using KACL.Models;

namespace KACL.Api;

public sealed record ApiError(string Error);

public sealed record OperationResponse(bool Success, string Message);

public sealed record StreamEndpointsResponse(
  string Mp3Url,
  StreamStatusSnapshot StreamStatus);
