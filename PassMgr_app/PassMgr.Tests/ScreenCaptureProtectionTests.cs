using PassMgr.Vault;
using PassMgr.ViewModels;

namespace PassMgr.Tests;

public class ScreenCaptureProtectionTests
{
    [Fact]
    public async Task LockAndSuccessfulUnlockRestoreProtection()
    {
        var directory = Path.Combine(Path.GetTempPath(), "passmgr-screen-protection-" + Guid.NewGuid());
        Directory.CreateDirectory(directory);
        try
        {
            using var vault = new VaultStore(Path.Combine(directory, "vault.kdbx"));
            vault.Create("test master password");
            vault.Lock();
            var protection = new FakeScreenCaptureProtection();
            var vm = new MainViewModel(vault, null, null, screenCaptureProtection: protection)
                { MasterPassword = "test master password" };
            await vm.UnlockCommand.ExecuteAsync(null);
            vm.BlockScreenCaptures = false;
            vm.LockCommand.Execute(null);
            Assert.True(vm.BlockScreenCaptures);
            Assert.True(protection.IsEnabled);

            vm.BlockScreenCaptures = false;
            vm.MasterPassword = "wrong password";
            await vm.UnlockCommand.ExecuteAsync(null);
            Assert.False(vm.BlockScreenCaptures);
            vm.MasterPassword = "test master password";
            await vm.UnlockCommand.ExecuteAsync(null);
            Assert.True(vm.BlockScreenCaptures);
            Assert.True(protection.IsEnabled);
        }
        finally { Directory.Delete(directory, true); }
    }

    [Fact]
    public void SettingIsAppliedImmediatelyAndLoadedByNewViewModel()
    {
        using var vault = new VaultStore(Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".kdbx"));
        var protection = new FakeScreenCaptureProtection();
        var vm = new MainViewModel(vault, null, null, screenCaptureProtection: protection);
        Assert.True(vm.BlockScreenCaptures);
        vm.BlockScreenCaptures = false;
        Assert.False(protection.IsEnabled);
        var next = new MainViewModel(vault, null, null, screenCaptureProtection: protection);
        Assert.False(next.BlockScreenCaptures);
        next.BlockScreenCaptures = true;
        Assert.True(protection.IsEnabled);
    }

    [Fact]
    public void FailedSettingChangeKeepsPreviousStateAndReportsError()
    {
        using var vault = new VaultStore(Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".kdbx"));
        var protection = new FakeScreenCaptureProtection { Fail = true };
        var vm = new MainViewModel(vault, null, null, screenCaptureProtection: protection);
        vm.BlockScreenCaptures = false;
        Assert.True(vm.BlockScreenCaptures);
        Assert.True(protection.IsEnabled);
        Assert.Contains("Nie udało się zapisać ustawienia", vm.ScreenCaptureSettingsError);
        Assert.Contains("Nie udało się zapisać ustawienia", vm.Result);
    }
}

internal sealed class FakeScreenCaptureProtection : IScreenCaptureProtection
{
    public bool IsEnabled { get; private set; } = true;
    public bool Fail { get; set; }
    public void SetEnabled(bool enabled)
    {
        if (Fail) throw new InvalidOperationException("Błąd zapisu");
        IsEnabled = enabled;
    }
}
