using System.Security.Cryptography;
using System.Text.Json;
using RelaxKonOS.Protocol.Developer;
using RelaxKonOS.ServerModules.Packaging;

namespace RelaxKonServer.Services;

/// <summary>Read the two committed indexes directly. Never expose the build workspace as static files.</summary>
public static class ExtensionStore
{
    public static void MapExtensionStore(this WebApplication app)
    {
        var root = app.Configuration["ExtensionStore:Root"];
        if (string.IsNullOrWhiteSpace(root)) return;
        if (!Path.IsPathFullyQualified(root)) throw new InvalidOperationException("ExtensionStore:Root must be absolute.");
        var apps = Path.Combine(root, "AppDelivery");
        var modules = Path.Combine(root, "ModuleDelivery");
        var policyPath = app.Configuration["ExtensionStore:ModulePolicy"];
        var policy = string.IsNullOrWhiteSpace(policyPath) ? null :
            JsonSerializer.Deserialize<ModulePackageTrustPolicy>(File.ReadAllBytes(policyPath), JsonSerializerOptions.Web)
                ?? throw new InvalidDataException("Missing module store policy");
        string[] methods = ["GET", "HEAD"];
        app.MapMethods("/apps/catalog.json", methods, Task<IResult> (HttpContext ctx) => Serve(ctx, apps, null, null));
        app.MapMethods("/apps/{id}/{version}.roapp", methods, (HttpContext ctx, string id, string version) =>
            OfficialDesktopCatalogRules.ApplicationIds.Contains(id) && OfficialDesktopCatalogRules.ValidVersion(version)
                ? Serve(ctx, apps, OfficialDesktopCatalogRules.ArtifactPath(id, version), null)
                : Task.FromResult(Results.NotFound()));
        if (policy == null) return;
        app.MapMethods("/stable/catalog.json", methods, Task<IResult> (HttpContext ctx) => Serve(ctx, modules, null, policy));
        app.MapMethods("/{name}.rkmodule", methods, (HttpContext ctx, string name) =>
            Serve(ctx, modules, name + ".rkmodule", policy));
    }

    private static async Task<IResult> Serve(HttpContext ctx, string directory, string? requested, ModulePackageTrustPolicy? policy)
    {
        ctx.Response.Headers.CacheControl = "no-store";
        try
        {
            var index = Path.Combine(directory, "catalog.json");
            if (!File.Exists(index)) return Results.NotFound();
            if (Linked(directory) || Linked(index)) return Results.NotFound();
            byte[] bytes;
            await using (var input = Open(index))
            {
                if (input.Length > (policy == null ? OfficialDesktopCatalogRules.MaximumCatalogBytes : 6 * 1024 * 1024))
                    throw new InvalidDataException("Oversized catalog");
                bytes = new byte[input.Length];
                await input.ReadExactlyAsync(bytes, ctx.RequestAborted);
            }
            var files = new Dictionary<string, (long Size, string Hash)>(StringComparer.Ordinal);
            if (policy == null)
            {
                var doc = JsonSerializer.Deserialize<OfficialDesktopCatalogDocument>(bytes, JsonSerializerOptions.Web);
                if (doc?.SchemaVersion != OfficialDesktopCatalogRules.SchemaVersion ||
                    doc.Releases is not { Length: <= OfficialDesktopCatalogRules.MaximumReleases })
                    throw new InvalidDataException("Invalid app catalog");
                foreach (var entry in doc.Releases)
                {
                    if (!OfficialDesktopCatalogRules.IsValid(entry) ||
                        !files.TryAdd(OfficialDesktopCatalogRules.ArtifactPath(entry.AppId, entry.Version), (entry.Bytes, entry.Sha256)))
                        throw new InvalidDataException("Invalid app release");
                }
            }
            else
            {
                var context = new ModulePackageContext("store", "", "1.0.0", false);
                var catalog = ModulePackageVerifier.VerifyCatalog(bytes, policy, context,
                    ModulePackageTrustHistory.Empty(policy, context), DateTimeOffset.UtcNow).Catalog;
                foreach (var release in catalog.Releases)
                {
                    var m = release.Manifest;
                    if (catalog.RevokedReleaseIds.Contains(m.ReleaseId) || catalog.RevokedDigests.Contains(release.ArchiveSha256)) continue;
                    var name = $"{m.ModuleId}-{m.Version}-{m.Rid}.rkmodule";
                    if (release.DownloadUri != policy.ArtifactOrigin + name ||
                        !files.TryAdd(name, (release.ArchiveBytes, release.ArchiveSha256)))
                        throw new InvalidDataException("Invalid module release");
                }
            }
            if (requested == null)
            {
                ctx.Response.Headers.CacheControl = "no-cache";
                return Results.Bytes(bytes, "application/json");
            }
            if (!files.TryGetValue(requested, out var file)) return Results.NotFound();
            var path = Path.Combine(directory, requested);
            if (Linked(Path.GetDirectoryName(path)!) || Linked(path)) return Results.NotFound();
            var stream = Open(path);
            try
            {
                if (stream.Length != file.Size ||
                    Convert.ToHexStringLower(await SHA256.HashDataAsync(stream, ctx.RequestAborted)) != file.Hash)
                    throw new InvalidDataException("Store archive mismatch");
                stream.Position = 0;
                ctx.Response.Headers.CacheControl = policy == null ? "public, max-age=31536000, immutable" : "no-cache";
                return Results.File(stream, "application/octet-stream", enableRangeProcessing: true);
            }
            catch { await stream.DisposeAsync(); throw; }
        }
        catch (Exception e) when (e is IOException or InvalidDataException or JsonException or ModulePackageException or UnauthorizedAccessException)
        {
            ctx.RequestServices.GetRequiredService<ILoggerFactory>().CreateLogger("ExtensionStore")
                .LogWarning(e, "Store content unavailable for {Path}", ctx.Request.Path);
            return Results.StatusCode(StatusCodes.Status503ServiceUnavailable);
        }
    }

    private static bool Linked(string path) => File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint);
    private static FileStream Open(string path) => new(path, FileMode.Open, FileAccess.Read,
        FileShare.Read | FileShare.Delete, 65536, FileOptions.Asynchronous | FileOptions.SequentialScan);
}
