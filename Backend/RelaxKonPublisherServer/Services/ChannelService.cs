using Microsoft.Extensions.Options;
using RelaxKonBuild;
using RelaxKon_Publisher.Models;

namespace RelaxKon_Publisher.Services;

public sealed record ChannelRequest(string Action, string Channel, string Kind = "", string Id = "",
    string Version = "", string Token = "", string Snapshot = "");

public sealed class ChannelService(IOptions<PublisherPathsOptions> paths, IOptions<ModulePublishingOptions> dev,
    IConfiguration config, PublisherService jobs)
{
    private PublisherPathsOptions Paths => paths.Value;
    private string Root => Path.IsPathFullyQualified(Paths.ChannelRoot) ? Paths.ChannelRoot :
        throw new InvalidOperationException("请配置独立的 ChannelRoot 绝对路径。");
    private ModulePublishingOptions Stable => config.GetSection("StablePublishing").Get<ModulePublishingOptions>()
        ?? throw new InvalidOperationException("请配置 StablePublishing。");

    public async Task<object> Inspect(CancellationToken ct)
    {
        async Task<object> Read(string channel, ModulePublishingOptions options) =>
            await new ReleaseChannels(Root, channel, options, _ => {}, "").InspectAsync(ct);
        return new { dev = await Read("dev", dev.Value), stable = await Read("stable", Stable),
            automatic = Paths.AutoSync, tasks = jobs.Recent() };
    }

    public PublisherJob Start(ChannelRequest r, string actor)
    {
        if (r.Channel is not ("dev" or "stable")) throw new ArgumentException("无效渠道");
        string[] command = r.Action switch
        {
            "sync" when r.Channel == "dev" && Path.IsPathFullyQualified(Paths.Plan) => ["dev-sync", Paths.Plan],
            "review" when r.Channel == "stable" => ["review", r.Kind, r.Id, r.Version],
            "approve" when r.Channel == "stable" => ["approve", r.Kind, r.Id, r.Version, r.Token],
            "renew" => ["renew", r.Channel],
            "rollback" => ["rollback", r.Channel, r.Kind, r.Snapshot],
            "resume" when r.Channel == "dev" => ["resume", "dev", r.Kind],
            _ => throw new ArgumentException("无效操作或未配置计划文件")
        };
        if (r.Action == "sync" && Paths.Branch.Length > 0) command = [.. command, Paths.Branch];
        var stable = r.Channel == "stable" ? Stable : null;
        var root = Root;
        return jobs.StartTask($"{r.Channel} · {r.Action} {r.Id} {r.Version}".Trim(), actor, r.Action == "sync" ? "build" : "review",
            async (job, ct) =>
            {
                await ReleaseChannels.RunAsync([Paths.RelaxKonOSPath, root, .. command], dev.Value, ct, line =>
                {
                    job.AddLog("info", line);
                    if (r.Action == "review" && line.StartsWith("review ", StringComparison.Ordinal))
                        job.ReviewToken = line.Split(' ')[^1];
                }, actor, stable);
                return [];
            });
    }
}

public sealed class DevWorker(ChannelService service, IOptions<PublisherPathsOptions> paths,
    ILogger<DevWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!paths.Value.AutoSync) return;
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(30));
        do
        {
            try
            {
                if (!new[] { "app", "module" }.Any(k => File.Exists(Path.Combine(paths.Value.ChannelRoot, "dev", k + ".paused"))))
                    service.Start(new("sync", "dev"), "dev-watch");
            }
            catch (Exception ex) { logger.LogWarning(ex, "Dev 自动同步未启动"); }
        } while (await timer.WaitForNextTickAsync(stoppingToken));
    }
}
