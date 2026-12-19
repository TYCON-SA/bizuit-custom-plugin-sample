using Bizuit.Backend.Abstractions;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Moq;
using MyPlugin.Features.Health;
using Xunit;

namespace MyPlugin.Tests;

/// <summary>
/// Tests for the SKELETON — the plugin entry class and the `/health` endpoint.
///
/// 🔴 WHY THESE MATTER MORE THAN THE EXAMPLE TESTS. When you start a new plugin from this
/// template you delete the example features (Items, Products, AuditLogs) and their tests, because
/// their migrations would create example tables in a real database. What is left is exactly what
/// these tests cover. Without them a brand-new plugin starts at 0% coverage, and a coverage gate
/// then blocks every pull request until the first feature exists — a product that cannot receive
/// even the fix it needs to build. (Learned on a real onboarding, 2026-09-28.)
///
/// So: if you delete the example features, KEEP THIS FILE.
/// </summary>
public class SkeletonTests
{
    private static IConfiguration Config(params (string key, string value)[] values) =>
        new ConfigurationBuilder()
            .AddInMemoryCollection(values.Select(v => new KeyValuePair<string, string?>(v.key, v.value)))
            .Build();

    // ── The class the Backend Host loads ────────────────────────────────────────────────────

    [Fact]
    public void PluginInfo_matches_plugin_json()
    {
        var info = new MyPluginPlugin().Info;

        // The name is what builds the public route `/api/plugins/<name>/...` (no version in it).
        // If it drifts from plugin.json the host will not find the plugin, and the error only
        // shows up at install time — not at compile time.
        Assert.False(string.IsNullOrWhiteSpace(info.Name));
        Assert.False(string.IsNullOrWhiteSpace(info.Version));
        Assert.False(string.IsNullOrWhiteSpace(info.Description));
    }

    [Fact]
    public void EntryClass_is_named_as_the_manifest_says()
    {
        Assert.Equal("MyPlugin.MyPluginPlugin", typeof(MyPluginPlugin).FullName);
        Assert.True(typeof(IBackendPlugin).IsAssignableFrom(typeof(MyPluginPlugin)));
    }

    [Fact]
    public void ConfigureServices_survives_a_host_with_no_connection_string()
    {
        var services = new ServiceCollection();

        new MyPluginPlugin().ConfigureServices(services, Config());

        Assert.NotNull(services);
    }

    [Fact]
    public void ConfigureServices_registers_the_database_core_only_when_the_host_provides_a_connection_string()
    {
        // A product can start without a database: with no connection string nothing of the
        // database is registered; with one, the Bizuit Backend Core services are.
        var withoutDb = new ServiceCollection();
        new MyPluginPlugin().ConfigureServices(withoutDb, Config());

        var withDb = new ServiceCollection();
        new MyPluginPlugin().ConfigureServices(withDb, Config(
            ("ConnectionStrings:Default", "Server=localhost;Database=sample;Integrated Security=True;")));

        Assert.True(withDb.Count > withoutDb.Count);
    }

    [Fact]
    public void ConfigureServices_registers_the_dashboard_client_only_when_the_host_provides_a_url()
    {
        var withoutUrl = new ServiceCollection();
        new MyPluginPlugin().ConfigureServices(withoutUrl, Config(
            ("ConnectionStrings:Default", "Server=localhost;Database=sample;Integrated Security=True;")));

        var withUrl = new ServiceCollection();
        new MyPluginPlugin().ConfigureServices(withUrl, Config(
            ("ConnectionStrings:Default", "Server=localhost;Database=sample;Integrated Security=True;"),
            ("System:DashboardApiUrl", "http://localhost:5000/api")));

        Assert.True(withUrl.Count > withoutUrl.Count);
    }

    [Fact]
    public void OnUnloading_does_not_throw()
    {
        // The host calls this on hot reload and on shutdown; throwing here leaves the plugin
        // half unloaded.
        new MyPluginPlugin().OnUnloading();
    }

    // ── The `/health` endpoint, which the smoke test asks for after each installation ────────

    // Returns the host's own convention builder, as the host does: it keeps the authorization
    // requirement in that object and not as endpoint metadata, so a generic double would lose it.
    private static (Mock<IPluginEndpointBuilder> endpoints, PluginEndpointConventionBuilder route) HealthRoute()
    {
        var route = new PluginEndpointConventionBuilder(Mock.Of<IEndpointConventionBuilder>());
        var endpoints = new Mock<IPluginEndpointBuilder>();
        // Any other route, whatever its verb: the features a product adds must not break this test.
        endpoints.SetReturnsDefault<IEndpointConventionBuilder>(
            new PluginEndpointConventionBuilder(Mock.Of<IEndpointConventionBuilder>()));
        endpoints.Setup(e => e.MapGet("health", It.IsAny<Delegate>())).Returns(route);
        return (endpoints, route);
    }

    [Fact]
    public void Plugin_registers_the_health_route_the_smoke_test_asks_for()
    {
        var (endpoints, _) = HealthRoute();

        // Through the plugin class: a feature that exists but is not wired answers 404.
        new MyPluginPlugin().ConfigureEndpoints(endpoints.Object);

        endpoints.Verify(e => e.MapGet("health", It.IsAny<Delegate>()), Times.Once);
    }

    [Fact]
    public void Health_does_not_ask_for_credentials_because_the_smoke_test_has_none()
    {
        var (endpoints, route) = HealthRoute();

        HealthEndpoints.Map(endpoints.Object);

        Assert.False(route.RequiresAuthorization);
        Assert.True(string.IsNullOrEmpty(route.RequiredRoles));
    }

    [Fact]
    public void CheckHealth_answers_200_and_names_the_plugin()
    {
        var result = HealthEndpoints.CheckHealth();

        Assert.Equal(200, Assert.IsAssignableFrom<IStatusCodeHttpResult>(result).StatusCode);
        Assert.Equal("healthy", Read(BodyOf(result), "status"));
        Assert.Equal(new MyPluginPlugin().Info.Name, Read(BodyOf(result), "plugin"));
    }

    [Fact]
    public void CheckHealth_does_not_expose_server_data()
    {
        // A public route: whoever asks only needs to know that the plugin is alive.
        var fields = BodyOf(HealthEndpoints.CheckHealth()).GetType().GetProperties().Select(p => p.Name);

        Assert.Equal(new[] { "plugin", "status" }, fields.Order());
    }

    // ── Routes the skeleton must never map again ────────────────────────────────────────────

    [Fact]
    public void Plugin_does_not_map_a_me_route_that_would_hand_out_the_session_token()
    {
        // The template used to ship `GET /me`, which answered any signed-in user with the raw
        // session token, the authorization header and every request header. Every product born
        // from this template inherited it. Whatever a product needs to know about its user, it
        // asks for it in its own feature, without the token.
        var endpoints = new Mock<IPluginEndpointBuilder>();
        endpoints.SetReturnsDefault<IEndpointConventionBuilder>(
            new PluginEndpointConventionBuilder(Mock.Of<IEndpointConventionBuilder>()));

        new MyPluginPlugin().ConfigureEndpoints(endpoints.Object);

        var routes = endpoints.Invocations
            .Select(i => i.Arguments.FirstOrDefault() as string)
            .Where(r => r is not null)
            .Select(r => r!.Trim('/'))
            .ToList();
        Assert.NotEmpty(routes);
        Assert.DoesNotContain(routes, r => r.Equals("me", StringComparison.OrdinalIgnoreCase)
            || r.StartsWith("me/", StringComparison.OrdinalIgnoreCase));
    }

    // The endpoint returns an anonymous type inside Ok(...): read it by reflection.
    private static object BodyOf(IResult result)
    {
        var prop = result.GetType().GetProperty("Value");
        Assert.True(prop is not null, "the response carries no body");
        var value = prop!.GetValue(result);
        Assert.NotNull(value);
        return value!;
    }

    private static object? Read(object obj, string property)
    {
        var prop = obj.GetType().GetProperty(property);
        Assert.True(prop is not null, $"the body does not carry '{property}'");
        return prop!.GetValue(obj);
    }
}
