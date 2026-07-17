namespace FerglieSoap.Models;

public sealed record PlayoutTrack(
  string FilePath,
  string Source,
  Guid? ShowId,
  string? ShowName,
  DateTimeOffset StartedUtc,
  TimeSpan Duration);

public sealed record PlayoutSnapshot(
  Guid? ActiveShowId,
  string? ActiveShowName,
  DateTimeOffset? ActiveShowEndsUtc,
  string? CurrentSource,
  string? CurrentTrackPath,
  string? CurrentShowName,
  DateTimeOffset? CurrentTrackStartedUtc,
  TimeSpan? CurrentTrackDuration,
  int TracksSinceLastJingle,
  long TrackSequence);
