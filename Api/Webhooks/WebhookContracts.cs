using KACL.Models;
using KACL.Services;

namespace KACL.Api.Webhooks;

public sealed record WebhookSubscriptionResponse(
  Guid Id,
  string TargetUrl,
  IReadOnlyList<string> EventTypes,
  bool Enabled,
  int MaxRetries,
  DateTime CreatedUtc,
  DateTime UpdatedUtc);

public sealed record CreateWebhookSubscriptionRequest {
  public string TargetUrl { get; init; } = string.Empty;

  public IReadOnlyList<string> EventTypes { get; init; } = Array.Empty<string>();

  public string SigningSecret { get; init; } = string.Empty;

  public bool Enabled { get; init; } = true;

  public int MaxRetries { get; init; } = 8;
}

public sealed record UpdateWebhookSubscriptionRequest {
  public string? TargetUrl { get; init; }

  public IReadOnlyList<string>? EventTypes { get; init; }

  public string? SigningSecret { get; init; }

  public bool? Enabled { get; init; }

  public int? MaxRetries { get; init; }
}

public static class WebhookContracts {
  public static string? Validate(this CreateWebhookSubscriptionRequest request) {
    return ValidateCore(request.TargetUrl, request.EventTypes, request.SigningSecret, request.MaxRetries);
  }

  public static string? Validate(this UpdateWebhookSubscriptionRequest request, WebhookSubscription current) {
    return ValidateCore(
      request.TargetUrl ?? current.TargetUrl,
      request.EventTypes ?? PlayoutEventPublisher.ParseEventTypesCsv(current.EventTypesCsv),
      request.SigningSecret ?? current.SigningSecret,
      request.MaxRetries ?? current.MaxRetries);
  }

  public static WebhookSubscription ToEntity(this CreateWebhookSubscriptionRequest request) {
    var now = DateTime.UtcNow;
    return new WebhookSubscription {
      Id = Guid.NewGuid(),
      TargetUrl = request.TargetUrl.Trim(),
      EventTypesCsv = PlayoutEventPublisher.NormalizeEventTypes(request.EventTypes),
      SigningSecret = request.SigningSecret.Trim(),
      Enabled = request.Enabled,
      MaxRetries = Math.Clamp(request.MaxRetries, 1, 50),
      CreatedUtc = now,
      UpdatedUtc = now,
    };
  }

  public static void ApplyTo(this UpdateWebhookSubscriptionRequest request, WebhookSubscription entity) {
    if (!string.IsNullOrWhiteSpace(request.TargetUrl)) {
      entity.TargetUrl = request.TargetUrl.Trim();
    }

    if (request.EventTypes is not null) {
      entity.EventTypesCsv = PlayoutEventPublisher.NormalizeEventTypes(request.EventTypes);
    }

    if (!string.IsNullOrWhiteSpace(request.SigningSecret)) {
      entity.SigningSecret = request.SigningSecret.Trim();
    }

    if (request.Enabled.HasValue) {
      entity.Enabled = request.Enabled.Value;
    }

    if (request.MaxRetries.HasValue) {
      entity.MaxRetries = Math.Clamp(request.MaxRetries.Value, 1, 50);
    }

    entity.UpdatedUtc = DateTime.UtcNow;
  }

  public static WebhookSubscriptionResponse ToResponse(this WebhookSubscription subscription) {
    return new WebhookSubscriptionResponse(
      subscription.Id,
      subscription.TargetUrl,
      PlayoutEventPublisher.ParseEventTypesCsv(subscription.EventTypesCsv),
      subscription.Enabled,
      subscription.MaxRetries,
      subscription.CreatedUtc,
      subscription.UpdatedUtc);
  }

  private static string? ValidateCore(
    string targetUrl,
    IReadOnlyList<string> eventTypes,
    string signingSecret,
    int maxRetries) {
    if (string.IsNullOrWhiteSpace(targetUrl)) {
      return "TargetUrl is required.";
    }

    if (!Uri.TryCreate(targetUrl, UriKind.Absolute, out var parsed) ||
        (parsed.Scheme != Uri.UriSchemeHttp && parsed.Scheme != Uri.UriSchemeHttps)) {
      return "TargetUrl must be an absolute HTTP(S) URL.";
    }

    if (eventTypes.Count == 0) {
      return "At least one EventType is required.";
    }

    if (string.IsNullOrWhiteSpace(signingSecret)) {
      return "SigningSecret is required.";
    }

    if (maxRetries < 1 || maxRetries > 50) {
      return "MaxRetries must be between 1 and 50.";
    }

    return null;
  }
}
