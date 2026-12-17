using System.Text;
using KeePassLib;
using KeePassLib.Keys;
using KeePassLib.Serialization;
using PassMgr.Ble;
using PassMgr.Vault;

namespace PassMgr.Tests;

public class QuickActionVaultTests
{
    [Fact]
    public void ActionsAreEncryptedPersistedAndHiddenFromLoginSearch()
    {
        var directory = NewDirectory();
        try
        {
            var path = Path.Combine(directory, "vault.kdbx");
            using var vault = new VaultStore(path);
            vault.Create("test master password");
            vault.Add("Normal", "alice", "secret");
            var actions = Enumerable.Range(0, 5).Select(i => Action("Action " + i, i,
                new QuickActionStep(QuickActionStepType.Text, Text: "private " + i))).ToArray();
            vault.SaveQuickActions(actions);
            Assert.Single(vault.Entries());
            Assert.True(vault.QuickActions().Count == 5);
            Assert.True(vault.QuickActions().Select(a => a.Order).Distinct().Count() == 5);

            var protectedEntry = GetQuickActionEntry(path);
            Assert.True(protectedEntry.Strings.Get("PassMgr.QuickAction")!.IsProtected);
            var encrypted = File.ReadAllBytes(path);
            Assert.DoesNotContain("private 0", Encoding.UTF8.GetString(encrypted));

            vault.Lock();
            vault.Open("test master password");
            Assert.Equal(actions.Select(a => a.Id), vault.QuickActions().Select(a => a.Id));
            Assert.Equal("private 4", vault.QuickActions()[4].Steps[0].Text);
            Assert.Throws<ArgumentException>(() => vault.SaveQuickActions(
                Enumerable.Range(0, 6).Select(i => Action("Too many " + i, i,
                    new QuickActionStep(QuickActionStepType.Key, "A"))).ToArray()));
        }
        finally { Directory.Delete(directory, true); }
    }

    [Fact]
    public void RestoreReplacesDatabaseAndKeepsSafetyCopyAndSupportsLegacyBackup()
    {
        var directory = NewDirectory();
        try
        {
            var path = Path.Combine(directory, "vault.kdbx");
            using var vault = new VaultStore(path);
            vault.Create("test master password");
            vault.Add("Original", "alice", "one");
            vault.SaveQuickActions(new[] { Action("Macro", 0,
                new QuickActionStep(QuickActionStepType.Shortcut, "ESC", new[] { "CTRL" })) });
            byte[] actionBackup;
            using (var buffer = new MemoryStream()) { vault.Export(buffer); actionBackup = buffer.ToArray(); }

            vault.Add("Temporary", "bob", "two");
            vault.SaveQuickActions(new[]
            {
                Action("Changed", 0, new QuickActionStep(QuickActionStepType.Key, "ENTER"))
            });
            string safetyCopy;
            using (var backup = new MemoryStream(actionBackup))
                safetyCopy = vault.RestoreBackup(backup, "test master password");

            Assert.True(File.Exists(safetyCopy));
            Assert.Single(vault.Entries());
            Assert.Equal("Original", Assert.Single(vault.Entries()).Title);
            Assert.Equal("Macro", Assert.Single(vault.QuickActions()).Label);
            using var restored = new VaultStore(safetyCopy);
            restored.Open("test master password");
            Assert.Equal("Temporary", restored.Entries().Last().Title);
            Assert.Equal("Changed", Assert.Single(restored.QuickActions()).Label);

            var legacyPath = Path.Combine(directory, "legacy.kdbx");
            using var legacy = new VaultStore(legacyPath);
            legacy.Create("test master password");
            legacy.Add("Legacy", "carol", "old");
            byte[] legacyBackup;
            using (var buffer = new MemoryStream()) { legacy.Export(buffer); legacyBackup = buffer.ToArray(); }
            using (var backup = new MemoryStream(legacyBackup))
                vault.RestoreBackup(backup, "test master password");
            Assert.Equal("Legacy", Assert.Single(vault.Entries()).Title);
            Assert.Empty(vault.QuickActions());
        }
        finally { Directory.Delete(directory, true); }
    }

    [Fact]
    public void InvalidBackupDoesNotChangeOpenDatabaseOrFile()
    {
        var directory = NewDirectory();
        try
        {
            var path = Path.Combine(directory, "vault.kdbx");
            using var vault = new VaultStore(path);
            vault.Create("test master password");
            vault.Add("Keep", "alice", "secret");
            var before = File.ReadAllBytes(path);
            Assert.ThrowsAny<Exception>(() => vault.RestoreBackup(
                new MemoryStream(new byte[] { 1, 2, 3, 4 }), "test master password"));
            Assert.Equal(before, File.ReadAllBytes(path));
            Assert.Equal("Keep", Assert.Single(vault.Entries()).Title);
            Assert.ThrowsAny<Exception>(() => vault.RestoreBackup(
                new MemoryStream(before), "incorrect password"));
            Assert.Equal(before, File.ReadAllBytes(path));
        }
        finally { Directory.Delete(directory, true); }
    }

    private static QuickAction Action(string label, int order, params QuickActionStep[] steps) =>
        new(Guid.NewGuid(), label, order, steps);

    private static PwEntry GetQuickActionEntry(string path)
    {
        var database = new PwDatabase();
        try
        {
            var key = new CompositeKey();
            key.AddUserKey(new KcpPassword("test master password"));
            database.Open(IOConnectionInfo.FromPath(path), key, null);
            return database.RootGroup.GetEntries(true)
                .First(entry => entry.Strings.ReadSafe("PassMgr.EntryType") == "QuickAction").CloneDeep();
        }
        finally { database.Close(); }
    }

    private static string NewDirectory()
    {
        var directory = Path.Combine(Path.GetTempPath(), "passmgr-quick-action-" + Guid.NewGuid());
        Directory.CreateDirectory(directory);
        return directory;
    }
}
