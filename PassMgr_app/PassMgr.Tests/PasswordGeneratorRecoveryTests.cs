using KeePassLib;
using KeePassLib.Keys;
using KeePassLib.Security;
using KeePassLib.Serialization;
using PassMgr.Vault;
using PassMgr.ViewModels;

namespace PassMgr.Tests;

public class PasswordGeneratorRecoveryTests
{
    private const string Password = "test master password";
    private const string Field = "PassMgr.PasswordGeneratorSettings";
    private const string Warning = "Nie udało się odczytać ustawień generatora dla części wpisów. Zastosowano ustawienia domyślne.";
    private static readonly PasswordGeneratorSettings ValidSettings = new() { Length = 32, CustomCharacters = "xyz" };

    [Theory]
    [InlineData("{\"Length\":")]
    [InlineData("{not json}")]
    [InlineData("null")]
    [InlineData("{\"Length\":\"20\"}")]
    [InlineData("{\"Length\":7}")]
    [InlineData("{\"Length\":65}")]
    [InlineData("{\"CustomCharacters\":null}")]
    [InlineData("{\"CustomCharacters\":\"\u0105\"}")]
    [InlineData("{\"IncludeLowercase\":false,\"IncludeUppercase\":false,\"IncludeDigits\":false,\"IncludeSpecial\":false,\"CustomCharacters\":\"\"}")]
    public void CorruptSettingsAreIsolatedAndPreservedDuringUnrelatedEdits(string raw)
    {
        using var fixture = new Fixture();
        fixture.SetField(raw);
        var before = File.ReadAllBytes(fixture.Path);
        fixture.Vault.Open(Password);

        var entries = fixture.Vault.Entries();
        Assert.Equal(2, entries.Count);
        var bad = entries.Single(entry => entry.Title == "Bad");
        var good = entries.Single(entry => entry.Title == "Good");
        Assert.True(bad.GeneratorSettingsInvalid);
        Assert.Null(bad.GeneratorSettings);
        Assert.Equal("alice", bad.Username);
        Assert.Equal("current", fixture.Vault.Password(bad.Id));
        Assert.Equal("previous", fixture.Vault.PreviousPassword(bad.Id));
        Assert.Equal(3, bad.InputSchemeIds!.Count);
        Assert.Equal("bob", good.Username);
        Assert.Equal("other", fixture.Vault.Password(good.Id));
        Assert.Equal(ValidSettings, good.GeneratorSettings);
        Assert.False(good.GeneratorSettingsInvalid);
        Assert.Equal(before, File.ReadAllBytes(fixture.Path));
        Assert.Equal(raw, fixture.ReadField());

        fixture.Vault.Update(bad.Id, "Renamed", "changed", "manual", false, bad.InputSchemeIds.Reverse().ToArray());
        Assert.Equal(raw, fixture.ReadField("Renamed"));
        Assert.Equal("previous", fixture.Vault.PreviousPassword(bad.Id));
        Assert.True(fixture.Vault.Entries().Single(entry => entry.Id == bad.Id).GeneratorSettingsInvalid);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public async Task UnlockWarnsOnceAndEditsOnlyRepairAfterBothConfirmations(bool biometric, bool confirmDefaults)
    {
        using var fixture = new Fixture();
        const string raw = "{\"Length\":";
        fixture.SetField(raw);
        var auth = new FakeBiometric();
        var vm = new MainViewModel(fixture.Vault, null, auth) { MasterPassword = Password };
        var warningCount = 0;
        vm.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(vm.Result) && vm.Result == Warning) warningCount++;
        };
        if (biometric) await vm.UnlockBiometricCommand.ExecuteAsync(null);
        else await vm.UnlockCommand.ExecuteAsync(null);
        Assert.True(vm.Unlocked);
        Assert.True(fixture.Vault.IsOpen);
        Assert.Equal(2, vm.Entries.Count);
        Assert.Equal(OperationMessageKind.Warning, vm.ResultKind);
        Assert.Equal(Warning, vm.Result);
        vm.SetResult("");
        vm.Search = "Bad";
        vm.Search = "";
        Assert.Equal("", vm.Result);
        Assert.Equal(1, warningCount);
        vm.LockCommand.Execute(null);
        if (biometric) await vm.UnlockBiometricCommand.ExecuteAsync(null);
        else
        {
            vm.MasterPassword = Password;
            await vm.UnlockCommand.ExecuteAsync(null);
        }
        Assert.Equal(2, warningCount);

        vm.Entries.Single(entry => entry.Title == "Bad").EditCommand.Execute(null);
        Assert.Equal("Generuj hasło — 20 znaków", vm.GenerateButtonText);
        vm.OpenGeneratorSettings();
        vm.GeneratorLength = 28;
        vm.CancelGeneratorSettingsCommand.Execute(null);
        vm.NewTitle = "Renamed";
        vm.NewUsername = "changed";
        vm.NewPassword = "manual";
        vm.InputSchemeSelections[0].Selected = false;
        await vm.AddCommand.ExecuteAsync(null);
        Assert.Equal(raw, fixture.ReadField("Renamed"));

        vm.Entries.Single(entry => entry.Title == "Renamed").EditCommand.Execute(null);
        vm.GenerateCommand.Execute(null);
        await vm.AddCommand.ExecuteAsync(null);
        Assert.Equal(raw, fixture.ReadField("Renamed"));

        vm.Entries.Single(entry => entry.Title == "Renamed").EditCommand.Execute(null);
        vm.OpenGeneratorSettings();
        vm.GeneratorLength = 28;
        vm.ConfirmGeneratorSettingsCommand.Execute(null);
        vm.CancelAddCommand.Execute(null);
        Assert.Equal(raw, fixture.ReadField("Renamed"));

        vm.Entries.Single(entry => entry.Title == "Renamed").EditCommand.Execute(null);
        vm.OpenGeneratorSettings();
        if (!confirmDefaults) vm.GeneratorLength = 28;
        vm.ConfirmGeneratorSettingsCommand.Execute(null);
        await vm.AddCommand.ExecuteAsync(null);
        var repaired = fixture.Vault.Entries().Single(entry => entry.Title == "Renamed");
        Assert.False(repaired.GeneratorSettingsInvalid);
        Assert.Equal(confirmDefaults ? null : 28, repaired.GeneratorSettings?.Length);
        Assert.NotEqual(raw, fixture.ReadField("Renamed"));
        Assert.Equal(ValidSettings, fixture.Vault.Entries().Single(entry => entry.Title == "Good").GeneratorSettings);
        vm.LockCommand.Execute(null);
        vm.MasterPassword = Password;
        await vm.UnlockCommand.ExecuteAsync(null);
        Assert.True(vm.Unlocked);
        Assert.Equal("", vm.Result);
        Assert.Equal(2, warningCount);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    public async Task MissingOrEmptySettingsDoNotWarn(string? raw)
    {
        using var fixture = new Fixture();
        if (raw is not null) fixture.SetField(raw);
        var vm = new MainViewModel(fixture.Vault, null, null) { MasterPassword = Password };
        await vm.UnlockCommand.ExecuteAsync(null);
        Assert.True(vm.Unlocked);
        Assert.Equal("", vm.Result);
        Assert.False(fixture.Vault.Entries().Single(entry => entry.Title == "Bad").GeneratorSettingsInvalid);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task OtherReadFailuresCloseVaultAndClearPartiallyLoadedSession(bool biometric)
    {
        using var fixture = new Fixture();
        fixture.Mutate(db =>
        {
            var entry = new PwEntry(true, true);
            entry.Strings.Set("PassMgr.EntryType", new ProtectedString(false, "SavedTextContent"));
            db.RootGroup.AddEntry(entry, true);
        });
        var states = new List<bool>();
        var vm = new MainViewModel(fixture.Vault, null, new FakeBiometric(), states.Add) { MasterPassword = Password };
        if (biometric) await vm.UnlockBiometricCommand.ExecuteAsync(null);
        else await vm.UnlockCommand.ExecuteAsync(null);
        Assert.False(vm.Unlocked);
        Assert.True(vm.Locked);
        Assert.False(fixture.Vault.IsOpen);
        Assert.False(vm.Busy);
        Assert.False(vm.Unlocking);
        Assert.Empty(vm.Entries);
        Assert.Empty(vm.SavedContents);
        Assert.Equal(new[] { true, false }, states);
        Assert.Contains("Nie udało się", vm.Result);
        Assert.Throws<InvalidOperationException>(() => fixture.Vault.Entries());
    }

    private sealed class FakeBiometric : IBiometricUnlock
    {
        public bool IsSupported => true;
        public bool IsEnabled => true;
        public Task WaitUntilReadyAsync() => Task.CompletedTask;
        public Task EnableAsync(string masterPassword) => Task.CompletedTask;
        public Task<string> AuthenticateAsync() => Task.FromResult(Password);
        public void Disable() { }
    }

    private sealed class Fixture : IDisposable
    {
        private readonly string _directory = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "passmgr-recovery-" + Guid.NewGuid());
        public string Path => System.IO.Path.Combine(_directory, "vault.kdbx");
        public VaultStore Vault { get; }

        public Fixture()
        {
            Directory.CreateDirectory(_directory);
            Vault = new VaultStore(Path);
            Vault.Create(Password);
            Vault.Add("Bad", "alice", "previous");
            var bad = Vault.Entries().Single();
            Vault.Update(bad.Id, bad.Title, bad.Username, "current", true);
            Vault.Add("Good", "bob", "other", Vault.DefaultEntrySchemeIds(), ValidSettings);
            Vault.Lock();
        }

        public void SetField(string value) => Mutate(db =>
            Find(db, "Bad").Strings.Set(Field, new ProtectedString(true, value)));

        public string? ReadField(string title = "Bad")
        {
            string? value = null;
            Inspect(db => value = Find(db, title).Strings.Get(Field)?.ReadString(), false);
            return value;
        }

        public void Mutate(Action<PwDatabase> action) => Inspect(action, true);

        private void Inspect(Action<PwDatabase> action, bool save)
        {
            var key = new CompositeKey();
            key.AddUserKey(new KcpPassword(Password));
            var db = new PwDatabase();
            try
            {
                db.Open(IOConnectionInfo.FromPath(Path), key, null);
                action(db);
                if (save)
                {
                    using var output = new MemoryStream();
                    new KdbxFile(db).Save(output, null, KdbxFormat.Default, null);
                    File.WriteAllBytes(Path, output.ToArray());
                }
            }
            finally { db.Close(); }
        }

        private static PwEntry Find(PwDatabase db, string title) =>
            db.RootGroup.GetEntries(true).Single(entry => entry.Strings.ReadSafe(PwDefs.TitleField) == title);

        public void Dispose()
        {
            Vault.Dispose();
            Directory.Delete(_directory, true);
        }
    }
}
