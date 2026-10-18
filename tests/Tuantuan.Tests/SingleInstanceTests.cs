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

    [Fact]
    public void SetupMutex_DifferentDataDirectories_BlocksSetupUntilAllPrimaryInstancesExit()
    {
        bool existedBefore = Mutex.TryOpenExisting(SingleInstance.SetupMutexName, out Mutex? existing);
        existing?.Dispose();
        string directory = Path.Combine(Path.GetTempPath(), "Tuantuan-instance-" + Guid.NewGuid().ToString("N"));
        using (var first = new SingleInstance(directory))
        {
            using (var second = new SingleInstance(directory + "-other"))
            {
                Assert.True(first.IsPrimary);
                Assert.True(second.IsPrimary);
                using Mutex setup = Mutex.OpenExisting(SingleInstance.SetupMutexName);
                Assert.True(setup.WaitOne(0));
                setup.ReleaseMutex();
            }
            Assert.True(Mutex.TryOpenExisting(SingleInstance.SetupMutexName, out Mutex? afterSecondExit));
            afterSecondExit?.Dispose();
        }
        bool existsAfter = Mutex.TryOpenExisting(SingleInstance.SetupMutexName, out Mutex? afterAllExit);
        afterAllExit?.Dispose();
        Assert.Equal(existedBefore, existsAfter);
    }

    [Theory]
    [InlineData(@"C:\Users\test\AppData\Local\Tuantuan", @"C:\Users\test\AppData\Local\Programs\Tuantuan\", true)]
    [InlineData(@"C:\Users\test\AppData\Local\Tuantuan\", @"c:\users\test\appdata\local\programs\tuantuan", true)]
    [InlineData(@"C:\isolated-data", @"C:\Users\test\AppData\Local\Programs\Tuantuan", false)]
    [InlineData(@"C:\Users\test\AppData\Local\Tuantuan", @"C:\workspace\src\Tuantuan\bin\Debug", false)]
    [InlineData(@"C:\Users\test\AppData\Local\Tuantuan", @"C:\Users\test\AppData\Local\Programs\Tuantuan-test", false)]
    public void CanRefreshInstalledStartupPath_RequiresInstalledProgramAndDefaultData(string dataDirectory, string applicationDirectory, bool expected)
    {
        Assert.Equal(expected, App.CanRefreshInstalledStartupPath(dataDirectory, applicationDirectory, @"C:\Users\test\AppData\Local"));
    }
}
