using Bizuit.Backend.Abstractions;
using Microsoft.AspNetCore.Http;

namespace MyPlugin.Features.Health;

/// <summary>
/// Liveness check. Part of the skeleton, not an example: the smoke test that a product pipeline
/// runs after each installation asks for <c>GET /api/plugins/&lt;name&gt;/health</c> and requires a
/// 200. The host reporting the plugin as loaded does not prove that its own routes answer.
/// Without this route the installation ends in red even though the plugin works.
/// </summary>
public static class HealthEndpoints
{
    public static void Map(IPluginEndpointBuilder endpoints)
    {
        // Anonymous: the smoke test has no credentials, and a 401 would read as "not serving".
        endpoints.MapGet("health", CheckHealth)
            .AllowAnonymous();
    }

    /// <summary>
    /// Answers without touching the database, so it still works when the database is down.
    /// It is a public route: keep server data (machine, paths, versions) out of the response.
    /// </summary>
    internal static IResult CheckHealth() => Results.Ok(new
    {
        status = "healthy",
        // Read from the plugin class, so a renamed plugin does not have to change it here too.
        plugin = new MyPluginPlugin().Info.Name
    });
}
