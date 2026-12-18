using System.Text.Json;
using KeePassLib;
using KeePassLib.Keys;
using KeePassLib.Security;
using KeePassLib.Serialization;
using PassMgr.Ble;
using PassMgr.Vault;
using PassMgr.ViewModels;

namespace PassMgr.Tests;

public class InputSchemeMigrationTests
{
    private const string Password = "test master password";
    private const string ImportedField = "PassMgr.ImportedFactorySchemeIds";
    private const string DefaultsField = "PassMgr.DefaultEntrySchemeIds";
    private const string SchemeField = "PassMgr.InputScheme";
    private const string BindingsField = "PassMgr.InputSchemeIds";

    [Fact]
    public void NewVaultInitializesFactoryRegistryAndIndependentDefaults()
    {
        WithVault((path, vault) =>
        {
            var schemes = vault.InputSchemes();
            Assert.Equal(10, schemes.Count);
            Assert.Equal(InputSchemeRules.CreateDefaults().Select(s => s.Id), schemes.Select(s => s.Id));
            Assert.Equal(new[] { InputSchemeRules.LoginPasswordEnterId, InputSchemeRules.PasswordId, InputSchemeRules.OldPasswordId },
                vault.DefaultEntrySchemeIds());
            vault.Add("First", "alice", "secret");
            vault.Add("Empty", "alice", "secret", Array.Empty<Guid>());
            vault.Lock();

            var before = File.ReadAllBytes(path);
            Inspect(path, db =>
            {
                var ids = ReadIds(db, ImportedField);
                Assert.Equal(10, ids.Length);
                Assert.Equal(10, ids.Distinct().Count());
            });
            vault.Open(Password);
            Assert.Equal(before, File.ReadAllBytes(path));
            Assert.Empty(vault.Entries().Single(e => e.Title == "Empty").InputSchemeIds!);
            Assert.Equal(3, vault.Entries().Single(e => e.Title == "First").InputSchemeIds!.Count);
        });
    }

    [Fact]
    public void EightSchemeVaultMigratesOnceWithoutChangingEntriesOrExistingDefinitions()
    {
        WithVault((path, vault) =>
        {
            var assignments = new[] { InputSchemeRules.PasswordId, InputSchemeRules.LoginPasswordEnterId };
            vault.Add("Existing", "alice", "secret", assignments);
            vault.Add("Empty", "alice", "secret", Array.Empty<Guid>());
            vault.Lock();
            Mutate(path, db =>
            {
                db.CustomData.Remove(ImportedField);
                db.CustomData.Remove(DefaultsField);
                foreach (var entry in SchemeEntries(db).Where(e =>
                             ReadScheme(e).Id == InputSchemeRules.LoginId || ReadScheme(e).Id == InputSchemeRules.LoginEnterId).ToArray())
                    entry.ParentGroup.Entries.Remove(entry);
                var existing = SchemeEntries(db).Single(e => ReadScheme(e).Id == InputSchemeRules.PasswordId);
                WriteScheme(existing, ReadScheme(existing) with { Name = "Zmieniony", BackgroundColor = "#123456" });
            });
            vault.Open(Password);
            Assert.Equal(10, vault.InputSchemes().Count);
            var edited = vault.InputSchemes().Single(s => s.Id == InputSchemeRules.PasswordId);
            Assert.Equal("Zmieniony", edited.Name);
            Assert.Equal("#123456", edited.BackgroundColor);
            Assert.Equal(assignments, vault.Entries().Single(e => e.Title == "Existing").InputSchemeIds);
            Assert.Empty(vault.Entries().Single(e => e.Title == "Empty").InputSchemeIds!);
            Assert.Equal(3, vault.DefaultEntrySchemeIds().Count);
            vault.Lock();
            var migrated = File.ReadAllBytes(path);
            Inspect(path, db => Assert.Equal(10, ReadIds(db, ImportedField).Length));
            vault.Open(Password);
            Assert.Equal(migrated, File.ReadAllBytes(path));
        });
    }

    [Fact]
    public void RegistryRespectsDeletedAndEditedSchemesAndKeepsUserSchemes()
    {
        WithVault((path, vault) =>
        {
            vault.Lock();
            var userId = Guid.NewGuid();
            Mutate(path, db =>
            {
                var removed = SchemeEntries(db).Single(e => ReadScheme(e).Id == InputSchemeRules.PasswordId);
                removed.ParentGroup.Entries.Remove(removed);
                var edited = SchemeEntries(db).Single(e => ReadScheme(e).Id == InputSchemeRules.LoginId);
                WriteScheme(edited, ReadScheme(edited) with
                {
                    Name = "Mój login",
                    Icon = "KeyOutline",
                    Operations = new[] { new InputSchemeOperation(InputSchemeOperationType.Enter) }
                });
                var custom = new PwEntry(true, true);
                custom.Strings.Set("PassMgr.EntryType", new ProtectedString(false, "InputScheme"));
                WriteScheme(custom, new InputScheme(userId, "Własny", new[] { new InputSchemeOperation(InputSchemeOperationType.Tab) },
                    "#123456", "KeyOutline", 10));
                db.RootGroup.AddEntry(custom, true);
                db.CustomData.Set(ImportedField, JsonSerializer.Serialize(ReadIds(db, ImportedField)
                    .Where(id => id != InputSchemeRules.LoginEnterId && id != InputSchemeRules.LoginId).ToArray()));
                var newFactory = SchemeEntries(db).Single(e => ReadScheme(e).Id == InputSchemeRules.LoginEnterId);
                newFactory.ParentGroup.Entries.Remove(newFactory);
            });
            vault.Open(Password);
            var schemes = vault.InputSchemes();
            Assert.DoesNotContain(schemes, s => s.Id == InputSchemeRules.PasswordId);
            Assert.Contains(schemes, s => s.Id == userId);
            Assert.Single(schemes, s => s.Id == InputSchemeRules.LoginEnterId);
            var modified = schemes.Single(s => s.Id == InputSchemeRules.LoginId);
            Assert.Equal("Mój login", modified.Name);
            Assert.Equal("KeyOutline", modified.Icon);
            Assert.Equal(InputSchemeOperationType.Enter, Assert.Single(modified.Operations).Type);
            Assert.Equal(InputSchemeRules.LoginEnterId, schemes.Last().Id);
            vault.Lock();
            Inspect(path, db =>
            {
                Assert.Contains(InputSchemeRules.PasswordId, ReadIds(db, ImportedField));
                Assert.Contains(InputSchemeRules.LoginId, ReadIds(db, ImportedField));
                Assert.DoesNotContain(userId, ReadIds(db, ImportedField));
            });
        });
    }

    [Fact]
    public void LegacyVaultAndEmptyCatalogWithRegistryAreHandledSeparately()
    {
        WithVault((path, vault) =>
        {
            vault.Add("Legacy", "alice", "secret");
            vault.Lock();
            Mutate(path, db =>
            {
                foreach (var entry in SchemeEntries(db).ToArray()) entry.ParentGroup.Entries.Remove(entry);
                db.CustomData.Remove(ImportedField);
                db.CustomData.Remove(DefaultsField);
                db.RootGroup.GetEntries(true).Single().Strings.Remove(BindingsField);
            });
            vault.Open(Password);
            Assert.Equal(10, vault.InputSchemes().Count);
            Assert.Equal(3, Assert.Single(vault.Entries()).InputSchemeIds!.Count);
            vault.Lock();
            Mutate(path, db =>
            {
                foreach (var entry in SchemeEntries(db).ToArray()) entry.ParentGroup.Entries.Remove(entry);
                db.CustomData.Set(DefaultsField, "[]");
            });
            vault.Open(Password);
            Assert.Empty(vault.InputSchemes());
            Assert.Empty(vault.DefaultEntrySchemeIds());
            vault.Add("New", "bob", "secret");
            Assert.Empty(vault.Entries().Single(e => e.Title == "New").InputSchemeIds!);
            Assert.Equal(3, vault.Entries().Single(e => e.Title == "Legacy").InputSchemeIds!.Count);
        });
    }

    [Fact]
    public void ChangedDefaultsAffectOnlyNewEntriesAndSurviveOtherSavesAndExport()
    {
        WithVault((path, vault) =>
        {
            vault.Add("Before", "alice", "secret");
            vault.Lock();
            var defaults = new[] { InputSchemeRules.LoginEnterId, InputSchemeRules.LoginId };
            Mutate(path, db => db.CustomData.Set(DefaultsField, JsonSerializer.Serialize(defaults)));
            vault.Open(Password);
            vault.Add("After", "bob", "secret");
            Assert.Equal(defaults, vault.Entries().Single(e => e.Title == "After").InputSchemeIds);
            Assert.Equal(3, vault.Entries().Single(e => e.Title == "Before").InputSchemeIds!.Count);
            vault.SaveTextContent("Test", "content");
            using var exported = new MemoryStream();
            vault.Export(exported);
            var exportPath = Path.Combine(Path.GetDirectoryName(path)!, "export.kdbx");
            File.WriteAllBytes(exportPath, exported.ToArray());
            using var restored = new VaultStore(exportPath);
            restored.Open(Password);
            Assert.Equal(defaults, restored.DefaultEntrySchemeIds());
            Inspect(exportPath, db => Assert.Equal(10, ReadIds(db, ImportedField).Length));
        });
    }

    [Fact]
    public void NewFactorySchemesGenerateLoginAndLoginEnter()
    {
        var schemes = InputSchemeRules.CreateDefaults();
        var login = schemes.Single(s => s.Id == InputSchemeRules.LoginId);
        var loginEnter = schemes.Single(s => s.Id == InputSchemeRules.LoginEnterId);
        Assert.Equal("#4F46E5", login.BackgroundColor);
        Assert.Equal("#0E7490", loginEnter.BackgroundColor);
        Assert.Equal("AccountOutline", login.Icon);
        Assert.Equal("AccountOutline", loginEnter.Icon);
        var steps = InputSchemeRules.ToQuickActionSteps(login, "alice", "secret", null);
        Assert.Equal(new[] { new QuickActionStep(QuickActionStepType.Text, Text: "alice") }, steps);
        steps = InputSchemeRules.ToQuickActionSteps(loginEnter, "alice", "secret", null);
        Assert.Equal(new[] { new QuickActionStep(QuickActionStepType.Text, Text: "alice"),
            new QuickActionStep(QuickActionStepType.Key, "ENTER") }, steps);
    }

    [Fact]
    public async Task EntryEditorUsesDatabaseDefaultsAndPreservesAssignmentOrder()
    {
        var directory = Path.Combine(Path.GetTempPath(), "passmgr-scheme-ui-" + Guid.NewGuid());
        Directory.CreateDirectory(directory);
        try
        {
            var path = Path.Combine(directory, "vault.kdbx");
            using var vault = new VaultStore(path);
            vault.Create(Password);
            vault.Lock();
            var defaults = new[] { InputSchemeRules.LoginEnterId, InputSchemeRules.LoginId };
            Mutate(path, db => db.CustomData.Set(DefaultsField, JsonSerializer.Serialize(defaults)));
            var vm = new MainViewModel(vault, null, null) { MasterPassword = Password };
            await vm.UnlockCommand.ExecuteAsync(null);
            vm.BeginAddCommand.Execute(null);
            Assert.Equal(defaults.Order(), vm.InputSchemeSelections.Where(s => s.Selected).Select(s => s.Scheme.Id).Order());
            vm.NewTitle = "Example";
            vm.NewUsername = "alice";
            vm.NewPassword = "secret";
            await vm.AddCommand.ExecuteAsync(null);
            Assert.Equal(defaults, Assert.Single(vault.Entries()).InputSchemeIds);
            Assert.Equal(defaults, Assert.Single(vm.Entries).Schemes.Select(s => s.Scheme.Id));
            Assert.Single(vm.Entries).EditCommand.Execute(null);
            await vm.AddCommand.ExecuteAsync(null);
            Assert.Equal(defaults, Assert.Single(vault.Entries()).InputSchemeIds);
        }
        finally { Directory.Delete(directory, true); }
    }

    private static void WithVault(Action<string, VaultStore> test)
    {
        var directory = Path.Combine(Path.GetTempPath(), "passmgr-scheme-test-" + Guid.NewGuid());
        Directory.CreateDirectory(directory);
        try
        {
            var path = Path.Combine(directory, "vault.kdbx");
            using var vault = new VaultStore(path);
            vault.Create(Password);
            test(path, vault);
        }
        finally { Directory.Delete(directory, true); }
    }

    private static IEnumerable<PwEntry> SchemeEntries(PwDatabase db) =>
        db.RootGroup.GetEntries(true).Where(e => e.Strings.ReadSafe("PassMgr.EntryType") == "InputScheme");

    private static InputScheme ReadScheme(PwEntry entry) =>
        JsonSerializer.Deserialize<InputScheme>(entry.Strings.ReadSafe(SchemeField))!;

    private static void WriteScheme(PwEntry entry, InputScheme scheme) =>
        entry.Strings.Set(SchemeField, new ProtectedString(true, JsonSerializer.Serialize(scheme)));

    private static Guid[] ReadIds(PwDatabase db, string field) =>
        JsonSerializer.Deserialize<Guid[]>(db.CustomData.Get(field))!;

    private static void Inspect(string path, Action<PwDatabase> action, bool save = false)
    {
        var key = new CompositeKey();
        key.AddUserKey(new KcpPassword(Password));
        var db = new PwDatabase();
        try
        {
            db.Open(IOConnectionInfo.FromPath(path), key, null);
            action(db);
            if (save)
            {
                using var output = new MemoryStream();
                new KdbxFile(db).Save(output, null, KdbxFormat.Default, null);
                File.WriteAllBytes(path, output.ToArray());
            }
        }
        finally { db.Close(); }
    }

    private static void Mutate(string path, Action<PwDatabase> action) => Inspect(path, action, true);
}
