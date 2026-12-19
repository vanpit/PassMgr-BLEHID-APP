using PassMgr.Vault;
using PassMgr.ViewModels;

namespace PassMgr.Tests;

public class BiometricUnlockTests
{
    [Fact]
    public async Task CancelingBiometricsDiscardsPendingShares()
    {
        using var vault = new VaultStore(Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".kdbx"));
        var biometric = new FakeBiometric();
        await biometric.EnableAsync("correct master");
        biometric.Cancel = true;
        var shares = new PendingShareService();
        shares.Enqueue("private");
        var vm = new MainViewModel(vault, null, biometric, pendingShares: shares) { Creating = false };

        await vm.UnlockBiometricCommand.ExecuteAsync(null);

        Assert.False(shares.HasPending);
        Assert.False(vm.Unlocked);
    }

    [Theory]
    [InlineData("correct master", true)]
    [InlineData("wrong master", false)]
    public async Task PasswordUnlockShowsProgressUntilSuccessOrFailure(string password, bool succeeds)
    {
        var directory = Path.Combine(Path.GetTempPath(), "passmgr-unlock-" + Guid.NewGuid());
        Directory.CreateDirectory(directory);
        try
        {
            using var vault = new VaultStore(Path.Combine(directory, "vault.kdbx"));
            vault.Create("correct master");
            vault.Lock();
            var vaultStates = new List<bool>();
            var protection = new FakeScreenCaptureProtection();
            protection.SetEnabled(false);
            var vm = new MainViewModel(vault, null, null, vaultStates.Add, protection) { MasterPassword = password };
            var transitions = new List<bool>();
            vm.PropertyChanged += (_, e) =>
            {
                if (e.PropertyName == nameof(vm.Unlocking)) transitions.Add(vm.Unlocking);
            };

            await vm.UnlockCommand.ExecuteAsync(null);

            Assert.Equal(new[] { true, false }, transitions);
            Assert.Equal(succeeds, vm.Unlocked);
            Assert.Equal(succeeds, vm.BlockScreenCaptures);
            Assert.Equal(succeeds, protection.IsEnabled);
            Assert.False(vm.Unlocking);
            Assert.False(vm.Busy);
            Assert.Equal(succeeds ? new[] { true } : Array.Empty<bool>(), vaultStates);
            if (!succeeds) Assert.Contains("Nie udało się otworzyć sejfu", vm.Result);
        }
        finally { Directory.Delete(directory, true); }
    }

    [Theory]
    [InlineData("correct master", true)]
    [InlineData("wrong master", false)]
    public async Task BiometricUnlockShowsProgressAfterAuthentication(string password, bool succeeds)
    {
        var directory = Path.Combine(Path.GetTempPath(), "passmgr-unlock-" + Guid.NewGuid());
        Directory.CreateDirectory(directory);
        try
        {
            using var vault = new VaultStore(Path.Combine(directory, "vault.kdbx"));
            vault.Create("correct master");
            vault.Lock();
            var authentication = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
            var biometric = new FakeBiometric { Authentication = authentication };
            await biometric.EnableAsync("correct master");
            var vaultStates = new List<bool>();
            var protection = new FakeScreenCaptureProtection();
            protection.SetEnabled(false);
            var vm = new MainViewModel(vault, null, biometric, vaultStates.Add, protection);
            var transitions = new List<bool>();
            vm.PropertyChanged += (_, e) =>
            {
                if (e.PropertyName == nameof(vm.Unlocking)) transitions.Add(vm.Unlocking);
            };

            var unlock = vm.UnlockBiometricCommand.ExecuteAsync(null);
            Assert.True(vm.Busy);
            Assert.False(vm.Unlocking);
            authentication.SetResult(password);
            await unlock;

            Assert.Equal(new[] { true, false }, transitions);
            Assert.Equal(succeeds, vm.Unlocked);
            Assert.Equal(succeeds, vm.BlockScreenCaptures);
            Assert.Equal(succeeds, protection.IsEnabled);
            Assert.False(vm.Unlocking);
            Assert.False(vm.Busy);
            Assert.Equal(succeeds ? new[] { true } : Array.Empty<bool>(), vaultStates);
            if (!succeeds) Assert.Contains("Nie udało się odblokować biometrycznie", vm.Result);
        }
        finally { Directory.Delete(directory, true); }
    }

    [Fact]
    public async Task StartupWaitsForReadinessAndPromptsOnlyOnce()
    {
        var directory = Path.Combine(Path.GetTempPath(), "passmgr-biometric-" + Guid.NewGuid());
        Directory.CreateDirectory(directory);
        try
        {
            using var vault = new VaultStore(Path.Combine(directory, "vault.kdbx"));
            vault.Create("correct master");
            vault.Lock();
            var biometric = new FakeBiometric { Ready = new TaskCompletionSource<bool>() };
            await biometric.EnableAsync("correct master");
            var vm = new MainViewModel(vault, null, biometric);
            var startup = vm.StartBiometricUnlockAsync();
            Assert.Equal(0, biometric.AuthenticationCalls);
            biometric.Ready.SetResult(true);
            await startup;
            Assert.True(vm.Unlocked);
            Assert.Equal(1, biometric.AuthenticationCalls);
            vm.LockCommand.Execute(null);
            await vm.StartBiometricUnlockAsync();
            Assert.False(vm.Unlocked);
            Assert.Equal(1, biometric.AuthenticationCalls);
        }
        finally { Directory.Delete(directory, true); }
    }

    [Fact]
    public async Task StartupDoesNotPromptIfPasswordUnlockFinishesFirst()
    {
        var directory = Path.Combine(Path.GetTempPath(), "passmgr-biometric-" + Guid.NewGuid());
        Directory.CreateDirectory(directory);
        try
        {
            using var vault = new VaultStore(Path.Combine(directory, "vault.kdbx"));
            vault.Create("correct master");
            vault.Lock();
            var biometric = new FakeBiometric { Ready = new TaskCompletionSource<bool>() };
            await biometric.EnableAsync("correct master");
            var vm = new MainViewModel(vault, null, biometric) { MasterPassword = "correct master" };
            var startup = vm.StartBiometricUnlockAsync();
            await vm.UnlockCommand.ExecuteAsync(null);
            biometric.Ready.SetResult(true);
            await startup;
            Assert.True(vm.Unlocked);
            Assert.Equal(0, biometric.AuthenticationCalls);
        }
        finally { Directory.Delete(directory, true); }
    }

    [Fact]
    public async Task BiometricSetupRequiresCorrectMasterPasswordAndCanBeDisabled()
    {
        var directory = Path.Combine(Path.GetTempPath(), "passmgr-biometric-" + Guid.NewGuid());
        Directory.CreateDirectory(directory);
        try
        {
            using var vault = new VaultStore(Path.Combine(directory, "vault.kdbx"));
            vault.Create("correct master");
            vault.Lock();
            var biometric = new FakeBiometric();
            var vaultStates = new List<bool>();
            var vm = new MainViewModel(vault, null, biometric, vaultStates.Add) { MasterPassword = "wrong", EnableBiometrics = true };
            await vm.UnlockCommand.ExecuteAsync(null);
            Assert.False(vm.Unlocked);
            Assert.False(biometric.IsEnabled);

            vm.MasterPassword = "correct master";
            vm.EnableBiometrics = true;
            await vm.UnlockCommand.ExecuteAsync(null);
            Assert.True(vm.Unlocked);
            Assert.True(vm.BiometricsEnabled);
            vm.LockCommand.Execute(null);

            biometric.Cancel = true;
            await vm.UnlockBiometricCommand.ExecuteAsync(null);
            Assert.False(vm.Unlocked);
            Assert.False(vault.IsOpen);
            biometric.Cancel = false;
            await vm.UnlockBiometricCommand.ExecuteAsync(null);
            Assert.True(vm.Unlocked);
            vm.LockCommand.Execute(null);
            vm.DisableBiometricsCommand.Execute(null);
            Assert.False(vm.BiometricsEnabled);
            vm.MasterPassword = "correct master";
            await vm.UnlockCommand.ExecuteAsync(null);
            Assert.True(vm.Unlocked);
            Assert.Equal(new[] { true, false, true, false, true }, vaultStates);
        }
        finally { Directory.Delete(directory, true); }
    }

    [Fact]
    public async Task FailedBiometricSetupLeavesVaultOpenAndPasswordUsable()
    {
        var directory = Path.Combine(Path.GetTempPath(), "passmgr-biometric-" + Guid.NewGuid());
        Directory.CreateDirectory(directory);
        try
        {
            using var vault = new VaultStore(Path.Combine(directory, "vault.kdbx"));
            var biometric = new FakeBiometric { Cancel = true };
            var vm = new MainViewModel(vault, null, biometric)
            {
                MasterPassword = "correct master",
                MasterConfirmation = "correct master",
                EnableBiometrics = true
            };
            await vm.UnlockCommand.ExecuteAsync(null);
            Assert.True(vm.Unlocked);
            Assert.False(vm.BiometricsEnabled);
            Assert.Contains("nie udało się włączyć biometrii", vm.Result);
            vm.LockCommand.Execute(null);
            vm.MasterPassword = "correct master";
            await vm.UnlockCommand.ExecuteAsync(null);
            Assert.True(vm.Unlocked);
        }
        finally { Directory.Delete(directory, true); }
    }

    private sealed class FakeBiometric : IBiometricUnlock
    {
        private string _password = "";
        public bool IsSupported => true;
        public bool IsEnabled { get; private set; }
        public bool Cancel { get; set; }
        public TaskCompletionSource<bool>? Ready { get; set; }
        public TaskCompletionSource<string>? Authentication { get; set; }
        public int AuthenticationCalls { get; private set; }
        public Task WaitUntilReadyAsync() => Ready?.Task ?? Task.CompletedTask;
        public Task EnableAsync(string masterPassword)
        {
            if (Cancel) throw new OperationCanceledException("Anulowano");
            _password = masterPassword;
            IsEnabled = true;
            return Task.CompletedTask;
        }
        public Task<string> AuthenticateAsync()
        {
            AuthenticationCalls++;
            if (Cancel) throw new OperationCanceledException("Anulowano");
            return Authentication?.Task ?? Task.FromResult(_password);
        }
        public void Disable() { _password = ""; IsEnabled = false; }
    }
}
