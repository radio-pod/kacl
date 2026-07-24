namespace KACL.Models;

public sealed class WebhookSubscription {
  public Guid Id { get; set; } = Guid.NewGuid();

  public string TargetUrl { get; set; } = string.Empty;

  public string EventTypesCsv { get; set; } = "*";

  public string SigningSecret { get; set; } = string.Empty;

  public bool Enabled { get; set; } = true;

  public int MaxRetries { get; set; } = 8;

  public DateTime CreatedUtc { get; set; } = DateTime.UtcNow;

  public DateTime UpdatedUtc { get; set; } = DateTime.UtcNow;
}

public sealed class WebhookDelivery {
  public Guid Id { get; set; } = Guid.NewGuid();

  public Guid SubscriptionId { get; set; }

  public string EventId { get; set; } = string.Empty;

  public string EventType { get; set; } = string.Empty;

  public string BodyJson { get; set; } = string.Empty;

  public string TargetUrl { get; set; } = string.Empty;

  public string SigningSecret { get; set; } = string.Empty;

  public string Status { get; set; } = "pending";

  public int AttemptCount { get; set; }

  public int MaxRetries { get; set; } = 8;

  public DateTime NextAttemptUtc { get; set; } = DateTime.UtcNow;

  public DateTime? DeliveredUtc { get; set; }

  public string? LastError { get; set; }

  public DateTime CreatedUtc { get; set; } = DateTime.UtcNow;

  public DateTime UpdatedUtc { get; set; } = DateTime.UtcNow;
}
