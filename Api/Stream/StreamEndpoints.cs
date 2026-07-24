using KACL.Services;

namespace KACL.Api.Stream;

public static class StreamEndpoints {
  public static void MapStreamEndpoints(this WebApplication app) {
    var stream = app.MapGroup("").WithTags("Stream");

    stream.MapGet("/stream/status", (HttpContext context, IStreamOutputService streamOutputService) => {
      var scheme = context.Request.Scheme;
      var host = context.Request.Host.Value;
      var status = streamOutputService.GetStatus();
      var response = new StreamEndpointsResponse($"{scheme}://{host}/stream/mp3", status);
      return Results.Ok(response);
    })
      .WithSummary("Get stream endpoint and status")
      .WithDescription("Returns the absolute listener URL for MP3 plus the current output status.")
      .Produces<StreamEndpointsResponse>(StatusCodes.Status200OK);

    stream.MapGet("/stream/mp3", async (
      HttpContext context,
      LiveStreamBroadcaster broadcaster,
      CancellationToken cancellationToken) => {
      context.Response.ContentType = "audio/mpeg";
      context.Response.Headers.CacheControl = "no-cache";

      var (id, reader) = broadcaster.Subscribe();
      try {
        await foreach (var chunk in reader.ReadAllAsync(cancellationToken)) {
          await context.Response.Body.WriteAsync(chunk, cancellationToken);
          await context.Response.Body.FlushAsync(cancellationToken);
        }
      } finally {
        broadcaster.Unsubscribe(id);
      }
    })
      .WithSummary("MP3 listener stream")
      .WithDescription("Live MP3 broadcast — encoded in-process from the current playout track, fanned out to any number of simultaneous listeners.")
      .Produces(StatusCodes.Status200OK, contentType: "audio/mpeg");
  }
}
