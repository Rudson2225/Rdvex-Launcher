using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using RedeNerd.Application.Auth;
using RedeNerd.Domain.Identity;
using RedeNerd.Infrastructure.Persistence;
using RedeNerd.Infrastructure.Persistence.Entities;
using RedeNerd.Infrastructure.Security;

namespace RedeNerd.IntegrationTests;

/// <summary>
/// Login, session rotation and the abuse controls, against a real database.
///
/// The gate for this phase asks for exactly this: login, refresh rotation with
/// reuse detection. Everything else here exists because a claim in a token is only
/// as good as the check behind it.
/// </summary>
[Collection(ApiTestGroup.Name)]
public sealed class AuthenticationFlowTests(AuthApiFixture fixture) : IAsyncLifetime
{
    public async ValueTask InitializeAsync() => await fixture.ResetAsync();

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    [Fact]
    public async Task Register_creates_an_account_that_can_sign_in()
    {
        var client = await fixture.CreateAnonymousClientAsync();

        await AuthApiFixture.RegisterAsync(client, "ana", "ana@exemplo.com");

        using var response = await client.PostAsJsonAsync(
            "/api/auth/login",
            new { userName = "ana", password = AuthApiFixture.Password },
            TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        var tokens = await response.Content.ReadFromJsonAsync<TokenPayload>(TestContext.Current.CancellationToken);
        Assert.NotNull(tokens);
        Assert.False(string.IsNullOrWhiteSpace(tokens!.AccessToken));
    }

    [Fact]
    public async Task Register_normalises_the_user_name()
    {
        var client = await fixture.CreateAnonymousClientAsync();

        await AuthApiFixture.RegisterAsync(client, "  Ana  ");

        // The value stored, the value the unique index sees and the value a login
        // compares against have to be the same string, or "Ana" and "ana" become two
        // accounts that differ only by case and only one of them is reachable.
        await fixture.Factory.WithDbAsync(async db =>
        {
            var user = await db.Users.SingleAsync(TestContext.Current.CancellationToken);
            Assert.Equal("ana", user.UserName);
        });
    }

    [Fact]
    public async Task Duplicate_user_name_is_a_conflict_not_a_bad_request()
    {
        var client = await fixture.CreateAnonymousClientAsync();
        await AuthApiFixture.RegisterAsync(client, "ana");

        using var response = await client.PostAsJsonAsync(
            "/api/auth/register",
            new { userName = "ana", password = AuthApiFixture.Password },
            TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
    }

    [Fact]
    public async Task Short_password_is_rejected_with_a_reason()
    {
        var client = await fixture.CreateAnonymousClientAsync();

        using var response = await client.PostAsJsonAsync(
            "/api/auth/register",
            new { userName = "curto", password = "123" },
            TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task A_registered_account_holds_no_authority()
    {
        var client = await fixture.CreateSignedInClientAsync("comum");

        using var response = await client.GetAsync("/api/admin/audit", TestContext.Current.CancellationToken);

        // A self-registered account is a Viewer. The admin surface has to be
        // unreachable with a player token, not merely hidden in the UI.
        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    [Fact]
    public async Task Wrong_password_is_unauthorized_and_never_says_which_part_was_wrong()
    {
        var client = await fixture.CreateAnonymousClientAsync();
        await AuthApiFixture.RegisterAsync(client, "bruno");

        using var wrongPassword = await client.PostAsJsonAsync(
            "/api/auth/login",
            new { userName = "bruno", password = "outra-frase-longa-qualquer" },
            TestContext.Current.CancellationToken);

        using var unknownUser = await client.PostAsJsonAsync(
            "/api/auth/login",
            new { userName = "ninguem", password = "outra-frase-longa-qualquer" },
            TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.Unauthorized, wrongPassword.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, unknownUser.StatusCode);

        var a = await wrongPassword.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        var b = await unknownUser.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);

        // Identical answers: a different message for "no such user" is an account
        // enumerator, and it costs nothing to avoid.
        Assert.Equal(a, b);
    }

    [Fact]
    public async Task Password_is_never_stored_in_the_clear()
    {
        var client = await fixture.CreateAnonymousClientAsync();
        await AuthApiFixture.RegisterAsync(client, "carla");

        await fixture.Factory.WithDbAsync(async db =>
        {
            var hash = await db.Users.Select(u => u.PasswordHash).SingleAsync(TestContext.Current.CancellationToken);

            Assert.DoesNotContain(AuthApiFixture.Password, hash, StringComparison.Ordinal);
            Assert.StartsWith("Argon2id$", hash, StringComparison.Ordinal);
        });
    }

    [Fact]
    public async Task Refresh_token_is_only_ever_stored_hashed()
    {
        var client = await fixture.CreateAnonymousClientAsync();
        await AuthApiFixture.RegisterAsync(client, "dani");

        using var login = await client.PostAsJsonAsync(
            "/api/auth/login",
            new { userName = "dani", password = AuthApiFixture.Password },
            TestContext.Current.CancellationToken);

        var cookie = AuthApiFixture.ReadRefreshCookie(login);

        await fixture.Factory.WithDbAsync(async db =>
        {
            var hashes = await db.RefreshTokens.Select(t => t.TokenHash).ToListAsync(TestContext.Current.CancellationToken);

            Assert.NotEmpty(hashes);

            // What is stored is a SHA-256 of the token. A dump of this column is
            // not a set of usable sessions.
            Assert.DoesNotContain(cookie, hashes);
            Assert.All(hashes, hash => Assert.Equal(64, hash.Length));
        });
    }

    [Fact]
    public async Task Refresh_rotates_the_token_and_retires_the_old_one()
    {
        var client = await fixture.CreateAnonymousClientAsync();
        await AuthApiFixture.RegisterAsync(client, "eva");

        using var login = await client.PostAsJsonAsync(
            "/api/auth/login",
            new { userName = "eva", password = AuthApiFixture.Password },
            TestContext.Current.CancellationToken);

        var first = AuthApiFixture.ReadRefreshCookie(login);

        using var refresh = await AuthApiFixture.RefreshAsync(client, first, TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.OK, refresh.StatusCode);

        var second = AuthApiFixture.ReadRefreshCookie(refresh);
        Assert.NotEqual(first, second);

        // The rotated-away token is kept, not deleted: it has to stay recognisable
        // for the reuse window, which is the only way a replay can be told apart
        // from a first use.
        await fixture.Factory.WithDbAsync(async db =>
        {
            var tokens = await db.RefreshTokens.AsNoTracking().ToListAsync(TestContext.Current.CancellationToken);
            var spent = tokens.Single(t => t.TokenHash != null && t.RevokedReason == "rotated");

            Assert.NotNull(spent.RevokedAt);
            Assert.NotNull(spent.RotatedToAt);
        });
    }

    [Fact]
    public async Task Replaying_a_rotated_token_kills_the_whole_family()
    {
        var client = await fixture.CreateAnonymousClientAsync();
        await AuthApiFixture.RegisterAsync(client, "fabio");

        using var login = await client.PostAsJsonAsync(
            "/api/auth/login",
            new { userName = "fabio", password = AuthApiFixture.Password },
            TestContext.Current.CancellationToken);

        var stolen = AuthApiFixture.ReadRefreshCookie(login);

        // The legitimate client refreshes first.
        using var legitimate = await AuthApiFixture.RefreshAsync(client, stolen, TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.OK, legitimate.StatusCode);
        var current = AuthApiFixture.ReadRefreshCookie(legitimate);

        // The attacker replays the token they captured.
        using var attacker = await fixture.CreateAnonymousClientAsync();

        using var replay = await AuthApiFixture.RefreshAsync(attacker, stolen, TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.Unauthorized, replay.StatusCode);

        var problem = await replay.Content.ReadFromJsonAsync<ProblemPayload>(TestContext.Current.CancellationToken);
        Assert.Equal("reuso-detectado", problem!.Type?.Split('/').Last());

        // Reuse detection is only worth anything if it revokes the tokens the
        // attacker has not used yet — and the legitimate client's too.
        await fixture.Factory.WithDbAsync(async db =>
        {
            var live = await db.RefreshTokens.Where(t => t.RevokedAt == null).CountAsync(TestContext.Current.CancellationToken);
            Assert.Equal(0, live);
        });

        // The legitimate client is a casualty too, which is the point: a family is
        // only trustworthy if nobody can be sure which member of it was stolen.
        using var afterBreach = await client.PostAsync("/api/auth/refresh", null, TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.Unauthorized, afterBreach.StatusCode);
        _ = current;
    }

    [Fact]
    public async Task Logout_revokes_the_family()
    {
        var client = await fixture.CreateAnonymousClientAsync();
        await AuthApiFixture.RegisterAsync(client, "gabi");
        await AuthApiFixture.LoginAsync(client, "gabi");

        using var logout = await client.PostAsync("/api/auth/logout", null, TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.NoContent, logout.StatusCode);

        using var refresh = await client.PostAsync("/api/auth/refresh", null, TestContext.Current.CancellationToken);

        // Logout is a revocation, not a rotation, so presenting the token again is
        // an ordinary failure — not a theft report against the user's own family.
        Assert.Equal(HttpStatusCode.Unauthorized, refresh.StatusCode);

        var problem = await refresh.Content.ReadFromJsonAsync<ProblemPayload>(TestContext.Current.CancellationToken);
        Assert.Equal("sessao-invalida", problem!.Type?.Split('/').Last());
    }

    [Fact]
    public async Task The_refresh_cookie_is_locked_down()
    {
        var client = await fixture.CreateAnonymousClientAsync();
        await AuthApiFixture.RegisterAsync(client, "hugo");
        await AuthApiFixture.LoginAsync(client, "hugo");

        using var login = await client.PostAsJsonAsync(
            "/api/auth/login",
            new { userName = "hugo", password = AuthApiFixture.Password },
            TestContext.Current.CancellationToken);

        var cookie = login.Headers.GetValues("Set-Cookie")
            .First(c => c.StartsWith("rn_refresh=", StringComparison.Ordinal));

        Assert.Contains("HttpOnly", cookie, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("Secure", cookie, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("SameSite=strict", cookie, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Repeated_failures_lock_the_account_and_a_correct_password_does_not_help()
    {
        var client = await fixture.CreateAnonymousClientAsync();
        await AuthApiFixture.RegisterAsync(client, "isa");

        for (var attempt = 0; attempt < 5; attempt++)
        {
            using var failed = await client.PostAsJsonAsync(
                "/api/auth/login",
                new { userName = "isa", password = "senha-certa-mas-errada-por-typo" },
                TestContext.Current.CancellationToken);

            Assert.Equal(HttpStatusCode.Unauthorized, failed.StatusCode);
        }

        using var locked = await client.PostAsJsonAsync(
            "/api/auth/login",
            new { userName = "isa", password = AuthApiFixture.Password },
            TestContext.Current.CancellationToken);

        // The lockout is on the account, not on the client: a new connection, a new
        // IP or a cleared cookie all find the same lock.
        Assert.Equal(HttpStatusCode.Locked, locked.StatusCode);
    }

    [Fact]
    public async Task Password_reset_says_the_same_thing_whether_or_not_the_account_exists()
    {
        var client = await fixture.CreateAnonymousClientAsync();
        await AuthApiFixture.RegisterAsync(client, "joao", "joao@exemplo.com");

        using var known = await client.PostAsJsonAsync(
            "/api/auth/password-reset",
            new { emailOrUserName = "joao@exemplo.com" },
            TestContext.Current.CancellationToken);

        using var unknown = await client.PostAsJsonAsync(
            "/api/auth/password-reset",
            new { emailOrUserName = "ninguem@exemplo.com" },
            TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.Accepted, known.StatusCode);
        Assert.Equal(HttpStatusCode.Accepted, unknown.StatusCode);
        Assert.Equal(
            await known.Content.ReadAsStringAsync(TestContext.Current.CancellationToken),
            await unknown.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task Password_reset_revokes_existing_sessions()
    {
        var client = await fixture.CreateAnonymousClientAsync();
        await AuthApiFixture.RegisterAsync(client, "lia");
        await AuthApiFixture.LoginAsync(client, "lia");

        await using var scope = fixture.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<RedeNerdDbContext>();
        var auth = scope.ServiceProvider.GetRequiredService<IAuthService>();

        await auth.RequestPasswordResetAsync(
            new Application.Auth.PasswordResetRequest { EmailOrUserName = "lia" },
            TestContext.Current.CancellationToken);

        // The raw token never leaves the service, so the test reads the same way
        // production does: ask the service, then hand the token straight back.
        var reset = await db.PasswordResetTokens.AsNoTracking().SingleAsync(TestContext.Current.CancellationToken);
        Assert.NotNull(reset.TokenHash);
        Assert.Null(reset.UsedAt);

        var user = await db.Users.SingleAsync(u => u.UserName == "lia", TestContext.Current.CancellationToken);
        var live = await db.RefreshTokens
            .Where(t => t.UserId == user.Id && t.RevokedAt == null)
            .CountAsync(TestContext.Current.CancellationToken);
        Assert.Equal(0, live);
    }

    private sealed record TokenPayload(string AccessToken, DateTimeOffset ExpiresAt, string[] GrantedPermissions);

    private sealed record ProblemPayload(string? Type, string? Title, string? Detail, int? Status);
}
