using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using PlantOps.Api.Controllers;
using PlantOps.Api.Data;
using PlantOps.Api.Security;

namespace PlantOps.Api.Tests;

[TestFixture, Category("Integration"), NonParallelizable]
public sealed class AuthenticationIntegrationTests
{
    private Uri _baseUri = null!;
    private DemoAccount[] _accounts = [];

    [OneTimeSetUp]
    public void Configure()
    {
        var baseUrl = Environment.GetEnvironmentVariable("PLANTOPS_TEST_BASE_URL");
        var accountFile = Environment.GetEnvironmentVariable("PLANTOPS_TEST_ACCOUNTS");
        if (baseUrl is null || accountFile is null)
            Assert.Ignore("Run scripts/test-authentication.ps1 to start an isolated local API and supply private demo credentials.");
        _baseUri = new Uri(baseUrl!);
        Assert.That(_baseUri.IsLoopback, Is.True, "Integration tests must target a local API.");
        _accounts = JsonSerializer.Deserialize<DemoAccount[]>(File.ReadAllText(accountFile!),
            new JsonSerializerOptions { PropertyNameCaseInsensitive = true })!;
    }

    private HttpClient Client() => new(new HttpClientHandler { CookieContainer = new CookieContainer(), AllowAutoRedirect = false })
    {
        BaseAddress = _baseUri, Timeout = TimeSpan.FromSeconds(20)
    };

    private static async Task<string> Token(HttpClient client)
    {
        var token = await client.GetFromJsonAsync<CsrfResponse>("/api/auth/csrf");
        return token!.Token;
    }

    private static async Task<HttpResponseMessage> Post(HttpClient client, string path, object? body = null, string? token = null)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, path);
        request.Headers.Add("X-CSRF-TOKEN", token ?? await Token(client));
        if (body is not null) request.Content = JsonContent.Create(body);
        return await client.SendAsync(request);
    }

    private async Task<UserSession> Login(HttpClient client, string role)
    {
        var account = _accounts.Single(candidate => candidate.Role == role);
        using var response = await Post(client, "/api/auth/login", new { account.Email, account.Password });
        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK));
        return (await response.Content.ReadFromJsonAsync<UserSession>())!;
    }

    [Test]
    public async Task CopyableOperatorCredentialsSignInWithoutJsonEscapes()
    {
        var accountFile = Environment.GetEnvironmentVariable("PLANTOPS_TEST_ACCOUNTS")!;
        var lines = File.ReadAllLines(Path.ChangeExtension(accountFile, ".txt"));
        var index = Array.FindIndex(lines, line => line == "Role: Operator");
        Assert.That(index, Is.GreaterThanOrEqualTo(0));
        var email = lines[index + 1]["Email: ".Length..];
        var password = lines[index + 2]["Password: ".Length..];
        var expected = _accounts.Single(account => account.Role == AppRoles.Operator);
        // Compare booleans so an assertion failure cannot print a password.
        Assert.That(password == expected.Password, Is.True, "Plain-text credential differs from the original secret.");
        using var client = Client();
        using var response = await Post(client, "/api/auth/login", new { Email = email, Password = password });
        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK));
    }

    [Test]
    public async Task AnonymousRequestsCannotAccessProtectedEndpoints()
    {
        using var client = Client();
        foreach (var endpoint in new[] { "/api/auth/me", "/api/system/status", "/api/access/operator", "/api/access/supervisor" })
        {
            using var response = await client.GetAsync(endpoint);
            Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.Unauthorized), endpoint);
            Assert.That(response.Headers.Location, Is.Null);
        }
    }

    [Test]
    public async Task LoginRequiresAntiforgeryToken()
    {
        using var client = Client();
        var account = _accounts[0];
        using var response = await client.PostAsJsonAsync("/api/auth/login", new { account.Email, account.Password });
        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest));
    }

    [Test]
    public async Task InvalidAntiforgeryTokenIsRejected()
    {
        using var client = Client();
        var account = _accounts[0];
        using var response = await Post(client, "/api/auth/login", new { account.Email, account.Password }, "invalid-token");
        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest));
    }

    [Test]
    public async Task InvalidPasswordReturnsGenericUnauthorizedResponse()
    {
        using var client = Client();
        using var response = await Post(client, "/api/auth/login", new { _accounts[0].Email, Password = "DefinitelyIncorrect-123!" });
        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.Unauthorized));
        Assert.That(await response.Content.ReadAsStringAsync(), Does.Not.Contain(_accounts[0].Email));
    }

    [Test]
    public async Task OperatorCannotAccessSupervisorEndpoint()
    {
        using var client = Client();
        var session = await Login(client, AppRoles.Operator);
        Assert.That(session.Roles, Is.EquivalentTo(new[] { AppRoles.Operator }));
        using var allowed = await client.GetAsync("/api/access/operator");
        using var denied = await client.GetAsync("/api/access/supervisor");
        Assert.That(allowed.StatusCode, Is.EqualTo(HttpStatusCode.OK));
        Assert.That(denied.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden));
        Assert.That(denied.Headers.Location, Is.Null);
    }

    [Test]
    public async Task SupervisorCanAccessBothRoleEndpoints()
    {
        using var client = Client();
        await Login(client, AppRoles.Supervisor);
        foreach (var endpoint in new[] { "/api/access/operator", "/api/access/supervisor", "/api/system/status", "/api/auth/me" })
        {
            using var response = await client.GetAsync(endpoint);
            Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK));
        }
    }

    [Test]
    public async Task ClientSuppliedRoleDoesNotGrantSupervisorAccess()
    {
        using var client = Client();
        var account = _accounts.Single(candidate => candidate.Role == AppRoles.Operator);
        using var response = await Post(client, "/api/auth/login", new { account.Email, account.Password, Roles = new[] { AppRoles.Supervisor } });
        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK));
        using var denied = await client.GetAsync("/api/access/supervisor");
        Assert.That(denied.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden));
    }

    [Test]
    public async Task LogoutRequiresCurrentIdentityTokenAndClearsSession()
    {
        using var client = Client();
        var anonymousToken = await Token(client);
        await Login(client, AppRoles.Operator);
        using var missing = await client.PostAsync("/api/auth/logout", null);
        Assert.That(missing.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest));
        using var stale = await Post(client, "/api/auth/logout", token: anonymousToken);
        Assert.That(stale.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest));
        using var logout = await Post(client, "/api/auth/logout");
        Assert.That(logout.StatusCode, Is.EqualTo(HttpStatusCode.NoContent));
        using var me = await client.GetAsync("/api/auth/me");
        Assert.That(me.StatusCode, Is.EqualTo(HttpStatusCode.Unauthorized));
    }

    [Test]
    public async Task FiveBadPasswordsLockTheAccountEvenWithCorrectPassword()
    {
        var settingsFile = Environment.GetEnvironmentVariable("PLANTOPS_TEST_SETTINGS")!;
        using var settings = JsonDocument.Parse(File.ReadAllText(settingsFile));
        var connection = settings.RootElement.GetProperty("ConnectionStrings").GetProperty("PlantOps").GetString()!;
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddDbContext<PlantOpsDbContext>(options => options.UseSqlServer(connection));
        services.AddIdentityCore<ApplicationUser>(IdentityConfiguration.Configure).AddRoles<IdentityRole>()
            .AddEntityFrameworkStores<PlantOpsDbContext>();
        await using var provider = services.BuildServiceProvider();
        await using var scope = provider.CreateAsyncScope();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
        var email = "lockout-test-" + Guid.NewGuid().ToString("N") + "@plantops.local";
        var user = new ApplicationUser { UserName = email, Email = email, DisplayName = "Temporary lockout test" };
        var password = "Aa1!" + Convert.ToBase64String(RandomNumberGenerator.GetBytes(24));
        Assert.That((await users.CreateAsync(user, password)).Succeeded, Is.True);
        try
        {
            using var client = Client();
            for (var attempt = 0; attempt < 5; attempt++)
            {
                using var bad = await Post(client, "/api/auth/login", new { Email = email, Password = "WrongPassword-123!" });
                Assert.That(bad.StatusCode, Is.EqualTo(HttpStatusCode.Unauthorized));
            }
            using var correct = await Post(client, "/api/auth/login", new { Email = email, Password = password });
            Assert.That(correct.StatusCode, Is.EqualTo(HttpStatusCode.Unauthorized));
            // Reload because the API updated this user through a different DbContext.
            await scope.ServiceProvider.GetRequiredService<PlantOpsDbContext>().Entry(user).ReloadAsync();
            Assert.That(await users.IsLockedOutAsync(user), Is.True);
        }
        finally { Assert.That((await users.DeleteAsync(user)).Succeeded, Is.True); }
    }

    [Test]
    public async Task SessionCookieIsHttpOnlyAndSameSiteStrict()
    {
        using var client = Client();
        var account = _accounts[0];
        using var response = await Post(client, "/api/auth/login", new { account.Email, account.Password });
        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK));
        var sessionCookie = response.Headers.GetValues("Set-Cookie").Single(value => value.StartsWith("PlantOps.Session="));
        Assert.That(sessionCookie.ToLowerInvariant(), Does.Contain("httponly").And.Contain("samesite=strict"));
        Assert.That(response.Headers.CacheControl?.NoStore, Is.True);
    }

    private sealed record DemoAccount(string Email, string Password, string Role);
    private sealed record CsrfResponse(string Token);
}
