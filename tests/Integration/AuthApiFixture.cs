using System.Net;
using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using RedeNerd.Api.Contracts;
using RedeNerd.Application.Auth;
using RedeNerd.Domain.Identity;
using RedeNerd.Infrastructure.Persistence.Entities;

namespace RedeNerd.IntegrationTests;

/// <summary>
/// The shared host: real API, real PostgreSQL, fresh database per test.
/// </summary>
public sealed class AuthApiFixture : IAsyncLifetime
{
    public PostgresFixture Postgres { get; } = new();

    public ApiFactory Factory { get; private set; } = null!;

    public HttpClient Client { get; private set; } = null!;

    public async ValueTask InitializeAsync()
    {
        await Postgres.InitializeAsync();
        ApiFactory.PublishConfiguration(Postgres.ConnectionString);

        Factory = new ApiFactory();

        // Creating the first client builds the host, which is what applies the
        // migrations. Creating the database is part of that: Migrate issues
        // CREATE DATABASE when the target is missing.
        Client = Factory.CreateClient();
        await ResetAsync();
    }

    public async ValueTask DisposeAsync()
    {
        Client?.Dispose();

        if (Factory is not null)
        {
            await Factory.DisposeAsync();
        }

        await Postgres.DisposeAsync();
    }

    /// <summary>
    /// Empties the tables and mints a client that does not follow redirects or
    /// carry cookies.
    ///
    /// Redirects matter: without this, a 301 would silently turn a refused
    /// request into a successful-looking one, and the test would pass on the wrong
    /// evidence.
    /// </summary>
    public async Task ResetAsync()
    {
        await Postgres.ResetAsync();

        // Respawn empties every table, which includes the reference rows a deployment
        // is expected to have: the provider states. Re-seeded through the product's
        // own initializer rather than a fixture copy, then the state cache is
        // re-hydrated to match — otherwise a test that switched a provider off would
        // leave the *next* test reading a stale cache and fail for the wrong reason.
        await using var scope = Factory.Services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<RedeNerd.Infrastructure.Persistence.DatabaseInitializer>()
            .SeedAsync(TestContext.Current.CancellationToken);

        Client.DefaultRequestHeaders.Remove("Authorization");
    }

    public async Task<HttpClient> CreateAnonymousClientAsync()
    {
        var client = Factory.CreateClient(new Microsoft.AspNetCore.Mvc.Testing.WebApplicationFactoryClientOptions
        {
            AllowAutoRedirect = false,
            HandleCookies = false,
        });

        return client;
    }

    /// <summary>Registers an account through the public API and returns its user name.</summary>
    public static async Task<string> RegisterAsync(HttpClient client, string userName, string? email = null)
    {
        var payload = new
        {
            userName,
            password = Password,
            email,
        };

        using var response = await client.PostAsJsonAsync("/api/auth/register", payload, TestContext.Current.CancellationToken);
        response.EnsureSuccessStatusCode();

        return userName;
    }

    public const string Password = "uma-frase-de-teste-bem-longa";

    public static async Task LoginAsync(HttpClient client, string userName, string? twoFactorCode = null)
    {
        _ = await LoginAndReadTokenAsync(client, userName, twoFactorCode);
    }

    /// <summary>
    /// Signs in and returns the access token from the response body.
    ///
    /// The token is read from the login response itself rather than from a follow-up
    /// "who am I" call: a test that has to ask the server who it is, in order to
    /// prove the server knows who it is, would pass even if login handed out nothing.
    /// </summary>
    public static async Task<string> LoginAndReadTokenAsync(HttpClient client, string userName, string? twoFactorCode = null)
    {
        using var response = await client.PostAsJsonAsync(
            "/api/auth/login",
            new { userName, password = Password, twoFactorCode },
            TestContext.Current.CancellationToken);

        response.EnsureSuccessStatusCode();

        var body = await response.Content.ReadFromJsonAsync<TokenResponse>(TestContext.Current.CancellationToken);

        return body?.AccessToken
            ?? throw new InvalidOperationException("O login respondeu 200 sem token de acesso.");
    }

    /// <summary>
    /// Registers and signs in on an existing client, leaving its cookies in place.
    ///
    /// Used where the test supplies its own client — the rate-limiting class, which
    /// runs against a host with a budget of four requests and so cannot afford a
    /// second one.
    /// </summary>
    public static async Task<HttpClient> RegisterAndLoginAsync(HttpClient client, string userName)
    {
        await RegisterAsync(client, userName);
        await LoginAsync(client, userName);

        return client;
    }

    /// <summary>Registers, then signs in, returning a client carrying the access token.</summary>
    public async Task<HttpClient> CreateSignedInClientAsync(string userName, RoleName? role = null)
    {
        var client = CreateBrowserClient();
        await RegisterAsync(client, userName);

        // The role is applied before the login, not after: a token encodes the role
        // at the moment it is minted, so promoting an account and then reusing the
        // token it already had would test a permission that the server never granted.
        if (role is not null)
        {
            await SetRoleAsync(userName, role.Value);
        }

        var token = await LoginAndReadTokenAsync(client, userName);
        client.DefaultRequestHeaders.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", token);

        return client;
    }

    /// <summary>
    /// A client that behaves like a browser: keeps cookies, so <c>/api/auth/refresh</c>
    /// works the way it does for a player.
    ///
    /// The cookie travels in the <c>Set-Cookie</c> of the login response, so a client
    /// that does not keep cookies cannot refresh at all — which is the correct
    /// behaviour, and the reason the attacker-facing tests use
    /// <see cref="CreateAnonymousClientAsync"/> and carry cookies by hand.
    /// </summary>
    public HttpClient CreateBrowserClient() =>
        Factory.CreateClient(new Microsoft.AspNetCore.Mvc.Testing.WebApplicationFactoryClientOptions
        {
            AllowAutoRedirect = false,
            HandleCookies = true,
        });

    /// <summary>
    /// Promotes an account directly in the database.
    ///
    /// Granting a role over HTTP is itself a permission-guarded operation, so
    /// bootstrapping "an account with this role" through the API would mean
    /// starting from a SuperAdmin every time and testing the thing with the thing.
    /// </summary>
    public async Task SetRoleAsync(string userName, RoleName role)
    {
        await Factory.WithDbAsync(async db =>
        {
            var user = await db.Users.SingleAsync(u => u.UserName == userName, TestContext.Current.CancellationToken);
            user.Role = role;

            // The stamp is what invalidates tokens minted under the old role.
            user.SecurityStamp++;
            await db.SaveChangesAsync(TestContext.Current.CancellationToken);
        });
    }

    /// <summary>
    /// Refreshes, presenting one specific refresh cookie.
    ///
    /// The cookie goes on by hand instead of living in a cookie jar. These tests are
    /// about *which* token was presented — a jar would quietly swap in whatever the
    /// previous response set, and a replay test that replays the server's newest token
    /// proves nothing.
    /// </summary>
    public static Task<HttpResponseMessage> RefreshAsync(
        HttpClient client,
        string cookie,
        CancellationToken cancellationToken = default)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, "/api/auth/refresh");
        request.Headers.Add("Cookie", $"rn_refresh={cookie}");

        return client.SendAsync(request, cancellationToken);
    }

    public static string ReadRefreshCookie(HttpResponseMessage response)
    {
        foreach (var header in response.Headers.GetValues("Set-Cookie"))
        {
            foreach (var part in header.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                if (part.StartsWith("rn_refresh=", StringComparison.Ordinal))
                {
                    return part["rn_refresh=".Length..];
                }
            }
        }

        throw new InvalidOperationException("A resposta não trouxe o cookie de refresh.");
    }
}
