using PassMgr.Ble;
using PassMgr.Vault;
using PassMgr.ViewModels;

namespace PassMgr.Tests;

public class EntryEditingTests
{
    [Fact]
    public async Task ActionAndSchemesFollowConnectionWhileEditingRemainsAvailable()
    {
        var directory = Path.Combine(Path.GetTempPath(), "passmgr-action-" + Guid.NewGuid());
        Directory.CreateDirectory(directory);
        try
        {
            using var vault = new VaultStore(Path.Combine(directory, "vault.kdbx"));
            vault.Create("test master password");
            vault.Add("Example", "alice", "secret");
            vault.Lock();
            var vm = new MainViewModel(vault, new FakeBle(), null) { MasterPassword = "test master password" };
            await vm.UnlockCommand.ExecuteAsync(null);
            var item = Assert.Single(vm.Entries);
            Assert.True(item.CanType);
            Assert.True(item.Schemes[0].CanExecute);
            Assert.False(item.Schemes[2].CanExecute);

            vm.Connected = false;
            Assert.False(item.CanType);
            Assert.All(item.Schemes, scheme => Assert.False(scheme.CanExecute));
            item.OpenActionCommand.Execute(null);
            Assert.False(vm.SchemeActionOverlayOpen);
            Assert.True(item.EditCommand.CanExecute(null));
            Assert.True(item.DeleteCommand.CanExecute(null));

            vm.Connected = true;
            Assert.True(item.CanType);
            item.OpenActionCommand.Execute(null);
            Assert.True(vm.SchemeActionOverlayOpen);
        }
        finally { Directory.Delete(directory, true); }
    }

    [Fact]
    public async Task MissingOldPasswordShowsInformationOnlyAndSendsNothing()
    {
        var directory = Path.Combine(Path.GetTempPath(), "passmgr-old-password-" + Guid.NewGuid());
        Directory.CreateDirectory(directory);
        try
        {
            using var vault = new VaultStore(Path.Combine(directory, "vault.kdbx"));
            vault.Create("test master password");
            vault.Add("Example", "alice", "secret");
            vault.Lock();
            var ble = new FakeBle();
            var vm = new MainViewModel(vault, ble, null) { MasterPassword = "test master password" };
            await vm.UnlockCommand.ExecuteAsync(null);
            var entry = Assert.Single(vault.Entries());
            var oldPasswordScheme = vault.InputSchemes().Single(scheme => scheme.Id == InputSchemeRules.OldPasswordId);
            vm.PrepareScheme(entry, oldPasswordScheme);
            Assert.True(vm.Confirming);
            Assert.True(vm.SchemeMissingOldPassword);
            Assert.Equal("Example", vm.ConfirmationText);
            Assert.Equal("", vm.SchemeConfirmationSequence);
            vm.CancelConfirmationCommand.Execute(null);
            Assert.False(vm.Confirming);
            Assert.Equal(0, ble.Calls);
            vm.PrepareScheme(entry, oldPasswordScheme);
            await vm.ConfirmTypingCommand.ExecuteAsync(null);
            Assert.Equal(0, ble.Calls);
            Assert.False(vm.Confirming);
        }
        finally { Directory.Delete(directory, true); }
    }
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
            Assert.Equal(3, item.Schemes.Count);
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

    [Fact]
    public async Task ReorderedSchemesSurviveReopenEditingAndAssignmentChangesWithoutAffectingOtherEntries()
    {
        var directory = Path.Combine(Path.GetTempPath(), "passmgr-reorder-" + Guid.NewGuid());
        Directory.CreateDirectory(directory);
        try
        {
            var path = Path.Combine(directory, "vault.kdbx");
            using var vault = new VaultStore(path);
            vault.Create("test master password");
            vault.Add("First", "alice", "secret");
            vault.Add("Other", "bob", "other secret");
            var defaults = vault.DefaultEntrySchemeIds().ToArray();
            var catalog = vault.InputSchemes().Select(s => s.Id).ToArray();
            vault.Lock();
            var ble = new FakeBle();
            var vm = new MainViewModel(vault, ble, null) { MasterPassword = "test master password" };
            await vm.UnlockCommand.ExecuteAsync(null);
            vm.Connected = false;
            var item = vm.Entries.Single(e => e.Title == "First");
            Assert.All(item.Schemes, s => Assert.False(s.CanExecute));
            await item.ReorderSchemesAsync(2, 0);
            var reordered = new[] { defaults[2], defaults[0], defaults[1] };
            Assert.Equal(reordered, item.Schemes.Select(s => s.Scheme.Id));
            Assert.Equal(reordered, vault.Entries().Single(e => e.Title == "First").InputSchemeIds);
            Assert.False(vm.Confirming);
            Assert.Equal(0, ble.Calls);

            item.EditCommand.Execute(null);
            Assert.Equal(catalog, vm.InputSchemeSelections.Select(s => s.Scheme.Id));
            vm.NewTitle = "Renamed";
            await vm.AddCommand.ExecuteAsync(null);
            item = vm.Entries.Single(e => e.Title == "Renamed");
            Assert.Equal(reordered, item.Schemes.Select(s => s.Scheme.Id));
            item.EditCommand.Execute(null);
            vm.InputSchemeSelections.Single(s => s.Scheme.Id == defaults[0]).Selected = false;
            vm.InputSchemeSelections.Single(s => s.Scheme.Id == InputSchemeRules.LoginId).Selected = true;
            await vm.AddCommand.ExecuteAsync(null);
            var edited = new[] { defaults[2], defaults[1], InputSchemeRules.LoginId };
            Assert.Equal(edited, vm.Entries.Single(e => e.Title == "Renamed").Schemes.Select(s => s.Scheme.Id));
            Assert.Equal(defaults, vault.Entries().Single(e => e.Title == "Other").InputSchemeIds);
            Assert.Equal(defaults, vault.DefaultEntrySchemeIds());
            Assert.Equal(catalog, vault.InputSchemes().Select(s => s.Id));

            vm.LockCommand.Execute(null);
            vm.MasterPassword = "test master password";
            await vm.UnlockCommand.ExecuteAsync(null);
            Assert.Equal(edited, vm.Entries.Single(e => e.Title == "Renamed").Schemes.Select(s => s.Scheme.Id));
            vault.Add("New", "charlie", "new secret");
            Assert.Equal(defaults, vault.Entries().Single(e => e.Title == "New").InputSchemeIds);
        }
        finally { Directory.Delete(directory, true); }
    }

    [Fact]
    public async Task GeneratorButtonTextTracksCommittedFormSettingsAndPolishPluralForms()
    {
        var directory = Path.Combine(Path.GetTempPath(), "passmgr-generator-label-" + Guid.NewGuid());
        Directory.CreateDirectory(directory);
        try
        {
            using var vault = new VaultStore(Path.Combine(directory, "vault.kdbx"));
            vault.Create("test master password");
            vault.Add("Example", "alice", "original", vault.DefaultEntrySchemeIds(),
                new PasswordGeneratorSettings { Length = 32 });
            vault.Lock();
            var vm = new MainViewModel(vault, new FakeBle(), null) { MasterPassword = "test master password" };
            await vm.UnlockCommand.ExecuteAsync(null);

            vm.BeginAddCommand.Execute(null);
            Assert.Equal("Generuj hasło — 20 znaków", vm.GenerateButtonText);
            var changes = 0;
            vm.PropertyChanged += (_, e) =>
            {
                if (e.PropertyName == nameof(MainViewModel.GenerateButtonText)) changes++;
            };
            var pluralLengths = new[] { 22, 23, 24, 32, 33, 34, 42, 43, 44, 52, 53, 54, 62, 63, 64 };
            for (var length = 8; length <= 64; length++)
            {
                var previousText = vm.GenerateButtonText;
                vm.OpenGeneratorSettings();
                vm.GeneratorLength = length;
                Assert.Equal(previousText, vm.GenerateButtonText);
                changes = 0;
                vm.ConfirmGeneratorSettingsCommand.Execute(null);
                Assert.True(changes > 0);
                var unit = pluralLengths.Contains(length) ? "znaki" : "znaków";
                Assert.Equal($"Generuj hasło — {length} {unit}", vm.GenerateButtonText);
                Assert.Equal(length, vm.NewPassword.Length);
            }

            vm.NewPassword = "manual";
            Assert.Equal("Generuj hasło — 64 znaki", vm.GenerateButtonText);
            vm.GenerateCommand.Execute(null);
            Assert.Equal(64, vm.NewPassword.Length);
            vm.OpenGeneratorSettings();
            vm.GeneratorLength = 10;
            vm.CancelGeneratorSettingsCommand.Execute(null);
            Assert.Equal("Generuj hasło — 64 znaki", vm.GenerateButtonText);
            vm.OpenGeneratorSettings();
            vm.ResetGeneratorSettingsCommand.Execute(null);
            vm.ConfirmGeneratorSettingsCommand.Execute(null);
            Assert.Equal("Generuj hasło — 20 znaków", vm.GenerateButtonText);
            vm.CancelAddCommand.Execute(null);

            Assert.Single(vm.Entries).EditCommand.Execute(null);
            Assert.Equal("Generuj hasło — 32 znaki", vm.GenerateButtonText);
            vm.GenerateCommand.Execute(null);
            Assert.Equal(32, vm.NewPassword.Length);
            vm.CancelAddCommand.Execute(null);
            vm.BeginAddCommand.Execute(null);
            Assert.Equal("Generuj hasło — 20 znaków", vm.GenerateButtonText);
        }
        finally { Directory.Delete(directory, true); }
    }

    [Fact]
    public async Task CancellingGeneratorDialogKeepsPasswordAndEntrySettingsUntilFormIsCancelled()
    {
        var directory = Path.Combine(Path.GetTempPath(), "passmgr-generator-cancel-" + Guid.NewGuid());
        Directory.CreateDirectory(directory);
        try
        {
            using var vault = new VaultStore(Path.Combine(directory, "vault.kdbx"));
            vault.Create("test master password");
            var settings = new PasswordGeneratorSettings
            {
                IncludeLowercase = false,
                IncludeUppercase = false,
                IncludeDigits = false,
                IncludeSpecial = false,
                CustomCharacters = "xyz",
                Length = 8
            };
            vault.Add("Example", "alice", "original", vault.DefaultEntrySchemeIds(), settings);
            var id = Assert.Single(vault.Entries()).Id;
            vault.Lock();
            var vm = new MainViewModel(vault, new FakeBle(), null) { MasterPassword = "test master password" };
            await vm.UnlockCommand.ExecuteAsync(null);

            var item = Assert.Single(vm.Entries);
            item.EditCommand.Execute(null);
            var originalPassword = vm.NewPassword;
            vm.OpenGeneratorSettings();
            vm.ResetGeneratorSettingsCommand.Execute(null);
            vm.GeneratorIncludeLowercase = false;
            vm.GeneratorIncludeUppercase = false;
            vm.GeneratorIncludeDigits = false;
            vm.GeneratorIncludeSpecial = false;
            vm.GeneratorCustomCharacters = "@";
            vm.GeneratorLength = 12;
            vm.CancelGeneratorSettingsCommand.Execute(null);

            Assert.Equal(originalPassword, vm.NewPassword);
            vm.GenerateCommand.Execute(null);
            Assert.Equal(8, vm.NewPassword.Length);
            Assert.All(vm.NewPassword, character => Assert.Contains(character, settings.CustomCharacters));
            vm.CancelAddCommand.Execute(null);
            Assert.Equal("original", vault.Password(id));
            Assert.Equal(settings, Assert.Single(vault.Entries()).GeneratorSettings);

            item.EditCommand.Execute(null);
            vm.OpenGeneratorSettings();
            vm.ResetGeneratorSettingsCommand.Execute(null);
            vm.ConfirmGeneratorSettingsCommand.Execute(null);
            Assert.Equal(20, vm.NewPassword.Length);
            await vm.AddCommand.ExecuteAsync(null);
            Assert.Null(Assert.Single(vault.Entries()).GeneratorSettings);
        }
        finally { Directory.Delete(directory, true); }
    }

    [Fact]
    public async Task ResettingAndConfirmingGeneratorSettingsUsesDefaultsOnlyForTheCurrentForm()
    {
        var directory = Path.Combine(Path.GetTempPath(), "passmgr-generator-defaults-" + Guid.NewGuid());
        Directory.CreateDirectory(directory);
        try
        {
            using var vault = new VaultStore(Path.Combine(directory, "vault.kdbx"));
            vault.Create("test master password");
            vault.Lock();
            var vm = new MainViewModel(vault, new FakeBle(), null) { MasterPassword = "test master password" };
            await vm.UnlockCommand.ExecuteAsync(null);

            vm.BeginAddCommand.Execute(null);
            vm.NewTitle = "Example";
            vm.OpenGeneratorSettings();
            vm.GeneratorIncludeLowercase = false;
            vm.GeneratorIncludeUppercase = false;
            vm.GeneratorIncludeDigits = false;
            vm.GeneratorIncludeSpecial = false;
            vm.GeneratorCustomCharacters = "#";
            vm.GeneratorLength = 8;
            vm.ResetGeneratorSettingsCommand.Execute(null);

            Assert.True(vm.GeneratorIncludeLowercase);
            Assert.True(vm.GeneratorIncludeUppercase);
            Assert.True(vm.GeneratorIncludeDigits);
            Assert.True(vm.GeneratorIncludeSpecial);
            Assert.Equal("", vm.GeneratorCustomCharacters);
            Assert.Equal(20, vm.GeneratorLength);
            vm.ConfirmGeneratorSettingsCommand.Execute(null);
            Assert.False(vm.GeneratorSettingsOpen);
            Assert.Equal(20, vm.NewPassword.Length);
            Assert.Contains(vm.NewPassword, char.IsAsciiLetterLower);
            Assert.Contains(vm.NewPassword, char.IsAsciiLetterUpper);
            Assert.Contains(vm.NewPassword, char.IsAsciiDigit);
            Assert.Contains(vm.NewPassword, character => "!@#$%^&*()-_=+[]{};:,.?/\\|~".Contains(character));

            await vm.AddCommand.ExecuteAsync(null);
            Assert.Null(Assert.Single(vault.Entries()).GeneratorSettings);
        }
        finally { Directory.Delete(directory, true); }
    }

    [Fact]
    public async Task FailedReorderRestoresUiAndVaultAndUnchangedOrderDoesNotWrite()
    {
        var directory = Path.Combine(Path.GetTempPath(), "passmgr-reorder-failure-" + Guid.NewGuid());
        Directory.CreateDirectory(directory);
        try
        {
            var path = Path.Combine(directory, "vault.kdbx");
            using var vault = new VaultStore(path);
            vault.Create("test master password");
            vault.Add("Example", "alice", "secret");
            vault.Lock();
            var vm = new MainViewModel(vault, null, null) { MasterPassword = "test master password" };
            await vm.UnlockCommand.ExecuteAsync(null);
            var item = Assert.Single(vm.Entries);
            var original = item.Schemes.Select(s => s.Scheme.Id).ToArray();
            var entry = Assert.Single(vault.Entries());
            var bytes = File.ReadAllBytes(path);
            using (new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                Assert.False(vault.ReorderInputSchemes(entry.Id, original, original));
                await item.ReorderSchemesAsync(0, 0);
                Assert.Equal(bytes, File.ReadAllBytes(path));
                await item.ReorderSchemesAsync(0, 2);
                Assert.Contains("Nie udało się zapisać kolejności", vm.Result);
                Assert.Equal(original, item.Schemes.Select(s => s.Scheme.Id));
                Assert.Equal(original, Assert.Single(vault.Entries()).InputSchemeIds);
            }
            Assert.Equal(bytes, File.ReadAllBytes(path));
            Assert.False(vm.Busy);
            Assert.False(vm.Confirming);
            Assert.Throws<ArgumentException>(() => vault.ReorderInputSchemes(entry.Id, original,
                new[] { original[0], original[1], InputSchemeRules.LoginId }));
            Assert.Throws<InvalidOperationException>(() => vault.ReorderInputSchemes(entry.Id, original.Reverse().ToArray(), original));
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
