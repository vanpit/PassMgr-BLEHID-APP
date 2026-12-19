using System.Text;
using KeePassLib;
using KeePassLib.Keys;
using KeePassLib.Serialization;
using PassMgr.Ble;
using PassMgr.Vault;

namespace PassMgr.Tests;

public class VaultTests
{
    [Fact]
    public void InputSchemesInitializeOnceAndEntriesReceiveThreeDefaultBindings()
    {
        var directory = Path.Combine(Path.GetTempPath(), "passmgr-scheme-" + Guid.NewGuid());
        Directory.CreateDirectory(directory);
        try
        {
            var path = Path.Combine(directory, "vault.kdbx");
            using var vault = new VaultStore(path);
            vault.Create("test master password");
            Assert.Equal(10, vault.InputSchemes().Count);
            vault.Add("Example", "alice", "secret");
            var entry = Assert.Single(vault.Entries());
            Assert.Equal(
                new[] { InputSchemeRules.LoginPasswordEnterId, InputSchemeRules.PasswordId, InputSchemeRules.OldPasswordId },
                entry.InputSchemeIds);
            vault.Lock();
            vault.Open("test master password");
            Assert.Equal(10, vault.InputSchemes().Count);
            Assert.Equal(3, Assert.Single(vault.Entries()).InputSchemeIds!.Count);
        }
        finally { Directory.Delete(directory, true); }
    }
    [Fact]
    public void EditedAndRotatedPasswordsSurviveReopenAndExport()
    {
        var directory = Path.Combine(Path.GetTempPath(), "passmgr-test-" + Guid.NewGuid());
        Directory.CreateDirectory(directory);
        try
        {
            var path = Path.Combine(directory, "vault.kdbx");
            using var vault = new VaultStore(path);
            vault.Create("test master password");
            vault.Add("Original", "alice", "initial-secret");
            var id = Assert.Single(vault.Entries()).Id;
            Assert.False(Assert.Single(vault.Entries()).HasPreviousPassword);
            Assert.Throws<InvalidOperationException>(() => vault.PreviousPassword(id));

            vault.Update(id, "Updated", "bob", "manual-secret", false);
            Assert.False(Assert.Single(vault.Entries()).HasPreviousPassword);
            vault.Update(id, "Updated", "bob", "generated-one", true);
            Assert.Equal("manual-secret", vault.PreviousPassword(id));
            Assert.True(Assert.Single(vault.Entries()).HasPreviousPassword);
            vault.Update(id, "Updated", "bob", "generated-two", true);
            Assert.Equal("generated-one", vault.PreviousPassword(id));
            vault.Update(id, "Updated", "bob", "manual-again", false);
            Assert.Equal("generated-one", vault.PreviousPassword(id));
            vault.Lock();
            vault.Open("test master password");
            var entry = Assert.Single(vault.Entries());
            Assert.Equal("Updated", entry.Title);
            Assert.Equal("bob", entry.Username);
            Assert.True(entry.HasPreviousPassword);
            Assert.Equal("manual-again", vault.Password(id));
            Assert.Equal("generated-one", vault.PreviousPassword(id));

            using var export = new MemoryStream();
            vault.Export(export);
            Assert.DoesNotContain("generated-one", Encoding.UTF8.GetString(export.ToArray()));
            var exportedPath = Path.Combine(directory, "export.kdbx");
            File.WriteAllBytes(exportedPath, export.ToArray());
            using var exported = new VaultStore(exportedPath);
            exported.Open("test master password");
            Assert.Equal("generated-one", exported.PreviousPassword(id));
            var key = new CompositeKey();
            key.AddUserKey(new KcpPassword("test master password"));
            var database = new PwDatabase();
            database.Open(IOConnectionInfo.FromPath(exportedPath), key, null);
            Assert.True(database.RootGroup.FindEntry(id, true).Strings.Get("PassMgr.PreviousPassword").IsProtected);
            database.Close();
        }
        finally { Directory.Delete(directory, true); }
    }

    [Fact]
    public void FailedEditLeavesOriginalEntryIntact()
    {
        if (!OperatingSystem.IsWindows()) return;
        var directory = Path.Combine(Path.GetTempPath(), "passmgr-test-" + Guid.NewGuid());
        Directory.CreateDirectory(directory);
        try
        {
            var path = Path.Combine(directory, "vault.kdbx");
            using var vault = new VaultStore(path);
            vault.Create("test master password");
            vault.Add("Original", "alice", "old-secret");
            var id = Assert.Single(vault.Entries()).Id;
            using (new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.None))
            {
                var error = Record.Exception(() => vault.Update(id, "Changed", "bob", "new-secret", true));
                Assert.True(error is IOException or UnauthorizedAccessException);
            }
            Assert.Equal("Original", Assert.Single(vault.Entries()).Title);
            Assert.False(Assert.Single(vault.Entries()).HasPreviousPassword);
            Assert.Equal("old-secret", vault.Password(id));
            vault.Lock();
            vault.Open("test master password");
            Assert.Equal("old-secret", vault.Password(id));
        }
        finally { Directory.Delete(directory, true); }
    }

    [Fact]
    public void EncryptedVaultRoundTripsAndRejectsWrongPassword()
    {
        var directory = Path.Combine(Path.GetTempPath(), "passmgr-test-" + Guid.NewGuid());
        Directory.CreateDirectory(directory);
        try
        {
            var path = Path.Combine(directory, "vault.kdbx");
            using var vault = new VaultStore(path);
            vault.Create("test master password");
            vault.Add("Example", "alice", "secret-password");
            var encrypted = File.ReadAllBytes(path);
            Assert.DoesNotContain("secret-password", Encoding.UTF8.GetString(encrypted));
            Assert.Equal(4, BitConverter.ToInt32(encrypted, 8) >> 16);
            var id = Assert.Single(vault.Entries()).Id;
            vault.Lock();
            Assert.ThrowsAny<Exception>(() => vault.Open("wrong"));
            Assert.Equal(encrypted, File.ReadAllBytes(path));
            vault.Open("test master password");
            Assert.Equal("secret-password", vault.Password(id));
            using var export = new MemoryStream();
            vault.Export(export);
            var exportedPath = Path.Combine(directory, "export.kdbx");
            File.WriteAllBytes(exportedPath, export.ToArray());
            using var exported = new VaultStore(exportedPath);
            exported.Open("test master password");
            Assert.Equal("secret-password", exported.Password(Assert.Single(exported.Entries()).Id));
            vault.Delete(id);
            vault.Lock();
            vault.Open("test master password");
            Assert.Empty(vault.Entries());
            Assert.Throws<InvalidOperationException>(() => vault.Create("other"));
        }
        finally { Directory.Delete(directory, true); }
    }

    [Fact]
    public void GeneratedPasswordsHaveAllClassesAndAreAscii()
    {
        for (var i = 0; i < 100; i++)
        {
            var password = PasswordGenerator.Generate();
            Assert.Equal(20, password.Length);
            Assert.Contains(password, char.IsAsciiLetterLower);
            Assert.Contains(password, char.IsAsciiLetterUpper);
            Assert.Contains(password, char.IsAsciiDigit);
            Assert.Contains(password, c => !char.IsAsciiLetterOrDigit(c));
            Assert.All(password, c => Assert.InRange(c, '!', '~'));
        }
    }

    [Fact]
    public void GeneratorSettingsRoundTripPerEntryAndLegacyEntriesUseDefaults()
    {
        var directory = Path.Combine(Path.GetTempPath(), "passmgr-generator-settings-" + Guid.NewGuid());
        Directory.CreateDirectory(directory);
        try
        {
            var path = Path.Combine(directory, "vault.kdbx");
            using var vault = new VaultStore(path);
            vault.Create("test master password");
            vault.Add("First", "alice", "secret");
            vault.Add("Second", "bob", "other-secret");
            var entries = vault.Entries();
            var first = entries.Single(entry => entry.Title == "First");
            Assert.Null(first.GeneratorSettings);

            var settings = new PasswordGeneratorSettings
            {
                IncludeLowercase = false,
                IncludeUppercase = false,
                IncludeDigits = false,
                IncludeSpecial = false,
                CustomCharacters = "@#$%",
                Length = 32
            };
            vault.Update(first.Id, first.Title, first.Username, "secret", false,
                first.InputSchemeIds!, settings);

            vault.Lock();
            vault.Open("test master password");
            entries = vault.Entries();
            Assert.Equal(settings, entries.Single(entry => entry.Title == "First").GeneratorSettings);
            Assert.Null(entries.Single(entry => entry.Title == "Second").GeneratorSettings);

            var database = new PwDatabase();
            var key = new CompositeKey();
            key.AddUserKey(new KcpPassword("test master password"));
            try
            {
                database.Open(IOConnectionInfo.FromPath(path), key, null);
                var stored = database.RootGroup.GetEntries(true)
                    .Single(entry => entry.Strings.ReadSafe(PwDefs.TitleField) == "First")
                    .Strings.Get("PassMgr.PasswordGeneratorSettings");
                Assert.NotNull(stored);
                Assert.True(stored!.IsProtected);
            }
            finally { database.Close(); }
        }
        finally { Directory.Delete(directory, true); }
    }
}
