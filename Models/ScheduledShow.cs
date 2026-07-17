namespace FerglieSoap.Models;

public sealed class ScheduledShow {
  public Guid Id { get; set; } = Guid.NewGuid();

  public string Name { get; set; } = string.Empty;

  public string PlaylistPath { get; set; } = string.Empty;

  public string? CronExpression { get; set; }

  public DateTimeOffset? OneOffStartUtc { get; set; }

  public DateTimeOffset? OneOffEndUtc { get; set; }

  public int DurationMinutes { get; set; } = 60;

  public string TimeZoneId { get; set; } = "UTC";

  public bool Enabled { get; set; } = true;

  public int Priority { get; set; }

  public DateTimeOffset CreatedUtc { get; set; } = DateTimeOffset.UtcNow;

  public DateTimeOffset UpdatedUtc { get; set; } = DateTimeOffset.UtcNow;
}
