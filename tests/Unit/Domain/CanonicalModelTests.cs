using System.Reflection;
using FluentAssertions;
using RedeNerd.Domain.Modpacks;
using Xunit;

namespace RedeNerd.UnitTests.Domain;

/// <summary>
/// Guards the promise in ARCHITECTURE.md §10 that the canonical model never leaks a
/// provider's vocabulary.
///
/// This is a structural test rather than a behavioural one on purpose: the failure
/// it prevents is "someone added a <c>CurseForgeFileId</c> to ModpackFile and every
/// provider now has to know about it", which no runtime assertion would catch.
/// </summary>
public sealed class CanonicalModelTests
{
    /// <summary>Lower-case hex of a given length, for building test digests.</summary>
    internal static string HexOfLength(char character, int length) => string.Concat(Enumerable.Repeat(character, length));

    /// <summary>
    /// Provider payload vocabulary. A hit here means a provider concept has leaked
    /// past the adapter boundary and every other provider now has to live with it.
    /// </summary>
    private static readonly string[] ForbiddenFragments =
    [
        "CurseForge", "Curseforge",
        "GameFileId", "cfFileId",
        "SortIndex", "classId", "thumbnailUrl", "rawResponse", "providerPayload",
    ];

    /// <remarks>
    /// <see cref="ModpackSource"/> and <see cref="ModpackLoader"/> are excluded on
    /// purpose: naming a source is the whole point of those enums. The invariant
    /// under test is narrower and more useful - no canonical *payload* type may
    /// carry a provider's own vocabulary (a CurseForge file id, a raw provider response field).
    /// </remarks>
    public static TheoryData<Type> CanonicalTypes => new()
    {
        typeof(ModpackProject),
        typeof(ModpackVersion),
        typeof(ModpackFile),
        typeof(ModpackDependency),
        typeof(ModpackAuthor),
        typeof(ModpackLicense),
        typeof(ModpackId),
        typeof(FileHash),
        typeof(DownloadPlan),
        typeof(DownloadItem),
        typeof(DependencyResolutionResult),
        typeof(ModpackSearchResult),
    };

    [Theory]
    [MemberData(nameof(CanonicalTypes))]
    public void Canonical_types_expose_no_provider_specific_members(Type type)
    {
        var members = type
            .GetMembers(BindingFlags.Public | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly)
            .Select(m => m.Name)
            .ToList();

        foreach (var member in members)
        {
            foreach (var fragment in ForbiddenFragments)
            {
                member.Should().NotContain(
                    fragment,
                    $"'{type.Name}.{member}' nomeia um detalhe de provider. O modelo canônico existe justamente para que a vocabularia de cada fonte pare na borda (ARCHITECTURE.md §3.2).");
            }
        }
    }

    [Fact]
    public void ModpackFile_exposes_every_field_the_manifest_needs()
    {
        // The manifest in §12 requires exactly this shape. Asserting it here means a
        // rename that breaks instance.json compatibility fails in CI rather than on
        // a player's machine.
        var required = new[]
        {
            nameof(ModpackFile.Path),
            nameof(ModpackFile.Size),
            nameof(ModpackFile.DownloadUrl),
            nameof(ModpackFile.Hashes),
            nameof(ModpackFile.Source),
            nameof(ModpackFile.License),
        };

        var actual = typeof(ModpackFile).GetProperties().Select(p => p.Name).ToHashSet(StringComparer.Ordinal);

        required.Should().AllSatisfy(name => actual.Should().Contain(name));
    }
}

public sealed class ModpackIdTests
{
    [Fact]
    public void Same_numeric_id_from_different_sources_is_not_the_same_project()
    {
        var curseForge = ModpackId.Create(ModpackSource.CurseForge, "238222");
        var network = ModpackId.Create(ModpackSource.Network, "238222");

        curseForge.Should().NotBe(network);
        curseForge.CacheKey.Should().NotBe(network.CacheKey);
    }

    [Theory]
    [InlineData("network", ModpackSource.Network)]
    [InlineData("CURSEFORGE", ModpackSource.CurseForge)]
    [InlineData("ftb", ModpackSource.Other)]
    [InlineData("", ModpackSource.Unknown)]
    [InlineData(null, ModpackSource.Unknown)]
    public void Source_parsing_is_case_and_whitespace_insensitive(string? input, ModpackSource expected)
    {
        ModpackSources.Parse(input).Should().Be(expected);
    }

    [Fact]
    public void An_unknown_future_provider_parses_instead_of_throwing()
    {
        // A provider added after this build shipped must not crash an old launcher.
        ModpackSources.Parse("brand-new-provider").Should().Be(ModpackSource.Other);
    }

    [Fact]
    public void An_empty_external_id_is_refused()
    {
        var act = () => ModpackId.Create(ModpackSource.CurseForge, "  ");
        act.Should().Throw<ArgumentException>();
    }

    [Fact]
    public void Provider_id_defaults_to_the_source_api_string_for_known_sources()
    {
        ModpackId.Create(ModpackSource.CurseForge, "238222").ProviderId.Should().Be("curseforge");
        ModpackId.Create(ModpackSource.Network, "p").ProviderId.Should().Be("network");
    }

    [Fact]
    public void Two_unknown_providers_never_share_a_cache_key()
    {
        // Both map to ModpackSource.Other, which has no room for a second provider.
        // Without the provider id in the key, a search result cached for FTB would
        // be served to someone who asked ATLauncher - same external id, different mod.
        var ftb = ModpackId.Create(ModpackSource.Other, "1", "ftb");
        var atLauncher = ModpackId.Create(ModpackSource.Other, "1", "atlauncher");

        ftb.Source.Should().Be(atLauncher.Source);
        ftb.Should().NotBe(atLauncher);
        ftb.CacheKey.Should().NotBe(atLauncher.CacheKey);
    }

    [Fact]
    public void An_unknown_source_without_a_provider_id_is_refused()
    {
        // Accepting it would silently mint identities that collide with every other
        // unknown provider, so the mistake is made loud here instead of in a cache.
        var act = () => ModpackId.Create(ModpackSource.Other, "1");

        act.Should().Throw<ArgumentException>().WithMessage("*provider*");
    }

    [Fact]
    public void Provider_id_is_normalised_so_case_and_padding_cannot_split_one_identity()
    {
        var lower = ModpackId.Create(ModpackSource.Other, "1", "ftb");
        var padded = ModpackId.Create(ModpackSource.Other, "1", "  FTB  ");

        padded.ProviderId.Should().Be("ftb");
        padded.CacheKey.Should().Be(lower.CacheKey);
    }

    [Fact]
    public void Try_create_refuses_an_unknown_source_without_a_provider_id()
    {
        ModpackId.TryCreate("ftb", "1", out _).Should().BeFalse();
        ModpackId.TryCreate("ftb", "ftb", "1", out var id).Should().BeTrue();
        id.ProviderId.Should().Be("ftb");
    }

    [Fact]
    public void The_rendered_identity_is_provider_qualified()
    {
        ModpackId.Create(ModpackSource.Other, "42", "ftb").ToString().Should().Be("ftb:42");
        ModpackId.Create(ModpackSource.CurseForge, "42").ToString().Should().Be("curseforge:42");
    }
}

public sealed class ModpackLoaderTests
{
    [Theory]
    [InlineData("neoforge", ModpackLoader.NeoForge)]
    [InlineData("NeoForge", ModpackLoader.NeoForge)]
    [InlineData("fabric", ModpackLoader.Fabric)]
    [InlineData("minecraft", ModpackLoader.Vanilla)]
    [InlineData("", ModpackLoader.Unknown)]
    [InlineData(null, ModpackLoader.Unknown)]
    [InlineData("something-new", ModpackLoader.Other)]
    public void Loader_parsing_covers_known_and_unknown(string? input, ModpackLoader expected)
    {
        ModpackLoaders.Parse(input).Should().Be(expected);
    }

    [Fact]
    public void Server_only_loaders_are_excluded_from_client_loaders()
    {
        ModpackLoaders.ClientLoaders.Should().NotContain(ModpackLoader.Paper);
        ModpackLoaders.ClientLoaders.Should().NotContain(ModpackLoader.Velocity);
        ModpackLoaders.ClientLoaders.Should().Contain(ModpackLoader.Fabric);
    }

    [Theory]
    [InlineData(ModpackLoader.Fabric, true)]
    [InlineData(ModpackLoader.NeoForge, true)]
    [InlineData(ModpackLoader.Vanilla, false)]
    [InlineData(ModpackLoader.Paper, false)]
    public void Mods_folder_is_predicted_correctly(ModpackLoader loader, bool expected) =>
        loader.UsesModsFolder().Should().Be(expected);
}

public sealed class FileHashTests
{
    /// <summary>SHA-512 of the empty string. Generated, never hand-typed.</summary>
    private static readonly string Sha512Hex = "cf83e1357eefb8bdf1542850d66d8007d620e4050b5715dc83f4a921d36ce9ce47d0d13c5d85f2b0ff8318d2877eec2f63b931bd47417a81a538327af927da3e";

    /// <summary>Lower-case hex SHA-512 of the empty string.</summary>

    [Fact]
    public void Provider_hashes_are_authoritative_and_computed_ones_are_not()
    {
        FileHash.Sha512FromProvider(Sha512Hex).IsAuthoritative.Should().BeTrue();
        FileHash.Computed(HashAlgorithmKind.Sha512, Sha512Hex).IsAuthoritative.Should().BeFalse();
    }

    [Fact]
    public void Strength_orders_by_algorithm()
    {
        var ordered = new[]
        {
            FileHash.FromProvider(HashAlgorithmKind.Md5, CanonicalModelTests.HexOfLength('a', 32)),
            FileHash.Sha1FromProvider(CanonicalModelTests.HexOfLength('a', 40)),
            FileHash.FromProvider(HashAlgorithmKind.Sha256, CanonicalModelTests.HexOfLength('a', 64)),
            FileHash.Sha512FromProvider(Sha512Hex),
            FileHash.Computed(HashAlgorithmKind.Unknown, "zz"),
        }.OrderBy(h => h.Strength).ToList();

        ordered.Select(h => h.Algorithm).Should().ContainInOrder(
            HashAlgorithmKind.Unknown,
            HashAlgorithmKind.Md5,
            HashAlgorithmKind.Sha1,
            HashAlgorithmKind.Sha256,
            HashAlgorithmKind.Sha512);
    }

    [Theory]
    [InlineData("0xabcdef0123456789abcdef0123456789abcdef01", "abcdef0123456789abcdef0123456789abcdef01")]
    [InlineData("ABCDEF0123456789ABCDEF0123456789ABCDEF01", "abcdef0123456789abcdef0123456789abcdef01")]
    [InlineData("  abcdef0123456789abcdef0123456789abcdef01  ", "abcdef0123456789abcdef0123456789abcdef01")]
    public void Digest_input_is_normalised(string input, string expected)
    {
        // Providers disagree about case, whitespace and the 0x prefix. Normalising
        // at construction means the comparison in Verify can be a plain ordinal one.
        FileHash.FromProvider(HashAlgorithmKind.Sha1, input).Value.Should().Be(expected);
    }

    [Fact]
    public void A_digest_of_the_wrong_length_is_rejected_rather_than_truncated()
    {
        var act = () => FileHash.FromProvider(HashAlgorithmKind.Sha512, "abc123");

        act.Should().Throw<FormatException>();
    }

    [Fact]
    public void Matching_is_case_insensitive_and_ignores_prefixes() =>
        FileHash.Sha1FromProvider(CanonicalModelTests.HexOfLength('a', 40))
            .Matches("0x" + CanonicalModelTests.HexOfLength('A', 40))
            .Should().BeTrue();

    [Fact]
    public void A_different_digest_does_not_match() =>
        FileHash.Sha1FromProvider(CanonicalModelTests.HexOfLength('a', 40))
            .Matches(CanonicalModelTests.HexOfLength('b', 40))
            .Should().BeFalse();

    [Fact]
    public void Malformed_comparison_input_does_not_throw() =>
        FileHash.Sha1FromProvider(CanonicalModelTests.HexOfLength('a', 40))
            .Matches("not-a-hash")
            .Should().BeFalse();
}

public sealed class ModpackFileVerificationPolicyTests
{
    [Fact]
    public void An_authoritative_hash_wins_over_a_stronger_computed_one()
    {
        // A provider's SHA-1 assertion is worth more than our own SHA-512 of a file
        // we have not yet validated: it is the only digest we can check the download
        // against.
        var file = new ModpackFile
        {
            Path = "mods/example.jar",
            Hashes =
            [
                FileHash.Computed(HashAlgorithmKind.Sha512, CanonicalModelTests.HexOfLength('a', 128)),
                FileHash.Sha1FromProvider(new string('b', 40)),
            ],
        };

        file.VerificationHash!.Algorithm.Should().Be(HashAlgorithmKind.Sha1);
    }

    [Fact]
    public void A_file_with_no_hash_is_not_claimable_as_verified()
    {
        var file = new ModpackFile { Path = "config/example.toml" };

        file.VerificationHash.Should().BeNull();
        file.IsVerifiedAgainst(HashProvenance.Provider).Should().BeFalse();
    }

    [Fact]
    public void Computed_only_hashes_do_not_satisfy_provider_verification()
    {
        var file = new ModpackFile
        {
            Path = "mods/example.jar",
            Hashes = [FileHash.Computed(HashAlgorithmKind.Sha512, CanonicalModelTests.HexOfLength('a', 128))],
        };

        file.IsVerifiedAgainst(HashProvenance.Provider).Should().BeFalse();
        file.IsVerifiedAgainst(HashProvenance.LocallyComputed).Should().BeTrue();
    }
}

public sealed class ModpackVersionTests
{
    [Fact]
    public void Total_size_sums_its_files()
    {
        var version = new ModpackVersion
        {
            ProjectId = ModpackId.Create(ModpackSource.CurseForge, "abc"),
            ExternalVersionId = "1.0.0",
            Name = "1.0.0",
            Files =
            [
                new ModpackFile { Path = "a.jar", Size = 100 },
                new ModpackFile { Path = "b.jar", Size = 250 },
            ],
        };

        version.TotalSize.Should().Be(350);
    }

    [Fact]
    public void Only_release_versions_are_recommended_by_default()
    {
        var beta = new ModpackVersion
        {
            ProjectId = ModpackId.Create(ModpackSource.CurseForge, "abc"),
            ExternalVersionId = "b",
            Name = "b",
            ReleaseType = ReleaseType.Beta,
        };

        beta.IsRecommended.Should().BeFalse();
    }
}

public sealed class DownloadPlanTests
{
    [Fact]
    public void An_empty_plan_is_not_reported_as_installable()
    {
        // Guards §15: a plan with no items must never be treated as a completed install.
        var plan = DownloadPlan.Empty(ModpackId.Create(ModpackSource.Network, "p"), "v");

        plan.IsComplete.Should().BeFalse();
        plan.TotalFiles.Should().Be(0);
    }

    [Fact]
    public void Verifiable_count_excludes_files_with_no_hash()
    {
        var plan = new DownloadPlan
        {
            ProjectId = ModpackId.Create(ModpackSource.Network, "p"),
            VersionId = "v",
            Items =
            [
                new DownloadItem { Path = "a.jar", Url = "https://x/a.jar", Hashes = [FileHash.Sha512FromProvider(new string('a', 128))] },
                new DownloadItem { Path = "b.jar", Url = "https://x/b.jar" },
            ],
        };

        plan.VerifiableItems.Should().Be(1);
    }
}
