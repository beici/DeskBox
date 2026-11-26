using DeskBox.Helpers;

namespace DeskBox.Tests;

public sealed class NativeSafetyRegressionTests
{
    [Fact]
    public void RecycleBinGate_RealExportFailsNonSingleMatchAndNeverInvokesRestore()
    {
        ShortcutNativeLoadResult load = ShortcutNativeModule.Default;
        Assert.True(load.Success, $"{load.Failure}: {load.Detail}");
        Assert.NotEqual(
            0UL,
            load.Module!.Capabilities & ShortcutNativeModule.RecycleBinCapability);

        // An identity that cannot exist. The export enumerates the real bin,
        // matches nothing, and the restore request must fail without reaching
        // `InvokeVerb` — a zero or ambiguous match must never restore an
        // unrelated item.
        string parent = Path.Combine(Path.GetTempPath(), "DeskBox.Tests", "recycle-bin-gate");
        string name = $"absent-{Guid.NewGuid():N}.txt";

        RecycleBinNativeCallResult query = RecycleBinNativeBackend.Invoke(
            RecycleBinNativeOperation.Query,
            parent,
            name);
        Assert.True(query.Success, query.Detail);
        Assert.Equal(0U, query.MatchedCount);

        RecycleBinNativeCallResult restore = RecycleBinNativeBackend.Invoke(
            RecycleBinNativeOperation.Restore,
            parent,
            name);

        Assert.Equal(RecycleBinNativeCallFailure.NativeFailure, restore.Failure);
        Assert.Equal(RecycleBinOperationFailedStatus, restore.Status);
        Assert.NotEqual(1U, restore.MatchedCount);
        Assert.Equal(0U, restore.RestoredCount);
        // The gate ran the enumeration to completion, then rejected the
        // restore: the verb phase was neither attempted nor recorded.
        Assert.Equal(DeskBoxNativeHResultOk, restore.EnumerateHResult);
        Assert.Equal(0U, restore.AttemptedPhases & RecycleBinInvokePhase);
        Assert.Equal(ShortcutNativeModule.HResultNotAttempted, restore.InvokeHResult);
    }

    // ABI contract v1: status 7 is DESKBOX_NATIVE_STATUS_OPERATION_FAILED and
    // phase bit 7 is DESKBOX_RECYCLE_BIN_PHASE_INVOKE.
    private const uint RecycleBinOperationFailedStatus = 7;
    private const uint RecycleBinInvokePhase = 1U << 7;
    private const int DeskBoxNativeHResultOk = 0;


    [Fact]
    public void ShellModules_KeepSharedComInitializationAndExactPathNormalization()
    {
        string quickAccess = Read("native/deskbox-native/src/quick_access.rs");
        string recycleBin = Read("native/deskbox-native/src/recycle_bin.rs");
        string scaffold = Read("native/deskbox-native/src/com_scaffold.rs");
        Assert.Contains("com_shell_prelude!", quickAccess, StringComparison.Ordinal);
        Assert.Contains("CoInitializeEx", scaffold, StringComparison.Ordinal);
        Assert.Contains("normalize_full_path", recycleBin, StringComparison.Ordinal);
        Assert.Contains("GetFullPathNameW", scaffold, StringComparison.Ordinal);
    }

    private static string Read(string path) => File.ReadAllText(TestPaths.FromRepository(path));
}
