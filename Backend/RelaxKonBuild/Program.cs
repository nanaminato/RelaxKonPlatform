using System.Text.Json;
using RelaxKonBuild;

try
{
    if (args.Length < 3) throw new ArgumentException("Expected <OS checkout> <private workspace> <command>");
    var config = Environment.GetEnvironmentVariable("RELAXKON_MODULE_CONFIG");
    var settings = new ModulePublishingOptions();
    var channels = args[2] is "dev-sync" or "dev-watch" or "review" or "approve" or "history" or "status" or "rollback" or "renew" or "resume";
    if (config != null && (channels || args[2] is "module" or "sync" or "watch" or "store-config" or "git-sync" or "git-watch" or "git-plan"))
    {
        using var json = JsonDocument.Parse(File.ReadAllBytes(config));
        settings = json.RootElement.GetProperty("ModulePublishing").Deserialize<ModulePublishingOptions>()
            ?? throw new InvalidDataException("Missing ModulePublishing settings");
    }
    var publisher = new ExtensionPublisher(args[0], args[1], settings);
    if (args[2..] is ["store-config"])
    {
        StoreConfiguration.Export(args[0], args[1], settings);
        return 0;
    }
    if (args[2..] is ["list"])
    {
        foreach (var t in publisher.List()) Console.WriteLine($"{t.Kind} {t.Id} {t.Version} {string.Join(' ', t.Rids)}");
        return 0;
    }
    using var cancel = new CancellationTokenSource();
    Console.CancelKeyPress += (_, e) => { e.Cancel = true; cancel.Cancel(); };
    if (channels)
        return await ReleaseChannels.RunAsync(args, settings, cancel.Token);
    var git = args[2] is "git-sync" or "git-watch" or "git-plan";
    var watch = args[2] is "watch" or "git-watch";
    if (git && args.Length is not (4 or 5)) throw new ArgumentException("Expected git-plan | git-sync | git-watch PLAN.json [branch]");
    if (args[2] == "watch" && args.Length != 4) throw new ArgumentException("watch requires a plan file");
    string? previous = null;
    var recheck = DateTimeOffset.MaxValue;
    do
    {
        try
        {
            if (git)
            {
                var revision = await ExtensionPublisher.GitSyncAsync(args[0], args[1], settings, File.ReadAllBytes(args[3]),
                    args.ElementAtOrDefault(4), args[2] == "git-plan", DateTimeOffset.UtcNow >= recheck ? null : previous,
                    Console.WriteLine, cancel.Token);
                if (revision != previous || DateTimeOffset.UtcNow >= recheck)
                    recheck = DateTimeOffset.UtcNow.AddSeconds(Math.Clamp(settings.ValiditySeconds / 10, 30, 3600));
                previous = revision;
            }
            else
            {
                var plan = args[2..] is ["sync" or "watch", var path] ? File.ReadAllBytes(path) : null;
                var revision = plan == null ? null : await publisher.PlanRevisionAsync(plan, cancel.Token);
                if (revision == null || revision != previous || DateTimeOffset.UtcNow >= recheck)
                {
                    BuildRequest[] requests = args[2..] switch
                    {
                        ["app", var id] => [new("app", id)],
                        ["module", var id, var version, _, ..] => [new("module", id, version, args[5..])],
                        ["sync" or "watch", _] => JsonSerializer.Deserialize<BuildRequest[]>(plan!, JsonSerializerOptions.Web)
                            ?? throw new InvalidDataException("Missing release plan"),
                        _ => throw new ArgumentException("Use list | store-config | app ID | module ID VERSION RID ... | sync PLAN.json | watch PLAN.json")
                    };
                    if (requests.Length == 0 || requests.Any(r => r is null || r.Kind is not ("app" or "module")))
                        throw new InvalidDataException("Expected application or module targets");
                    foreach (var request in requests)
                    {
                        var files = await publisher.PublishAsync(request, Console.WriteLine, cancel.Token, plan != null, revision);
                        if (files.Length == 0) Console.WriteLine($"Unchanged: {request.Id}");
                        foreach (var file in files) Console.WriteLine(file);
                    }
                    previous = revision;
                    if (requests.Any(r => r.Kind == "module"))
                        recheck = DateTimeOffset.UtcNow.AddSeconds(Math.Clamp(settings.ValiditySeconds / 10, 30, 3600));
                }
            }
        }
        catch (Exception e) when (watch && !cancel.IsCancellationRequested)
        {
            previous = null;
            Console.Error.WriteLine($"Sync failed, retrying in 30 seconds: {e.Message}");
        }
        if (watch) await Task.Delay(TimeSpan.FromSeconds(30), cancel.Token);
    } while (watch);
    return 0;
}
catch (OperationCanceledException) { return 130; }
catch (Exception error)
{
    Console.Error.WriteLine(error.Message);
    return 1;
}
