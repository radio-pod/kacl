namespace KACL.Api.Shows;

public sealed record ShowResponse(
  Guid Id,
  string Name,
  string PlaylistPath,
  string? CronExpression,
  DateTimeOffset? OneOffStartUtc,
  DateTimeOffset? OneOffEndUtc,
  int DurationMinutes,
  string TimeZoneId,
  bool Enabled,
  int Priority,
  DateTimeOffset CreatedUtc,
  DateTimeOffset UpdatedUtc);

public sealed record CreateShowRequest {
  // Optional caller-supplied ID, for callers (radio-pod's app) that need
  // their own ID to be kacl's ID too, with no separate mapping to maintain.
  // If a show with this ID already exists, POST behaves as an upsert
  // (applies the request fields to the existing row) instead of creating a
  // duplicate or erroring. Omit for the original always-create behavior.
  public Guid? Id { get; init; }

  public string Name { get; init; } = string.Empty;

  public string PlaylistPath { get; init; } = string.Empty;

  public string? CronExpression { get; init; }

  public DateTimeOffset? OneOffStartUtc { get; init; }

  public DateTimeOffset? OneOffEndUtc { get; init; }

  public int DurationMinutes { get; init; } = 60;

  public string TimeZoneId { get; init; } = "UTC";

  public bool Enabled { get; init; } = true;

  public int Priority { get; init; }
}

public sealed record UpdateShowRequest {
  public string Name { get; init; } = string.Empty;

  public string PlaylistPath { get; init; } = string.Empty;

  public string? CronExpression { get; init; }

  public DateTimeOffset? OneOffStartUtc { get; init; }

  public DateTimeOffset? OneOffEndUtc { get; init; }

  public int DurationMinutes { get; init; } = 60;

  public string TimeZoneId { get; init; } = "UTC";

  public bool Enabled { get; init; } = true;

  public int Priority { get; init; }
}
