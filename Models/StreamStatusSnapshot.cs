namespace FerglieSoap.Models;

public sealed record StreamStatusSnapshot(
    bool Mp3ProcessRunning,
    bool AacProcessRunning,
    bool HlsProcessRunning,
    string? ActiveTrackPath,
    DateTimeOffset? LastRestartUtc,
    string? LastError,
    DateTimeOffset GeneratedUtc);
