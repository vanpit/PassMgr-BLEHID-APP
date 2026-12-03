using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using KeePassLib;
using KeePassLib.Cryptography.Cipher;
using KeePassLib.Cryptography.KeyDerivation;
using KeePassLib.Keys;
using KeePassLib.Security;
using KeePassLib.Serialization;

namespace PassMgr.Vault;

public sealed record VaultEntry(PwUuid Id, string Title, string Username, bool HasPreviousPassword);

public sealed class VaultStore : IDisposable
{
    private const string PreviousPasswordField = "PassMgr.PreviousPassword";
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
        .Select(e => new VaultEntry(e.Uuid, e.Strings.ReadSafe(PwDefs.TitleField),
            e.Strings.ReadSafe(PwDefs.UserNameField), e.Strings.Get(PreviousPasswordField)?.Length > 0))
        .OrderBy(e => e.Title, StringComparer.CurrentCultureIgnoreCase).ToArray();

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

    public void Lock()
    {
        _database?.Close();
        _database = null;
    }

    public void Dispose() => Lock();

    private PwDatabase Database => _database ?? throw new InvalidOperationException("Sejf jest zablokowany.");
    private PwEntry Find(PwUuid id) => Database.RootGroup.FindEntry(id, true) ?? throw new InvalidOperationException("Nie znaleziono wpisu.");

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
