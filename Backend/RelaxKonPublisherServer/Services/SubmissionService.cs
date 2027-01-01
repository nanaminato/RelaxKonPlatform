using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Options;
using RelaxKonOS.Protocol.Developer;
using static RelaxKon_Publisher.Services.SubmissionSnapshot;

namespace RelaxKon_Publisher.Services;

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record Proposal(string Kind, string Id, string Version, string Commit, string Project, string License,
    string Notes, string Permissions, string[] Rids, bool Consent, Guid? Previous = null);
public sealed record Decision(string Action, string Comment, string Snapshot);
public sealed record Review(string Action, string Comment, string Reviewer, DateTimeOffset Time);
public sealed record Submission(Guid Key, int Revision, string Author, Proposal Request, string Snapshot,
    SourceEntry[] Files, string[] Changes, MockReport Report, Review? Decision);
public sealed record Registration(string Author, string Kind, string Id, string Repository);

public sealed class SubmissionService(IConfiguration config, IOptions<PublisherPathsOptions> paths)
{
    private readonly SemaphoreSlim gate = new(1);
    private string Root => Path.IsPathFullyQualified(paths.Value.Workspace)
        ? Path.Combine(paths.Value.Workspace, "submissions") : throw new InvalidOperationException("请配置私有工作目录。");
    private Registration[] Projects => config.GetSection("CommunityProjects").Get<Registration[]>() ?? [];
    private string Record(Guid key) => Path.Combine(Root, key.ToString("N") + ".json");
    private string Blob(string hash) => Path.Combine(Root, hash + ".snapshot");
    private Submission[] All() => !Directory.Exists(Root) ? [] : Directory.GetFiles(Root, "*.json")
        .Select(path => JsonSerializer.Deserialize<Submission>(File.ReadAllBytes(path))!)
        .OrderByDescending(s => s.Report.Time).ToArray();

    public object List(string actor, bool reviewer) => new
    {
        projects = Projects.Where(p => p.Author == actor).Select(p => new { p.Id, p.Kind }),
        records = All().Where(s => reviewer || s.Author == actor)
    };

    private static void Save(string path, byte[] bytes, bool replace = false)
    {
        var tmp = path + ".tmp";
        File.WriteAllBytes(tmp, bytes);
        File.Move(tmp, path, replace);
    }

    private byte[] Verified(Submission record)
    {
        var bytes = File.ReadAllBytes(Blob(record.Snapshot));
        if (Digest(bytes) != record.Snapshot) throw new InvalidDataException("快照完整性校验失败。");
        return bytes;
    }

    public object Preview(Guid key, int index)
    {
        var record = All().Single(s => s.Key == key);
        var files = JsonSerializer.Deserialize<SourceBlob[]>(Verified(record))!;
        if (index < 0 || index >= files.Length) throw new ArgumentException("无效文件编号。");
        var bytes = files[index].Content;
        if (bytes.Length > 256 * 1024 || bytes.Contains((byte)0))
            throw new InvalidDataException("仅预览不超过 256 KiB 的文本文件。");
        return new { text = System.Text.Encoding.UTF8.GetString(bytes) };
    }

    public async Task<Submission> Submit(string author, Proposal r, CancellationToken ct)
    {
        if (!r.Consent || r.Kind is not ("app" or "module") || !OfficialDesktopCatalogRules.ValidVersion(r.Version)
            || !Regex.IsMatch(r.Id, @"\A[a-z][a-z0-9-]{0,31}\.[a-z0-9][a-z0-9.-]{0,62}\z")
            || r.Id.StartsWith("relaxkonos.", StringComparison.Ordinal) || r.Id.Contains("..") || r.Id.EndsWith('.')
            || !Regex.IsMatch(r.Commit, @"\A(?:[a-f0-9]{40}|[a-f0-9]{64})\z")
            || new[] { r.Notes, r.Permissions, r.License, r.Project }.Any(s => string.IsNullOrWhiteSpace(s) || s.Length > 1000)
            || r.Rids == null || (r.Kind == "module") != (r.Rids.Length > 0) || r.Rids.Length != r.Rids.Distinct().Count()
            || r.Rids.Any(rid => rid is not ("linux-x64" or "win-x64" or "linux-arm64" or "win-arm64")))
            throw new ArgumentException("请检查包名、授权、三段版本、完整提交号、平台及必填说明。");
        CheckSecrets(string.Join('\n', r.Notes, r.Permissions, r.License, r.Project));
        var project = Projects.SingleOrDefault(p => p.Id == r.Id && p.Kind == r.Kind);
        if (project?.Author != author) throw new ArgumentException("项目未登记或不属于当前账号。");
        await gate.WaitAsync(ct);
        try
        {
            var versions = All().Where(s => s.Request.Id == r.Id && s.Request.Kind == r.Kind).ToArray();
            if (versions.Any(s => s.Author != author)) throw new InvalidOperationException("包名归属已变化，请人工复核。");
            var prior = versions.Where(s => s.Request.Version == r.Version).MaxBy(s => s.Revision);
            if (prior != null && JsonSerializer.Serialize(r) == JsonSerializer.Serialize(prior.Request))
            {
                Verified(prior);
                return prior;
            }
            if (prior?.Key != r.Previous || prior != null && prior.Decision?.Action != "return")
                throw new InvalidOperationException("只能基于最新退回记录修订，请刷新投稿列表。");
            var files = await Read(project.Repository, r.Commit, ct);
            var report = Inspect(files, r);
            var entries = files.Select(f => new SourceEntry(f.Path, f.Mode, f.Content.Length, Digest(f.Content))).ToArray();
            var bytes = JsonSerializer.SerializeToUtf8Bytes(files);
            var snapshot = Digest(bytes);
            var before = prior?.Files.ToDictionary(f => f.Path) ?? [];
            var changes = entries.Where(e => before.GetValueOrDefault(e.Path) != e)
                .Select(e => (before.ContainsKey(e.Path) ? "修改 " : "新增 ") + e.Path)
                .Concat(before.Keys.Except(entries.Select(e => e.Path)).Select(path => "删除 " + path)).ToArray();
            var submission = new Submission(Guid.NewGuid(), (prior?.Revision ?? 0) + 1, author, r, snapshot,
                entries, changes, report, null);
            ct.ThrowIfCancellationRequested();
            Directory.CreateDirectory(Root);
            if (!File.Exists(Blob(snapshot))) Save(Blob(snapshot), bytes);
            else Verified(submission);
            Save(Record(submission.Key), JsonSerializer.SerializeToUtf8Bytes(submission));
            return submission;
        }
        finally { gate.Release(); }
    }

    public async Task<Submission> Decide(Guid key, string actor, Decision decision, CancellationToken ct)
    {
        if (decision.Action is not ("return" or "approve" or "reject") ||
            string.IsNullOrWhiteSpace(decision.Comment) || decision.Comment.Length > 1000)
            throw new ArgumentException("请填写明确的审核意见。");
        CheckSecrets(decision.Comment);
        await gate.WaitAsync(ct);
        try
        {
            var item = All().Single(s => s.Key == key);
            if (item.Decision != null || item.Author == actor || item.Snapshot != decision.Snapshot)
                throw new InvalidOperationException("禁止自审、重复审批或使用其他快照的审核结果。");
            Verified(item);
            var result = item with { Decision = new(decision.Action, decision.Comment, actor, DateTimeOffset.UtcNow) };
            Save(Record(key), JsonSerializer.SerializeToUtf8Bytes(result), true);
            return result;
        }
        finally { gate.Release(); }
    }
}
