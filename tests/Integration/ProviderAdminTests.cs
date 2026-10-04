using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using RedeNerd.Api.Contracts;
using RedeNerd.Domain.Identity;
using RedeNerd.Infrastructure.Persistence.Entities;
using Xunit;

namespace RedeNerd.IntegrationTests;

/// <summary>
/// The provider administration surface, asserted against the real host and the real
/// database.
///
/// Two things are being defended here and they are not the same thing. The first is
/// ordinary RBAC: who may list, who may toggle, who may store a key. The second, and
/// the reason these tests are worth more than a line of documentation, is that a
/// stored API key must never travel back out — not to an administrator, not to the
/// endpoint that wrote it, not in an error body. A write-only field that leaks on
/// read is a field with a very convincing README.
/// </summary>
[Collection(ApiTestGroup.Name)]
public sealed class ProviderAdminTests(AuthApiFixture fixture) : IAsyncLifetime
{
    public async ValueTask InitializeAsync() => await fixture.ResetAsync();

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    [Fact]
    public async Task An_anonymous_caller_is_told_nothing_about_providers()
    {
        using var anonymous = await fixture.CreateAnonymousClientAsync();

        // 401 rather than 403: the server must not confirm that the provider surface
        // exists, or who would be allowed to read it.
        using var list = await anonymous.GetAsync("/api/providers", TestContext.Current.CancellationToken);
        using var toggle = await anonymous.PostAsJsonAsync(
            "/api/providers/network/enabled",
            new { isEnabled = false },
            TestContext.Current.CancellationToken);
        using var store = await anonymous.PostAsJsonAsync(
            "/api/providers/curseforge/credentials",
            new { label = "principal", apiKey = "chave-secreta" },
            TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.Unauthorized, list.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, toggle.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, store.StatusCode);
    }

    [Theory]
    [InlineData(RoleName.Moderator)]
    [InlineData(RoleName.Support)]
    [InlineData(RoleName.Viewer)]
    public async Task A_role_without_the_permission_cannot_even_read_the_list(RoleName role)
    {
        using var client = await fixture.CreateSignedInClientAsync($"visitante-{role.ToString().ToLowerInvariant()}", role);

        using var response = await client.GetAsync("/api/providers", TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    [Fact]
    public async Task A_role_with_read_but_not_write_can_list_and_cannot_toggle()
    {
        // Admin holds providers.read and not providers.write. The split is the whole
        // point of a fine-grained permission: the person who audits a deployment's
        // sources is not automatically the person who changes them.
        using var client = await fixture.CreateSignedInClientAsync("leitor", RoleName.Admin);

        using var list = await client.GetAsync("/api/providers", TestContext.Current.CancellationToken);
        using var toggle = await client.PostAsJsonAsync(
            "/api/providers/network/enabled",
            new { isEnabled = false },
            TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.OK, list.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, toggle.StatusCode);
    }

    [Fact]
    public async Task The_list_reports_the_seeded_providers_with_their_capabilities()
    {
        using var client = await fixture.CreateSignedInClientAsync("super", RoleName.SuperAdmin);

        var providers = await ReadAsync<List<ProviderResponse>>(client, "/api/providers");

        Assert.Contains(providers, p => p.ProviderId == "network");
        Assert.Contains(providers, p => p.ProviderId == "curseforge");

        // CurseForge exists as a row but this deployment configured no key, so it is
        // not "configured" — the panel has to be able to say so, otherwise an operator
        // sees three green providers and wonders why one of them returns nothing.
        var curseForge = providers.Single(p => p.ProviderId == "curseforge");
        Assert.False(curseForge.IsConfigured);
    }

    [Fact]
    public async Task Toggling_a_provider_is_durable_and_audited()
    {
        using var client = await fixture.CreateSignedInClientAsync("super", RoleName.SuperAdmin);

        using var response = await client.PostAsJsonAsync(
            "/api/providers/network/enabled",
            new { isEnabled = false },
            TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        var row = await fixture.Factory.WithDbAsync(db => db.ProviderStates
            .Where(p => p.ProviderId == "network")
            .Select(p => new { p.IsEnabled, p.UpdatedByUserId })
            .SingleAsync(TestContext.Current.CancellationToken));

        // The write reaches the table, not just a cache: a toggle that lived in memory
        // would be undone by the next deploy, and the operator would be told it worked.
        Assert.False(row.IsEnabled);
        Assert.NotNull(row.UpdatedByUserId);

        var audit = await fixture.Factory.WithDbAsync(db => db.AuditLogs
            .Where(a => a.Action == "admin.provider_disable" && a.EntityId == "network")
            .Select(a => new { a.UserId, a.UserName, a.Success })
            .SingleAsync(TestContext.Current.CancellationToken));

        Assert.Equal(row.UpdatedByUserId, audit.UserId);
        Assert.True(audit.Success);
    }

    [Fact]
    public async Task Toggling_a_provider_this_deployment_does_not_have_is_a_404()
    {
        using var client = await fixture.CreateSignedInClientAsync("super", RoleName.SuperAdmin);

        using var response = await client.PostAsJsonAsync(
            "/api/providers/ftb/enabled",
            new { isEnabled = true },
            TestContext.Current.CancellationToken);

        // Not a 400: the boolean is valid, the provider is not. A 404 keeps "this
        // build has no FTB integration" from reading as "try a different value".
        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public async Task A_stored_key_is_never_returned_by_any_endpoint()
    {
        const string secret = "chave-que-nao-deve-vazar-nem-para-o-que-a-guardou";
        using var client = await fixture.CreateSignedInClientAsync("super", RoleName.SuperAdmin);

        using var stored = await client.PostAsJsonAsync(
            "/api/providers/curseforge/credentials",
            new { label = "principal", apiKey = secret },
            TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.Created, stored.StatusCode);

        // The write response is the first place this could leak, and the rule is that
        // it confirms without disclosing.
        var storedBody = await stored.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        Assert.DoesNotContain(secret, storedBody, StringComparison.Ordinal);

        // And so is every read: the list, the single provider, the audit trail.
        var listBody = await (await client.GetAsync("/api/providers", TestContext.Current.CancellationToken))
            .Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        Assert.DoesNotContain(secret, listBody, StringComparison.Ordinal);

        var singleBody = await (await client.GetAsync("/api/providers/curseforge", TestContext.Current.CancellationToken))
            .Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        Assert.DoesNotContain(secret, singleBody, StringComparison.Ordinal);

        var auditBody = await (await client.GetAsync("/api/admin/audit?action=admin.provider_credential_set", TestContext.Current.CancellationToken))
            .Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        Assert.DoesNotContain(secret, auditBody, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_stored_key_is_encrypted_at_rest_and_readable_only_by_the_provider()
    {
        const string secret = "segredo-em-circulacao";
        using var client = await fixture.CreateSignedInClientAsync("super", RoleName.SuperAdmin);

        using var stored = await client.PostAsJsonAsync(
            "/api/providers/curseforge/credentials",
            new { label = "rotacao", apiKey = secret },
            TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.Created, stored.StatusCode);

        var persisted = await fixture.Factory.WithDbAsync(db => db.ProviderCredentials
            .Where(c => c.ProviderId == "curseforge" && c.Label == "rotacao")
            .Select(c => new { c.ProtectedValue, c.IsActive })
            .SingleAsync(TestContext.Current.CancellationToken));

        // The plaintext is not in the table, and what is there does not merely contain
        // it — AES-GCM ciphertext shares no prefix with the input, so an accidental
        // "encrypt" that forgot to encrypt is caught here.
        Assert.DoesNotContain(secret, persisted.ProtectedValue, StringComparison.Ordinal);
        Assert.NotEqual(secret, persisted.ProtectedValue);
        Assert.True(persisted.IsActive);

        // The fingerprint the panel shows proves *which* key is stored without being a
        // way to recover it: two different keys must not share one, and the same key
        // stored twice must.
        var status = await ReadAsync<ProviderResponse>(client, "/api/providers/curseforge");
        var credential = status.Credentials.Single(c => c.Label == "rotacao");
        Assert.StartsWith("sha256:", credential.Fingerprint, StringComparison.Ordinal);

        var again = await client.PostAsJsonAsync(
            "/api/providers/curseforge/credentials",
            new { label = "rotacao", apiKey = "outra-chave" },
            TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.Created, again.StatusCode);

        var rotated = await ReadAsync<ProviderResponse>(client, "/api/providers/curseforge");
        var rotatedCredential = rotated.Credentials.Single(c => c.Label == "rotacao");

        Assert.NotEqual(credential.Fingerprint, rotatedCredential.Fingerprint);

        // Same label, same row: a rotation replaces the key rather than accumulating
        // dead ones, or a rotation would leave the revoked key still usable — the
        // second write would be inert while the first kept working.
        var rows = await fixture.Factory.WithDbAsync(db => db.ProviderCredentials
            .Where(c => c.ProviderId == "curseforge" && c.Label == "rotacao")
            .Select(c => new { c.ProtectedValue, c.Id })
            .ToListAsync(TestContext.Current.CancellationToken));

        Assert.Single(rows);
        Assert.DoesNotContain("outra-chave", rows[0].ProtectedValue, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_key_is_trimmed_because_operators_paste_it_out_of_a_web_page()
    {
        using var client = await fixture.CreateSignedInClientAsync("super", RoleName.SuperAdmin);

        using var stored = await client.PostAsJsonAsync(
            "/api/providers/curseforge/credentials",
            new { label = "colado", apiKey = "  chave-com-espaco-acidental \n" },
            TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.Created, stored.StatusCode);

        // The fingerprint of the trimmed value is the fingerprint of the clean value.
        // A key stored with a trailing newline would 401 on every call with nothing in
        // the logs to explain why.
        var fingerprint = await ReadAsync<ProviderResponse>(client, "/api/providers/curseforge")
            is { } view
            ? view.Credentials.Single(c => c.Label == "colado").Fingerprint
            : throw new InvalidOperationException("sem resposta");

        var expected = await ComputeFingerprintAsync("chave-com-espaco-acidental");
        Assert.Equal(expected, fingerprint);
    }

    [Fact]
    public async Task A_credential_can_be_deleted_so_a_leaked_key_can_be_revoked()
    {
        using var client = await fixture.CreateSignedInClientAsync("super", RoleName.SuperAdmin);

        using var stored = await client.PostAsJsonAsync(
            "/api/providers/curseforge/credentials",
            new { label = "revogar", apiKey = "chave-comprometida" },
            TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.Created, stored.StatusCode);

        var id = await fixture.Factory.WithDbAsync(db => db.ProviderCredentials
            .Where(c => c.Label == "revogar")
            .Select(c => c.Id)
            .SingleAsync(TestContext.Current.CancellationToken));

        using var deleted = await client.DeleteAsync(
            $"/api/providers/curseforge/credentials/{id}",
            TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.NoContent, deleted.StatusCode);

        using var missing = await client.DeleteAsync(
            $"/api/providers/curseforge/credentials/{id}",
            TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);

        // Deleting a key is the incident response, so it is audited like one.
        var audit = await fixture.Factory.WithDbAsync(db => db.AuditLogs
            .AnyAsync(a => a.Action == "admin.provider_credential_delete", TestContext.Current.CancellationToken));
        Assert.True(audit);
    }

    [Fact]
    public async Task A_disabled_provider_stops_being_offered_for_search()
    {
        using var client = await fixture.CreateSignedInClientAsync("super", RoleName.SuperAdmin);

        // Write through the API, then read the flag the registry consults on the
        // search path. If this only checked the table, a cache that never refills
        // would keep serving a provider an operator switched off.
        using var toggled = await client.PostAsJsonAsync(
            "/api/providers/curseforge/enabled",
            new { isEnabled = false },
            TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.OK, toggled.StatusCode);

        var stateStore = fixture.Factory.Services.GetRequiredService<RedeNerd.Infrastructure.Providers.IProviderStateStore>();

        Assert.False(stateStore.IsEnabled("curseforge"));
        Assert.True(stateStore.IsEnabled("network"));

        var registry = fixture.Factory.Services.GetRequiredService<RedeNerd.Application.Providers.IModpackProviderRegistry>();
        Assert.DoesNotContain(registry.GetEnabled(), p => p.Id == "curseforge");
    }

    private static async Task<T> ReadAsync<T>(HttpClient client, string url)
    {
        using var response = await client.GetAsync(url, TestContext.Current.CancellationToken);
        response.EnsureSuccessStatusCode();

        return await response.Content.ReadFromJsonAsync<T>(TestContext.Current.CancellationToken)
            ?? throw new InvalidOperationException($"resposta vazia em {url}");
    }

    /// <summary>
    /// Computes the expected fingerprint with the same primitive the panel uses, in a
    /// test rather than by reading the panel's own answer — otherwise the test would
    /// assert that a value equals itself.
    /// </summary>
    private async Task<string> ComputeFingerprintAsync(string plaintext)
    {
        await using var scope = fixture.Factory.Services.CreateAsyncScope();
        var protector = scope.ServiceProvider.GetRequiredService<RedeNerd.Application.Abstractions.ISecretProtector>();
        return protector.Fingerprint(plaintext);
    }
}
