using KACL.Api;
using KACL.Api.Control;
using KACL.Api.Health;
using KACL.Api.Library;
using KACL.Api.Playout;
using KACL.Api.Shows;
using KACL.Api.Stream;
using KACL.Api.Webhooks;
using KACL.Common;
using KACL.Data;
using KACL.Options;
using KACL.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Microsoft.OpenApi;
using Quartz;

var builder = WebApplication.CreateBuilder(args);

builder.Services.Configure<AutomationOptions>(
  builder.Configuration.GetSection(AutomationOptions.SectionName));

var bootstrapOptions =
  builder.Configuration.GetSection(AutomationOptions.SectionName).Get<AutomationOptions>() ?? new AutomationOptions();
var databasePath = PathResolver.Resolve(builder.Environment.ContentRootPath, bootstrapOptions.DatabasePath);
var databaseDirectory = Path.GetDirectoryName(databasePath);
if (!string.IsNullOrWhiteSpace(databaseDirectory)) {
  Directory.CreateDirectory(databaseDirectory);
}

builder.Services.AddDbContext<AutomationDbContext>(options =>
  options.UseSqlite($"Data Source={databasePath}"));

builder.Services.AddHttpClient("webhook-delivery");

builder.Services.AddEndpointsApiExplorer();
builder.Services.AddSwaggerGen(options => {
  options.SwaggerDoc("v1", new OpenApiInfo {
    Title = "KACL Automation API",
    Version = "v1",
    Description = "Playout, scheduling, library, and stream control API for the KACL radio automation service."
  });

  options.AddSecurityDefinition(ApiKeySecurityOperationFilter.SchemeId, new OpenApiSecurityScheme {
    Type = SecuritySchemeType.ApiKey,
    In = ParameterLocation.Header,
    Name = "X-Api-Key",
    Description = "API key for control/webhook endpoints. Also accepted as 'Authorization: Bearer <key>'. " +
                  "Unauthenticated access is allowed when Automation:Api:ControlApiKey is unset."
  });

  options.OperationFilter<ApiKeySecurityOperationFilter>();
});

builder.Services.AddSingleton<IMediaLibraryService, MediaLibraryService>();
builder.Services.AddSingleton<IAudioProbeService, FfprobeAudioProbeService>();
builder.Services.AddSingleton<IPlayoutCoordinator, PlayoutCoordinator>();
builder.Services.AddSingleton<IPlayoutEventPublisher, PlayoutEventPublisher>();
builder.Services.AddHostedService<WebhookDeliveryWorker>();
builder.Services.AddSingleton<LiveStreamBroadcaster>();
builder.Services.AddSingleton<AudioMixEngine>();
builder.Services.AddHostedService(sp => sp.GetRequiredService<AudioMixEngine>());
builder.Services.AddSingleton<StreamingPipelineService>();
builder.Services.AddSingleton<IStreamOutputService>(sp => sp.GetRequiredService<StreamingPipelineService>());
builder.Services.AddHostedService(sp => sp.GetRequiredService<StreamingPipelineService>());

if (bootstrapOptions.InternalSchedulerEnabled) {
  builder.Services.AddQuartz();
  builder.Services.AddQuartzHostedService(options => { options.WaitForJobsToComplete = true; });
  builder.Services.AddSingleton<IShowSchedulerService, ShowSchedulerService>();
  builder.Services.AddHostedService<SchedulerBootstrapService>();
} else {
  builder.Services.AddSingleton<IShowSchedulerService, NoopShowSchedulerService>();
}

var app = builder.Build();
await EnsureStorageAsync(app);

app.UseSwagger();
app.UseSwaggerUI(options => {
  options.SwaggerEndpoint("/swagger/v1/swagger.json", "KACL Automation API v1");
});

app.MapHealthEndpoints();
app.MapLibraryEndpoints();
app.MapShowEndpoints();
app.MapPlayoutEndpoints();
app.MapStreamEndpoints();
app.MapControlEndpoints();
app.MapWebhookEndpoints();

await app.RunAsync();

static async Task EnsureStorageAsync(WebApplication app) {
  using var scope = app.Services.CreateScope();
  var options = scope.ServiceProvider.GetRequiredService<IOptions<AutomationOptions>>().Value;
  var root = app.Environment.ContentRootPath;

  Directory.CreateDirectory(PathResolver.Resolve(root, options.DeadAirFolder));
  Directory.CreateDirectory(PathResolver.Resolve(root, options.JingleFolder));

  var dbPath = PathResolver.Resolve(root, options.DatabasePath);
  var dbDirectory = Path.GetDirectoryName(dbPath);
  if (!string.IsNullOrWhiteSpace(dbDirectory)) {
    Directory.CreateDirectory(dbDirectory);
  }

  var db = scope.ServiceProvider.GetRequiredService<AutomationDbContext>();
  await db.Database.EnsureCreatedAsync();
}
