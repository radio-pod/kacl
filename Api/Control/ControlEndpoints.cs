using KACL.Models;
using KACL.Options;
using KACL.Services;
using Microsoft.Extensions.Options;

namespace KACL.Api.Control;

public static class ControlEndpoints {
  public static void MapControlEndpoints(this WebApplication app) {
    var controlPlayout = app.MapGroup("/control/playout").WithTags("Control");

    controlPlayout.MapPost("/start", async (
      HttpContext context,
      StartPlayoutSessionRequest request,
      IPlayoutCoordinator playoutCoordinator,
      IOptions<AutomationOptions> options,
      CancellationToken cancellationToken) => {
      if (!ControlAuthorization.IsAuthorized(context, options.Value)) {
        return Results.Unauthorized();
      }

      var validationError = request.Validate();
      if (validationError is not null) {
        return Results.BadRequest(new ApiError(validationError));
      }

      var result = await playoutCoordinator.StartExternalSessionAsync(
        request.ToModel(),
        app.Environment.ContentRootPath,
        cancellationToken);

      return result.Success
        ? Results.Ok(new StartPlayoutSessionResponse(true, result.Message, result.SessionId, result.EndsAtUtc))
        : Results.BadRequest(new ApiError(result.Message));
    })
      .WithMetadata(new RequiresApiKeyAttribute())
      .WithSummary("Start an external playout session")
      .WithDescription("Used by external sources (e.g. a DJ tool) to take over playout for a session.")
      .Produces<StartPlayoutSessionResponse>(StatusCodes.Status200OK)
      .Produces<ApiError>(StatusCodes.Status400BadRequest)
      .Produces(StatusCodes.Status401Unauthorized);

    controlPlayout.MapPost("/stop", async (
      HttpContext context,
      IPlayoutCoordinator playoutCoordinator,
      IOptions<AutomationOptions> options,
      CancellationToken cancellationToken) => {
      if (!ControlAuthorization.IsAuthorized(context, options.Value)) {
        return Results.Unauthorized();
      }

      var stopped = await playoutCoordinator.StopActiveShowAsync("Control API stop", cancellationToken);
      return stopped
        ? Results.Ok(new OperationResponse(true, "Active session stopped."))
        : Results.NotFound(new ApiError("No active session."));
    })
      .WithMetadata(new RequiresApiKeyAttribute())
      .WithSummary("Stop the active session")
      .Produces<OperationResponse>(StatusCodes.Status200OK)
      .Produces<ApiError>(StatusCodes.Status404NotFound)
      .Produces(StatusCodes.Status401Unauthorized);

    controlPlayout.MapPost("/skip", async (
      HttpContext context,
      IPlayoutCoordinator playoutCoordinator,
      IOptions<AutomationOptions> options,
      CancellationToken cancellationToken) => {
      if (!ControlAuthorization.IsAuthorized(context, options.Value)) {
        return Results.Unauthorized();
      }

      await playoutCoordinator.SkipCurrentTrackAsync("Control API skip", cancellationToken);
      return Results.Ok(new OperationResponse(true, "Track skip requested."));
    })
      .WithMetadata(new RequiresApiKeyAttribute())
      .WithSummary("Skip the current track")
      .Produces<OperationResponse>(StatusCodes.Status200OK)
      .Produces(StatusCodes.Status401Unauthorized);

    controlPlayout.MapGet("/status", (
      HttpContext context,
      IPlayoutCoordinator playoutCoordinator,
      IOptions<AutomationOptions> options) => {
      if (!ControlAuthorization.IsAuthorized(context, options.Value)) {
        return Results.Unauthorized();
      }

      return Results.Ok(playoutCoordinator.GetSnapshot());
    })
      .WithMetadata(new RequiresApiKeyAttribute())
      .WithSummary("Get playout status (control API)")
      .Produces<PlayoutSnapshot>(StatusCodes.Status200OK)
      .Produces(StatusCodes.Status401Unauthorized);

    app.MapGet("/control/stream/endpoints", (
      HttpContext context,
      IStreamOutputService streamOutputService,
      IOptions<AutomationOptions> options) => {
      if (!ControlAuthorization.IsAuthorized(context, options.Value)) {
        return Results.Unauthorized();
      }

      var baseUri = $"{context.Request.Scheme}://{context.Request.Host.Value}";
      return Results.Ok(new StreamEndpointsResponse(
        $"{baseUri}/stream/mp3",
        streamOutputService.GetStatus()));
    })
      .WithTags("Control")
      .WithMetadata(new RequiresApiKeyAttribute())
      .WithSummary("Get stream endpoints (control API)")
      .Produces<StreamEndpointsResponse>(StatusCodes.Status200OK)
      .Produces(StatusCodes.Status401Unauthorized);
  }
}
