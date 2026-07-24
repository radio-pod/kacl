using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using KACL.Data;
using KACL.Models;
using KACL.Options;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace KACL.Services;

public sealed class WebhookDeliveryWorker(
  IServiceScopeFactory scopeFactory,
  IHttpClientFactory httpClientFactory,
  IOptionsMonitor<AutomationOptions> optionsMonitor,
  ILogger<WebhookDeliveryWorker> logger) : BackgroundService {
  protected override async Task ExecuteAsync(CancellationToken stoppingToken) {
    logger.LogInformation("Webhook delivery worker started.");

    while (!stoppingToken.IsCancellationRequested) {
      await ProcessPendingDeliveriesAsync(stoppingToken);

      var pollMs = Math.Max(200, optionsMonitor.CurrentValue.Webhooks.DeliveryPollMilliseconds);
      await Task.Delay(TimeSpan.FromMilliseconds(pollMs), stoppingToken);
    }

    logger.LogInformation("Webhook delivery worker stopped.");
  }

  private async Task ProcessPendingDeliveriesAsync(CancellationToken cancellationToken) {
    if (!optionsMonitor.CurrentValue.Webhooks.Enabled) {
      return;
    }

    using var scope = scopeFactory.CreateScope();
    var db = scope.ServiceProvider.GetRequiredService<AutomationDbContext>();
    var now = DateTime.UtcNow;
    var batchSize = Math.Clamp(optionsMonitor.CurrentValue.Webhooks.DeliveryBatchSize, 1, 200);

    var dueDeliveries = await db.WebhookDeliveries
      .Where(x => x.Status == "pending" && x.NextAttemptUtc <= now)
      .OrderBy(x => x.NextAttemptUtc)
      .Take(batchSize)
      .ToListAsync(cancellationToken);

    if (dueDeliveries.Count == 0) {
      return;
    }

    foreach (var delivery in dueDeliveries) {
      await TryDeliverAsync(delivery, cancellationToken);
    }

    await db.SaveChangesAsync(cancellationToken);
  }

  private async Task TryDeliverAsync(WebhookDelivery delivery, CancellationToken cancellationToken) {
    using var request = new HttpRequestMessage(HttpMethod.Post, delivery.TargetUrl) {
      Content = new StringContent(delivery.BodyJson, Encoding.UTF8, "application/json")
    };

    request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
    request.Headers.TryAddWithoutValidation("X-KACL-Event-Id", delivery.EventId);
    request.Headers.TryAddWithoutValidation("X-KACL-Event-Type", delivery.EventType);
    request.Headers.TryAddWithoutValidation("X-KACL-Signature",
      BuildSignature(delivery.SigningSecret, delivery.BodyJson));

    var client = httpClientFactory.CreateClient("webhook-delivery");

    try {
      using var response = await client.SendAsync(request, cancellationToken);
      if (response.IsSuccessStatusCode) {
        delivery.Status = "delivered";
        delivery.DeliveredUtc = DateTime.UtcNow;
        delivery.UpdatedUtc = DateTime.UtcNow;
        delivery.LastError = null;
        return;
      }

      RegisterFailedAttempt(delivery, $"HTTP {(int)response.StatusCode} {response.ReasonPhrase}");
    } catch (HttpRequestException exception) {
      RegisterFailedAttempt(delivery, exception.Message);
    } catch (TaskCanceledException exception) when (!cancellationToken.IsCancellationRequested) {
      RegisterFailedAttempt(delivery, exception.Message);
    }
  }

  private void RegisterFailedAttempt(WebhookDelivery delivery, string error) {
    delivery.AttemptCount++;
    delivery.LastError = error;
    delivery.UpdatedUtc = DateTime.UtcNow;

    if (delivery.AttemptCount >= delivery.MaxRetries) {
      delivery.Status = "failed";
      logger.LogWarning(
        "Webhook delivery {DeliveryId} permanently failed for event {EventType} -> {TargetUrl}: {Error}",
        delivery.Id,
        delivery.EventType,
        delivery.TargetUrl,
        error);
      return;
    }

    var backoffSeconds = Math.Min(300, Math.Pow(2, delivery.AttemptCount));
    delivery.NextAttemptUtc = DateTime.UtcNow.AddSeconds(backoffSeconds);
    delivery.Status = "pending";

    logger.LogWarning(
      "Webhook delivery {DeliveryId} failed attempt {Attempt}/{MaxAttempts} for event {EventType} -> {TargetUrl}: {Error}",
      delivery.Id,
      delivery.AttemptCount,
      delivery.MaxRetries,
      delivery.EventType,
      delivery.TargetUrl,
      error);
  }

  private static string BuildSignature(string secret, string bodyJson) {
    var secretBytes = Encoding.UTF8.GetBytes(secret);
    var payloadBytes = Encoding.UTF8.GetBytes(bodyJson);
    using var hmac = new HMACSHA256(secretBytes);
    var digest = hmac.ComputeHash(payloadBytes);
    return $"sha256={Convert.ToHexString(digest).ToLowerInvariant()}";
  }
}
