namespace RelaxKon_Publisher.Services;

public sealed class PublisherPathsOptions
{
    public string RelaxKonOSPath { get; init; } = "";
    public string ChannelRoot { get; init; } = "";
    public string Plan { get; init; } = "";
    public string Branch { get; init; } = "";
    public bool AutoSync { get; init; }
    public string Workspace { get; init; } = "";
}
