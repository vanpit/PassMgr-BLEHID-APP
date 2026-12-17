using PassMgr.Ble;
using PassMgr.Vault;
using PassMgr.ViewModels;

namespace PassMgr.Tests;

public class EntryEditingTests
{
    [Fact]
    public async Task GeneratedReplacementIsSavedOnlyOnConfirmationAndOldPasswordRequiresTypingConfirmation()
    {
        var directory = Path.Combine(Path.GetTempPath(), "passmgr-edit-" + Guid.NewGuid());
        Directory.CreateDirectory(directory);
        try
        {
            using var vault = new VaultStore(Path.Combine(directory, "vault.kdbx"));
            vault.Create("test master password");
            vault.Add("Example", "alice", "original");
            var id = Assert.Single(vault.Entries()).Id;
            vault.Lock();
            var ble = new FakeBle();
            var vm = new MainViewModel(vault, ble, null) { MasterPassword = "test master password" };
            await vm.UnlockCommand.ExecuteAsync(null);
            var item = Assert.Single(vm.Entries);
            item.EditCommand.Execute(null);
            vm.GenerateCommand.Execute(null);
            vm.CancelAddCommand.Execute(null);
            Assert.Equal("original", vault.Password(id));
            Assert.False(Assert.Single(vault.Entries()).HasPreviousPassword);

            item.EditCommand.Execute(null);
            vm.NewTitle = "Renamed";
            vm.GenerateCommand.Execute(null);
            var generated = vm.NewPassword;
            Assert.Equal(20, generated.Length);
            await vm.AddCommand.ExecuteAsync(null);
            Assert.Equal("original", vault.PreviousPassword(id));
            Assert.Equal(generated, vault.Password(id));
            item = Assert.Single(vm.Entries);
            Assert.Equal("Renamed", item.Title);
            Assert.True(item.HasPreviousPassword);

            item.TypePreviousPasswordCommand.Execute(null);
            Assert.True(vm.Confirming);
            Assert.Equal(0, ble.Calls);
            await vm.ConfirmTypingCommand.ExecuteAsync(null);
            Assert.Equal(1, ble.Calls);
            Assert.Equal("original", ble.Password);
            Assert.True(ble.PasswordOnly);
        }
        finally { Directory.Delete(directory, true); }
    }

    [Fact]
    public async Task ConnectionChangeInvalidatesPasswordConfirmationForItsOriginalDongle()
    {
        var directory = Path.Combine(Path.GetTempPath(), "passmgr-target-" + Guid.NewGuid());
        Directory.CreateDirectory(directory);
        try
        {
            using var vault = new VaultStore(Path.Combine(directory, "vault.kdbx"));
            vault.Create("test master password");
            vault.Add("Example", "alice", "secret");
            vault.Lock();
            var ble = new FakeBle { ActiveDeviceName = "Biurko" };
            var vm = new MainViewModel(vault, ble, null) { MasterPassword = "test master password" };
            await vm.UnlockCommand.ExecuteAsync(null);

            Assert.Single(vm.Entries).TypePasswordCommand.Execute(null);
            Assert.Contains("Biurko", vm.ConfirmationText);
            Assert.True(vm.Confirming);

            ble.SwitchDevice("001122334455", "Salon");
            await vm.ConfirmTypingCommand.ExecuteAsync(null);

            Assert.False(vm.Confirming);
            Assert.Equal(0, ble.Calls);
            Assert.Contains("unieważniono", vm.Result);
        }
        finally { Directory.Delete(directory, true); }
    }

    private sealed class FakeBle : IBleService
    {
        public event Action<string, bool>? StateChanged { add { } remove { } }
        public event Action? DevicesChanged;
        public string Status => "Gotowy";
        public bool IsConnected => true;
        public string ActiveDeviceId { get; private set; } = "AABBCCDDEEFF";
        public string ActiveDeviceName { get; set; } = "PassMgr";
        public int Calls { get; private set; }
        public string Password { get; private set; } = "";
        public bool PasswordOnly { get; private set; }
        public void SwitchDevice(string id, string name)
        {
            ActiveDeviceId = id;
            ActiveDeviceName = name;
            DevicesChanged?.Invoke();
        }
        public string? QuickActionCompatibilityError(IReadOnlyList<QuickActionStep> steps) => null;
        public Task<string> TypeQuickActionAsync(IReadOnlyList<QuickActionStep> steps) => Task.FromResult("OK");
        public Task CancelTypingAsync() => Task.CompletedTask;
        public Task<string> TypeAsync(string username, string password, bool passwordOnly = false)
        {
            Calls++;
            Password = password;
            PasswordOnly = passwordOnly;
            return Task.FromResult("OK");
        }
    }
}
