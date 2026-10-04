using RedeNerd.Domain.Instances;
using Xunit;

namespace RedeNerd.UnitTests.Instances;

public sealed class InstanceLaunchContextTests
{
    [Fact]
    public void Valid_context_is_accepted()
    {
        var context = new InstanceLaunchContext
        {
            InstanceId = "test-instance",
            JavaExecutablePath = "/usr/bin/java",
            InstanceDirectory = "/home/user/.redenerd/instances/test-instance",
            MinimumMemoryMB = 512,
            MaximumMemoryMB = 4096,
        };
        context.Validate();
    }

    [Fact]
    public void Null_instance_id_is_rejected()
    {
        var context = new InstanceLaunchContext
        {
            InstanceId = null!,
            JavaExecutablePath = "/usr/bin/java",
            InstanceDirectory = "/home/user/.redenerd/instances/test-instance",
        };
        Assert.Throws<ArgumentNullException>(() => context.Validate());
    }

    [Fact]
    public void Null_java_path_is_rejected()
    {
        var context = new InstanceLaunchContext
        {
            InstanceId = "test-instance",
            JavaExecutablePath = null!,
            InstanceDirectory = "/home/user/.redenerd/instances/test-instance",
        };
        Assert.Throws<ArgumentNullException>(() => context.Validate());
    }

    [Fact]
    public void Null_instance_directory_is_rejected()
    {
        var context = new InstanceLaunchContext
        {
            InstanceId = "test-instance",
            JavaExecutablePath = "/usr/bin/java",
            InstanceDirectory = null!,
        };
        Assert.Throws<ArgumentNullException>(() => context.Validate());
    }

    [Fact]
    public void Invalid_memory_range_is_rejected()
    {
        var context = new InstanceLaunchContext
        {
            InstanceId = "test-instance",
            JavaExecutablePath = "/usr/bin/java",
            InstanceDirectory = "/home/user/.redenerd/instances/test-instance",
            MinimumMemoryMB = 4096,
            MaximumMemoryMB = 512,
        };
        Assert.Throws<ArgumentException>(() => context.Validate());
    }

    [Fact]
    public void Minimum_memory_below_256_is_rejected()
    {
        var context = new InstanceLaunchContext
        {
            InstanceId = "test-instance",
            JavaExecutablePath = "/usr/bin/java",
            InstanceDirectory = "/home/user/.redenerd/instances/test-instance",
            MinimumMemoryMB = 128,
            MaximumMemoryMB = 4096,
        };
        Assert.Throws<ArgumentException>(() => context.Validate());
    }
}
