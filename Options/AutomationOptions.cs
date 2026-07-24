namespace KACL.Options;

public sealed class AutomationOptions {
  public const string SectionName = "Automation";

  public bool InternalSchedulerEnabled { get; set; } = true;

  public string DeadAirFolder { get; set; } = "media/dead-air";

  public string JingleFolder { get; set; } = "media/jingles";

  public string DatabasePath { get; set; } = "data/automation.db";

  public int JingleEveryTracks { get; set; } = 4;

  public int DefaultTrackDurationSeconds { get; set; } = 180;

  public AudioOptions Audio { get; set; } = new();

  public ApiOptions Api { get; set; } = new();

  public WebhookOptions Webhooks { get; set; } = new();
}

public sealed class AudioOptions {
  public int SampleRateHz { get; set; } = 44100;

  public int Channels { get; set; } = 2;

  public int Mp3BitrateKbps { get; set; } = 128;

  /// How long the equal-power crossfade between tracks lasts, and how far
  /// ahead of a track ending the next one starts decoding.
  public double CrossfadeSeconds { get; set; } = 3.0;
}

public sealed class ApiOptions {
  public string? ControlApiKey { get; set; }
}

public sealed class WebhookOptions {
  public bool Enabled { get; set; } = true;

  public int DeliveryBatchSize { get; set; } = 20;

  public int DeliveryPollMilliseconds { get; set; } = 1000;
}
