using System.Text.Json;
using KACL.Data;
using KACL.Models;
using KACL.Options;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace KACL.Services;

public sealed class PlayoutEventPublisher(
  IServiceScopeFactory scopeFactory,
  IOptionsMonitor<AutomationOptions> optionsMonitor) : IPlayoutEventPublisher {
  public async Task PublishAsync(string eventType, object payload, CancellationToken cancellationToken) {
    var options = optionsMonitor.CurrentValue;
    if (!options.Webhooks.Enabled) {
      return;
    }

    using var scope = scopeFactory.CreateScope();
    var db = scope.ServiceProvider.GetRequiredService<AutomationDbContext>();
    var subscriptions = await db.WebhookSubscriptions
      .Where(x => x.Enabled)
      .ToListAsync(cancellationToken);

    if (subscriptions.Count == 0) {
      return;
    }

    var occurredAt = DateTime.UtcNow;
    var eventId = Guid.NewGuid().ToString("N");
    var bodyJson = JsonSerializer.Serialize(new {
      id = eventId,
      type = eventType,
      occurredAt,
      version = 1,
      payload,
    });

    foreach (var subscription in subscriptions) {
      if (!MatchesEventType(eventType, subscription.EventTypesCsv)) {
        continue;
      }

      db.WebhookDeliveries.Add(new WebhookDelivery {
        Id = Guid.NewGuid(),
        SubscriptionId = subscription.Id,
        EventId = eventId,
        EventType = eventType,
        BodyJson = bodyJson,
        TargetUrl = subscription.TargetUrl,
        SigningSecret = subscription.SigningSecret,
        Status = "pending",
        AttemptCount = 0,
        MaxRetries = Math.Max(1, subscription.MaxRetries),
        NextAttemptUtc = occurredAt,
        CreatedUtc = occurredAt,
        UpdatedUtc = occurredAt,
      });
    }

    await db.SaveChangesAsync(cancellationToken);
  }

  public static string NormalizeEventTypes(IEnumerable<string> eventTypes) {
    var normalized = eventTypes
      .Select(static x => x.Trim())
      .Where(static x => !string.IsNullOrWhiteSpace(x))
      .Distinct(StringComparer.OrdinalIgnoreCase)
      .OrderBy(static x => x, StringComparer.OrdinalIgnoreCase)
      .ToArray();

    return normalized.Length == 0 ? "*" : string.Join(',', normalized);
  }

  public static string[] ParseEventTypesCsv(string eventTypesCsv) {
    return eventTypesCsv
      .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
      .Where(static x => !string.IsNullOrWhiteSpace(x))
      .Distinct(StringComparer.OrdinalIgnoreCase)
      .ToArray();
  }

  public static bool MatchesEventType(string eventType, string eventTypesCsv) {
    var eventTypes = ParseEventTypesCsv(eventTypesCsv);
    if (eventTypes.Length == 0) {
      return false;
    }

    return eventTypes.Any(x => x.Equals("*", StringComparison.OrdinalIgnoreCase)) ||
           eventTypes.Any(x => x.Equals(eventType, StringComparison.OrdinalIgnoreCase));
  }
}
