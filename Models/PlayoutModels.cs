namespace KACL.Models;

public sealed record PlayoutTrack(
  string FilePath,
  string Source,
  string? SessionId,
  Guid? ShowId,
  string? ShowName,
  string? Title,
  string? Artist,
  string? ImageUrl,
  DateTimeOffset StartedUtc,
  TimeSpan Duration);

public sealed record PlayoutSnapshot(
  string? ActiveSessionId,
  Guid? ActiveShowId,
  string? ActiveShowName,
  string? ActiveArtist,
  string? ActiveImageUrl,
  DateTimeOffset? ActiveShowEndsUtc,
  string? CurrentSource,
  string? CurrentTrackPath,
  string? CurrentShowName,
  string? CurrentTrackTitle,
  string? CurrentTrackArtist,
  DateTimeOffset? CurrentTrackStartedUtc,
  TimeSpan? CurrentTrackDuration,
  int TracksSinceLastJingle,
  long TrackSequence,
  string? ReportedSource,
  string? ReportedTrackPath,
  string? ReportedShowName,
  string? ReportedTrackTitle,
  string? ReportedTrackArtist,
  string? ReportedTrackImageUrl,
  DateTimeOffset? ReportedTrackStartedUtc,
  TimeSpan? ReportedTrackDuration);
