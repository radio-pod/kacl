namespace FerglieSoap.Options;

public sealed class AutomationOptions
{
    public const string SectionName = "Automation";

    public string DeadAirFolder { get; set; } = "media/dead-air";

    public string JingleFolder { get; set; } = "media/jingles";

    public string HlsOutputFolder { get; set; } = "stream/hls";

    public string DatabasePath { get; set; } = "data/automation.db";

    public int JingleEveryTracks { get; set; } = 4;

    public int DefaultTrackDurationSeconds { get; set; } = 180;

    public IcecastOptions Icecast { get; set; } = new();
}

public sealed class IcecastOptions
{
    public bool Enabled { get; set; } = true;

    public string Host { get; set; } = "localhost";

    public int Port { get; set; } = 8000;

    public string SourceUser { get; set; } = "source";

    public string SourcePassword { get; set; } = "hackme";

    public string Mp3Mount { get; set; } = "/live.mp3";

    public string AacMount { get; set; } = "/live.aac";

    public int Mp3BitrateKbps { get; set; } = 128;

    public int AacBitrateKbps { get; set; } = 128;
}
