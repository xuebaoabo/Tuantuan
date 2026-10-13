using Tuantuan.Desktop;
using Xunit;

namespace Tuantuan.Tests;

public sealed class SingleInstanceTests
{
    [Fact]
    public void ActivatePrimary_SameDataDirectory_DoesNotCreateSecondOwner()
    {
        string directory = Path.Combine(Path.GetTempPath(), "Tuantuan-instance-" + Guid.NewGuid().ToString("N"));
        using var primary = new SingleInstance(directory);
        using var activated = new ManualResetEventSlim();
        primary.ListenForActivation(() => activated.Set());
        using var secondary = new SingleInstance(directory + Path.DirectorySeparatorChar);
        Assert.True(primary.IsPrimary);
        Assert.False(secondary.IsPrimary);
        secondary.ActivatePrimary();
        Assert.True(activated.Wait(TimeSpan.FromSeconds(3)));
    }
}
