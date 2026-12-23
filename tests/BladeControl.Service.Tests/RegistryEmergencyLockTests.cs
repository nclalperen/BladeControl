using BladeControl.Runtime;
using BladeControl.Runtime.Tests;
using Microsoft.Win32;

namespace BladeControl.Service.Tests;

/// <summary>
/// The emergency lock in the real registry of Windows, below the current user so that no
/// administrator is needed. Only the laptop is a fake.
/// </summary>
[TestClass]
public sealed class RegistryEmergencyLockTests
{
    /// <summary>ERROR_CHILD_MUST_BE_VOLATILE.</summary>
    private const int ChildMustBeVolatile = 1021;

    private readonly string _path = $@"Software\BladeControl.Tests.{Guid.NewGuid():N}";

    [TestCleanup]
    public void Cleanup() =>
        Registry.CurrentUser.DeleteSubKeyTree(_path, throwOnMissingSubKey: false);

    [TestMethod]
    public async Task ANewStartAfterAnEmergencyIsLockedForTheSameReason()
    {
        var clock = new VirtualRuntimeClock();
        var telemetry = new FakeRuntimeTelemetry(clock);
        var hardware = new FakeRuntimeHardware();
        string? reason;
        await using (BladeRuntime runtime = Create())
        {
            runtime.StartThermalControl();
            telemetry.FixedCpuTemperature = 100;
            await runtime.RunScheduledAsync(CancellationToken.None, maximumCycles: 5);
            Assert.AreEqual(RuntimeState.EmergencyHandoff, runtime.State);
            reason = runtime.GetStatus().EmergencyStatus;
            StringAssert.Contains(reason, "temperature reached");
        }

        telemetry.FixedCpuTemperature = 50;
        await using BladeRuntime next = Create();
        Assert.IsTrue(next.InitializeHost());

        Assert.AreEqual(RuntimeState.EmergencyHandoff, next.State);
        StringAssert.EndsWith(next.GetStatus().EmergencyStatus, $": {reason}");
        Assert.ThrowsException<RuntimeOwnershipException>(next.StartThermalControl);

        BladeRuntime Create() => new(
            telemetry,
            telemetry,
            hardware,
            new InProcessRuntimeOwnershipGate(),
            clock,
            emergencyLock: new RegistryEmergencyLock(RegistryHive.CurrentUser, _path));
    }

    /// <summary>
    /// Windows drops such a key when it restarts. A test cannot restart Windows, but Windows
    /// refuses a lasting key only below one that will be gone.
    /// </summary>
    [TestMethod]
    public void TheKeyIsOneThatARestartOfWindowsRemoves()
    {
        var emergencyLock = new RegistryEmergencyLock(RegistryHive.CurrentUser, _path);
        emergencyLock.Save("first");
        emergencyLock.Save("second");
        Assert.AreEqual("second", emergencyLock.Read());

        using RegistryKey key = Registry.CurrentUser.OpenSubKey(_path, writable: true)!;
        IOException refusal = Assert.ThrowsException<IOException>(
            () => key.CreateSubKey("Lasting", writable: true, RegistryOptions.None));

        Assert.AreEqual(ChildMustBeVolatile, refusal.HResult & 0xFFFF, refusal.Message);
    }

    [TestMethod]
    public void WithoutAKeyThereIsNoLockAndAKeyWithoutACauseIsOne()
    {
        var emergencyLock = new RegistryEmergencyLock(RegistryHive.CurrentUser, _path);
        Assert.IsNull(emergencyLock.Read());

        Registry.CurrentUser.CreateSubKey(_path, writable: true, RegistryOptions.Volatile)
            .Dispose();

        Assert.AreEqual(string.Empty, emergencyLock.Read());
    }
}
