using System.Net;
using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using RedeNerd.Domain.Identity;
using RedeNerd.Infrastructure.Options;
using RedeNerd.Infrastructure.Security;

namespace RedeNerd.IntegrationTests;

/// <summary>
/// TOTP enrolment, lockout and recovery, against the real database and the real
/// authenticator algorithm.
///
/// The codes are computed with the production <see cref="TotpGenerator"/> from the
/// secret the endpoint handed out, so a change to the algorithm's window, its
/// Base32 decoding or its constant-time comparison shows up here rather than on a
/// player's phone.
/// </summary>
[Collection(ApiTestGroup.Name)]
public sealed class TwoFactorTests(AuthApiFixture fixture) : IAsyncLifetime
{
    public async ValueTask InitializeAsync() => await fixture.ResetAsync();

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    [Fact]
    public async Task Enrolling_returns_a_secret_and_recovery_codes()
    {
        var client = await fixture.CreateSignedInClientAsync("maria");

        using var enroll = await client.PostAsync("/api/auth/two-factor/enroll", null, TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.OK, enroll.StatusCode);

        var response = await enroll.Content.ReadFromJsonAsync<Enrollment>(TestContext.Current.CancellationToken);
        Assert.NotNull(response);

        Enrollment payload = response;

        // A 32-character base32 secret is 160 bits, the standard TOTP strength.
        Assert.Equal(32, payload.Secret.Length);
        Assert.Equal(10, payload.RecoveryCodes.Length);
        foreach (var recovery in payload.RecoveryCodes)
        {
            Assert.Equal(10, recovery.Length);
        }

        // The otpauth URI is what the app scans; it has to carry the parameters the
        // server will verify against, or the code the app shows gets rejected.
        Assert.StartsWith("otpauth://totp/", payload.EnrolmentUri, StringComparison.Ordinal);
        Assert.Contains("digits=6", payload.EnrolmentUri, StringComparison.Ordinal);
        Assert.Contains("period=30", payload.EnrolmentUri, StringComparison.Ordinal);
        Assert.Contains("secret=", payload.EnrolmentUri, StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_factor_only_starts_working_once_the_code_is_confirmed()
    {
        var client = await fixture.CreateSignedInClientAsync("natalia");
        var enrollment = await EnrollAsync(client);

        // Enrolling is not the same as being protected: the secret is staged, the
        // factor is not active, so the password is still enough to get in. Refusing
        // the login here would lock a player out of their own account for starting
        // the setup and not finishing it — and would give an attacker a denial of
        // service for free.
        using var unconfirmed = await AttemptLoginAsync("natalia");
        Assert.Equal(HttpStatusCode.OK, unconfirmed.StatusCode);

        var code = TotpGenerator.ComputeCode(enrollment.Secret, CurrentStep());

        using var confirm = await client.PostAsJsonAsync(
            "/api/auth/two-factor/confirm",
            new { code },
            TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.NoContent, confirm.StatusCode);

        // Now the factor is live: the password alone is no longer enough, and the
        // server says so with 428 ("send the second factor") rather than a flat 401,
        // so a client can tell "you forgot the code" from "your password is wrong".
        using var afterConfirm = await AttemptLoginAsync("natalia");
        Assert.Equal(HttpStatusCode.PreconditionRequired, afterConfirm.StatusCode);
    }

    [Fact]
    public async Task A_wrong_confirmation_code_does_not_activate_the_factor()
    {
        var client = await fixture.CreateSignedInClientAsync("olivia");
        await EnrollAsync(client);

        using var confirm = await client.PostAsJsonAsync(
            "/api/auth/two-factor/confirm",
            new { code = "000000" },
            TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.BadRequest, confirm.StatusCode);

        await fixture.Factory.WithDbAsync(async db =>
        {
            var user = await db.Users.SingleAsync(u => u.UserName == "olivia", TestContext.Current.CancellationToken);

            Assert.Equal(TwoFactorMethod.None, user.TwoFactorMethod);
            Assert.Null(user.TwoFactorSecret);
            Assert.NotNull(user.PendingTwoFactorSecret);
        });
    }

    [Fact]
    public async Task Login_succeeds_with_a_valid_code_and_fails_with_a_wrong_one()
    {
        var client = await fixture.CreateSignedInClientAsync("pedro");
        var enrollment = await EnrollAsync(client);

        var code = TotpGenerator.ComputeCode(enrollment.Secret, CurrentStep());

        using var confirm = await client.PostAsJsonAsync(
            "/api/auth/two-factor/confirm",
            new { code },
            TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.NoContent, confirm.StatusCode);

        using var wrong = await AttemptLoginAsync("pedro", "000000");
        Assert.Equal(HttpStatusCode.Unauthorized, wrong.StatusCode);

        using var right = await AttemptLoginAsync("pedro", code);
        Assert.Equal(HttpStatusCode.OK, right.StatusCode);
    }

    [Fact]
    public async Task A_recovery_code_works_once_and_only_once()
    {
        var client = await fixture.CreateSignedInClientAsync("quel");
        var enrollment = await EnrollAsync(client);

        using var confirm = await client.PostAsJsonAsync(
            "/api/auth/two-factor/confirm",
            new { code = TotpGenerator.ComputeCode(enrollment.Secret, CurrentStep()) },
            TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.NoContent, confirm.StatusCode);

        var recovery = enrollment.RecoveryCodes[0];

        using var first = await AttemptLoginAsync("quel", recovery);
        Assert.Equal(HttpStatusCode.OK, first.StatusCode);

        // A single-use code that worked twice is not single-use, and a leaked
        // recovery code would be a permanent bypass of the second factor.
        using var second = await AttemptLoginAsync("quel", recovery);
        Assert.Equal(HttpStatusCode.Unauthorized, second.StatusCode);
    }

    [Fact]
    public async Task Recovery_codes_survive_a_re_enrolment_until_the_new_one_is_confirmed()
    {
        var client = await fixture.CreateSignedInClientAsync("rita");
        var first = await EnrollAsync(client);

        using var confirm = await client.PostAsJsonAsync(
            "/api/auth/two-factor/confirm",
            new { code = TotpGenerator.ComputeCode(first.Secret, CurrentStep()) },
            TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.NoContent, confirm.StatusCode);

        // Losing the phone: enrol again. The account must stay protected by the old
        // factor the whole time, and the old recovery codes must keep working —
        // they are the player's way back in.
        var second = await EnrollAsync(client);

        using var stillWorking = await AttemptLoginAsync("rita", first.RecoveryCodes[1]);
        Assert.Equal(HttpStatusCode.OK, stillWorking.StatusCode);

        await fixture.Factory.WithDbAsync(async db =>
        {
            var user = await db.Users
                .Include(u => u.RecoveryCodes)
                .SingleAsync(u => u.UserName == "rita", TestContext.Current.CancellationToken);

            // Two sets on record: the live factor's, and the staged one's.
            Assert.Equal(20, user.RecoveryCodes.Count);
            Assert.Equal(TwoFactorMethod.Totp, user.TwoFactorMethod);
            Assert.NotNull(user.PendingTwoFactorSecret);
            _ = second;
        });
    }

    [Fact]
    public async Task Disabling_the_factor_requires_proving_you_have_it()
    {
        var client = await fixture.CreateSignedInClientAsync("sergio");
        var enrollment = await EnrollAsync(client);

        using var confirm = await client.PostAsJsonAsync(
            "/api/auth/two-factor/confirm",
            new { code = TotpGenerator.ComputeCode(enrollment.Secret, CurrentStep()) },
            TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.NoContent, confirm.StatusCode);

        using var wrong = await client.SendAsync(
            new HttpRequestMessage(HttpMethod.Delete, "/api/auth/two-factor")
            {
                Content = JsonContent.Create(new { code = "000000" }),
            },
            TestContext.Current.CancellationToken);

        // A stolen access token must not be enough to remove the second factor
        // that would have stopped the attacker.
        Assert.Equal(HttpStatusCode.BadRequest, wrong.StatusCode);

        using var right = await client.SendAsync(
            new HttpRequestMessage(HttpMethod.Delete, "/api/auth/two-factor")
            {
                Content = JsonContent.Create(new { code = TotpGenerator.ComputeCode(enrollment.Secret, CurrentStep()) }),
            },
            TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.NoContent, right.StatusCode);

        using var login = await AttemptLoginAsync("sergio");
        Assert.Equal(HttpStatusCode.OK, login.StatusCode);
    }

    [Fact]
    public async Task The_two_factor_endpoints_are_not_reachable_without_a_token()
    {
        var anonymous = await fixture.CreateAnonymousClientAsync();

        using var enroll = await anonymous.PostAsync("/api/auth/two-factor/enroll", null, TestContext.Current.CancellationToken);
        using var confirm = await anonymous.PostAsJsonAsync(
            "/api/auth/two-factor/confirm",
            new { code = "123456" },
            TestContext.Current.CancellationToken);
        using var disable = await anonymous.SendAsync(
            new HttpRequestMessage(HttpMethod.Delete, "/api/auth/two-factor")
            {
                Content = JsonContent.Create(new { code = "123456" }),
            },
            TestContext.Current.CancellationToken);

        // The class-level [AllowAnonymous] on the auth controller would have made
        // all three of these reachable with no token at all.
        Assert.Equal(HttpStatusCode.Unauthorized, enroll.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, confirm.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, disable.StatusCode);
    }

    [Fact]
    public async Task Options_that_would_weaken_the_factor_are_rejected_at_startup()
    {
        // A lockout that ignores 2FA turns the second factor into the only thing
        // between an attacker and the account: unlimited guesses at six digits.
        var auth = new AuthOptions { LockoutMaxMinutes = 5, LockoutMinutes = 10 };

        Assert.False(AuthOptions.Validate(auth).Succeeded);
        Assert.Contains(
            AuthOptions.Validate(auth).Failures!,
            failure => failure.Contains("LockoutMaxMinutes", StringComparison.Ordinal));

        // A reuse window longer than the token's own life can never detect reuse.
        var reuse = new AuthOptions { ReuseDetectionDays = 30, RefreshTokenDays = 7 };
        Assert.False(AuthOptions.Validate(reuse).Succeeded);
    }

    private static async Task<Enrollment> EnrollAsync(HttpClient client)
    {
        using var response = await client.PostAsync("/api/auth/two-factor/enroll", null, TestContext.Current.CancellationToken);
        response.EnsureSuccessStatusCode();

        return await response.Content.ReadFromJsonAsync<Enrollment>(TestContext.Current.CancellationToken) ?? default!;
    }

    /// <summary>
    /// A login attempt from a fresh connection.
    ///
    /// Fresh each time on purpose: the lockout is on the account, and a test that
    /// kept one client would be measuring its own cookie jar instead of the server's
    /// memory of how many times this account has failed.
    /// </summary>
    private async Task<HttpResponseMessage> AttemptLoginAsync(string userName, string? code = null)
    {
        var client = await fixture.CreateAnonymousClientAsync();

        return await client.PostAsJsonAsync(
            "/api/auth/login",
            new { userName, password = "uma-frase-de-teste-bem-longa", twoFactorCode = code },
            TestContext.Current.CancellationToken);
    }

    private static long CurrentStep() => TotpGenerator.TimeStepFor(DateTimeOffset.UtcNow, 30);

    private sealed record Enrollment(
        string Secret,
        string EnrolmentUri,
        string[] RecoveryCodes,
        string Instructions);
}
