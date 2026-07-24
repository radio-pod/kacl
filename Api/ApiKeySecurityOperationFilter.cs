using Microsoft.OpenApi;
using Swashbuckle.AspNetCore.SwaggerGen;

namespace KACL.Api;

[AttributeUsage(AttributeTargets.Method)]
public sealed class RequiresApiKeyAttribute : Attribute;

public sealed class ApiKeySecurityOperationFilter : IOperationFilter {
  public const string SchemeId = "ApiKey";

  public void Apply(OpenApiOperation operation, OperationFilterContext context) {
    var requiresApiKey = context.ApiDescription.ActionDescriptor.EndpointMetadata
      .OfType<RequiresApiKeyAttribute>()
      .Any();

    if (!requiresApiKey) {
      return;
    }

    var scheme = new OpenApiSecuritySchemeReference(SchemeId, context.Document, null);
    operation.Security ??= [];
    operation.Security.Add(new OpenApiSecurityRequirement { [scheme] = [] });
  }
}
