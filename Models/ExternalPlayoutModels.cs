namespace KACL.Models;

public sealed record ExternalPlayoutStartRequest(
  string ExternalSessionId,
  string Title,
  string Artist,
  string SourcePath,
  DateTimeOffset? ExpectedEndsAtUtc,
  string? ImageUrl,
  IReadOnlyDictionary<string, string>? Metadata);

public sealed record ExternalPlayoutStartResult(
  bool Success,
  string Message,
  string SessionId,
  DateTimeOffset? EndsAtUtc);
