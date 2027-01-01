using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace RelaxKon_Publisher.Services;

internal sealed record SourceBlob(string Path, string Mode, byte[] Content);
public sealed record SourceEntry(string Path, string Mode, long Bytes, string Sha256);
public sealed record Finding(string Path, int Line, string Message);
public sealed record MockReport(string Policy, string Verdict, DateTimeOffset Time, Finding[] Findings);

internal static class SubmissionSnapshot
{
    private const int MaxBytes = 8 * 1024 * 1024;
    private static readonly UTF8Encoding Utf8 = new(false, true);
    public static string Digest(byte[] bytes) => Convert.ToHexStringLower(SHA256.HashData(bytes));

    // Local, operator-provisioned repositories only. Never check out a tree or run project tools.
    public static async Task<SourceBlob[]> Read(string repo, string commit, CancellationToken ct)
    {
        if (!Path.IsPathFullyQualified(repo) || !Directory.Exists(Path.Combine(repo, ".git")))
            throw new ArgumentException("请管理员检查登记的本地 Git 仓库。");
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(TimeSpan.FromSeconds(30));
        var token = limit.Token;
        async Task Run(string[] args, Func<Process, Task> read)
        {
            var info = new ProcessStartInfo("git") { WorkingDirectory = repo, UseShellExecute = false,
                RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true, CreateNoWindow = true };
            info.Environment["GIT_ALLOW_PROTOCOL"] = "";
            info.Environment["GIT_NO_LAZY_FETCH"] = "1";
            info.Environment["GIT_TERMINAL_PROMPT"] = "0";
            info.ArgumentList.Add("--no-replace-objects");
            foreach (var arg in args) info.ArgumentList.Add(arg);
            using var process = Process.Start(info)!;
            try
            {
                var errors = process.StandardError.BaseStream.CopyToAsync(Stream.Null, token);
                await read(process);
                await process.WaitForExitAsync(token);
                await errors;
                if (process.ExitCode != 0) throw new InvalidDataException("请使用登记仓库当前 HEAD 历史中的完整提交号。");
            }
            finally { if (!process.HasExited) process.Kill(true); }
        }
        await Run(["cat-file", "-t", commit], async p =>
        {
            if (await p.StandardOutput.ReadLineAsync(token) != "commit")
                throw new InvalidDataException("请提供完整 Git 提交号。");
        });
        await Run(["merge-base", "--is-ancestor", commit, "HEAD"], _ => Task.CompletedTask);
        var entries = new List<(string Path, string Mode, string Id, int Size)>();
        var paths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        await Run(["ls-tree", "-rlz", "--full-tree", commit], async p =>
        {
            var buffer = new byte[256 * 1024];
            var used = await p.StandardOutput.BaseStream.ReadAtLeastAsync(buffer, buffer.Length, false, token);
            if (used == buffer.Length) throw new InvalidDataException("文件清单过大。");
            long total = 0;
            foreach (var line in Utf8.GetString(buffer, 0, used).Split('\0', StringSplitOptions.RemoveEmptyEntries))
            {
                var tab = line.IndexOf('\t');
                var meta = line[..tab].Split(' ', StringSplitOptions.RemoveEmptyEntries);
                var path = line[(tab + 1)..];
                if (meta is not ["100644" or "100755", "blob", _, _] || path.Length > 240 || !paths.Add(path)
                    || path.Contains('\\') || path.Contains(':') || path.Any(char.IsControl)
                    || path.Split('/').Any(s => s is "" or "." or ".." || s.Equals(".git", StringComparison.OrdinalIgnoreCase)))
                    throw new InvalidDataException("不支持链接、子模块、重复路径或异常文件名。");
                if (!int.TryParse(meta[3], out var size) || size < 0 || (total += size) > MaxBytes || entries.Count >= 512)
                    throw new InvalidDataException("每次投稿限 512 个文件、8 MiB。");
                entries.Add((path, meta[0], meta[2], size));
            }
        });
        var files = new List<SourceBlob>();
        await Run(["cat-file", "--batch"], async p =>
        {
            var output = p.StandardOutput.BaseStream;
            foreach (var entry in entries)
            {
                await p.StandardInput.WriteLineAsync(entry.Id.AsMemory(), token);
                await p.StandardInput.FlushAsync(token);
                var header = Encoding.ASCII.GetBytes($"{entry.Id} blob {entry.Size}\n");
                var actual = new byte[header.Length];
                await output.ReadExactlyAsync(actual, token);
                if (!actual.SequenceEqual(header)) throw new InvalidDataException("Git 对象与清单不一致。");
                var bytes = new byte[entry.Size];
                await output.ReadExactlyAsync(bytes, token);
                await output.ReadExactlyAsync(actual.AsMemory(0, 1), token);
                if (actual[0] != 10) throw new InvalidDataException("Git 对象不完整。");
                files.Add(new(entry.Path, entry.Mode, bytes));
            }
            p.StandardInput.Close();
        });
        return files.ToArray();
    }

    private static readonly Regex Secret = new(
        @"-----BEGIN [A-Z ]*PRIVATE KEY-----|(?:password|api[_-]?key|access[_-]?token|secret)\s*[""']?\s*[:=]\s*[""']?[^\s""']{6,}|gh[pousr]_[A-Za-z0-9]{20,}",
        RegexOptions.IgnoreCase | RegexOptions.NonBacktracking);

    internal static void CheckSecrets(string text)
    {
        if (Secret.IsMatch(text)) throw new InvalidDataException("疑似包含凭据，请清理后重新提交。");
    }

    public static MockReport Inspect(SourceBlob[] files, Proposal request)
    {
        var findings = new List<Finding>();
        foreach (var file in files)
        {
            var path = file.Path;
            CheckSecrets(path);
            if (Regex.IsMatch(path, @"(^|/)\.env($|\.)|\.(pem|pfx|key|p12)$", RegexOptions.IgnoreCase))
                throw new InvalidDataException("请移除密钥或环境配置文件。");
            var text = Encoding.UTF8.GetString(file.Content);
            CheckSecrets(text);
            if (text.StartsWith("version https://git-lfs.github.com/spec/")) throw new InvalidDataException("暂不支持 LFS 指针。");
            if (text.Contains('\0') || text.Contains('\uFFFD') || file.Mode == "100755")
                findings.Add(new(path, 0, "二进制、非 UTF-8 或可执行文件，需人工确认来源与用途。"));
            using var reader = new StringReader(text);
            for (var n = 1; findings.Count < 100 && reader.ReadLine() is { } line; n++)
            {
                if (line.Contains("<Exec", StringComparison.OrdinalIgnoreCase) || line.Contains("Process.Start"))
                    findings.Add(new(path, n, "发现外部进程调用，请核对执行目的和参数。"));
                if (line.Contains("HttpClient") || line.Contains("https://", StringComparison.OrdinalIgnoreCase))
                    findings.Add(new(path, n, "请核对网络访问与权限声明。"));
                if (line.Contains("PackageReference") && !files.Any(f => f.Path.EndsWith("packages.lock.json")))
                    findings.Add(new(path, n, "发现包引用，未找到依赖锁文件。"));
            }
        }
        if (!request.Project.EndsWith(".csproj", StringComparison.Ordinal) || !files.Any(f => f.Path == request.Project))
            throw new InvalidDataException("快照中没有指定的项目文件。");
        var dir = request.Project[..(request.Project.LastIndexOf('/') + 1)];
        var app = request.Kind == "app";
        var manifest = files.SingleOrDefault(f => f.Path == dir + (app ? "manifest.json" : "module-release.json"))
            ?? throw new InvalidDataException("项目同目录缺少清单。");
        using var doc = JsonDocument.Parse(manifest.Content);
        var m = doc.RootElement;
        if (m.GetProperty(app ? "id" : "moduleId").GetString() != request.Id
            || (app && m.GetProperty("version").GetString() != request.Version)
            || (!app && m.TryGetProperty("version", out var version) && version.GetString() != request.Version)
            || (!app && (dir + m.GetProperty("project").GetString() != request.Project
                || m.GetProperty("runtime").GetString() != "module-host"
                || request.Rids.Except(m.GetProperty("rids").EnumerateArray().Select(x => x.GetString())).Any())))
            throw new InvalidDataException("清单身份、版本、运行模式或平台与登记不匹配。");
        return new("mock-local-v1", findings.Count == 0 ? "未命中模拟规则，仍需人工审核" : "建议人工复核",
            DateTimeOffset.UtcNow, findings.Take(100).ToArray());
    }
}
