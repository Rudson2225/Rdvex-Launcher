using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Net.Mime;
using System.Text;
using RedeNerd.Api.Contracts;
using RedeNerd.Domain.Identity;
using Xunit;

namespace RedeNerd.IntegrationTests;

/// <summary>
/// Who may do what, asserted against the real authorization pipeline.
///
/// The grant table is written out here by hand rather than read back from
/// <see cref="Permissions"/>. A test that asks the code what it does and compares it
/// to the code proves nothing; this file is the specification, and a permission that
/// quietly appears for a role — or quietly disappears — fails the build.
/// </summary>
[Collection(ApiTestGroup.Name)]
public sealed class AuthorizationTests(AuthApiFixture fixture) : IAsyncLifetime
{
    public async ValueTask InitializeAsync() => await fixture.ResetAsync();

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    /// <summary>
    /// The agreed matrix. Anything not in this table is not granted.
    ///
    /// Read it as a job description per role: a Developer publishes modpacks and
    /// maintains providers, a Support agent reads the accounts they are asked about,
    /// a Viewer only browses, and nobody but a SuperAdmin rewrites settings.
    /// </summary>
    private static readonly IReadOnlyDictionary<RoleName, string[]> Expected = new Dictionary<RoleName, string[]>
    {
        [RoleName.SuperAdmin] =
        [
            Permissions.ServersRead, Permissions.ServersWrite,
            Permissions.ModpacksRead, Permissions.ModpacksWrite,
            Permissions.ProvidersRead, Permissions.ProvidersWrite,
            Permissions.UsersRead, Permissions.UsersWrite,
            Permissions.NewsWrite,
            Permissions.CommunityLinksRead, Permissions.CommunityLinksWrite,
            Permissions.AuditRead,
            Permissions.SettingsWrite,
        ],
        [RoleName.Admin] =
        [
            Permissions.ServersRead, Permissions.ServersWrite,
            Permissions.ModpacksRead, Permissions.ModpacksWrite,
            Permissions.ProvidersRead,
            Permissions.UsersRead,
            Permissions.NewsWrite,
            Permissions.CommunityLinksRead, Permissions.CommunityLinksWrite,
            Permissions.AuditRead,
        ],
        [RoleName.Moderator] =
        [
            Permissions.ServersRead, Permissions.ServersWrite,
            Permissions.NewsWrite,
            Permissions.CommunityLinksRead,
            Permissions.UsersRead,
        ],
        [RoleName.Developer] =
        [
            Permissions.ModpacksRead, Permissions.ModpacksWrite,
            Permissions.ProvidersRead, Permissions.ProvidersWrite,
            Permissions.ServersRead,
            Permissions.AuditRead,
        ],
        [RoleName.Support] =
        [
            Permissions.ServersRead,
            Permissions.UsersRead,
            Permissions.CommunityLinksRead,
        ],
        [RoleName.Viewer] =
        [
            Permissions.ServersRead,
            Permissions.ModpacksRead,
            Permissions.CommunityLinksRead,
        ],
    };

    [Fact]
    public void Every_role_grants_exactly_what_its_job_description_says()
    {
        foreach (var (role, expected) in Expected)
        {
            var actual = Permissions.ForRole(role);

            var missing = expected.Except(actual, StringComparer.Ordinal).OrderBy(p => p, StringComparer.Ordinal).ToArray();
            var extra = actual.Except(expected, StringComparer.Ordinal).OrderBy(p => p, StringComparer.Ordinal).ToArray();

            Assert.True(missing.Length == 0 && extra.Length == 0,
                $"{role}: faltando [{string.Join(", ", missing)}] e a mais [{string.Join(", ", extra)}]");
        }
    }

    [Fact]
    public void The_matrix_covers_every_role_and_every_permission()
    {
        // A role nobody described is a role whose powers were never argued about.
        Assert.Equal(Enum.GetValues<RoleName>().OrderBy(r => r), Expected.Keys.OrderBy(r => r));

        var covered = Expected.Values.SelectMany(p => p).Distinct(StringComparer.Ordinal).OrderBy(p => p, StringComparer.Ordinal);
        Assert.Equal(Permissions.All.OrderBy(p => p, StringComparer.Ordinal), covered);

        // And no duplicates inside a role: a repeated grant is a sign the table was
        // edited by appending rather than by deciding.
        foreach (var (role, grants) in Expected)
        {
            Assert.Equal(grants.Length, grants.Distinct(StringComparer.Ordinal).Count());
        }
    }

    [Fact]
    public void Only_a_superadmin_can_rewrite_the_settings()
    {
        // Brand, providers and the whole site configuration live behind one
        // permission. Handing it to an Admin would let a compromised Admin take the
        // site over; leaving it out of every other role is the point of the rule.
        foreach (var role in Enum.GetValues<RoleName>().Where(r => r != RoleName.SuperAdmin))
        {
            Assert.DoesNotContain(Permissions.SettingsWrite, Permissions.ForRole(role));
        }

        Assert.Contains(Permissions.SettingsWrite, Permissions.ForRole(RoleName.SuperAdmin));
    }

    [Fact]
    public void Nobody_below_superadmin_can_change_who_holds_authority()
    {
        // users.write is the permission that promotes accounts. If a Moderator or a
        // Developer could grant it to themselves, every other row in this table would
        // be a suggestion.
        foreach (var role in Enum.GetValues<RoleName>().Where(r => r != RoleName.SuperAdmin))
        {
            Assert.DoesNotContain(Permissions.UsersWrite, Permissions.ForRole(role));
        }
    }

    [Fact]
    public async Task A_token_states_the_role_and_never_the_permissions()
    {
        var client = await fixture.CreateSignedInClientAsync("bruno", RoleName.Moderator);

        var token = client.DefaultRequestHeaders.Authorization!.Parameter!;
        var payload = DecodeJwtPayload(token);

        Assert.Equal("Moderator", payload.GetProperty("role").GetString());

        // If the token listed permissions, a client could edit its own token to
        // claim an authority the server never granted. The role is a name, not a
        // grant; the grant stays on the server.
        Assert.False(payload.TryGetProperty("permissions", out _));
        Assert.False(payload.TryGetProperty("permission", out _));
        Assert.False(payload.TryGetProperty("scopes", out _));
    }

    [Theory]
    [InlineData(RoleName.Support, HttpStatusCode.OK)]
    [InlineData(RoleName.Viewer, HttpStatusCode.Forbidden)]
    [InlineData(RoleName.Developer, HttpStatusCode.Forbidden)]
    public async Task Reading_an_account_follows_users_read(RoleName role, HttpStatusCode expected)
    {
        var client = await fixture.CreateSignedInClientAsync("carla", role);
        var id = await SelfIdAsync(client);

        using var response = await client.GetAsync($"/api/admin/users/{id}", TestContext.Current.CancellationToken);

        Assert.Equal(expected, response.StatusCode);
    }

    [Theory]
    [InlineData(RoleName.Admin, HttpStatusCode.Forbidden)]
    [InlineData(RoleName.Moderator, HttpStatusCode.Forbidden)]
    [InlineData(RoleName.Support, HttpStatusCode.Forbidden)]
    [InlineData(RoleName.SuperAdmin, HttpStatusCode.OK)]
    public async Task Changing_an_account_follows_users_write(RoleName role, HttpStatusCode expected)
    {
        var client = await fixture.CreateSignedInClientAsync("dani", role);
        var id = await SelfIdAsync(client);

        using var request = new HttpRequestMessage(HttpMethod.Patch, $"/api/admin/users/{id}")
        {
            Content = JsonContent.Create(new { displayName = $"renomeado por {role}" }),
        };

        using var response = await client.SendAsync(request, TestContext.Current.CancellationToken);

        Assert.Equal(expected, response.StatusCode);
    }

    [Theory]
    [InlineData(RoleName.Developer, HttpStatusCode.OK)]
    [InlineData(RoleName.Support, HttpStatusCode.Forbidden)]
    [InlineData(RoleName.Viewer, HttpStatusCode.Forbidden)]
    public async Task Reading_the_audit_trail_follows_audit_read(RoleName role, HttpStatusCode expected)
    {
        var client = await fixture.CreateSignedInClientAsync("edu", role);

        using var response = await client.GetAsync("/api/admin/audit", TestContext.Current.CancellationToken);

        Assert.Equal(expected, response.StatusCode);
    }

    [Fact]
    public async Task No_token_at_all_is_refused_even_where_a_role_would_be_allowed()
    {
        var anonymous = await fixture.CreateAnonymousClientAsync();
        var id = await SelfIdAsync(await fixture.CreateSignedInClientAsync("fabi", RoleName.SuperAdmin));

        using var read = await anonymous.GetAsync($"/api/admin/users/{id}", TestContext.Current.CancellationToken);
        using var audit = await anonymous.GetAsync("/api/admin/audit", TestContext.Current.CancellationToken);

        // 401, not 403: the server must not tell an anonymous caller whether the
        // thing it asked for exists or who would be allowed to see it.
        Assert.Equal(HttpStatusCode.Unauthorized, read.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, audit.StatusCode);
    }

    [Fact]
    public async Task A_player_is_stopped_by_both_gates()
    {
        var player = await fixture.CreateSignedInClientAsync("gabi");

        // The admin surface is behind the coarse Staff door: a player never gets far
        // enough for the per-permission policy to be consulted.
        using var admin = await player.GetAsync("/api/admin/audit", TestContext.Current.CancellationToken);

        // The user list lives on the player-reachable surface, so the fine-grained
        // policy is what refuses it. Same answer, different reason — which is the
        // point of having both: a new endpoint has to pick a gate, and picking
        // neither is what would let it leak.
        using var list = await player.GetAsync("/api/users", TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.Forbidden, admin.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, list.StatusCode);
    }

    [Fact]
    public async Task A_player_can_still_read_and_change_their_own_profile()
    {
        var player = await fixture.CreateSignedInClientAsync("heloisa");

        using var me = await player.GetAsync("/api/users/me", TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.OK, me.StatusCode);

        using var update = await player.PutAsJsonAsync(
            "/api/users/me",
            new { displayName = "Heloisa dos Santos" },
            TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.OK, update.StatusCode);

        var profile = await update.Content.ReadFromJsonAsync<UserResponse>(TestContext.Current.CancellationToken);
        Assert.Equal("Heloisa dos Santos", profile!.DisplayName);
    }

    [Fact]
    public async Task A_player_cannot_read_another_accounts_profile()
    {
        var one = await fixture.CreateSignedInClientAsync("ines");
        var two = await fixture.CreateSignedInClientAsync("joao");
        var otherId = await SelfIdAsync(two);

        using var response = await one.GetAsync($"/api/users/{otherId}", TestContext.Current.CancellationToken);

        // Reading a person requires users.read. A player reading their own profile is
        // the /me case above; the by-id route is the staff route.
        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    private static async Task<Guid> SelfIdAsync(HttpClient client)
    {
        using var response = await client.GetAsync("/api/users/me", TestContext.Current.CancellationToken);
        response.EnsureSuccessStatusCode();

        var me = await response.Content.ReadFromJsonAsync<UserResponse>(TestContext.Current.CancellationToken);

        return me?.Id ?? throw new InvalidOperationException("A resposta de /users/me não trouxe o id.");
    }

    private static System.Text.Json.JsonElement DecodeJwtPayload(string token)
    {
        var payload = token.Split('.')[1].Replace('-', '+').Replace('_', '/');
        var padded = payload.PadRight(payload.Length + ((4 - (payload.Length % 4)) % 4), '=');

        using var document = System.Text.Json.JsonDocument.Parse(Encoding.UTF8.GetString(Convert.FromBase64String(padded)));

        return document.RootElement.Clone();
    }
}
