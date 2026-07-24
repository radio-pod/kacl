using KACL.Models;
using KACL.Services;

namespace KACL.Api.Playout;

public static class PlayoutEndpoints {
  public static void MapPlayoutEndpoints(this WebApplication app) {
    var playout = app.MapGroup("/playout").WithTags("Playout");

    playout.MapGet("/status", (IPlayoutCoordinator playoutCoordinator) => {
      var snapshot = playoutCoordinator.GetSnapshot();
      return Results.Ok(snapshot);
    })
      .WithSummary("Get playout status")
      .WithDescription("Returns a snapshot of the current playout session and track.")
      .Produces<PlayoutSnapshot>(StatusCodes.Status200OK);

    playout.MapPost("/stop", async (IPlayoutCoordinator playoutCoordinator, CancellationToken cancellationToken) => {
      var stopped = await playoutCoordinator.StopActiveShowAsync("Manual playout stop", cancellationToken);
      return stopped
        ? Results.Ok(new OperationResponse(true, "Active show stopped."))
        : Results.NotFound(new ApiError("No active show."));
    })
      .WithSummary("Stop the active show")
      .Produces<OperationResponse>(StatusCodes.Status200OK)
      .Produces<ApiError>(StatusCodes.Status404NotFound);

    playout.MapPost("/skip", async (IPlayoutCoordinator playoutCoordinator, CancellationToken cancellationToken) => {
      await playoutCoordinator.SkipCurrentTrackAsync("Manual skip", cancellationToken);
      return Results.Ok(new OperationResponse(true, "Track skip requested."));
    })
      .WithSummary("Skip the current track")
      .Produces<OperationResponse>(StatusCodes.Status200OK);
  }
}
