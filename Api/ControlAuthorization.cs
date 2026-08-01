using System.Security.Cryptography;
using System.Text;
using KACL.Options;

namespace KACL.Api;

public static class ControlAuthorization {
  public static bool IsAuthorized(HttpContext context, AutomationOptions options) {
    var configuredApiKey = options.Api.ControlApiKey;
    if (string.IsNullOrWhiteSpace(configuredApiKey)) {
      return true;
    }

    var providedApiKey = GetProvidedApiKey(context.Request);
    if (string.IsNullOrWhiteSpace(providedApiKey)) {
      return false;
    }

    return FixedTimeEquals(configuredApiKey, providedApiKey);
  }

  private static string? GetProvidedApiKey(HttpRequest request) {
    var authorization = request.Headers.Authorization.ToString();
    if (authorization.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase)) {
      return authorization["Bearer ".Length..].Trim();
    }

    var xApiKey = request.Headers["X-Api-Key"].ToString();
    if (!string.IsNullOrWhiteSpace(xApiKey)) {
      return xApiKey.Trim();
    }

    // SignalR's JS client sends accessTokenFactory's token as an
    // "access_token" query param (on the negotiate request and on
    // transports like WebSockets that can't carry custom headers) rather
    // than an Authorization header — PlayoutHub relies on this fallback.
    var accessToken = request.Query["access_token"].ToString();
    return string.IsNullOrWhiteSpace(accessToken) ? null : accessToken.Trim();
  }

  private static bool FixedTimeEquals(string expected, string provided) {
    var expectedBytes = Encoding.UTF8.GetBytes(expected);
    var providedBytes = Encoding.UTF8.GetBytes(provided);
    if (expectedBytes.Length != providedBytes.Length) {
      return false;
    }

    return CryptographicOperations.FixedTimeEquals(expectedBytes, providedBytes);
  }
}
