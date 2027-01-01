using System.Text.Json;
using System.Text.Json.Nodes;
using RelaxKonOS.ServerModules.Packaging;

namespace RelaxKonBuild;

public static class StoreConfiguration
{
    // Export trust material locally, never enroll a key downloaded alongside a catalog.
    public static void Export(string checkout, string workspace, ModulePublishingOptions settings)
    {
        var publicKey = new ModulePublishing(settings).ValidateSettings();
        var os = Path.GetFullPath(checkout);
        var defaults = JsonNode.Parse(File.ReadAllBytes(Path.Combine(os, "RelaxKonOS.Server", "appsettings.json")),
            documentOptions: new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true });
        var source = defaults?["ModulePackages"]?["Sources"]?[settings.SourceId];
        // ASP.NET configuration merges arrays by index. Preserve the trusted host's built-in ordering.
        var ids = source?["AuthorizedModuleIds"]?.Deserialize<string[]>()
            ?? ModulePublishing.Discover(os).Select(m => m.ModuleId).ToArray();
        if (ids.Length == 0 || settings.Purpose != "official")
            throw new InvalidOperationException("An official source and configured modules are required.");
        var policy = new ModulePackageTrustPolicy(1, settings.SourceId, (source?["Revision"]?.GetValue<long>() ?? 0) + 1,
            true, settings.PublisherId, settings.Purpose, settings.ArtifactOrigin, ids,
            new Dictionary<string, string> { [settings.KeyId] = publicKey }, settings.ValiditySeconds);
        var hostPolicy = JsonSerializer.SerializeToNode(policy)!.AsObject();
        hostPolicy["CatalogUri"] = settings.ArtifactOrigin + "stable/catalog.json";
        var folder = Path.Combine(Path.GetFullPath(workspace), "store-config");
        if (Directory.Exists(folder) && Directory.EnumerateFileSystemEntries(folder).Any())
            throw new InvalidOperationException("Export directory is not empty. Use a fresh private workspace.");
        Directory.CreateDirectory(folder);
        var json = new JsonSerializerOptions { WriteIndented = true };
        void Write(string name, object value)
        {
            using var file = File.Open(Path.Combine(folder, name), FileMode.CreateNew, FileAccess.Write);
            JsonSerializer.Serialize(file, value, json);
        }
        Write("module-policy.json", policy);
        Write("catalog-source.json", new { catalogUri = settings.ArtifactOrigin + "apps/catalog.json" });
        Write("appsettings.host.fragment.json", new
        {
            ModulePackages = new
            {
                Refresh = new { Enabled = true, IntervalSeconds = 300 },
                Sources = new Dictionary<string, JsonObject> { [settings.SourceId] = hostPolicy }
            }
        });
        Console.WriteLine(folder);
    }
}
