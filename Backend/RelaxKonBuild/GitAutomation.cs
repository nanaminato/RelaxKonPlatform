using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Xml.Linq;
using RelaxKonOS.Protocol.Developer;

namespace RelaxKonBuild;

public sealed partial class ExtensionPublisher
{
    private bool gitMode;
    private bool channelBuild;
    private sealed record Baseline(string Commit, string Hash, string Version, string Floor);

    internal static async Task<string> GitSyncAsync(string source, string workspace, ModulePublishingOptions options,
        byte[] plan, string? branch, bool preview, string? previous, Action<string> log, CancellationToken ct, bool managed = false)
    {
        var requests = JsonSerializer.Deserialize<BuildRequest[]>(plan, JsonSerializerOptions.Web);
        if (requests is not { Length: > 0 } || requests.Any(r => r == null || r.Kind is not ("app" or "module"))
            || requests.DistinctBy(r => (r.Kind, r.Id)).Count() != requests.Length)
            throw new InvalidDataException("Expected unique app/module targets");
        if (Directory.Exists(source))
        {
            source = Path.GetFullPath(source);
            var relative = Path.GetRelativePath(source, Path.GetFullPath(workspace)).Replace('\\', '/');
            if (!Path.IsPathRooted(relative) && relative != ".." && !relative.StartsWith("../"))
                throw new ArgumentException("Keep the workspace outside the source repository");
        }
        else if (!Uri.TryCreate(source, UriKind.Absolute, out var uri) || uri.Scheme is not ("https" or "ssh"))
            throw new ArgumentException("Expected a trusted local repository, HTTPS or SSH URL");

        Directory.CreateDirectory(workspace);
        using var lease = File.Open(Path.Combine(workspace, "git.lock"), FileMode.OpenOrCreate, FileAccess.Write, FileShare.None);
        var cache = Directory.CreateDirectory(Path.Combine(workspace, "git-source")).FullName;
        var publisher = new ExtensionPublisher(cache, workspace, options) { gitMode = true, channelBuild = managed };
        Task<string> Git(params string[] args) => publisher.Run("git", args, _ => { }, ct, capture: true);
        var marker = Path.Combine(cache, ".git", "relaxkon-build");
        if (!Directory.EnumerateFileSystemEntries(cache).Any())
        {
            await Git("init", "-q");
            File.WriteAllText(marker, "1");
        }
        if (!File.Exists(marker)) throw new InvalidOperationException("Expected a dedicated git-source cache");
        var reference = branch == null ? "HEAD" : "refs/heads/" + branch;
        if (branch != null) await Git("check-ref-format", reference);
        await Git("fetch", "--quiet", "--no-tags", "--no-recurse-submodules", "--", source, reference);
        var commit = (await Git("rev-parse", "--verify", "FETCH_HEAD^{commit}")).Trim();
        var revision = commit + ":" + Convert.ToHexStringLower(SHA256.HashData(plan));
        if (revision == previous) return revision;
        await Git("-c", "core.longpaths=true", "checkout", "--quiet", "--detach", commit);
        var sha = await publisher.CleanHead(ct);
        log($"Git {reference} {sha}");
        var tree = (await Git("ls-tree", "-rz", "--full-tree", sha)).Split('\0', StringSplitOptions.RemoveEmptyEntries)
            .ToDictionary(line => line[(line.IndexOf('\t') + 1)..], line => line, StringComparer.OrdinalIgnoreCase);
        await publisher.ProcessPlan(requests, sha, tree, preview, log, ct);
        return revision;
    }

    private async Task ProcessPlan(BuildRequest[] requests, string sha, Dictionary<string,string> tree,
        bool preview, Action<string> log, CancellationToken ct)
    {
        var state = Path.Combine(root, "git-state.json");
        var saved = File.Exists(state)
            ? JsonSerializer.Deserialize<Dictionary<string, Baseline>>(File.ReadAllBytes(state))
                ?? throw new InvalidDataException("Invalid Git state")
            : new Dictionary<string, Baseline>();
        var versions = new Dictionary<string, Version>();
        void Record(string key, string value)
        {
            var v = Version.Parse(value);
            if (v > versions.GetValueOrDefault(key)) versions[key] = v;
        }
        var apps = Path.Combine(root, "output", "AppDelivery", "catalog.json");
        if (requests.Any(r => r.Kind == "app") && File.Exists(apps))
            foreach (var item in JsonSerializer.Deserialize<OfficialDesktopCatalogDocument>(
                File.ReadAllBytes(apps), JsonSerializerOptions.Web)!.Releases)
                Record("app:" + item.AppId, item.Version);
        var output = Path.Combine(root, "output", ModulePublishing.OutputDirectory);
        var catalog = Path.Combine(output, ModulePublishing.CatalogName);
        if (requests.Any(r => r.Kind == "module") && File.Exists(catalog))
            foreach (var item in (await modules.ReadPreviousAsync(catalog, modules.ValidateSettings(), ct)).Releases)
                Record("module:" + item.Manifest.ModuleId, item.Manifest.Version);

        var jobs = new List<(string Key, BuildRequest Request, Baseline Next, bool ReuseVersion)>();
        foreach (var request in requests)
        {
            var key = request.Kind + ":" + request.Id;
            var floor = request.Version;
            string project;
            if (request.Kind == "app")
            {
                var app = Apps().Single(a => a.Target.Id == request.Id);
                if (request.Rids is { Count: > 0 } || !OfficialDesktopCatalogRules.ValidVersion(app.Target.Version)
                    || (!string.IsNullOrEmpty(floor) && floor != app.Target.Version))
                    throw new ArgumentException("Invalid application plan for " + key);
                floor = app.Target.Version;
                project = Directory.GetFiles(app.Directory, "*.csproj").Single();
            }
            else project = modules.Resolve(request, os)[0].Module.Project;

            var hash = InputHash(project, request.Kind == "app", tree);
            var old = saved.GetValueOrDefault(key);
            var latest = versions.GetValueOrDefault(key);
            var changed = old == null || old.Hash != hash || old.Floor != floor;
            var version = Version.Parse(floor);
            if (!changed)
            {
                version = Version.Parse(old!.Version);
                if (latest != version) throw new InvalidOperationException($"Catalog diverged from Git state: {key}");
            }
            else if (latest >= version)
            {
                version = new Version(latest.Major, latest.Minor, checked(latest.Build + 1));
                log($"Auto version {key}: {floor} -> {version}");
            }
            var next = request with { Version = version.ToString() };
            if (!changed && request.Kind == "module")
            {
                var (pending, renew) = await modules.UnpublishedAsync(modules.Resolve(next, os), next.Version, output, ct);
                if (pending.Count > 0 || renew)
                {
                    log(pending.Count == 0 ? $"Renew {key}" : $"Build {key} {version} {string.Join(' ', pending.Select(t => t.Rid))}");
                    jobs.Add((key, next, old!, true));
                    continue;
                }
            }
            if (!changed) { log($"Unchanged: {key}"); continue; }
            log($"Build {key} {version} {string.Join(' ', next.Rids ?? [])}");
            jobs.Add((key, next, new(sha, hash, next.Version, floor), false));
        }
        if (preview) return;
        foreach (var job in jobs)
        {
            foreach (var path in await PublishAsync(job.Request, log, ct, job.ReuseVersion, sha + ":git"))
                log(path);
            saved[job.Key] = job.Next;
            File.WriteAllBytes(state + ".tmp", JsonSerializer.SerializeToUtf8Bytes(saved));
            File.Move(state + ".tmp", state, true);
        }
    }

    // Hash tracked paths as well as Git object IDs so renames and removals invalidate the right targets.
    private string InputHash(string project, bool app, Dictionary<string,string> tree)
    {
        var inputs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var visited = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        string Relative(string file) => Path.GetRelativePath(os, file).Replace('\\', '/');
        void Visit(string file)
        {
            if (!visited.Add(file)) return;
            if (!tree.ContainsKey(Relative(file))) throw new InvalidDataException("Untracked project: " + file);
            var dir = Path.GetDirectoryName(file)!;
            var prefix = Relative(dir) + "/";
            foreach (var path in tree.Keys)
                if (path.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) && !path.EndsWith(".md", StringComparison.OrdinalIgnoreCase))
                    inputs.Add(path);
            for (var parent = dir; ; parent = Path.GetDirectoryName(parent)!)
            {
                foreach (var name in new[] { "global.json", "Directory.Build.props", "Directory.Build.targets", "Directory.Packages.props", "NuGet.config" })
                    inputs.Add(Relative(Path.Combine(parent, name)));
                if (Relative(parent) == ".") break;
            }
            foreach (var node in XDocument.Load(file).Descendants())
            {
                var kind = node.Name.LocalName;
                var include = node.Attribute(kind == "Import" ? "Project" : "Include")?.Value;
                if (include == null || kind is "PackageReference" or "FrameworkReference" or "Reference") continue;
                foreach (var part in include.Split(';', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
                {
                    if (part.Contains("$(")) throw new InvalidDataException("Dynamic build input: " + part);
                    var absolute = Path.GetFullPath(part.Replace('\\', '/'), dir);
                    if (kind == "ProjectReference") Visit(absolute);
                    else
                    {
                        var pattern = Relative(absolute);
                        if (pattern.IndexOfAny(['*','?']) < 0) inputs.Add(pattern);
                        else foreach (var path in tree.Keys)
                            if (System.IO.Enumeration.FileSystemName.MatchesSimpleExpression(pattern, path)) inputs.Add(path);
                    }
                }
            }
        }
        Visit(project);
        if (app) Visit(Path.Combine(os, "Tools", "RelaxKonOS.DevCli", "RelaxKonOS.DevCli.csproj"));
        var data = string.Join('\0', inputs.Where(tree.ContainsKey).Select(p => tree[p]).Order(StringComparer.Ordinal));
        return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(data)));
    }
}
