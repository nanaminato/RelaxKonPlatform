using System.Diagnostics;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using RelaxKonOS.Protocol.Developer;

namespace RelaxKonBuild;

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record BuildRequest(string Kind, string Id, string Version = "", IReadOnlyList<string>? Rids = null);
public sealed record Target(string Kind, string Id, string Name, string Version, string[] Rids);

/// <summary>Trusted checkouts only. Both the CLI and local publisher use the same lock and catalogs.</summary>
public sealed partial class ExtensionPublisher(string checkout, string workspace, ModulePublishingOptions settings)
{
    private readonly string os = Path.GetFullPath(checkout);
    private readonly string root = Path.GetFullPath(workspace);
    private readonly ModulePublishing modules = new(settings);

    public async Task<string> PlanRevisionAsync(byte[] plan, CancellationToken ct) =>
        await CleanHead(ct) + ":" + Convert.ToHexStringLower(SHA256.HashData(plan));

    private async Task<string> CleanHead(CancellationToken ct)
    {
        var head = await Run("git", ["rev-parse", "HEAD"], _ => { }, ct);
        if (head.Length is not (40 or 64) || !head.All(char.IsAsciiHexDigitLower)
            || (await Run("git", ["status", "--porcelain"], _ => { }, ct)).Length != 0)
            throw new InvalidOperationException("请使用干净的专用 Git 工作树。");
        return head;
    }

    private IEnumerable<(Target Target, string Directory)> Apps()
    {
        foreach (var dir in Directory.EnumerateDirectories(Path.Combine(os, "Applications")))
        {
            var file = Path.Combine(dir, "manifest.json");
            if (!File.Exists(file)) continue;
            using var doc = JsonDocument.Parse(File.ReadAllBytes(file));
            var body = doc.RootElement;
            var id = body.GetProperty("id").GetString()!;
            if (OfficialDesktopCatalogRules.ApplicationIds.Contains(id))
                yield return (new("app", id, body.GetProperty("displayName").GetString()!,
                    body.GetProperty("version").GetString()!, []), dir);
        }
    }

    public Target[] List() => Apps().Select(a => a.Target).OrderBy(a => a.Id)
        .Concat(ModulePublishing.Discover(os).Select(m => new Target("module", m.ModuleId, m.Name, "", m.Rids))).ToArray();

    public async Task<string[]> PublishAsync(BuildRequest request, Action<string> log, CancellationToken ct,
        bool skipPublished = false, string? revision = null)
    {
        if (!File.Exists(Path.Combine(os, "RelaxKonOS.sln"))) throw new ArgumentException("Invalid OS checkout");
        if (request.Kind is not ("app" or "module") || string.IsNullOrWhiteSpace(request.Id))
            throw new ArgumentException("Only app and module targets are supported");
        Directory.CreateDirectory(root);
        using var lease = File.Open(Path.Combine(root, "build.lock"), FileMode.OpenOrCreate, FileAccess.Write, FileShare.None);
        if (File.Exists(Path.Combine(root, "stable.channel")) ||
            File.Exists(Path.Combine(root, "dev.channel")) && !channelBuild)
            throw new InvalidOperationException("Use the channel commands for managed workspaces");
        var work = Directory.CreateDirectory(Path.Combine(root, "work", Guid.NewGuid().ToString("N")));
        try
        {
            ct.ThrowIfCancellationRequested();
            var sha = await CleanHead(ct);
            if (revision != null && !revision.StartsWith(sha + ":", StringComparison.Ordinal))
                throw new InvalidOperationException("计划执行期间源码已变化。");
            log($"Source: {sha}");
            if (request.Kind == "app")
                return await PublishApp(request, work.FullName, log, skipPublished, sha, ct);
            var targets = modules.Resolve(request, os);
            var output = Path.Combine(root, "output", ModulePublishing.OutputDirectory);
            var stage = Path.Combine(work.FullName, "stage");
            var renew = false;
            if (skipPublished)
                (targets, renew) = await modules.UnpublishedAsync(targets, request.Version, output, ct);
            if (targets.Count == 0 && !renew) return [];
            await modules.PreflightAsync(targets, request.Version, output, ct);
            var files = await modules.BuildAsync(targets, request.Version, sha, stage, output, work.FullName,
                (target, path) => Run("dotnet", ["publish", target.Module.Project, "-c", "Release", "-r", target.Rid,
                    "--self-contained", "false", "-m:1", "-o", path], log, ct), _ => { }, ct);
            if (await CleanHead(ct) != sha) throw new InvalidOperationException("模块构建期间源码已变化。");
            ct.ThrowIfCancellationRequested();
            Directory.CreateDirectory(output);
            // The previous catalog remains readable until every new immutable archive is present.
            var added = new List<string>();
            try
            {
                foreach (var file in Directory.GetFiles(stage, "*.rkmodule"))
                {
                    var dest = Path.Combine(output, Path.GetFileName(file));
                    if (File.Exists(dest)) continue; // existing release verified by BuildAsync
                    File.Move(file, dest);
                    added.Add(dest);
                }
                File.Move(Path.Combine(stage, "public-key.spki"), Path.Combine(output, "public-key.spki"), true);
                File.Move(Path.Combine(stage, "catalog.json"), Path.Combine(output, "catalog.json"), true);
            }
            catch
            {
                foreach (var file in added) File.Delete(file);
                throw;
            }
            return files.ToArray();
        }
        finally { work.Delete(recursive: true); }
    }

    private async Task<string[]> PublishApp(BuildRequest request, string work, Action<string> log, bool skip, string sha, CancellationToken ct)
    {
        var (app, project) = Apps().Single(a => a.Target.Id == request.Id);
        if (!OfficialDesktopCatalogRules.ValidVersion(app.Version) || request.Rids is { Count: > 0 }
            || (!string.IsNullOrEmpty(request.Version) && request.Version != app.Version && !gitMode))
            throw new ArgumentException("Application target must match the source manifest");
        var patch = gitMode && request.Version != app.Version;
        if (patch) app = app with { Version = request.Version };
        var output = Path.Combine(root, "output", "AppDelivery");
        var index = Path.Combine(output, "catalog.json");
        var inputs = new List<string>();
        var found = false;
        if (File.Exists(index))
        {
            var catalog = JsonSerializer.Deserialize<OfficialDesktopCatalogDocument>(File.ReadAllBytes(index), JsonSerializerOptions.Web);
            if (catalog?.SchemaVersion != OfficialDesktopCatalogRules.SchemaVersion || catalog.Releases is null)
                throw new InvalidDataException("Invalid existing catalog");
            foreach (var item in catalog.Releases)
            {
                if (!OfficialDesktopCatalogRules.IsValid(item)) throw new InvalidDataException("Invalid existing release");
                found |= item.AppId == app.Id && item.Version == app.Version;
                var path = Path.Combine(output, OfficialDesktopCatalogRules.ArtifactPath(item.AppId, item.Version));
                await using var stream = File.OpenRead(path);
                if (stream.Length != item.Bytes || Convert.ToHexStringLower(await SHA256.HashDataAsync(stream, ct)) != item.Sha256)
                    throw new InvalidDataException($"Archive mismatch: {path}");
                inputs.Add(path);
            }
        }
        else if (Directory.Exists(output) && Directory.EnumerateFileSystemEntries(output).Any())
            throw new InvalidDataException("Missing catalog in non-empty AppDelivery");
        if (found)
        {
            if (skip) return [];
            throw new InvalidOperationException("Version already published");
        }
        if (patch)
        {
            var copy = Path.Combine(work, "src");
            await Run("git", ["-c", "core.longpaths=true", "checkout-index", "--all", "--prefix=" + copy.Replace('\\', '/') + "/"], log, ct);
            project = Path.Combine(copy, Path.GetRelativePath(os, project));
            var manifest = Path.Combine(project, "manifest.json");
            var doc = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllBytes(manifest))!;
            doc["version"] = app.Version;
            File.WriteAllText(manifest, doc.ToJsonString());
        }
        var package = Path.Combine(work, "app.roapp");
        string[] cli = ["run", "-c", "Release", "--project", "Tools/RelaxKonOS.DevCli", "--"];
        await Run("dotnet", [.. cli, "pack", project, "--configuration", "Release", "--work-dir", work, "--output", package], log, ct);
        if (await CleanHead(ct) != sha) throw new InvalidOperationException("应用构建期间源码已变化。");
        await Run("dotnet", ["run", "-c", "Release", "--no-build", "--project", "Tools/RelaxKonOS.DevCli",
            "--", "official-catalog", "--output", output, .. inputs, package], log, ct);
        return ["AppDelivery/" + OfficialDesktopCatalogRules.ArtifactPath(app.Id, app.Version), "AppDelivery/catalog.json"];
    }

    private async Task<string> Run(string tool, string[] args, Action<string> log, CancellationToken ct, bool capture = false)
    {
        var start = new ProcessStartInfo(tool) { WorkingDirectory = os, UseShellExecute = false,
            RedirectStandardOutput = true, RedirectStandardError = true, CreateNoWindow = true };
        start.Environment.Remove("RELAXKON_MODULE_CONFIG");
        start.Environment.Remove("RELAXKON_STABLE_CONFIG");
        start.Environment["GIT_TERMINAL_PROMPT"] = "0";
        foreach (var arg in args) start.ArgumentList.Add(arg);
        using var process = Process.Start(start)!;
        using var registration = ct.Register(() =>
        {
            try { if (!process.HasExited) process.Kill(entireProcessTree: true); }
            catch (InvalidOperationException) { }
        });
        async Task<string> Read(StreamReader reader)
        {
            var last = "";
            while (await reader.ReadLineAsync() is { } line) log(last = line);
            return last;
        }
        var stdout = capture ? process.StandardOutput.ReadToEndAsync() : Read(process.StandardOutput);
        var stderr = Read(process.StandardError);
        await Task.WhenAll(stdout, stderr, process.WaitForExitAsync());
        ct.ThrowIfCancellationRequested();
        if (process.ExitCode != 0) throw new InvalidOperationException($"{tool} failed ({process.ExitCode})");
        return await stdout;
    }
}
