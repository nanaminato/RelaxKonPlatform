using System.Security.Cryptography;
using System.Text.Json;
using RelaxKonBuild;
using RelaxKonOS.ServerModules.Packaging;

foreach (var input in new[] { """{"kind":"app","id":"a","buildClient":true}""", """{"buildServer":true}""" })
{
    try
    {
        JsonSerializer.Deserialize<BuildRequest>(input, JsonSerializerOptions.Web);
        throw new Exception("Legacy system build request accepted");
    }
    catch (JsonException) { }
}
Console.WriteLine("PASS: system build flags rejected");
if (args.Length == 0) return;
if (args is ["--store-acceptance", var repo, var work])
{
    await OnlineStoreChecks.RunAsync(repo, work);
    return;
}
if (args is not ["--module-acceptance", var os, var artifacts])
    throw new ArgumentException("--module-acceptance OS_CHECKOUT WORKSPACE");

var run = Path.GetFullPath(Path.Combine(artifacts, Guid.NewGuid().ToString("N")));
Directory.CreateDirectory(run);
var keyPath = Path.Combine(run, "test.pem");
var output = Path.Combine(run, "output");
using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
try
{
    await File.WriteAllTextAsync(keyPath, key.ExportPkcs8PrivateKeyPem());
    var publisher = new ExtensionPublisher(os, run, new ModulePublishingOptions
    {
        SourceId = "publisher-test", PublisherId = "publisher-test", KeyId = "test-key",
        PrivateKeyPath = keyPath, ArtifactOrigin = "https://modules.example/"
    });
    var discovered = publisher.List().Single(t => t.Id == "cloud-storage");
    Check(discovered.Rids.Contains("linux-x64") && discovered.Rids.Contains("win-x64"), "RID discovery");
    Task<string[]> Publish(string version, string[] rids, bool sync = false) =>
        publisher.PublishAsync(new("module", "cloud-storage", version, rids), _ => { }, CancellationToken.None, sync);
    await Publish("0.0.1", ["win-x64", "linux-x64"]);
    Check((await Publish("0.0.1", ["win-x64", "linux-x64"], true)).Length == 0, "repeat sync should skip");
    var catalogPath = Path.Combine(output, "ModuleDelivery", "catalog.json");
    var firstEnvelope = await File.ReadAllBytesAsync(catalogPath);
    var context = new ModulePackageContext("publisher-test", "win-x64", "1.0.0", false);
    var policy = new ModulePackageTrustPolicy(1, "publisher-test", 1, true, "publisher-test", "official",
        "https://modules.example/", ["cloud-storage"],
        new Dictionary<string, string> { ["test-key"] = Convert.ToBase64String(key.ExportSubjectPublicKeyInfo()) }, 604800);
    var first = ModulePackageVerifier.VerifyCatalog(firstEnvelope, policy, context,
        ModulePackageTrustHistory.Empty(policy, context), DateTimeOffset.UtcNow);
    Check(first.Catalog.Sequence == 1 && first.Catalog.Releases.Select(release => release.Manifest.Rid)
        .Order(StringComparer.Ordinal).SequenceEqual(["linux-x64", "win-x64"]), "one signed directory contains both RIDs");
    try
    {
        await Publish("0.0.1", ["win-x64"]);
        throw new Exception("Expected immutable package rejection");
    }
    catch (InvalidOperationException error) when (error.Message.Contains("cloud-storage-0.0.1-win-x64.rkmodule")) { }
    var unchangedEnvelope = await File.ReadAllBytesAsync(catalogPath);
    Check(firstEnvelope.SequenceEqual(unchangedEnvelope), "rejected build leaves catalog intact");
    await Publish("0.0.2", ["win-x64"]);
    var second = ModulePackageVerifier.VerifyCatalog(await File.ReadAllBytesAsync(catalogPath), policy, context,
        first.NextHistory, DateTimeOffset.UtcNow);
    Check(second.Catalog.Sequence == 2 && second.Catalog.Releases.Length == 3, "next catalog preserves both previous releases");
    Check(!Directory.Exists(Path.Combine(output, "Downloads")), "module-only task leaves website download output alone");
    Console.WriteLine($"PASS: CloudStorage discovery, two RID archives, unified signature, immutable version, and catalog history (sequence 1 → 2). Output: {output}");

}
finally { File.Delete(keyPath); }

static void Check(bool valid, string message)
{
    if (!valid) throw new Exception(message);
}
