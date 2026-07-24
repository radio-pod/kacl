using System.ComponentModel.DataAnnotations;
using KACL.Models;

namespace KACL.Api.Control;

public sealed record StartPlayoutSessionRequest {
  [Required]
  public string ExternalSessionId { get; init; } = string.Empty;

  [Required]
  public string Title { get; init; } = string.Empty;

  public string Artist { get; init; } = string.Empty;

  [Required]
  public string SourcePath { get; init; } = string.Empty;

  public string? ImageUrl { get; init; }

  public DateTimeOffset? ExpectedEndsAtUtc { get; init; }

  public Dictionary<string, string>? Metadata { get; init; }

  public string? Validate() {
    if (string.IsNullOrWhiteSpace(ExternalSessionId)) {
      return "ExternalSessionId is required.";
    }

    if (string.IsNullOrWhiteSpace(Title)) {
      return "Title is required.";
    }

    if (string.IsNullOrWhiteSpace(SourcePath)) {
      return "SourcePath is required.";
    }

    if (ExpectedEndsAtUtc.HasValue && ExpectedEndsAtUtc.Value <= DateTimeOffset.UtcNow) {
      return "ExpectedEndsAtUtc must be in the future.";
    }

    return null;
  }

  public ExternalPlayoutStartRequest ToModel() {
    return new ExternalPlayoutStartRequest(
      ExternalSessionId.Trim(),
      Title.Trim(),
      Artist.Trim(),
      SourcePath.Trim(),
      ExpectedEndsAtUtc?.ToUniversalTime(),
      string.IsNullOrWhiteSpace(ImageUrl) ? null : ImageUrl.Trim(),
      Metadata);
  }
}

public sealed record StartPlayoutSessionResponse(
  bool Success,
  string Message,
  string SessionId,
  DateTimeOffset? EndsAtUtc);
