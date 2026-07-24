using KACL.Data;

namespace KACL.Api.Health;

public static class HealthEndpoints {
  public static void MapHealthEndpoints(this WebApplication app) {
    var health = app.MapGroup("/health").WithTags("Health");

    health.MapGet("/live", () => Results.Ok(new OperationResponse(true, "live")))
      .WithSummary("Liveness probe")
      .WithDescription("Always returns 200 once the process is up. Does not check dependencies.")
      .Produces<OperationResponse>(StatusCodes.Status200OK);

    health.MapGet("/ready", async (AutomationDbContext db, CancellationToken cancellationToken) => {
      var canConnect = await db.Database.CanConnectAsync(cancellationToken);
      return canConnect
        ? Results.Ok(new OperationResponse(true, "ready"))
        : Results.StatusCode(StatusCodes.Status503ServiceUnavailable);
    })
      .WithSummary("Readiness probe")
      .WithDescription("Checks that the database is reachable.")
      .Produces<OperationResponse>(StatusCodes.Status200OK)
      .Produces(StatusCodes.Status503ServiceUnavailable);
  }
}
