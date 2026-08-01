using KACL.Hubs;
using Microsoft.AspNetCore.SignalR;

namespace KACL.Services;

/// <summary>
/// Pushes playout.* events to every connected SignalR client (in practice,
/// the app's Node server — see PlayoutHub) instead of the old durable
/// webhook queue. Event volume is tiny (roughly one event per few minutes),
/// so the durability the old queue gave up isn't missed: a dropped push is
/// caught by the app's own periodic /playout/status reconciliation poll.
/// </summary>
public sealed class PlayoutEventPublisher(IHubContext<PlayoutHub> hubContext) : IPlayoutEventPublisher {
  public async Task PublishAsync(string eventType, object payload, CancellationToken cancellationToken) {
    var envelope = new {
      id = Guid.NewGuid().ToString("N"),
      type = eventType,
      occurredAt = DateTime.UtcNow,
      version = 1,
      payload,
    };

    await hubContext.Clients.All.SendAsync("playoutEvent", envelope, cancellationToken);
  }
}
