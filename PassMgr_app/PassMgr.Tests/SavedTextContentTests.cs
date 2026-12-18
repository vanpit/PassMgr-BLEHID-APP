using System.Text;
using KeePassLib;
using KeePassLib.Keys;
using KeePassLib.Serialization;
using PassMgr.Ble;
using PassMgr.Vault;
using PassMgr.ViewModels;

namespace PassMgr.Tests;

public class SavedTextContentTests
{
    [Fact]
    public void ContentsPreserveExactTextAndSurviveVaultWritesExportAndRestore()
    {
        var directory = NewDirectory();
        try
        {
            var path = Path.Combine(directory, "vault.kdbx");
            using var vault = new VaultStore(path);
            vault.Create("test master password");
            vault.Add("Login", "alice", "secret");
            var name = "  Notes  ";
            var text = " \tfirst\r\nsecond\nthird\rlast  ";
            vault.SaveTextContent(name, text);

            var saved = Assert.Single(vault.SavedTextContents());
            Assert.Equal(name, saved.Name);
            Assert.Equal(text, saved.Content);
            Assert.Equal("  first second third last  ", saved.Preview);
            Assert.Single(vault.Entries());

            var protectedEntry = GetSavedTextContentEntry(path);
            Assert.True(protectedEntry.Strings.Get("PassMgr.SavedTextContent")!.IsProtected);
            var encrypted = File.ReadAllBytes(path);
            Assert.DoesNotContain(name, Encoding.UTF8.GetString(encrypted));
            Assert.DoesNotContain(text, Encoding.UTF8.GetString(encrypted));

            vault.SaveTextContent("  notes  ", "replacement", true);
            Assert.Single(vault.SavedTextContents());
            Assert.Equal("replacement", Assert.Single(vault.SavedTextContents()).Content);
            Assert.Throws<InvalidOperationException>(() => vault.SaveTextContent("  NOTES  ", "duplicate"));

            vault.SaveTextContent("Second", "text");
            vault.SaveQuickActions(Array.Empty<QuickAction>());
            Assert.Equal(new[] { "  notes  ", "Second" }, vault.SavedTextContents().Select(item => item.Name));

            using var export = new MemoryStream();
            vault.Export(export);
            using var backup = new MemoryStream(export.ToArray());
            vault.RestoreBackup(backup, "test master password");
            Assert.Equal("replacement", vault.SavedTextContents()[0].Content);

            vault.Lock();
            vault.Open("test master password");
            Assert.Equal(new[] { "  notes  ", "Second" }, vault.SavedTextContents().Select(item => item.Name));
            vault.DeleteTextContent("SECOND");
            Assert.Single(vault.SavedTextContents());
            vault.DeleteTextContent("  NOTES  ");
            Assert.Empty(vault.SavedTextContents());
        }
        finally { Directory.Delete(directory, true); }
    }

    [Fact]
    public void LegacyVaultWithoutSavedContentsOpensWithAnEmptyCollection()
    {
        var directory = NewDirectory();
        try
        {
            var path = Path.Combine(directory, "legacy.kdbx");
            using var vault = new VaultStore(path);
            vault.Create("test master password");
            vault.Add("Legacy", "alice", "secret");
            vault.Lock();
            vault.Open("test master password");

            Assert.Empty(vault.SavedTextContents());
            Assert.Equal("Legacy", Assert.Single(vault.Entries()).Title);
        }
        finally { Directory.Delete(directory, true); }
    }

    [Fact]
    public async Task BlankNamesAndEmptyTextCannotBeSaved()
    {
        var directory = NewDirectory();
        try
        {
            using var vault = new VaultStore(Path.Combine(directory, "vault.kdbx"));
            vault.Create("test master password");
            var vm = new MainViewModel(vault, null, null)
            {
                Unlocked = true,
                TextDrawerOpen = true,
                DrawerText = "text",
                SavedContentName = " \t "
            };
            vm.OpenSavedContents();
            Assert.False(vm.CanSaveTextContent);
            await vm.SaveSavedTextContentAsync();
            Assert.Empty(vault.SavedTextContents());

            vm.SavedContentName = "Named";
            vm.DrawerText = "";
            Assert.False(vm.CanSaveTextContent);
            await vm.SaveSavedTextContentAsync();
            Assert.Empty(vault.SavedTextContents());
            Assert.Throws<ArgumentException>(() => vault.SaveTextContent("\t", "text"));
            Assert.Throws<ArgumentException>(() => vault.SaveTextContent("Named", ""));
        }
        finally { Directory.Delete(directory, true); }
    }

    [Fact]
    public async Task DrawerCanSaveOverwriteLoadDeleteAndClearContentsOnLock()
    {
        var directory = NewDirectory();
        try
        {
            using var vault = new VaultStore(Path.Combine(directory, "vault.kdbx"));
            vault.Create("test master password");
            var vm = new MainViewModel(vault, null, null)
            {
                Unlocked = true,
                TextDrawerOpen = true,
                DrawerText = "text\twith\r\nexact whitespace",
                SavedContentName = "Template"
            };

            vm.OpenSavedContents();
            Assert.True(vm.CanSaveTextContent);
            await vm.SaveSavedTextContentAsync();
            Assert.True(vm.SavedContentsOpen);
            Assert.Equal("text\twith\r\nexact whitespace", vm.DrawerText);
            Assert.Equal("", vm.SavedContentName);
            Assert.Equal("text\twith\r\nexact whitespace", Assert.Single(vm.SavedContents).Content);

            vm.SavedContentName = "template";
            vm.DrawerText = "updated";
            await vm.SaveSavedTextContentAsync();
            Assert.True(vm.SavedContentOverwriteConfirming);
            Assert.Equal("text\twith\r\nexact whitespace", Assert.Single(vault.SavedTextContents()).Content);
            await vm.ConfirmSavedTextContentOverwriteAsync();
            Assert.False(vm.SavedContentOverwriteConfirming);
            Assert.Equal("updated", Assert.Single(vault.SavedTextContents()).Content);
            Assert.True(vm.SavedContentsOpen);

            vm.LoadSavedTextContent(Assert.Single(vm.SavedContents));
            Assert.Equal("updated", vm.DrawerText);
            Assert.False(vm.SavedContentsOpen);
            Assert.True(vm.TextDrawerOpen);

            vm.OpenSavedContents();
            vm.PrepareSavedTextContentDelete(Assert.Single(vm.SavedContents));
            Assert.True(vm.SavedContentDeleteConfirming);
            Assert.Single(vault.SavedTextContents());
            await vm.ConfirmSavedTextContentDeleteAsync();
            Assert.Empty(vault.SavedTextContents());
            Assert.True(vm.SavedContentsOpen);

            vm.SavedContentName = "Sensitive name";
            vm.DrawerText = "Sensitive body";
            await vm.SaveSavedTextContentAsync();
            vm.LockCommand.Execute(null);
            Assert.False(vault.IsOpen);
            Assert.Empty(vm.SavedContents);
            Assert.False(vm.SavedContentsOpen);
            Assert.Equal("", vm.SavedContentName);
            Assert.Equal("", vm.SavedContentMessage);
            Assert.Equal("", vm.DrawerText);
        }
        finally { Directory.Delete(directory, true); }
    }

    private static PwEntry GetSavedTextContentEntry(string path)
    {
        var database = new PwDatabase();
        try
        {
            var key = new CompositeKey();
            key.AddUserKey(new KcpPassword("test master password"));
            database.Open(IOConnectionInfo.FromPath(path), key, null);
            return database.RootGroup.GetEntries(true)
                .First(entry => entry.Strings.ReadSafe("PassMgr.EntryType") == "SavedTextContent").CloneDeep();
        }
        finally { database.Close(); }
    }

    private static string NewDirectory()
    {
        var directory = Path.Combine(Path.GetTempPath(), "passmgr-saved-content-" + Guid.NewGuid());
        Directory.CreateDirectory(directory);
        return directory;
    }
}
