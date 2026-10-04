using RedeNerd.Domain.Instances;
using Xunit;

namespace RedeNerd.UnitTests.Instances;

public sealed class InstanceStatusTests
{
    [Theory]
    [InlineData(InstanceStatus.Created, InstanceStatus.Installing)]
    [InlineData(InstanceStatus.Created, InstanceStatus.Error)]
    [InlineData(InstanceStatus.Installing, InstanceStatus.Ready)]
    [InlineData(InstanceStatus.Installing, InstanceStatus.Error)]
    [InlineData(InstanceStatus.Ready, InstanceStatus.Updating)]
    [InlineData(InstanceStatus.Ready, InstanceStatus.Repairing)]
    [InlineData(InstanceStatus.Ready, InstanceStatus.Launching)]
    [InlineData(InstanceStatus.Ready, InstanceStatus.Error)]
    [InlineData(InstanceStatus.Updating, InstanceStatus.Ready)]
    [InlineData(InstanceStatus.Updating, InstanceStatus.Error)]
    [InlineData(InstanceStatus.Repairing, InstanceStatus.Ready)]
    [InlineData(InstanceStatus.Repairing, InstanceStatus.Error)]
    [InlineData(InstanceStatus.Launching, InstanceStatus.Running)]
    [InlineData(InstanceStatus.Launching, InstanceStatus.Error)]
    [InlineData(InstanceStatus.Running, InstanceStatus.Stopping)]
    [InlineData(InstanceStatus.Running, InstanceStatus.Error)]
    [InlineData(InstanceStatus.Stopping, InstanceStatus.Stopped)]
    [InlineData(InstanceStatus.Stopping, InstanceStatus.Error)]
    [InlineData(InstanceStatus.Stopped, InstanceStatus.Launching)]
    [InlineData(InstanceStatus.Stopped, InstanceStatus.Updating)]
    [InlineData(InstanceStatus.Stopped, InstanceStatus.Repairing)]
    [InlineData(InstanceStatus.Error, InstanceStatus.Installing)]
    [InlineData(InstanceStatus.Error, InstanceStatus.Repairing)]
    [InlineData(InstanceStatus.Error, InstanceStatus.Created)]
    public void Valid_transitions_are_allowed(InstanceStatus from, InstanceStatus to)
    {
        Assert.True(InstanceStatusTransitions.IsValid(from, to));
    }

    [Theory]
    [InlineData(InstanceStatus.Created, InstanceStatus.Ready)]
    [InlineData(InstanceStatus.Created, InstanceStatus.Running)]
    [InlineData(InstanceStatus.Installing, InstanceStatus.Launching)]
    [InlineData(InstanceStatus.Ready, InstanceStatus.Running)]
    [InlineData(InstanceStatus.Ready, InstanceStatus.Stopped)]
    [InlineData(InstanceStatus.Running, InstanceStatus.Ready)]
    [InlineData(InstanceStatus.Running, InstanceStatus.Stopped)]
    [InlineData(InstanceStatus.Stopped, InstanceStatus.Running)]
    [InlineData(InstanceStatus.Stopped, InstanceStatus.Created)]
    [InlineData(InstanceStatus.Error, InstanceStatus.Ready)]
    [InlineData(InstanceStatus.Error, InstanceStatus.Running)]
    public void Invalid_transitions_are_rejected(InstanceStatus from, InstanceStatus to)
    {
        Assert.False(InstanceStatusTransitions.IsValid(from, to));
    }
}
