using KACL.Data;
using KACL.Services;
using Microsoft.EntityFrameworkCore;

namespace KACL.Api.Shows;

public static class ShowEndpoints {
  public static void MapShowEndpoints(this WebApplication app) {
    var shows = app.MapGroup("/shows").WithTags("Shows");

    shows.MapGet("/", async (AutomationDbContext db, CancellationToken cancellationToken) => {
      var list = await db.Shows
        .AsNoTracking()
        .OrderByDescending(x => x.Priority)
        .ThenBy(x => x.Name)
        .ToListAsync(cancellationToken);

      return Results.Ok(list.Select(static show => show.ToResponse()));
    })
      .WithSummary("List shows")
      .WithDescription("Returns all scheduled shows, ordered by priority then name.")
      .Produces<IEnumerable<ShowResponse>>(StatusCodes.Status200OK);

    shows.MapGet("/{id:guid}", async (Guid id, AutomationDbContext db, CancellationToken cancellationToken) => {
      var show = await db.Shows.AsNoTracking().SingleOrDefaultAsync(x => x.Id == id, cancellationToken);
      return show is null ? Results.NotFound(new ApiError("Show not found.")) : Results.Ok(show.ToResponse());
    })
      .WithSummary("Get a show")
      .Produces<ShowResponse>(StatusCodes.Status200OK)
      .Produces<ApiError>(StatusCodes.Status404NotFound);

    shows.MapPost("/", async (
      CreateShowRequest request,
      AutomationDbContext db,
      IShowSchedulerService schedulerService,
      CancellationToken cancellationToken) => {
      var validationError = request.Validate(app.Environment.ContentRootPath);
      if (validationError is not null) {
        return Results.BadRequest(new ApiError(validationError));
      }

      // Upsert: a caller-supplied Id matching an existing show updates it in
      // place instead of creating a duplicate or erroring. Lets callers that
      // own their own Id (radio-pod's app, syncing its Postgres show Ids
      // straight in) always call this one endpoint regardless of whether
      // it's the first sync or a later one.
      if (request.Id is { } id) {
        var existing = await db.Shows.SingleOrDefaultAsync(x => x.Id == id, cancellationToken);
        if (existing is not null) {
          request.ApplyTo(existing, app.Environment.ContentRootPath);
          await db.SaveChangesAsync(cancellationToken);
          await schedulerService.SyncAsync(cancellationToken);
          return Results.Ok(existing.ToResponse());
        }
      }

      var entity = request.ToEntity(app.Environment.ContentRootPath);
      db.Shows.Add(entity);
      await db.SaveChangesAsync(cancellationToken);
      await schedulerService.SyncAsync(cancellationToken);
      return Results.Created($"/shows/{entity.Id}", entity.ToResponse());
    })
      .WithSummary("Create a show (or upsert, if Id is supplied and already exists)")
      .WithDescription("Creates a scheduled show and syncs it into the scheduler. If Id is supplied and matches an existing show, updates it in place instead.")
      .Produces<ShowResponse>(StatusCodes.Status201Created)
      .Produces<ShowResponse>(StatusCodes.Status200OK)
      .Produces<ApiError>(StatusCodes.Status400BadRequest);

    shows.MapPut("/{id:guid}", async (
      Guid id,
      UpdateShowRequest request,
      AutomationDbContext db,
      IShowSchedulerService schedulerService,
      CancellationToken cancellationToken) => {
      var show = await db.Shows.SingleOrDefaultAsync(x => x.Id == id, cancellationToken);
      if (show is null) {
        return Results.NotFound(new ApiError("Show not found."));
      }

      var validationError = request.Validate(app.Environment.ContentRootPath);
      if (validationError is not null) {
        return Results.BadRequest(new ApiError(validationError));
      }

      request.ApplyTo(show, app.Environment.ContentRootPath);
      await db.SaveChangesAsync(cancellationToken);
      await schedulerService.SyncAsync(cancellationToken);
      return Results.Ok(show.ToResponse());
    })
      .WithSummary("Update a show")
      .WithDescription("Replaces a show's schedule/config and re-syncs it into the scheduler.")
      .Produces<ShowResponse>(StatusCodes.Status200OK)
      .Produces<ApiError>(StatusCodes.Status400BadRequest)
      .Produces<ApiError>(StatusCodes.Status404NotFound);

    shows.MapDelete("/{id:guid}", async (
      Guid id,
      AutomationDbContext db,
      IPlayoutCoordinator playoutCoordinator,
      IShowSchedulerService schedulerService,
      CancellationToken cancellationToken) => {
      var show = await db.Shows.SingleOrDefaultAsync(x => x.Id == id, cancellationToken);
      if (show is null) {
        return Results.NotFound(new ApiError("Show not found."));
      }

      db.Shows.Remove(show);
      await db.SaveChangesAsync(cancellationToken);
      await playoutCoordinator.StopShowAsync(id, "Show deleted", cancellationToken);
      await schedulerService.SyncAsync(cancellationToken);
      return Results.NoContent();
    })
      .WithSummary("Delete a show")
      .WithDescription("Deletes a show, stops it if active, and re-syncs the scheduler.")
      .Produces(StatusCodes.Status204NoContent)
      .Produces<ApiError>(StatusCodes.Status404NotFound);

    shows.MapPost("/{id:guid}/start", async (
      Guid id,
      IPlayoutCoordinator playoutCoordinator,
      CancellationToken cancellationToken) => {
      var started = await playoutCoordinator.StartShowAsync(id, "Manual API start", cancellationToken);
      return started
        ? Results.Ok(new OperationResponse(true, "Show started."))
        : Results.NotFound(new ApiError("Show not found or disabled."));
    })
      .WithSummary("Manually start a show")
      .WithDescription("Starts playout for a show immediately, outside its normal schedule.")
      .Produces<OperationResponse>(StatusCodes.Status200OK)
      .Produces<ApiError>(StatusCodes.Status404NotFound);

    shows.MapPost("/{id:guid}/stop", async (
      Guid id,
      IPlayoutCoordinator playoutCoordinator,
      CancellationToken cancellationToken) => {
      var stopped = await playoutCoordinator.StopShowAsync(id, "Manual API stop", cancellationToken);
      return stopped
        ? Results.Ok(new OperationResponse(true, "Show stopped."))
        : Results.NotFound(new ApiError("Show is not active."));
    })
      .WithSummary("Manually stop a show")
      .WithDescription("Stops a show if it is currently the active playout source.")
      .Produces<OperationResponse>(StatusCodes.Status200OK)
      .Produces<ApiError>(StatusCodes.Status404NotFound);
  }
}
