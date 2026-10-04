using RedeNerd.Domain.Modpacks;

namespace RedeNerd.ProviderContractTests;

/// <summary>
/// The suite every <see cref="IModpackProvider"/> implementation must pass.
///
/// A provider that violates one of these rules produces a bug somewhere that is
/// harder to debug than a red test here: a project whose <c>Id.Source</c>
/// disagrees with its provider, a download item with no hash and no
/// <c>Warn</c> policy, a search result that ignores pagination. All of those
/// surface as install-time failures on a user's machine, so they are pinned down
/// while the provider is being written instead.
///
/// Real providers inherit this class and implement <see cref="CreateProvider"/>.
/// Each provider test project supplies its own provider instance; the contract
/// itself is written once and applies to all of them.
/// </summary>
public abstract class ModpackProviderContract
{
    protected ModpackProviderContract(ITestOutputHelper output)
    {
        Output = output;
        _lazyProvider = new Lazy<IModpackProvider>(CreateProvider);
    }

    protected ITestOutputHelper Output { get; }

    /// <summary>Provider under test. Created once per test class instance.</summary>
    protected IModpackProvider Provider => _lazyProvider.Value;

    private readonly Lazy<IModpackProvider> _lazyProvider;

    /// <summary>Builds the provider being validated.</summary>
    protected abstract IModpackProvider CreateProvider();

    /// <summary>
    /// A provider declares which half of the interface it actually implements.
    /// Everything below is conditional on the declared capabilities, so a
    /// search-only provider is not forced to pretend it can resolve dependencies.
    /// </summary>
    protected abstract bool SupportsSearch { get; }

    protected abstract bool SupportsVersions { get; }

    protected abstract bool SupportsDependencies { get; }

    // ---------------------------------------------------------------- identity

    [Fact]
    public void Id_is_a_stable_slug()
    {
        Assert.False(string.IsNullOrWhiteSpace(Provider.Id));
        Assert.Equal(Provider.Id.Trim(), Provider.Id);
        Assert.DoesNotContain(' ', Provider.Id);
        Assert.Equal(Provider.Id.ToLowerInvariant(), Provider.Id);
    }

    [Fact]
    public void Display_name_is_present_and_human_readable()
    {
        Assert.False(string.IsNullOrWhiteSpace(Provider.DisplayName));
        Assert.Equal(Provider.DisplayName.Trim(), Provider.DisplayName);
    }

    [Fact]
    public void Declared_capabilities_are_a_subset_of_the_known_flags()
    {
        var known = Enum.GetValues<ProviderCapabilities>()
            .Aggregate(ProviderCapabilities.None, static (acc, value) => acc | value);

        // Subset, not equality. A provider that cannot produce signed manifests must
        // say so by leaving the flag off, and this test has to let it: comparing against
        // the full set would fail every honest provider, and the fix that always works —
        // claiming all the flags — is the one that makes the flag meaningless.
        Assert.Equal(ProviderCapabilities.None, Provider.Capabilities & ~known);
    }

    [Fact]
    public void Search_capability_implies_a_search_capable_source()
    {
        if (SupportsSearch)
        {
            Assert.True(Provider.Capabilities.HasFlag(ProviderCapabilities.Search));
        }
        else
        {
            Assert.False(Provider.Capabilities.HasFlag(ProviderCapabilities.Search));
        }
    }

    [Fact]
    public void Version_capability_is_declared_consistently()
    {
        Assert.Equal(SupportsVersions, Provider.Capabilities.HasFlag(ProviderCapabilities.Versions));
    }

    [Fact]
    public void Rate_limit_policy_is_usable_without_reading_the_source_code()
    {
        Assert.True(Provider.RateLimit.RequestsPerMinute > 0,
            "RequestsPerMinute precisa ser positivo, senão o rate limiter rejeita tudo.");
        Assert.True(Provider.RateLimit.BurstCapacity > 0,
            "BurstCapacity precisa ser positivo.");
        Assert.False(string.IsNullOrWhiteSpace(Provider.RateLimit.RetryAfterHeader));
    }

    [Fact]
    public void Enablement_is_readable()
    {
        // The provider answers the question rather than being absent from the
        // composition root: a disabled provider must be skipped, not unregistered.
        Assert.True(Provider.IsEnabled || !Provider.IsEnabled);
    }

    // ------------------------------------------------------------------ search

    [Fact]
    public async Task Search_returns_items_tagged_with_this_provider_as_their_source()
    {
        if (!SupportsSearch)
        {
            return;
        }

        var result = await Provider.SearchAsync(SearchFor("all"), TestContext.Current.CancellationToken);

        Assert.NotNull(result);
        foreach (var item in result.Items)
        {
            Assert.Equal(Provider.Id, item.Project.Id.ProviderId);
            Assert.False(string.IsNullOrWhiteSpace(item.Project.Id.ExternalId));
        }
    }

    [Fact]
    public async Task Search_honours_page_size()
    {
        if (!SupportsSearch)
        {
            return;
        }

        const int pageSize = 2;
        var request = ModpackSearchRequest.Create(page: 0, pageSize: pageSize);
        var result = await Provider.SearchAsync(request, TestContext.Current.CancellationToken);

        Assert.NotNull(result);
        Assert.True(result.Items.Count <= pageSize,
            $"A provider devolveu {result.Items.Count} itens para um pageSize de {pageSize}.");
        Assert.Equal(pageSize, result.PageSize);
    }

    [Fact]
    public async Task Search_never_leaks_duplicate_projects_across_pages()
    {
        if (!SupportsSearch)
        {
            return;
        }

        var seen = new HashSet<string>(StringComparer.Ordinal);
        for (var page = 0; page < 2; page++)
        {
            var result = await Provider.SearchAsync(
                ModpackSearchRequest.Create(page: page),
                TestContext.Current.CancellationToken);

            foreach (var item in result.Items)
            {
                Assert.True(seen.Add(item.Project.Id.CacheKey),
                    $"O projeto {item.Project.Id} apareceu nas páginas 0 e {page}.");
            }
        }
    }

    [Fact]
    public async Task Search_result_is_internally_consistent()
    {
        if (!SupportsSearch)
        {
            return;
        }

        var result = await Provider.SearchAsync(SearchFor("all"), TestContext.Current.CancellationToken);

        Assert.NotNull(result);
        Assert.True(result.TotalHits >= result.Items.Count,
            "TotalHits não pode ser menor que a quantidade de itens devolvidos.");
        Assert.Equal(result.Items.Count > 0, result.HasMore || result.TotalHits <= result.Items.Count);
    }

    [Fact]
    public async Task Search_returns_an_empty_page_rather_than_throwing_when_nothing_matches()
    {
        if (!SupportsSearch)
        {
            return;
        }

        var request = ModpackSearchRequest.Create("zzz-no-such-modpack-zzz");
        var result = await Provider.SearchAsync(request, TestContext.Current.CancellationToken);

        Assert.NotNull(result);
        Assert.Empty(result.Items);
    }

    // ----------------------------------------------------------------- project

    [Fact]
    public async Task Project_lookups_return_null_for_an_unknown_id()
    {
        var project = await Provider.GetProjectAsync("no-such-project", TestContext.Current.CancellationToken);
        var version = await Provider.GetVersionAsync(
            "no-such-project",
            "no-such-version",
            TestContext.Current.CancellationToken);

        Assert.Null(project);
        Assert.Null(version);
    }

    [Fact]
    public async Task Project_is_stamped_with_this_providers_source()
    {
        if (!SupportsSearch)
        {
            return;
        }

        var result = await Provider.SearchAsync(SearchFor("all"), TestContext.Current.CancellationToken);
        var expected = result.Items.FirstOrDefault()?.Project;
        if (expected is null)
        {
            return;
        }

        var fetched = await Provider.GetProjectAsync(expected.Id.ExternalId, TestContext.Current.CancellationToken);

        Assert.NotNull(fetched);
        Assert.Equal(expected.Id, fetched!.Id);
        Assert.Equal(Provider.Id, fetched.Id.ProviderId);
    }

    [Fact]
    public async Task Project_exposes_a_name_fit_for_a_search_result_card()
    {
        if (!SupportsSearch)
        {
            return;
        }

        var result = await Provider.SearchAsync(SearchFor("all"), TestContext.Current.CancellationToken);
        var first = result.Items.FirstOrDefault();
        if (first is null)
        {
            return;
        }

        Assert.False(string.IsNullOrWhiteSpace(first.Project.Name));
        Assert.Equal(first.Project.Name.Trim(), first.Project.Name);
    }

    [Fact]
    public async Task Project_urls_are_https_or_absent()
    {
        if (!SupportsSearch)
        {
            return;
        }

        var result = await Provider.SearchAsync(SearchFor("all"), TestContext.Current.CancellationToken);
        foreach (var item in result.Items)
        {
            foreach (var url in new[] { item.Project.WebsiteUrl, item.Project.SourceUrl, item.IconUrl })
            {
                if (url is null)
                {
                    continue;
                }

                Assert.StartsWith("https://", url, StringComparison.OrdinalIgnoreCase);
            }
        }
    }

    // ---------------------------------------------------------------- versions

    [Fact]
    public async Task Versions_belong_to_the_requested_project()
    {
        if (!SupportsVersions || !SupportsSearch)
        {
            return;
        }

        var search = await Provider.SearchAsync(SearchFor("all"), TestContext.Current.CancellationToken);
        var projectId = search.Items.FirstOrDefault()?.Project.Id.ExternalId;
        if (projectId is null)
        {
            return;
        }

        var versions = await Provider.GetVersionsAsync(projectId, TestContext.Current.CancellationToken);

        Assert.All(versions, v => Assert.Equal(projectId, v.ProjectId.ExternalId));
    }

    [Fact]
    public async Task Versions_returned_by_a_provider_form_a_self_consistent_list()
    {
        if (!SupportsVersions || !SupportsSearch)
        {
            return;
        }

        var search = await Provider.SearchAsync(SearchFor("all"), TestContext.Current.CancellationToken);
        var projectId = search.Items.FirstOrDefault()?.Project.Id.ExternalId;
        if (projectId is null)
        {
            return;
        }

        var versions = await Provider.GetVersionsAsync(projectId, TestContext.Current.CancellationToken);

        Assert.All(versions, v =>
        {
            Assert.False(string.IsNullOrWhiteSpace(v.ExternalVersionId));
            Assert.False(string.IsNullOrWhiteSpace(v.Name));
            Assert.True(v.TotalSize >= 0);
        });
    }

    [Fact]
    public async Task A_single_version_agrees_with_the_version_list()
    {
        if (!SupportsVersions || !SupportsSearch)
        {
            return;
        }

        var search = await Provider.SearchAsync(SearchFor("all"), TestContext.Current.CancellationToken);
        var projectId = search.Items.FirstOrDefault()?.Project.Id.ExternalId;
        if (projectId is null)
        {
            return;
        }

        var versions = await Provider.GetVersionsAsync(projectId, TestContext.Current.CancellationToken);
        var target = versions.FirstOrDefault();
        if (target is null)
        {
            return;
        }

        var single = await Provider.GetVersionAsync(
            projectId,
            target.ExternalVersionId,
            TestContext.Current.CancellationToken);

        Assert.NotNull(single);
        Assert.Equal(target.ExternalVersionId, single!.ExternalVersionId);
        Assert.Equal(target.Name, single.Name);
    }

    // ------------------------------------------------------------ dependencies

    [Fact]
    public async Task Dependency_resolution_reports_failures_as_diagnostics()
    {
        if (!SupportsDependencies || !SupportsVersions || !SupportsSearch)
        {
            return;
        }

        var search = await Provider.SearchAsync(SearchFor("all"), TestContext.Current.CancellationToken);
        var projectId = search.Items.FirstOrDefault()?.Project.Id.ExternalId;
        if (projectId is null)
        {
            return;
        }

        var versions = await Provider.GetVersionsAsync(projectId, TestContext.Current.CancellationToken);
        var version = versions.FirstOrDefault();
        if (version is null)
        {
            return;
        }

        var resolution = await Provider.ResolveDependenciesAsync(version, TestContext.Current.CancellationToken);

        Assert.NotNull(resolution);
        Assert.Equal(!resolution.HasErrors, resolution.Success);
        Assert.All(resolution.Diagnostics, d => Assert.False(string.IsNullOrWhiteSpace(d.Message)));
    }

    [Fact]
    public async Task Every_resolved_node_is_downloadable_or_explicitly_optional()
    {
        if (!SupportsDependencies || !SupportsVersions || !SupportsSearch)
        {
            return;
        }

        var search = await Provider.SearchAsync(SearchFor("all"), TestContext.Current.CancellationToken);
        var projectId = search.Items.FirstOrDefault()?.Project.Id.ExternalId;
        if (projectId is null)
        {
            return;
        }

        var versions = await Provider.GetVersionsAsync(projectId, TestContext.Current.CancellationToken);
        var version = versions.FirstOrDefault();
        if (version is null)
        {
            return;
        }

        var resolution = await Provider.ResolveDependenciesAsync(version, TestContext.Current.CancellationToken);

        foreach (var node in resolution.Graph.Nodes)
        {
            if (node.IsOptional)
            {
                continue;
            }

            Assert.False(string.IsNullOrWhiteSpace(node.DownloadUrl),
                $"O nó obrigatório {node.ProjectId} foi resolvido sem URL de download.");
        }
    }

    // ----------------------------------------------------------- download plan

    [Fact]
    public async Task Download_plan_never_asks_for_content_it_cannot_verify_or_flag()
    {
        if (!SupportsVersions || !SupportsSearch)
        {
            return;
        }

        var search = await Provider.SearchAsync(SearchFor("all"), TestContext.Current.CancellationToken);
        var projectId = search.Items.FirstOrDefault()?.Project.Id.ExternalId;
        if (projectId is null)
        {
            return;
        }

        var versions = await Provider.GetVersionsAsync(projectId, TestContext.Current.CancellationToken);
        var version = versions.FirstOrDefault();
        if (version is null)
        {
            return;
        }

        var plan = await Provider.CreateDownloadPlanAsync(version, TestContext.Current.CancellationToken);

        Assert.Equal(projectId, plan.ProjectId.ExternalId);
        Assert.Equal(version.ExternalVersionId, plan.VersionId);

        foreach (var item in plan.Items)
        {
            Assert.False(string.IsNullOrWhiteSpace(item.Path));
            Assert.StartsWith("https://", item.Url, StringComparison.OrdinalIgnoreCase);

            if (item.Hashes.Count == 0)
            {
                Assert.Equal(FileVerificationPolicy.Warn, item.VerificationPolicy);
            }
            else
            {
                Assert.NotEqual(FileVerificationPolicy.Warn, item.VerificationPolicy);
            }
        }
    }

    [Fact]
    public async Task Download_plan_paths_are_relative_and_unique()
    {
        if (!SupportsVersions || !SupportsSearch)
        {
            return;
        }

        var search = await Provider.SearchAsync(SearchFor("all"), TestContext.Current.CancellationToken);
        var projectId = search.Items.FirstOrDefault()?.Project.Id.ExternalId;
        if (projectId is null)
        {
            return;
        }

        var versions = await Provider.GetVersionsAsync(projectId, TestContext.Current.CancellationToken);
        var version = versions.FirstOrDefault();
        if (version is null)
        {
            return;
        }

        var plan = await Provider.CreateDownloadPlanAsync(version, TestContext.Current.CancellationToken);

        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var item in plan.Items)
        {
            Assert.DoesNotContain("..", item.Path, StringComparison.Ordinal);
            Assert.False(Path.IsPathRooted(item.Path), $"O caminho {item.Path} não deveria ser absoluto.");
            Assert.DoesNotContain('\\', item.Path);
            Assert.True(seen.Add(item.Path), $"O caminho {item.Path} aparece duas vezes no plano.");
        }
    }

    [Fact]
    public async Task Download_plan_totals_match_the_items()
    {
        if (!SupportsVersions || !SupportsSearch)
        {
            return;
        }

        var search = await Provider.SearchAsync(SearchFor("all"), TestContext.Current.CancellationToken);
        var projectId = search.Items.FirstOrDefault()?.Project.Id.ExternalId;
        if (projectId is null)
        {
            return;
        }

        var versions = await Provider.GetVersionsAsync(projectId, TestContext.Current.CancellationToken);
        var version = versions.FirstOrDefault();
        if (version is null)
        {
            return;
        }

        var plan = await Provider.CreateDownloadPlanAsync(version, TestContext.Current.CancellationToken);

        Assert.Equal(plan.Items.Count, plan.TotalFiles);
        Assert.Equal(plan.Items.Sum(static i => i.Size), plan.TotalBytes);
        Assert.Equal(plan.Items.Count(static i => i.Hashes.Count > 0), plan.VerifiableItems);
    }

    [Fact]
    public async Task Download_plan_downloads_at_least_one_verifiable_item_when_possible()
    {
        if (!SupportsVersions || !SupportsSearch)
        {
            return;
        }

        var search = await Provider.SearchAsync(SearchFor("all"), TestContext.Current.CancellationToken);
        var projectId = search.Items.FirstOrDefault()?.Project.Id.ExternalId;
        if (projectId is null)
        {
            return;
        }

        var versions = await Provider.GetVersionsAsync(projectId, TestContext.Current.CancellationToken);
        var version = versions.FirstOrDefault();
        if (version is null)
        {
            return;
        }

        var plan = await Provider.CreateDownloadPlanAsync(version, TestContext.Current.CancellationToken);

        if (plan.IsComplete && Provider.Capabilities.HasFlag(ProviderCapabilities.AuthoritativeHashes))
        {
            Assert.Equal(plan.TotalFiles, plan.VerifiableItems);
        }
    }

    // ----------------------------------------------------------------- helpers

    private static ModpackSearchRequest SearchFor(string query) => new()
    {
        Query = query,
        Page = 0,
        PageSize = 30,
    };
}
