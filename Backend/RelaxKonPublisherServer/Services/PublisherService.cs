using Microsoft.AspNetCore.SignalR;
using Microsoft.Extensions.Options;
using RelaxKonBuild;
using RelaxKon_Publisher.Hubs;
using RelaxKon_Publisher.Models;

namespace RelaxKon_Publisher.Services;

public sealed class PublisherService(IOptions<PublisherPathsOptions> paths,
    IOptions<ModulePublishingOptions> settings, IHubContext<PublisherHub> hub, ILogger<PublisherService> logger)
{
    private readonly object gate = new();
    private readonly Dictionary<Guid, PublisherJob> jobs = [];
    private CancellationTokenSource? active;

    private ExtensionPublisher Publisher()
    {
        var p = paths.Value;
        if (!Path.IsPathFullyQualified(p.RelaxKonOSPath) || !Path.IsPathFullyQualified(p.Workspace))
            throw new InvalidOperationException("请在 appsettings.Local.json 配置 RelaxKonOSPath 和 Workspace 的绝对路径。");
        return new ExtensionPublisher(p.RelaxKonOSPath, p.Workspace, settings.Value);
    }

    public Target[] List() => Publisher().List();

    public PublisherJob Start(BuildRequest request, string actor)
    {
        var publisher = Publisher();
        var target = publisher.List().SingleOrDefault(t => t.Kind == request.Kind && t.Id == request.Id)
            ?? throw new InvalidOperationException("请选择已登记的应用或模块。");
        if (target.Kind == "module" && (request.Rids is not { Count: > 0 } || request.Rids.Except(target.Rids).Any()))
            throw new InvalidOperationException("请选择模块支持的平台。");
        return StartTask(request.Id, actor, "build", (job, ct) =>
            publisher.PublishAsync(request, line => job.AddLog("info", line), ct));
    }

    public sealed record Summary(Guid Id, string Step, string Actor, string State, DateTimeOffset StartedAt, string? Error);
    private readonly List<Summary> recent = [];
    private string FileName => Path.Combine(paths.Value.Workspace, "publisher-jobs.json");
    private bool loaded;
    public Summary[] Recent()
    {
        lock (gate)
        {
            if (!loaded)
            {
                if (File.Exists(FileName))
                    foreach (var entry in System.Text.Json.JsonSerializer.Deserialize<Summary[]>(File.ReadAllBytes(FileName)) ?? [])
                        recent.Add(entry.State == "running" ? entry with { State = "failed", Error = "发布服务中断，请核对目录。" } : entry);
                loaded = true;
            }
            return recent.ToArray();
        }
    }

    private void Save(PublisherJob job)
    {
        Recent();
        recent.RemoveAll(j => j.Id == job.Id);
        if (job.Actor != "dev-watch" || job.State != "succeeded" || job.Logs.Any(l => l.Message.StartsWith("Snapshot ")))
            recent.Insert(0, new(job.Id, job.Step, job.Actor, job.State, job.StartedAt, job.Error));
        if (recent.Count > 100) recent.RemoveRange(100, recent.Count - 100);
        Directory.CreateDirectory(paths.Value.Workspace);
        File.WriteAllBytes(FileName + ".tmp", System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(recent));
        File.Move(FileName + ".tmp", FileName, true);
    }

    public PublisherJob StartTask(string step, string actor, string permission,
        Func<PublisherJob, CancellationToken, Task<string[]>> execute)
    {
        if (!Path.IsPathFullyQualified(paths.Value.Workspace))
            throw new InvalidOperationException("请配置私有 Workspace 绝对路径。");
        lock (gate)
        {
            if (active != null) throw new InvalidOperationException("已有任务正在构建。");
            var job = new PublisherJob { Step = step, Actor = actor, Permission = permission, ProgressTotal = 1, State = "running" };
            Save(job);
            if (jobs.Count >= 50) jobs.Remove(jobs.Values.MinBy(j => j.StartedAt)!.Id);
            jobs.Add(job.Id, job);
            active = new CancellationTokenSource();
            var ct = active.Token;
            _ = Task.Run(async () =>
            {
                try
                {
                    job.State = "running";
                    job.AffectedFiles = await execute(job, ct);
                    job.ProgressCurrent = 1;
                    job.State = "succeeded";
                }
                catch (OperationCanceledException) { job.State = "cancelled"; }
                catch (Exception e) { job.State = "failed"; job.Error = e.Message; }
                finally
                {
                    lock (gate)
                    {
                        job.FinishedAt = DateTimeOffset.UtcNow;
                        try { Save(job); }
                        catch (Exception e) { logger.LogError(e, "无法持久化任务"); }
                        active.Dispose();
                        active = null;
                    }
                    if (job.State == "failed")
                    {
                        logger.LogError("发布任务 {Step} 失败 {Error}", job.Step, job.Error);
                        await hub.Clients.All.SendAsync("jobFailed", job.Id, job.Step, job.Error);
                    }
                    await hub.Clients.Group(PublisherHub.JobGroup(job.Id)).SendAsync("jobUpdated", job);
                }
            });
            return job;
        }
    }

    public PublisherJob? GetJob(Guid id, bool cancel = false)
    {
        lock (gate)
        {
            if (!jobs.TryGetValue(id, out var job)) return null;
            if (cancel && job.FinishedAt is null)
            {
                job.CancellationRequested = true;
                active?.Cancel();
            }
            return job;
        }
    }
}
