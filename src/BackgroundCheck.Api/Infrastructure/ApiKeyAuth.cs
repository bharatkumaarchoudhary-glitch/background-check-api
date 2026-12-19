namespace BackgroundCheck.Api.Infrastructure;

public static class Roles
{
    public const string Recruiter = "Recruiter";
    public const string Vendor = "Vendor";
    public const string Adjudicator = "Adjudicator";
}

public sealed record ApiClient(string Name, string Role);

/// <summary>
/// Maps the X-Api-Key header to a client and role. Keys come from configuration
/// ("ApiKeys" section: key -> "Name:Role"). Swap for OAuth/OIDC in production;
/// the role checks on the endpoints stay the same.
/// </summary>
public sealed class ApiKeyRegistry
{
    private readonly Dictionary<string, ApiClient> _clients;

    public ApiKeyRegistry(IConfiguration configuration)
    {
        _clients = configuration.GetSection("ApiKeys").GetChildren()
            .Select(c => (Key: c.Key, Parts: (c.Value ?? string.Empty).Split(':', 2)))
            .Where(c => c.Parts.Length == 2)
            .ToDictionary(c => c.Key, c => new ApiClient(c.Parts[0], c.Parts[1]), StringComparer.Ordinal);
    }

    public ApiClient? Find(string? key) => key is not null && _clients.TryGetValue(key, out var client) ? client : null;
}

public static class ApiKeyEndpointExtensions
{
    public const string ClientItemKey = "api-client";

    /// <summary>Requires a valid API key whose role is one of <paramref name="roles"/>.</summary>
    public static RouteHandlerBuilder RequireRole(this RouteHandlerBuilder builder, params string[] roles) =>
        builder.AddEndpointFilter(async (context, next) =>
        {
            var http = context.HttpContext;
            var registry = http.RequestServices.GetRequiredService<ApiKeyRegistry>();
            var client = registry.Find(http.Request.Headers["X-Api-Key"].FirstOrDefault());

            if (client is null)
            {
                return Results.Problem(statusCode: StatusCodes.Status401Unauthorized, title: "Missing or invalid API key.");
            }

            if (!roles.Contains(client.Role))
            {
                return Results.Problem(statusCode: StatusCodes.Status403Forbidden,
                    title: $"Role {client.Role} may not perform this action.");
            }

            http.Items[ClientItemKey] = client;
            return await next(context);
        });

    public static string Actor(this HttpContext http) =>
        http.Items[ClientItemKey] is ApiClient client ? $"{client.Name} ({client.Role})" : "unknown";
}
