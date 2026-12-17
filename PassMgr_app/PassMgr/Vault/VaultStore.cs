using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using KeePassLib;
using KeePassLib.Cryptography.Cipher;
using KeePassLib.Cryptography.KeyDerivation;
using KeePassLib.Keys;
using KeePassLib.Security;
using KeePassLib.Serialization;
using PassMgr.Ble;

namespace PassMgr.Vault;

public sealed record VaultEntry(PwUuid Id, string Title, string Username, bool HasPreviousPassword);

public sealed class VaultStore : IDisposable
{
    private const string PreviousPasswordField = "PassMgr.PreviousPassword";
    private const string EntryTypeField = "PassMgr.EntryType";
    private const string QuickActionDataField = "PassMgr.QuickAction";
    private const string QuickActionEntryType = "QuickAction";
    private readonly string _path;
    private PwDatabase? _database;

    static VaultStore()
    {
        // Initialize KeePassLibStd's process-wide protection and KDF state before concurrent use.
        _ = new ProtectedBinary(true, new byte[] { 0 });
        _ = KdfPool.Get(new AesKdf().Uuid);
    }

    public VaultStore(string path) => _path = path;
    public bool Exists => File.Exists(_path);
    public bool IsOpen => _database is not null;

    public void Create(string masterPassword)
    {
        if (Exists) throw new InvalidOperationException("Sejf już istnieje.");
        if (string.IsNullOrEmpty(masterPassword)) throw new ArgumentException("Hasło główne nie może być puste.");
        var db = new PwDatabase();
        db.New(IOConnectionInfo.FromPath(_path), MakeKey(masterPassword));
        db.Name = "PassMgr";
        db.DataCipherUuid = new ChaCha20Engine().CipherUuid;
        db.KdfParameters.SetUInt64(AesKdf.ParamRounds, 600_000);
        try
        {
            Save(db, false);
            _database = db;
        }
        catch
        {
            db.Close();
            throw;
        }
    }

    public void Open(string masterPassword)
    {
        if (IsOpen) throw new InvalidOperationException("Sejf jest już otwarty.");
        var db = new PwDatabase();
        try
        {
            db.Open(IOConnectionInfo.FromPath(_path), MakeKey(masterPassword), null);
            _database = db;
        }
        catch
        {
            db.Close();
            throw;
        }
    }

    public IReadOnlyList<VaultEntry> Entries() => Database.RootGroup.GetEntries(true)
        .Where(e => e.Strings.ReadSafe(EntryTypeField) != QuickActionEntryType)
        .Select(e => new VaultEntry(e.Uuid, e.Strings.ReadSafe(PwDefs.TitleField),
            e.Strings.ReadSafe(PwDefs.UserNameField), e.Strings.Get(PreviousPasswordField)?.Length > 0))
        .OrderBy(e => e.Title, StringComparer.CurrentCultureIgnoreCase).ToArray();

    public IReadOnlyList<QuickAction> QuickActions()
    {
        return Database.RootGroup.GetEntries(true)
            .Where(IsQuickActionEntry)
            .Select(ReadQuickAction)
            .OrderBy(action => action.Order)
            .ToArray();
    }

    public void SaveQuickActions(IReadOnlyList<QuickAction> actions)
    {
        if (actions.Count > QuickActionRules.MaximumActions)
            throw new ArgumentException($"Można zdefiniować maksymalnie {QuickActionRules.MaximumActions} szybkich akcji.");
        if (actions.Select(a => a.Id).Distinct().Count() != actions.Count)
            throw new ArgumentException("Identyfikatory szybkich akcji muszą być unikalne.");
        foreach (var action in actions) QuickActionRules.Validate(action);

        var db = Database;
        var existing = db.RootGroup.GetEntries(true).Where(IsQuickActionEntry).ToArray();
        var originals = existing.Select(e => (Group: e.ParentGroup!, Entry: e.CloneDeep())).ToArray();
        var byId = existing.ToDictionary(e => ReadQuickAction(e).Id);
        try
        {
            foreach (var old in existing)
                old.ParentGroup!.Entries.Remove(old);
            foreach (var action in actions.OrderBy(a => a.Order))
            {
                var entry = byId.TryGetValue(action.Id, out var current) ? current : new PwEntry(true, true);
                entry.Strings.Set(PwDefs.TitleField, new ProtectedString(false, "PassMgr Quick Action"));
                entry.Strings.Set(PwDefs.UserNameField, new ProtectedString(false, ""));
                entry.Strings.Set(PwDefs.PasswordField, new ProtectedString(true, ""));
                entry.Strings.Set(EntryTypeField, new ProtectedString(false, QuickActionEntryType));
                entry.Strings.Set(QuickActionDataField,
                    new ProtectedString(true, JsonSerializer.Serialize(action)));
                db.RootGroup.AddEntry(entry, true);
            }
            Save(db, true);
        }
        catch
        {
            foreach (var current in db.RootGroup.GetEntries(true).Where(IsQuickActionEntry).ToArray())
                current.ParentGroup!.Entries.Remove(current);
            foreach (var original in originals)
                original.Group.AddEntry(original.Entry, true);
            throw;
        }
    }

    public string Password(PwUuid id) => Find(id).Strings.ReadSafe(PwDefs.PasswordField);

    public string PreviousPassword(PwUuid id)
    {
        var previous = Find(id).Strings.Get(PreviousPasswordField);
        if (previous is null || previous.Length == 0) throw new InvalidOperationException("Brak starego hasła.");
        return previous.ReadString();
    }

    public void Add(string title, string username, string password)
    {
        if (string.IsNullOrWhiteSpace(title)) throw new ArgumentException("Podaj nazwę wpisu.");
        if (string.IsNullOrEmpty(password)) throw new ArgumentException("Podaj hasło.");
        var db = Database;
        var entry = new PwEntry(true, true);
        entry.Strings.Set(PwDefs.TitleField, new ProtectedString(false, title.Trim()));
        entry.Strings.Set(PwDefs.UserNameField, new ProtectedString(false, username));
        entry.Strings.Set(PwDefs.PasswordField, new ProtectedString(true, password));
        db.RootGroup.AddEntry(entry, true);
        try { Save(db, true); }
        catch { db.RootGroup.Entries.Remove(entry); throw; }
    }

    public void Update(PwUuid id, string title, string username, string password, bool preservePrevious)
    {
        if (string.IsNullOrWhiteSpace(title)) throw new ArgumentException("Podaj nazwę wpisu.");
        if (string.IsNullOrEmpty(password)) throw new ArgumentException("Podaj hasło.");
        var db = Database;
        var entry = Find(id);
        var snapshot = entry.CloneDeep();
        try
        {
            if (preservePrevious && password != entry.Strings.ReadSafe(PwDefs.PasswordField))
                entry.Strings.Set(PreviousPasswordField, new ProtectedString(true, entry.Strings.ReadSafe(PwDefs.PasswordField)));
            entry.Strings.Set(PwDefs.TitleField, new ProtectedString(false, title.Trim()));
            entry.Strings.Set(PwDefs.UserNameField, new ProtectedString(false, username));
            entry.Strings.Set(PwDefs.PasswordField, new ProtectedString(true, password));
            entry.Touch(true, false);
            Save(db, true);
        }
        catch { entry.AssignProperties(snapshot, false, true, true); throw; }
    }

    public void Delete(PwUuid id)
    {
        var db = Database;
        var entry = Find(id);
        var group = entry.ParentGroup;
        if (!group.Entries.Remove(entry)) throw new InvalidOperationException("Nie znaleziono wpisu.");
        try { Save(db, true); }
        catch { group.AddEntry(entry, true); throw; }
    }

    public void Export(Stream destination)
    {
        if (!IsOpen) throw new InvalidOperationException("Sejf jest zablokowany.");
        using var source = new FileStream(_path, FileMode.Open, FileAccess.Read, FileShare.Read);
        source.CopyTo(destination);
    }

    public string RestoreBackup(Stream source, string masterPassword)
    {
        if (!IsOpen) throw new InvalidOperationException("Sejf jest zablokowany.");
        if (string.IsNullOrEmpty(masterPassword)) throw new ArgumentException("Wprowadź hasło główne, aby zweryfikować backup.");

        var directory = Path.GetDirectoryName(Path.GetFullPath(_path))!;
        Directory.CreateDirectory(directory);
        var stagedPath = Path.Combine(directory, "." + Guid.NewGuid().ToString("N") + ".restore.tmp");
        var backupPath = Path.Combine(directory,
            "vault-before-restore-" + DateTime.UtcNow.ToString("yyyyMMdd-HHmmss-fff") + ".kdbx");
        try
        {
            using (var staged = new FileStream(stagedPath, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                source.CopyTo(staged);
                staged.Flush(true);
            }

            var validation = new PwDatabase();
            try
            {
                validation.Open(IOConnectionInfo.FromPath(stagedPath), MakeKey(masterPassword), null);
                ValidateQuickActions(validation);
            }
            finally { validation.Close(); }

            File.Copy(_path, backupPath, false);
            var previous = _database!;
            previous.Close();
            _database = null;
            try
            {
                File.Move(stagedPath, _path, true);
                var restored = new PwDatabase();
                try
                {
                    restored.Open(IOConnectionInfo.FromPath(_path), MakeKey(masterPassword), null);
                    _database = restored;
                }
                catch
                {
                    restored.Close();
                    throw;
                }
            }
            catch (Exception restoreError)
            {
                try
                {
                    File.Copy(backupPath, _path, true);
                    var recovered = new PwDatabase();
                    try
                    {
                        recovered.Open(IOConnectionInfo.FromPath(_path), MakeKey(masterPassword), null);
                        _database = recovered;
                    }
                    catch
                    {
                        recovered.Close();
                        throw;
                    }
                }
                catch (Exception rollbackError)
                {
                    throw new AggregateException("Przywracanie nie powiodło się, a automatyczny powrót do kopii bezpieczeństwa również nie powiódł się.",
                        restoreError, rollbackError);
                }
                throw new InvalidOperationException("Nie udało się podmienić bazy; przywrócono jej kopię bezpieczeństwa.", restoreError);
            }
            return backupPath;
        }
        finally
        {
            if (File.Exists(stagedPath)) File.Delete(stagedPath);
        }
    }

    public void Lock()
    {
        _database?.Close();
        _database = null;
    }

    public void Dispose() => Lock();

    private PwDatabase Database => _database ?? throw new InvalidOperationException("Sejf jest zablokowany.");
    private PwEntry Find(PwUuid id) => Database.RootGroup.FindEntry(id, true) ?? throw new InvalidOperationException("Nie znaleziono wpisu.");
    private static bool IsQuickActionEntry(PwEntry entry) =>
        entry.Strings.ReadSafe(EntryTypeField) == QuickActionEntryType;

    private static QuickAction ReadQuickAction(PwEntry entry)
    {
        var value = entry.Strings.Get(QuickActionDataField)
            ?? throw new InvalidOperationException("Brak szyfrowanej definicji szybkiej akcji.");
        var action = JsonSerializer.Deserialize<QuickAction>(value.ReadString())
            ?? throw new InvalidOperationException("Nieprawidłowa definicja szybkiej akcji.");
        QuickActionRules.Validate(action);
        return action;
    }

    private static void ValidateQuickActions(PwDatabase database)
    {
        var entries = database.RootGroup.GetEntries(true).Where(IsQuickActionEntry).ToArray();
        if (entries.Length > QuickActionRules.MaximumActions)
            throw new InvalidOperationException("Backup zawiera więcej szybkich akcji niż obsługuje aplikacja.");
        var actions = entries.Select(ReadQuickAction).ToArray();
        if (actions.Select(a => a.Id).Distinct().Count() != actions.Length)
            throw new InvalidOperationException("Backup zawiera powielone identyfikatory szybkich akcji.");
    }

    private static CompositeKey MakeKey(string password)
    {
        var key = new CompositeKey();
        key.AddUserKey(new KcpPassword(password));
        return key;
    }

    private void Save(PwDatabase db, bool replace)
    {
        var directory = Path.GetDirectoryName(Path.GetFullPath(_path))!;
        Directory.CreateDirectory(directory);
        var temp = Path.Combine(directory, "." + Guid.NewGuid().ToString("N") + ".tmp");
        try
        {
            using var memory = new MemoryStream();
            new KdbxFile(db).Save(memory, null, KdbxFormat.Default, null);
            var encrypted = memory.ToArray();
            using (var file = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                file.Write(encrypted);
                file.Flush(true);
            }
            File.Move(temp, _path, replace);
        }
        finally
        {
            if (File.Exists(temp)) File.Delete(temp);
        }
    }
}
