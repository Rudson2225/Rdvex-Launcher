using RedeNerd.Domain.Instances;
using Xunit;

namespace RedeNerd.UnitTests.Instances;

public sealed class InstanceConfigurationTests
{
    [Fact]
    public void Default_configuration_is_valid()
    {
        var config = new InstanceConfiguration();
        config.Validate();
    }

    [Theory]
    [InlineData(256, 512)]
    [InlineData(512, 4096)]
    [InlineData(1024, 8192)]
    [InlineData(512, 32768)]
    public void Valid_memory_ranges_are_accepted(int min, int max)
    {
        var config = new InstanceConfiguration
        {
            MinimumMemoryMB = min,
            MaximumMemoryMB = max,
        };
        config.Validate();
    }

    [Theory]
    [InlineData(255, 512)]
    [InlineData(0, 512)]
    [InlineData(512, 511)]
    [InlineData(512, 32769)]
    [InlineData(4096, 2048)]
    public void Invalid_memory_ranges_are_rejected(int min, int max)
    {
        var config = new InstanceConfiguration
        {
            MinimumMemoryMB = min,
            MaximumMemoryMB = max,
        };
        Assert.Throws<ArgumentException>(() => config.Validate());
    }

    [Theory]
    [InlineData(8)]
    [InlineData(17)]
    [InlineData(21)]
    [InlineData(25)]
    public void Valid_java_major_versions_are_accepted(int major)
    {
        var config = new InstanceConfiguration
        {
            JavaMajorVersion = major,
        };
        config.Validate();
    }

    [Theory]
    [InlineData(7)]
    [InlineData(0)]
    [InlineData(101)]
    public void Invalid_java_major_versions_are_rejected(int major)
    {
        var config = new InstanceConfiguration
        {
            JavaMajorVersion = major,
        };
        Assert.Throws<ArgumentException>(() => config.Validate());
    }

    [Fact]
    public void Null_java_major_version_is_valid()
    {
        var config = new InstanceConfiguration
        {
            JavaMajorVersion = null,
        };
        config.Validate();
    }
}
