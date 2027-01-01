namespace RelaxKon_Publisher.Models;

public sealed record PublisherLogEntry(DateTimeOffset Timestamp, string Level, string Message);
public sealed class PublisherJob
{
    private const int MaximumLogEntries = 1_000;
    private readonly object logLock = new();
    private readonly List<PublisherLogEntry> logs = [];
    public Guid Id { get; init; } = Guid.NewGuid();
    public string Actor { get; init; } = "";
    public string Permission { get; init; } = "";
    public string? ReviewToken { get; set; }
    public string State { get; set; } = "queued";
    public string Step { get; set; } = "等待本机发布锁";
    public DateTimeOffset StartedAt { get; init; } = DateTimeOffset.UtcNow;
    public DateTimeOffset? FinishedAt { get; set; }
    public string? Error { get; set; }
    public IReadOnlyList<string> AffectedFiles { get; set; } = [];
    public int ProgressCurrent { get; set; }
    public int ProgressTotal { get; set; }
    public bool CancellationRequested { get; set; }

    public IReadOnlyList<PublisherLogEntry> Logs { get { lock (logLock) return logs.ToArray(); } }

    public void AddLog(string level, string message)
    {
        lock (logLock)
        {
            logs.Add(new PublisherLogEntry(DateTimeOffset.UtcNow, level, message));
            if (logs.Count > MaximumLogEntries) logs.RemoveRange(0, logs.Count - MaximumLogEntries);
        }
    }
}
