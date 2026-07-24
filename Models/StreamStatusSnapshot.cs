namespace KACL.Models;

public sealed record StreamStatusSnapshot(
  bool EncoderRunning,
  int ListenerCount,
  string? ActiveTrackPath,
  DateTimeOffset? LastTrackChangeUtc,
  string? LastError,
  DateTimeOffset GeneratedUtc);
