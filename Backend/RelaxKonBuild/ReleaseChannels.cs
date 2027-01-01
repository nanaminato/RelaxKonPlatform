using System.Security.Cryptography;
using System.Text.Json;
using RelaxKonOS.Protocol.Developer;
using RelaxKonOS.ServerModules.Packaging;
using static RelaxKonOS.Protocol.Developer.OfficialDesktopCatalogRules;
using static RelaxKonBuild.ModulePublishing;

namespace RelaxKonBuild;

public sealed class ReleaseChannels(string root, string channel, ModulePublishingOptions options, Action<string> log, string actor)
{
    private readonly string home = Path.Combine(root, channel);
    private readonly ModulePublishing signer = new(options);
    private string Folder(string kind) => Path.Combine(home, "output", kind == "app" ? "AppDelivery" : OutputDirectory);
    private string Index(string kind) => Path.Combine(Folder(kind), CatalogName);
    private string History(string kind) => Path.Combine(home, "history", kind);
    private string Pause(string kind) => Path.Combine(home, kind + ".paused");
    private static string Hash(byte[] bytes) => Convert.ToHexStringLower(SHA256.HashData(bytes));
    private static void Atomic(string path, byte[] bytes)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path + ".tmp", bytes);
        File.Move(path + ".tmp", path, true);
    }

    private void Initialize()
    {
        Directory.CreateDirectory(home);
        using var lease = File.Open(Path.Combine(home, "build.lock"), FileMode.OpenOrCreate, FileAccess.Write, FileShare.None);
        var marker = Path.Combine(home, channel + ".channel");
        if (!File.Exists(marker))
        {
            if (Directory.Exists(Path.Combine(home, "output"))) throw new InvalidOperationException("Use a new channel workspace");
            Atomic(marker, JsonSerializer.SerializeToUtf8Bytes(channel));
        }
    }

    public static async Task<int> RunAsync(string[] args, ModulePublishingOptions devSettings, CancellationToken ct,
        Action<string>? output = null, string? user = null, ModulePublishingOptions? stable = null)
    {
        var root = Directory.CreateDirectory(Path.GetFullPath(args[1])).FullName;
        var write = output ?? Console.WriteLine;
        var account = user ?? Environment.UserName;
        var dev = new ReleaseChannels(root, "dev", devSettings, write, account);
        var watch = args[2] == "dev-watch";
        if (args[2] is "dev-sync" or "dev-watch" && args.Length is not (4 or 5))
            throw new ArgumentException("dev-sync | dev-watch PLAN [branch]");
        string? previous = null;
        var recheck = DateTimeOffset.MinValue;
        do
        {
            try
            {
                using var lease = File.Open(Path.Combine(root, "channels.lock"), FileMode.OpenOrCreate, FileAccess.Write, FileShare.None);
                dev.Initialize();
                if (args[2] is "dev-sync" or "dev-watch")
                {
                    if (File.Exists(dev.Pause("app")) || File.Exists(dev.Pause("module")))
                        throw new InvalidOperationException("Dev paused after rollback. Use resume dev app|module");
                    try
                    {
                        previous = await ExtensionPublisher.GitSyncAsync(args[0], dev.home, devSettings,
                            File.ReadAllBytes(args[3]), args.ElementAtOrDefault(4), false,
                            DateTimeOffset.UtcNow >= recheck ? null : previous, write, ct, managed: true);
                    }
                    finally
                    {
                        dev.Save("app", "sync");
                        dev.Save("module", "sync");
                    }
                    if (DateTimeOffset.UtcNow >= recheck)
                    {
                        await dev.Status(ct);
                        var notice = Path.Combine(root, "stable", "expiry.json");
                        if (File.Exists(notice))
                        {
                            var expiry = JsonSerializer.Deserialize<Expiry>(File.ReadAllBytes(notice))!;
                            if (DateTimeOffset.UtcNow >= expiry.WarnAt)
                                Console.Error.WriteLine($"Stable catalog expires {expiry.ExpiresAt:O}. Check status stable and renew stable");
                        }
                        recheck = DateTimeOffset.UtcNow.AddSeconds(Math.Clamp(devSettings.ValiditySeconds / 10, 30, 3600));
                    }
                }
                else
                {
                    var promote = args[2] is "review" or "approve";
                    var name = promote ? "stable" : args.ElementAtOrDefault(3);
                    if (name is not ("dev" or "stable")) throw new ArgumentException("Expected dev or stable");
                    var target = dev;
                    if (name == "stable")
                    {
                        var settings = stable ?? ReadStable();
                        target = new(root, name, settings, write, account);
                        if (settings.SourceId == devSettings.SourceId || settings.ArtifactOrigin == devSettings.ArtifactOrigin
                            || settings.PublisherId != devSettings.PublisherId || settings.Purpose != devSettings.Purpose
                            || target.signer.ValidateSettings() == dev.signer.ValidateSettings())
                            throw new InvalidOperationException("Use separate source IDs, origins and keys with a common publisher and purpose");
                        target.Initialize();
                    }
                    return await target.Execute(args[2..], dev, ct);
                }
            }
            catch (Exception e) when (watch && !ct.IsCancellationRequested)
            {
                previous = null;
                Console.Error.WriteLine("Dev retry in 30s: " + e.Message);
            }
            if (watch) await Task.Delay(TimeSpan.FromSeconds(30), ct);
        } while (watch);
        return 0;
    }

    private static ModulePublishingOptions ReadStable()
    {
        var config = Environment.GetEnvironmentVariable("RELAXKON_STABLE_CONFIG")
            ?? throw new ArgumentException("Set RELAXKON_STABLE_CONFIG for Stable operations");
        using var json = JsonDocument.Parse(File.ReadAllBytes(config));
        return json.RootElement.GetProperty("ModulePublishing").Deserialize<ModulePublishingOptions>()!;
    }

    public sealed record Package(string Kind, string Id, string Version, string Rid, string Digest);
    public async Task<object> InspectAsync(CancellationToken ct)
    {
        var catalog = await Modules(Index("module"), ct);
        var packages = Apps(Index("app")).Select(a => new Package("app", a.AppId, a.Version, "", a.Sha256))
            .Concat(catalog?.Releases.Select(r => new Package("module", r.Manifest.ModuleId, r.Manifest.Version,
                r.Manifest.Rid, r.ArchiveSha256)) ?? []).ToArray();
        var events = Path.Combine(home, "history", "events.jsonl");
        var history = File.Exists(events) ? File.ReadLines(events).Where(line => line.Length > 0)
            .TakeLast(200).Reverse().Select(line => JsonSerializer.Deserialize<JsonElement>(line)).ToArray() : [];
        var paused = new[] { "app", "module" }.Where(k => File.Exists(Pause(k))).ToArray();
        var expiry = catalog?.ExpiresAt;
        var warning = catalog == null ? null : (DateTimeOffset?)(catalog.ExpiresAt - (catalog.ExpiresAt - catalog.IssuedAt) / 5);
        return new { channel, packages, history, paused, expiry, warning, catalog?.Sequence };
    }

    private string Save(string kind, string action)
    {
        if (!File.Exists(Index(kind)))
        {
            if (File.Exists(Path.Combine(History(kind), "current")))
                throw new InvalidDataException("Missing active catalog. Restore the workspace from backup");
            return "empty";
        }
        var bytes = File.ReadAllBytes(Index(kind));
        var id = Hash(bytes);
        var path = Path.Combine(History(kind), id + ".json");
        if (!File.Exists(path)) Atomic(path, bytes);
        else if (Hash(File.ReadAllBytes(path)) != id) throw new InvalidDataException("Snapshot corrupted");
        var head = Path.Combine(History(kind), "current");
        if (!File.Exists(head) || File.ReadAllText(head) != id)
        {
            var entry = new { time = DateTimeOffset.UtcNow, actor, channel, kind, action, snapshot = id };
            File.AppendAllText(Path.Combine(home, "history", "events.jsonl"), JsonSerializer.Serialize(entry) + Environment.NewLine);
            Atomic(head, System.Text.Encoding.ASCII.GetBytes(id));
            log($"Snapshot {channel} {kind} {id}");
        }
        return id;
    }

    private async Task<ModulePackageCatalog?> Modules(string path, CancellationToken ct) =>
        File.Exists(path) ? await signer.ReadPreviousAsync(path, signer.ValidateSettings(), ct) : null;

    private sealed record Expiry(DateTimeOffset WarnAt, DateTimeOffset ExpiresAt);

    private async Task<int> Status(CancellationToken ct)
    {
        var catalog = await Modules(Index("module"), ct);
        if (catalog == null) { log($"{channel}: no signed catalog"); return 0; }
        var left = catalog.ExpiresAt - DateTimeOffset.UtcNow;
        var threshold = (catalog.ExpiresAt - catalog.IssuedAt) / 5;
        if (channel == "stable")
            Atomic(Path.Combine(home, "expiry.json"), JsonSerializer.SerializeToUtf8Bytes(
                new Expiry(catalog.ExpiresAt - threshold, catalog.ExpiresAt)));
        var state = left <= TimeSpan.Zero ? "EXPIRED" :
            left <= threshold ? "WARNING" : "OK";
        log($"{state} {channel} sequence={catalog.Sequence} expires={catalog.ExpiresAt:O} remaining={left}");
        return state == "OK" ? 0 : 2;
    }

    private async Task<int> Execute(string[] command, ReleaseChannels dev, CancellationToken ct)
    {
        if (command is ["status", _]) return await Status(ct);
        if (command is ["history", _])
        {
            var events = Path.Combine(home, "history", "events.jsonl");
            if (File.Exists(events)) Console.Write(File.ReadAllText(events));
            return 0;
        }
        var promote = command[0] is "review" or "approve";
        var kind = promote ? command.ElementAtOrDefault(1) : command.ElementAtOrDefault(2);
        if (command is ["renew", _]) kind = "module";
        if (kind is not ("app" or "module")) throw new ArgumentException("Expected app or module");
        var current = Save(kind, "checkpoint");
        var source = this;
        var input = Index(kind);
        var action = command[0];
        string? candidate = null;
        if (promote)
        {
            if (command is not (["review", _, _, _] or ["approve", _, _, _, _]))
                throw new ArgumentException("review KIND ID VERSION | approve KIND ID VERSION REVIEW_HASH");
            source = dev;
            input = dev.Index(kind);
            candidate = dev.Save(kind, "candidate");
            var token = Hash(JsonSerializer.SerializeToUtf8Bytes(new { candidate, current, kind, id = command[2],
                version = command[3], options.SourceId, options.ArtifactOrigin, options.KeyId, key = signer.ValidateSettings() }));
            if (action == "approve" && token != command[4]) throw new InvalidOperationException("Review changed or invalid. Review again");
            action = $"{action} {command[2]} {command[3]} {token}";
        }
        else if (command is ["rollback", _, _, _] || command is ["resume", "dev", _])
        {
            var snapshot = command[0] == "resume" ? File.ReadAllText(Pause(kind)) : command[3];
            if (snapshot.Length != 64 || !snapshot.All(char.IsAsciiHexDigitLower)) throw new ArgumentException("Invalid snapshot");
            input = Path.Combine(History(kind), snapshot + ".json");
            if (Hash(File.ReadAllBytes(input)) != snapshot) throw new InvalidDataException("Snapshot mismatch");
            action += " " + snapshot;
        }
        else if (command is not ["renew", _]) throw new ArgumentException("Invalid channel command");

        var stage = Directory.CreateDirectory(Path.Combine(home, "work", Guid.NewGuid().ToString("N")));
        try
        {
            if (kind == "app") await StageApps(source, input, stage.FullName, promote ? command : null, ct);
            else await StageModules(source, input, stage.FullName, promote ? command : null, ct);
            if (promote && (Hash(File.ReadAllBytes(input)) != candidate || Save(kind, "checkpoint") != current))
                throw new InvalidOperationException("Catalog changed during review");
            if (command[0] == "review") { log(action); return 0; }
            ct.ThrowIfCancellationRequested();
            if (channel == "dev" && command[0] == "rollback" && !File.Exists(Pause(kind)))
                Atomic(Pause(kind), System.Text.Encoding.ASCII.GetBytes(current));
            var index = Path.Combine(stage.FullName, CatalogName);
            foreach (var file in Directory.EnumerateFiles(stage.FullName, "*", SearchOption.AllDirectories))
            {
                if (file == index) continue;
                var dest = Path.Combine(Folder(kind), Path.GetRelativePath(stage.FullName, file));
                Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
                if (File.Exists(dest))
                {
                    using var before = File.OpenRead(dest);
                    using var after = File.OpenRead(file);
                    if (!SHA256.HashData(before).SequenceEqual(SHA256.HashData(after))) throw new InvalidDataException("Immutable archive conflict");
                }
                else File.Move(file, dest);
            }
            File.Move(index, Index(kind), true);
            Save(kind, action);
            if (command[0] == "resume") File.Delete(Pause(kind));
            if (kind == "module") await Status(ct);
            return 0;
        }
        finally { stage.Delete(true); }
    }

    private static OfficialDesktopCatalogEntry[] Apps(string path)
    {
        if (!File.Exists(path)) return [];
        var doc = JsonSerializer.Deserialize<OfficialDesktopCatalogDocument>(File.ReadAllBytes(path), JsonSerializerOptions.Web);
        if (doc?.SchemaVersion != SchemaVersion || doc.Releases.Length > MaximumReleases || !doc.Releases.All(IsValid)
            || doc.Releases.DistinctBy(a => (a.AppId, a.Version)).Count() != doc.Releases.Length)
            throw new InvalidDataException("Invalid App catalog");
        return doc.Releases;
    }

    private async Task StageApps(ReleaseChannels source, string input, string stage, string[]? request, CancellationToken ct)
    {
        var items = Apps(input);
        if (request != null)
        {
            var item = items.Single(a => a.AppId == request[2] && a.Version == request[3]);
            log($"{item.DisplayName} {item.Version} sha256={item.Sha256}");
            var published = Apps(Index("app"));
            if (published.Any(a => a.AppId == item.AppId && a.Version == item.Version))
                throw new InvalidOperationException("App version already approved");
            items = [item, .. published];
        }
        foreach (var item in items)
        {
            var path = ArtifactPath(item.AppId, item.Version);
            var file = Path.Combine(stage, path);
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            File.Copy(Path.Combine((request != null && item == items[0] ? source : this).Folder("app"), path), file);
            await using var stream = File.OpenRead(file);
            if (stream.Length != item.Bytes || Convert.ToHexStringLower(await SHA256.HashDataAsync(stream, ct)) != item.Sha256)
                throw new InvalidDataException("App digest mismatch");
        }
        var bytes = JsonSerializer.SerializeToUtf8Bytes(new OfficialDesktopCatalogDocument(SchemaVersion,
            items.OrderBy(a => a.AppId).ThenByDescending(a => Version.Parse(a.Version)).ToArray()), JsonSerializerOptions.Web);
        if (bytes.Length > MaximumCatalogBytes || items.Length > MaximumReleases) throw new InvalidDataException("Catalog full");
        File.WriteAllBytes(Path.Combine(stage, CatalogName), bytes);
    }

    private async Task StageModules(ReleaseChannels source, string input, string stage, string[]? request, CancellationToken ct)
    {
        var old = await Modules(Index("module"), ct);
        var from = await source.Modules(input, ct) ?? throw new InvalidDataException("Missing module catalog");
        var releases = from.Releases.ToList();
        if (request != null)
        {
            if (from.ExpiresAt <= DateTimeOffset.UtcNow) throw new InvalidOperationException("Renew Dev first");
            releases = releases.Where(r => r.Manifest.ModuleId == request[2] && r.Manifest.Version == request[3]).ToList();
            releases.RemoveAll(r => old?.Releases.Any(a => ArchiveName(a) == ArchiveName(r)
                && a.ArchiveSha256 == r.ArchiveSha256) == true);
            if (releases.Count == 0) throw new InvalidOperationException("Unknown module version");
            foreach (var item in releases)
            {
                if (from.RevokedReleaseIds.Contains(item.Manifest.ReleaseId) || from.RevokedDigests.Contains(item.ArchiveSha256))
                    throw new InvalidOperationException("Dev release revoked");
                var file = ArchiveName(item);
                log($"{file} commit={item.Manifest.SourceCommit} sha256={item.ArchiveSha256}");
                File.Copy(Path.Combine(source.Folder("module"), file), Path.Combine(stage, file));
                if (request[0] == "review")
                {
                    await using var stream = File.OpenRead(Path.Combine(stage, file));
                    await ModulePackageVerifier.VerifyArchiveContentAsync(stream, item);
                }
            }
            if (request[0] == "review") return;
            releases = releases.Select(r => r with { DownloadUri = options.ArtifactOrigin + ArchiveName(r) })
                .Concat(old?.Releases ?? []).ToList();
        }
        if (old != null && releases.Any(r => old.RevokedReleaseIds.Contains(r.Manifest.ReleaseId)
            || old.RevokedDigests.Contains(r.ArchiveSha256)))
            throw new InvalidOperationException("Cannot restore revoked releases");
        await signer.SignAsync(releases, old, stage, Folder("module"), ct);
    }
}
