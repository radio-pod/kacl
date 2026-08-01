using KACL.Api;
using KACL.Options;
using Microsoft.AspNetCore.SignalR;
using Microsoft.Extensions.Options;

namespace KACL.Hubs;

/// <summary>
/// Server→client push of playout.* events (see PlayoutEventPublisher) — the
/// app's Node server is the sole client, connecting out to kacl instead of
/// kacl needing a route back into the app (the old webhook's model). No
/// client-invokable methods; this is a broadcast-only channel.
/// </summary>
public sealed class PlayoutHub(IOptionsMonitor<AutomationOptions> optionsMonitor) : Hub {
  public override Task OnConnectedAsync() {
    var options = optionsMonitor.CurrentValue;
    var httpContext = Context.GetHttpContext();
    if (httpContext is null || !ControlAuthorization.IsAuthorized(httpContext, options)) {
      Context.Abort();
      return Task.CompletedTask;
    }

    return base.OnConnectedAsync();
  }
}
