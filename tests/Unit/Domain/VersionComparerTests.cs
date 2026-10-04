using FluentAssertions;
using RedeNerd.Domain.Modpacks;
using Xunit;

namespace RedeNerd.UnitTests.Domain;

/// <summary>
/// Tests for <see cref="VersionComparer"/> numeric-aware version ordering.
///
/// Guards the promise that version strings like "1.10.2" compare numerically,
/// not lexicographically.
/// </summary>
public sealed class VersionComparerTests
{
    [Theory]
    [InlineData("1.0.0", "1.0.0", 0)]
    [InlineData("1.0.0", "1.0.1", -1)]
    [InlineData("1.0.1", "1.0.0", 1)]
    [InlineData("1.10.2", "1.9.4", 1)]
    [InlineData("1.9.4", "1.10.2", -1)]
    [InlineData("2.0.0", "1.99.99", 1)]
    [InlineData("1.0.0-alpha", "1.0.0-beta", -1)]
    [InlineData("1.0.0-alpha", "1.0.0", -1)]
    public void Compare_orders_versions_numerically(string a, string b, int expected)
    {
        var result = VersionComparer.Compare(a, b);

        Math.Sign(result).Should().Be(expected);
    }

    [Fact]
    public void Compare_null_is_less_than_any_version()
    {
        VersionComparer.Compare(null, "1.0.0").Should().Be(-1);
        VersionComparer.Compare("1.0.0", null).Should().Be(1);
        VersionComparer.Compare(null, null).Should().Be(0);
    }

    [Fact]
    public void SatisfiesMin_returns_true_when_version_is_greater_or_equal()
    {
        VersionComparer.SatisfiesMin("1.10.0", "1.9.0").Should().BeTrue();
        VersionComparer.SatisfiesMin("1.9.0", "1.9.0").Should().BeTrue();
        VersionComparer.SatisfiesMin("1.8.0", "1.9.0").Should().BeFalse();
    }

    [Fact]
    public void SatisfiesMax_returns_true_when_version_is_less_or_equal()
    {
        VersionComparer.SatisfiesMax("1.8.0", "1.9.0").Should().BeTrue();
        VersionComparer.SatisfiesMax("1.9.0", "1.9.0").Should().BeTrue();
        VersionComparer.SatisfiesMax("1.10.0", "1.9.0").Should().BeFalse();
    }

    [Fact]
    public void InRange_returns_true_when_version_is_within_bounds()
    {
        VersionComparer.InRange("1.5.0", "1.0.0", "2.0.0").Should().BeTrue();
        VersionComparer.InRange("1.0.0", "1.0.0", "2.0.0").Should().BeTrue();
        VersionComparer.InRange("2.0.0", "1.0.0", "2.0.0").Should().BeTrue();
        VersionComparer.InRange("0.9.0", "1.0.0", "2.0.0").Should().BeFalse();
        VersionComparer.InRange("2.1.0", "1.0.0", "2.0.0").Should().BeFalse();
    }

    [Fact]
    public void Compare_handles_multi_digit_segments_correctly()
    {
        VersionComparer.Compare("1.0.10", "1.0.2").Should().BeGreaterThan(0);
        VersionComparer.Compare("1.0.2", "1.0.10").Should().BeLessThan(0);
    }
}
