using KACL.Data;
using KACL.Options;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace KACL.Api.Webhooks;

public static class WebhookEndpoints {
  public static void MapWebhookEndpoints(this WebApplication app) {
    var webhooks = app.MapGroup("/webhooks").WithTags("Webhooks");

    webhooks.MapGet("/", async (
      HttpContext context,
      AutomationDbContext db,
      IOptions<AutomationOptions> options,
      CancellationToken cancellationToken) => {
      if (!ControlAuthorization.IsAuthorized(context, options.Value)) {
        return Results.Unauthorized();
      }

      var subscriptions = await db.WebhookSubscriptions
        .AsNoTracking()
        .OrderBy(x => x.TargetUrl)
        .ToListAsync(cancellationToken);

      return Results.Ok(subscriptions.Select(static x => x.ToResponse()));
    })
      .WithMetadata(new RequiresApiKeyAttribute())
      .WithSummary("List webhook subscriptions")
      .Produces<IEnumerable<WebhookSubscriptionResponse>>(StatusCodes.Status200OK)
      .Produces(StatusCodes.Status401Unauthorized);

    webhooks.MapPost("/", async (
      HttpContext context,
      CreateWebhookSubscriptionRequest request,
      AutomationDbContext db,
      IOptions<AutomationOptions> options,
      CancellationToken cancellationToken) => {
      if (!ControlAuthorization.IsAuthorized(context, options.Value)) {
        return Results.Unauthorized();
      }

      var validationError = request.Validate();
      if (validationError is not null) {
        return Results.BadRequest(new ApiError(validationError));
      }

      var entity = request.ToEntity();
      db.WebhookSubscriptions.Add(entity);
      await db.SaveChangesAsync(cancellationToken);
      return Results.Created($"/webhooks/{entity.Id}", entity.ToResponse());
    })
      .WithMetadata(new RequiresApiKeyAttribute())
      .WithSummary("Create a webhook subscription")
      .WithDescription("Subscribes a target URL to one or more playout event types.")
      .Produces<WebhookSubscriptionResponse>(StatusCodes.Status201Created)
      .Produces<ApiError>(StatusCodes.Status400BadRequest)
      .Produces(StatusCodes.Status401Unauthorized);

    webhooks.MapPatch("/{id:guid}", async (
      HttpContext context,
      Guid id,
      UpdateWebhookSubscriptionRequest request,
      AutomationDbContext db,
      IOptions<AutomationOptions> options,
      CancellationToken cancellationToken) => {
      if (!ControlAuthorization.IsAuthorized(context, options.Value)) {
        return Results.Unauthorized();
      }

      var subscription = await db.WebhookSubscriptions.SingleOrDefaultAsync(x => x.Id == id, cancellationToken);
      if (subscription is null) {
        return Results.NotFound(new ApiError("Subscription not found."));
      }

      var validationError = request.Validate(subscription);
      if (validationError is not null) {
        return Results.BadRequest(new ApiError(validationError));
      }

      request.ApplyTo(subscription);
      await db.SaveChangesAsync(cancellationToken);
      return Results.Ok(subscription.ToResponse());
    })
      .WithMetadata(new RequiresApiKeyAttribute())
      .WithSummary("Update a webhook subscription")
      .WithDescription("Partially updates a subscription; only provided fields are changed.")
      .Produces<WebhookSubscriptionResponse>(StatusCodes.Status200OK)
      .Produces<ApiError>(StatusCodes.Status400BadRequest)
      .Produces<ApiError>(StatusCodes.Status404NotFound)
      .Produces(StatusCodes.Status401Unauthorized);

    webhooks.MapDelete("/{id:guid}", async (
      HttpContext context,
      Guid id,
      AutomationDbContext db,
      IOptions<AutomationOptions> options,
      CancellationToken cancellationToken) => {
      if (!ControlAuthorization.IsAuthorized(context, options.Value)) {
        return Results.Unauthorized();
      }

      var subscription = await db.WebhookSubscriptions.SingleOrDefaultAsync(x => x.Id == id, cancellationToken);
      if (subscription is null) {
        return Results.NotFound(new ApiError("Subscription not found."));
      }

      db.WebhookSubscriptions.Remove(subscription);
      await db.SaveChangesAsync(cancellationToken);
      return Results.NoContent();
    })
      .WithMetadata(new RequiresApiKeyAttribute())
      .WithSummary("Delete a webhook subscription")
      .Produces(StatusCodes.Status204NoContent)
      .Produces<ApiError>(StatusCodes.Status404NotFound)
      .Produces(StatusCodes.Status401Unauthorized);
  }
}
