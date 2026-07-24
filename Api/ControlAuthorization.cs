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
    return string.IsNullOrWhiteSpace(xApiKey) ? null : xApiKey.Trim();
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
