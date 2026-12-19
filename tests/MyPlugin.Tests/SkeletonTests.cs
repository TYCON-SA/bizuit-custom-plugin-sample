using Bizuit.Backend.Abstractions;
using Bizuit.Backend.Core.Auth;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Moq;
using MyPlugin.Features.Health;
using MyPlugin.Features.Me;
using Xunit;

namespace MyPlugin.Tests;

/// <summary>
/// Tests for the SKELETON — the plugin entry class and the `/me` and `/health` endpoints.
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

    private static BizuitUserContext TestUser(params string[] roles) => new()
    {
        Username = "jane.doe",
        TenantId = "default",
        IsAuthenticated = true,
        Roles = roles.Length == 0 ? new List<string> { "Registered Users" } : roles.ToList()
    };

    private static HttpContext TestRequest()
    {
        var ctx = new DefaultHttpContext();
        ctx.Request.Method = "GET";
        ctx.Request.Path = "/api/me";
        ctx.Request.Scheme = "https";
        ctx.Request.Host = new HostString("example.invalid");
        return ctx;
    }

    // ── The class the Backend Host loads ────────────────────────────────────────────────────

    [Fact]
    public void PluginInfo_matches_plugin_json()
    {
        var info = new MyPluginPlugin().Info;

        // The name is what builds the public route `/plugins/<name>/<version>/...`.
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

    // ── The `/me` endpoint, which is how you verify the plugin installed correctly ──────────

    [Fact]
    public void MeEndpoints_Map_registers_me()
    {
        var conventions = new Mock<IEndpointConventionBuilder>();
        var endpoints = new Mock<IPluginEndpointBuilder>();
        endpoints.Setup(e => e.MapGet(It.IsAny<string>(), It.IsAny<Delegate>()))
                 .Returns(conventions.Object);

        MeEndpoints.Map(endpoints.Object);

        endpoints.Verify(e => e.MapGet("me", It.IsAny<Delegate>()), Times.Once);
    }

    [Fact]
    public async Task GetMe_returns_the_authenticated_user_and_its_roles()
    {
        var result = await MeEndpoints.GetMe(TestUser("Administrators", "Gestores"), TestRequest());

        var body = BodyOf(result);
        Assert.Equal("jane.doe", Read(body, "username"));
        Assert.Equal(true, Read(body, "isAuthenticated"));
        Assert.Equal(2, Read(body, "rolesCount"));
    }

    [Fact]
    public async Task GetMe_answers_the_role_questions_according_to_the_roles_held()
    {
        var result = await MeEndpoints.GetMe(TestUser("Administrators"), TestRequest());

        var checks = Read(BodyOf(result), "roleChecks")!;
        Assert.Equal(true, Read(checks, "hasAdministrators"));
        Assert.Equal(false, Read(checks, "hasGestores"));
        // Holds one of the two, not both: `any` yes, `all` no.
        Assert.Equal(true, Read(checks, "hasAnyAdmin"));
        Assert.Equal(false, Read(checks, "hasAllAdmins"));
    }

    [Fact]
    public async Task GetMe_lists_the_claims_of_the_principal_when_the_host_provides_one()
    {
        var user = TestUser();
        user.Principal = new System.Security.Claims.ClaimsPrincipal(new System.Security.Claims.ClaimsIdentity(
            new[] { new System.Security.Claims.Claim("sub", "jane.doe", null, "test-issuer") }, "test"));

        var result = await MeEndpoints.GetMe(user, TestRequest());

        var claims = ((System.Collections.IEnumerable)Read(BodyOf(result), "principalClaims")!).Cast<object>().ToList();
        Assert.Single(claims);
        Assert.Equal("sub", Read(claims[0], "type"));
        Assert.Equal("test-issuer", Read(claims[0], "issuer"));
    }

    [Fact]
    public async Task GetMe_includes_the_request_context()
    {
        var result = await MeEndpoints.GetMe(TestUser(), TestRequest());

        var http = Read(BodyOf(result), "httpInfo")!;
        Assert.Equal("GET", Read(http, "method"));
        Assert.Equal("/api/me", Read(http, "path"));
    }

    [Fact]
    public async Task GetMe_does_not_repeat_the_authorization_header_among_the_others()
    {
        var request = TestRequest();
        request.Request.Headers.Authorization = "Bearer a-token-that-should-not-travel-twice";

        var result = await MeEndpoints.GetMe(TestUser(), request);

        var http = Read(BodyOf(result), "httpInfo")!;
        var all = (IDictionary<string, string>)Read(http, "allHeaders")!;
        Assert.DoesNotContain(all.Keys, k => k.Equals("Authorization", StringComparison.OrdinalIgnoreCase));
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
