using System;
using Xunit;
using Rdvex.Launcher.Desktop.ViewModels;

namespace Rdvex.UnitTests;

public class EditInstanceViewModelClampTests
{
    [Theory]
    [InlineData(1024, 4096, 1024, 4096)] // 1024/4096 inalterado
    [InlineData(9000, 4000, 4000, 9000)] // 9000/4000 → min reduz/ max ajustado (4000<9000, swap)
    [InlineData(100, 100000, 512, 16384)] // 100/100000 → clamped to 512/16384
    [InlineData(1000, 500, 512, 1000)] // min>max: first clamped to 512/16384 range, then swapped
    public void ClampBounds_ShouldClampCorrectly(int min, int max, int expectedMin, int expectedMax)
    {
        // Act
        var (clampedMin, clampedMax) = EditInstanceViewModel.ClampBounds(min, max);

        // Assert
        Assert.Equal(expectedMin, clampedMin);
        Assert.Equal(expectedMax, clampedMax);
    }
}
