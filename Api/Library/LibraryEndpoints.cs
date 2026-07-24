using KACL.Services;

namespace KACL.Api.Library;

public static class LibraryEndpoints {
  public static void MapLibraryEndpoints(this WebApplication app) {
    var library = app.MapGroup("/library").WithTags("Library");

    library.MapGet("/dead-air", async (IMediaLibraryService mediaLibrary, CancellationToken cancellationToken) => {
        var tracks = await mediaLibrary.GetDeadAirTracksAsync(cancellationToken);
        return Results.Ok(tracks);
      })
      .WithSummary("List dead-air tracks")
      .WithDescription("Returns the tracks in the configured dead-air folder, used to fill gaps in playout.")
      .Produces<IReadOnlyList<string>>(StatusCodes.Status200OK);

    library.MapGet("/jingles", async (IMediaLibraryService mediaLibrary, CancellationToken cancellationToken) => {
        var tracks = await mediaLibrary.GetJinglesAsync(cancellationToken);
        return Results.Ok(tracks);
      })
      .WithSummary("List jingles")
      .WithDescription("Returns the tracks in the configured jingle folder, inserted periodically during playout.")
      .Produces<IReadOnlyList<string>>(StatusCodes.Status200OK);

    library.MapPost("/rescan", async (IMediaLibraryService mediaLibrary, CancellationToken cancellationToken) => {
        await mediaLibrary.RescanAsync(cancellationToken);
        return Results.Ok(new OperationResponse(true, "Library rescan complete."));
      })
      .WithSummary("Rescan media library")
      .WithDescription("Forces a rescan of the dead-air and jingle folders on disk.")
      .Produces<OperationResponse>(StatusCodes.Status200OK);
  }
}
