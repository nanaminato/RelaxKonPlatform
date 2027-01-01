using System.Net;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.Logging;
using RelaxKonBuild;
using RelaxKonOS.Protocol.Developer;
using RelaxKonOS.ServerModules.Packaging;
using RelaxKonServer.Services;

internal static class OnlineStoreChecks
{
    public static async Task RunAsync(string os, string artifacts)
    {
        var work = Directory.CreateDirectory(Path.GetFullPath(Path.Combine(artifacts, Guid.NewGuid().ToString("N")))).FullName;
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var keyFile = Path.Combine(work, "test.pem");
        try
        {
            await File.WriteAllTextAsync(keyFile, key.ExportPkcs8PrivateKeyPem());
            var options = new ModulePublishingOptions
            {
                SourceId = "store-test", PublisherId = "test", KeyId = "test-key",
                PrivateKeyPath = keyFile, ArtifactOrigin = "https://store.invalid/"
            };
            StoreConfiguration.Export(os, work, options);
            var output = Path.Combine(work, "output");
            var builder = WebApplication.CreateSlimBuilder();
            builder.Configuration["ExtensionStore:Root"] = output;
            builder.Configuration["ExtensionStore:ModulePolicy"] = Path.Combine(work, "store-config", "module-policy.json");
            builder.Logging.ClearProviders();
            using var tls = RSA.Create(2048);
            var csr = new CertificateRequest("CN=localhost", tls, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
            using var generated = csr.CreateSelfSigned(DateTimeOffset.UtcNow.AddMinutes(-5), DateTimeOffset.UtcNow.AddHours(1));
            using var certificate = X509CertificateLoader.LoadPkcs12(generated.Export(X509ContentType.Pfx), null);
            builder.WebHost.ConfigureKestrel(k => k.Listen(IPAddress.Loopback, 0, l => l.UseHttps(certificate)));
            await using var host = builder.Build();
            host.MapExtensionStore();
            await host.StartAsync();
            using var http = new HttpClient(new HttpClientHandler
            {
                AllowAutoRedirect = false, UseProxy = false,
                ServerCertificateCustomValidationCallback = (req, cert, _, _) =>
                    req.RequestUri?.IsLoopback == true && cert?.Thumbprint == certificate.Thumbprint
            }) { BaseAddress = new Uri(host.Urls.Single()) };
            async Task Status(string path, HttpStatusCode code)
            {
                using var response = await http.GetAsync(path);
                if (response.StatusCode != code) throw new Exception($"{path}: {response.StatusCode}, expected {code}");
            }
            var publisher = new ExtensionPublisher(os, work, options);
            await Status("apps/catalog.json", HttpStatusCode.NotFound);
            await publisher.PublishAsync(new("app", "relaxkonos.notepad"), Console.WriteLine, default);
            using var index = await http.GetAsync("apps/catalog.json");
            if (index.Headers.CacheControl?.NoCache != true) throw new Exception("Stale index");
            var app = JsonSerializer.Deserialize<OfficialDesktopCatalogDocument>(await index.Content.ReadAsByteArrayAsync(),
                JsonSerializerOptions.Web)!.Releases.Single();
            var path = "apps/" + OfficialDesktopCatalogRules.ArtifactPath(app.AppId, app.Version);
            var bytes = await http.GetByteArrayAsync(path);
            if (Convert.ToHexStringLower(SHA256.HashData(bytes)) != app.Sha256) throw new Exception("App hash mismatch");
            await Status("apps/" + app.AppId + "/9.9.9.roapp", HttpStatusCode.NotFound);
            await Status("store-config/module-policy.json", HttpStatusCode.NotFound);
            await Status("test.pem", HttpStatusCode.NotFound);
            var policy = JsonSerializer.Deserialize<ModulePackageTrustPolicy>(
                File.ReadAllBytes(builder.Configuration["ExtensionStore:ModulePolicy"]!))!;
            var context = new ModulePackageContext("consumer", "win-x64", "1.0.0", false);
            var history = ModulePackageTrustHistory.Empty(policy, context);
            for (var n = 1; n <= 2; n++)
            {
                await publisher.PublishAsync(new("module", "cloud-webdav", $"1.0.{n}", ["win-x64"]), Console.WriteLine, default);
                var envelope = await http.GetByteArrayAsync("stable/catalog.json");
                var verified = ModulePackageVerifier.VerifyCatalog(envelope, policy, context, history, DateTimeOffset.UtcNow);
                if (verified.Catalog.Sequence != n || verified.Catalog.Releases.Length != n) throw new Exception("Bad history");
                var release = verified.Catalog.Releases.Single(r => r.Manifest.Version == $"1.0.{n}");
                await using var archive = await http.GetStreamAsync(new Uri(release.DownloadUri).AbsolutePath);
                await using var buffer = new MemoryStream();
                await archive.CopyToAsync(buffer);
                buffer.Position = 0;
                await ModulePackageVerifier.VerifyCandidateAsync(buffer, envelope, policy, context, history,
                    release.Manifest.ReleaseId, DateTimeOffset.UtcNow, default);
                history = verified.NextHistory;
            }
            var folder = Path.Combine(output, "ModuleDelivery");
            var catalogPath = Path.Combine(folder, "catalog.json");
            var signed = ModulePackageJson.Read<SignedModulePackageCatalog>(File.ReadAllBytes(catalogPath));
            var current = ModulePackageJson.Read<ModulePackageCatalog>(Convert.FromBase64String(signed.Payload));
            var old = current with { IssuedAt = DateTimeOffset.UtcNow.AddDays(-6), ExpiresAt = DateTimeOffset.UtcNow.AddHours(1) };
            var (expiring, _) = await ModulePackageBuilder.SignCatalogAsync(old, options.KeyId, keyFile);
            await File.WriteAllBytesAsync(catalogPath, expiring);
            var renewed = await publisher.PublishAsync(new("module", "cloud-webdav", "1.0.2", ["win-x64"]),
                Console.WriteLine, default, skipPublished: true);
            if (!renewed.Contains("ModuleDelivery/catalog.json") || renewed.Any(p => p.EndsWith(".rkmodule")))
                throw new Exception("Renewal must not recompile modules");
            var next = ModulePackageVerifier.VerifyCatalog(await http.GetByteArrayAsync("stable/catalog.json"),
                policy, context, history, DateTimeOffset.UtcNow).Catalog;
            if (next.Sequence != 3) throw new Exception("Expected a higher sequence");
            var revoked = next with { Sequence = 4, RevokedReleaseIds = [next.Releases.Single(r => r.Manifest.Version == "1.0.2").Manifest.ReleaseId] };
            var (blocked, _) = await ModulePackageBuilder.SignCatalogAsync(revoked, options.KeyId, keyFile);
            await File.WriteAllBytesAsync(catalogPath, blocked);
            await Status("cloud-webdav-1.0.2-win-x64.rkmodule", HttpStatusCode.NotFound);
            await Status("cloud-webdav-1.0.1-win-x64.rkmodule", HttpStatusCode.OK);
            File.WriteAllText(Path.Combine(folder, "unlisted.rkmodule"), "unlisted");
            await Status("unlisted.rkmodule", HttpStatusCode.NotFound);
            File.WriteAllText(Path.Combine(folder, "cloud-webdav-1.0.1-win-x64.rkmodule"), "bad");
            await Status("cloud-webdav-1.0.1-win-x64.rkmodule", HttpStatusCode.ServiceUnavailable);

            File.WriteAllText(Path.Combine(folder, "catalog.json"), "{}");
            await Status("stable/catalog.json", HttpStatusCode.ServiceUnavailable);
            await host.StopAsync();
            Console.WriteLine("PASS: live HTTPS publication, app download, two signed module revisions, tamper and isolation checks");
        }
        finally { File.Delete(keyFile); }
    }
}
