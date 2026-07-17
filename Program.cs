using FerglieSoap.Api;
using FerglieSoap.Data;
using FerglieSoap.Models;
using FerglieSoap.Common;
using FerglieSoap.Options;
using FerglieSoap.Services;
using Microsoft.AspNetCore.StaticFiles;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Options;
using Quartz;

var builder = WebApplication.CreateBuilder(args);

builder.Services.Configure<AutomationOptions>(
  builder.Configuration.GetSection(AutomationOptions.SectionName));

var bootstrapOptions =
  builder.Configuration.GetSection(AutomationOptions.SectionName).Get<AutomationOptions>() ?? new();
var databasePath = PathResolver.Resolve(builder.Environment.ContentRootPath, bootstrapOptions.DatabasePath);
var databaseDirectory = Path.GetDirectoryName(databasePath);
if (!string.IsNullOrWhiteSpace(databaseDirectory)) {
  Directory.CreateDirectory(databaseDirectory);
}

builder.Services.AddDbContext<AutomationDbContext>(options =>
  options.UseSqlite($"Data Source={databasePath}"));

builder.Services.AddQuartz();
builder.Services.AddQuartzHostedService(options => { options.WaitForJobsToComplete = true; });
builder.Services.AddHttpClient("icecast-proxy", client => { client.Timeout = Timeout.InfiniteTimeSpan; });

builder.Services.AddSingleton<IMediaLibraryService, MediaLibraryService>();
builder.Services.AddSingleton<IAudioProbeService, FfprobeAudioProbeService>();
builder.Services.AddSingleton<IPlayoutCoordinator, PlayoutCoordinator>();
builder.Services.AddSingleton<IShowSchedulerService, ShowSchedulerService>();
builder.Services.AddHostedService<SchedulerBootstrapService>();
builder.Services.AddHostedService<PlayoutWorker>();
builder.Services.AddSingleton<StreamingPipelineService>();
builder.Services.AddSingleton<IStreamOutputService>(sp => sp.GetRequiredService<StreamingPipelineService>());
builder.Services.AddHostedService(sp => sp.GetRequiredService<StreamingPipelineService>());

var app = builder.Build();
await EnsureStorageAsync(app);

var automationOptions = app.Services.GetRequiredService<IOptions<AutomationOptions>>().Value;
var hlsOutputPath = PathResolver.Resolve(app.Environment.ContentRootPath, automationOptions.HlsOutputFolder);
Directory.CreateDirectory(hlsOutputPath);

var contentTypeProvider = new FileExtensionContentTypeProvider();
contentTypeProvider.Mappings[".m3u8"] = "application/vnd.apple.mpegurl";
contentTypeProvider.Mappings[".ts"] = "video/mp2t";

app.UseStaticFiles(new StaticFileOptions {
  FileProvider = new PhysicalFileProvider(hlsOutputPath),
  RequestPath = "/stream/hls",
  ContentTypeProvider = contentTypeProvider
});

MapHealthEndpoints(app);
MapLibraryEndpoints(app);
MapShowEndpoints(app);
MapPlayoutEndpoints(app);
MapStreamEndpoints(app);

await app.RunAsync();

static void MapHealthEndpoints(WebApplication app) {
  app.MapGet("/health/live", () => Results.Ok(new OperationResponse(true, "live")));

  app.MapGet("/health/ready", async (AutomationDbContext db, CancellationToken cancellationToken) => {
    var canConnect = await db.Database.CanConnectAsync(cancellationToken);
    return canConnect
      ? Results.Ok(new OperationResponse(true, "ready"))
      : Results.StatusCode(StatusCodes.Status503ServiceUnavailable);
  });
}

static void MapLibraryEndpoints(WebApplication app) {
  var library = app.MapGroup("/api/library");

  library.MapGet("/dead-air", async (IMediaLibraryService mediaLibrary, CancellationToken cancellationToken) => {
    var tracks = await mediaLibrary.GetDeadAirTracksAsync(cancellationToken);
    return Results.Ok(tracks);
  });

  library.MapGet("/jingles", async (IMediaLibraryService mediaLibrary, CancellationToken cancellationToken) => {
    var tracks = await mediaLibrary.GetJinglesAsync(cancellationToken);
    return Results.Ok(tracks);
  });

  library.MapPost("/rescan", async (IMediaLibraryService mediaLibrary, CancellationToken cancellationToken) => {
    await mediaLibrary.RescanAsync(cancellationToken);
    return Results.Ok(new OperationResponse(true, "Library rescan complete."));
  });
}

static void MapShowEndpoints(WebApplication app) {
  var shows = app.MapGroup("/api/shows");

  shows.MapGet("/", async (AutomationDbContext db, CancellationToken cancellationToken) => {
    var list = await db.Shows
      .AsNoTracking()
      .OrderByDescending(x => x.Priority)
      .ThenBy(x => x.Name)
      .ToListAsync(cancellationToken);

    return Results.Ok(list.Select(ShowApi.ToResponse));
  });

  shows.MapGet("/{id:guid}", async (Guid id, AutomationDbContext db, CancellationToken cancellationToken) => {
    var show = await db.Shows.AsNoTracking().SingleOrDefaultAsync(x => x.Id == id, cancellationToken);
    return show is null ? Results.NotFound(new ApiError("Show not found.")) : Results.Ok(show.ToResponse());
  });

  shows.MapPost("/", async (
    CreateShowRequest request,
    AutomationDbContext db,
    IShowSchedulerService schedulerService,
    CancellationToken cancellationToken) => {
    var validationError = request.Validate(app.Environment.ContentRootPath);
    if (validationError is not null) {
      return Results.BadRequest(new ApiError(validationError));
    }

    var entity = request.ToEntity(app.Environment.ContentRootPath);
    db.Shows.Add(entity);
    await db.SaveChangesAsync(cancellationToken);
    await schedulerService.SyncAsync(cancellationToken);
    return Results.Created($"/api/shows/{entity.Id}", entity.ToResponse());
  });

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
  });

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
  });

  shows.MapPost("/{id:guid}/start", async (
    Guid id,
    IPlayoutCoordinator playoutCoordinator,
    CancellationToken cancellationToken) => {
    var started = await playoutCoordinator.StartShowAsync(id, "Manual API start", cancellationToken);
    return started
      ? Results.Ok(new OperationResponse(true, "Show started."))
      : Results.NotFound(new ApiError("Show not found or disabled."));
  });

  shows.MapPost("/{id:guid}/stop", async (
    Guid id,
    IPlayoutCoordinator playoutCoordinator,
    CancellationToken cancellationToken) => {
    var stopped = await playoutCoordinator.StopShowAsync(id, "Manual API stop", cancellationToken);
    return stopped
      ? Results.Ok(new OperationResponse(true, "Show stopped."))
      : Results.NotFound(new ApiError("Show is not active."));
  });
}

static void MapPlayoutEndpoints(WebApplication app) {
  var playout = app.MapGroup("/api/playout");

  playout.MapGet("/status", (IPlayoutCoordinator playoutCoordinator) => {
    var snapshot = playoutCoordinator.GetSnapshot();
    return Results.Ok(snapshot);
  });

  playout.MapPost("/stop", async (IPlayoutCoordinator playoutCoordinator, CancellationToken cancellationToken) => {
    var stopped = await playoutCoordinator.StopActiveShowAsync("Manual playout stop", cancellationToken);
    return stopped
      ? Results.Ok(new OperationResponse(true, "Active show stopped."))
      : Results.NotFound(new ApiError("No active show."));
  });

  playout.MapPost("/skip", async (IPlayoutCoordinator playoutCoordinator, CancellationToken cancellationToken) => {
    await playoutCoordinator.SkipCurrentTrackAsync("Manual skip", cancellationToken);
    return Results.Ok(new OperationResponse(true, "Track skip requested."));
  });
}

static void MapStreamEndpoints(WebApplication app) {
  app.MapGet("/api/stream/status", (
    HttpContext context,
    IStreamOutputService streamOutputService,
    IOptions<AutomationOptions> options) => {
    var scheme = context.Request.Scheme;
    var host = context.Request.Host.Value;
    var status = streamOutputService.GetStatus();
    var response = new StreamEndpointsResponse(
      $"{scheme}://{host}/stream/mp3",
      $"{scheme}://{host}/stream/aac",
      $"{scheme}://{host}/stream/hls/live.m3u8",
      status);
    return Results.Ok(response);
  });

  app.MapGet("/stream/mp3", async (
    HttpContext context,
    IHttpClientFactory httpClientFactory,
    IOptions<AutomationOptions> options,
    CancellationToken cancellationToken) => {
    var upstream = BuildIcecastListenerUrl(options.Value.Icecast, options.Value.Icecast.Mp3Mount);
    await ProxyIcecastAsync(context, httpClientFactory, upstream, "audio/mpeg", cancellationToken);
  });

  app.MapGet("/stream/aac", async (
    HttpContext context,
    IHttpClientFactory httpClientFactory,
    IOptions<AutomationOptions> options,
    CancellationToken cancellationToken) => {
    var upstream = BuildIcecastListenerUrl(options.Value.Icecast, options.Value.Icecast.AacMount);
    await ProxyIcecastAsync(context, httpClientFactory, upstream, "audio/aac", cancellationToken);
  });

  app.MapGet("/stream/hls", () => Results.Redirect("/stream/hls/live.m3u8", false));
}

static async Task ProxyIcecastAsync(
  HttpContext context,
  IHttpClientFactory httpClientFactory,
  string upstreamUrl,
  string contentType,
  CancellationToken cancellationToken) {
  using var request = new HttpRequestMessage(HttpMethod.Get, upstreamUrl);
  var client = httpClientFactory.CreateClient("icecast-proxy");

  using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
  if (!response.IsSuccessStatusCode) {
    context.Response.StatusCode = (int)response.StatusCode;
    await context.Response.WriteAsJsonAsync(
      new ApiError($"Upstream stream request failed with status {(int)response.StatusCode}."),
      cancellationToken);
    return;
  }

  context.Response.StatusCode = StatusCodes.Status200OK;
  context.Response.ContentType = contentType;
  await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
  await stream.CopyToAsync(context.Response.Body, cancellationToken);
}

static string BuildIcecastListenerUrl(IcecastOptions options, string mount) {
  var normalizedMount = mount.StartsWith("/", StringComparison.Ordinal) ? mount : $"/{mount}";
  return $"http://{options.Host}:{options.Port}{normalizedMount}";
}

static async Task EnsureStorageAsync(WebApplication app) {
  using var scope = app.Services.CreateScope();
  var options = scope.ServiceProvider.GetRequiredService<IOptions<AutomationOptions>>().Value;
  var root = app.Environment.ContentRootPath;

  Directory.CreateDirectory(PathResolver.Resolve(root, options.DeadAirFolder));
  Directory.CreateDirectory(PathResolver.Resolve(root, options.JingleFolder));
  Directory.CreateDirectory(PathResolver.Resolve(root, options.HlsOutputFolder));

  var dbPath = PathResolver.Resolve(root, options.DatabasePath);
  var dbDirectory = Path.GetDirectoryName(dbPath);
  if (!string.IsNullOrWhiteSpace(dbDirectory)) {
    Directory.CreateDirectory(dbDirectory);
  }

  var db = scope.ServiceProvider.GetRequiredService<AutomationDbContext>();
  await db.Database.EnsureCreatedAsync();
}
