using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;
using KeePassLib;
using KeePassLib.Cryptography.Cipher;
using KeePassLib.Cryptography.KeyDerivation;
using KeePassLib.Keys;
using KeePassLib.Security;
using KeePassLib.Serialization;
using PassMgr.Ble;

namespace PassMgr.Vault;

public sealed record VaultEntry(PwUuid Id, string Title, string Username, bool HasPreviousPassword,
    IReadOnlyList<Guid>? InputSchemeIds, PasswordGeneratorSettings? GeneratorSettings = null,
    bool GeneratorSettingsInvalid = false);
public sealed record SavedTextContent(string Name, string Content)
{
    [JsonIgnore]
    public string Preview => Content.Replace("\r\n", " ").Replace('\r', ' ').Replace('\n', ' ')
        .Replace('\t', ' ').Replace('\v', ' ').Replace('\f', ' ')
        .Replace('\u0085', ' ').Replace('\u2028', ' ').Replace('\u2029', ' ');
}

public sealed class VaultStore : IDisposable
{
    private const string PreviousPasswordField = "PassMgr.PreviousPassword";
    private const string EntryTypeField = "PassMgr.EntryType";
    private const string QuickActionDataField = "PassMgr.QuickAction";
    private const string SavedTextContentDataField = "PassMgr.SavedTextContent";
    private const string InputSchemeDataField = "PassMgr.InputScheme";
    private const string EntryInputSchemeIdsField = "PassMgr.InputSchemeIds";
    private const string PasswordGeneratorSettingsField = "PassMgr.PasswordGeneratorSettings";
    private const string ImportedFactorySchemeIdsField = "PassMgr.ImportedFactorySchemeIds";
    private const string DefaultEntrySchemeIdsField = "PassMgr.DefaultEntrySchemeIds";
    private const string QuickActionEntryType = "QuickAction";
    private const string SavedTextContentEntryType = "SavedTextContent";
    private const string InputSchemeEntryType = "InputScheme";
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
            _database = db;
            EnsureInputSchemesAndEntryDefaults(db, false);
        }
        catch
        {
            _database = null;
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
            EnsureInputSchemesAndEntryDefaults(db, true);
        }
        catch
        {
            _database = null;
            db.Close();
            throw;
        }
    }

    public IReadOnlyList<VaultEntry> Entries() => Database.RootGroup.GetEntries(true)
        .Where(e => !IsQuickActionEntry(e) && !IsSavedTextContentEntry(e) && !IsInputSchemeEntry(e))
        .Select(e =>
        {
            var (settings, invalid) = ReadPasswordGeneratorSettings(e);
            return new VaultEntry(e.Uuid, e.Strings.ReadSafe(PwDefs.TitleField),
                e.Strings.ReadSafe(PwDefs.UserNameField), e.Strings.Get(PreviousPasswordField)?.Length > 0,
                ReadEntryInputSchemeIds(e), settings, invalid);
        })
        .OrderBy(e => e.Title, StringComparer.CurrentCultureIgnoreCase).ToArray();

    public IReadOnlyList<QuickAction> QuickActions()
    {
        return Database.RootGroup.GetEntries(true)
            .Where(IsQuickActionEntry)
            .Select(ReadQuickAction)
            .OrderBy(action => action.Order)
            .ToArray();
    }

    public IReadOnlyList<InputScheme> InputSchemes()
    {
        return Database.RootGroup.GetEntries(true)
            .Where(IsInputSchemeEntry)
            .Select(ReadInputScheme)
            .OrderBy(scheme => scheme.Order)
            .ToArray();
    }

    public IReadOnlyList<Guid> DefaultEntrySchemeIds() =>
        ReadGuidList(Database.CustomData.Get(DefaultEntrySchemeIdsField), DefaultEntrySchemeIdsField)
        ?? throw new InvalidOperationException("Brak domyślnych schematów wpisów.");

    public IReadOnlyList<SavedTextContent> SavedTextContents()
    {
        return Database.RootGroup.GetEntries(true)
            .Where(IsSavedTextContentEntry)
            .Select(ReadSavedTextContent)
            .OrderBy(content => content.Name, StringComparer.CurrentCultureIgnoreCase)
            .ThenBy(content => content.Name, StringComparer.Ordinal)
            .ToArray();
    }

    public void SaveTextContent(string name, string content, bool overwrite = false)
    {
        if (string.IsNullOrWhiteSpace(name)) throw new ArgumentException("Podaj nazwę treści.");
        if (string.IsNullOrEmpty(content)) throw new ArgumentException("Treść nie może być pusta.");
        var db = Database;
        var existing = db.RootGroup.GetEntries(true).Where(IsSavedTextContentEntry)
            .Select(entry => (Entry: entry, Content: ReadSavedTextContent(entry)))
            .FirstOrDefault(item => string.Equals(item.Content.Name, name, StringComparison.OrdinalIgnoreCase));
        if (existing.Entry is not null && !overwrite)
            throw new InvalidOperationException("Treść o tej nazwie już istnieje.");

        var entry = existing.Entry ?? new PwEntry(true, true);
        var snapshot = existing.Entry?.CloneDeep();
        try
        {
            entry.Strings.Set(PwDefs.TitleField, new ProtectedString(false, "PassMgr Saved Text"));
            entry.Strings.Set(PwDefs.UserNameField, new ProtectedString(false, ""));
            entry.Strings.Set(PwDefs.PasswordField, new ProtectedString(true, ""));
            entry.Strings.Set(EntryTypeField, new ProtectedString(false, SavedTextContentEntryType));
            entry.Strings.Set(SavedTextContentDataField,
                new ProtectedString(true, JsonSerializer.Serialize(new SavedTextContent(name, content))));
            if (existing.Entry is null) db.RootGroup.AddEntry(entry, true);
            else entry.Touch(true, false);
            Save(db, true);
        }
        catch
        {
            if (snapshot is null) db.RootGroup.Entries.Remove(entry);
            else entry.AssignProperties(snapshot, false, true, true);
            throw;
        }
    }

    public void DeleteTextContent(string name)
    {
        var db = Database;
        var entry = db.RootGroup.GetEntries(true).Where(IsSavedTextContentEntry)
            .FirstOrDefault(item => string.Equals(ReadSavedTextContent(item).Name, name, StringComparison.OrdinalIgnoreCase))
            ?? throw new InvalidOperationException("Nie znaleziono zapisanej treści.");
        var group = entry.ParentGroup!;
        if (!group.Entries.Remove(entry)) throw new InvalidOperationException("Nie znaleziono zapisanej treści.");
        try { Save(db, true); }
        catch { group.AddEntry(entry, true); throw; }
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
        => Add(title, username, password, DefaultEntrySchemeIds(), null);

    public void Add(string title, string username, string password, IReadOnlyList<Guid> inputSchemeIds)
        => Add(title, username, password, inputSchemeIds, null);

    public void Add(string title, string username, string password, IReadOnlyList<Guid> inputSchemeIds,
        PasswordGeneratorSettings? generatorSettings)
    {
        if (string.IsNullOrWhiteSpace(title)) throw new ArgumentException("Podaj nazwę wpisu.");
        if (string.IsNullOrEmpty(password)) throw new ArgumentException("Podaj hasło.");
        var ids = NormalizeEntryInputSchemeIds(inputSchemeIds);
        ValidateGeneratorSettings(generatorSettings);
        var db = Database;
        var entry = new PwEntry(true, true);
        entry.Strings.Set(PwDefs.TitleField, new ProtectedString(false, title.Trim()));
        entry.Strings.Set(PwDefs.UserNameField, new ProtectedString(false, username));
        entry.Strings.Set(PwDefs.PasswordField, new ProtectedString(true, password));
        entry.Strings.Set(EntryInputSchemeIdsField,
            new ProtectedString(true, JsonSerializer.Serialize(ids)));
        WritePasswordGeneratorSettings(entry, generatorSettings);
        db.RootGroup.AddEntry(entry, true);
        try { Save(db, true); }
        catch { db.RootGroup.Entries.Remove(entry); throw; }
    }

    public void Update(PwUuid id, string title, string username, string password, bool preservePrevious)
        => Update(id, title, username, password, preservePrevious,
            ReadEntryInputSchemeIds(Find(id)) ?? DefaultEntrySchemeIds(), null, false);

    public void Update(PwUuid id, string title, string username, string password, bool preservePrevious,
        IReadOnlyList<Guid> inputSchemeIds)
        => Update(id, title, username, password, preservePrevious, inputSchemeIds, null, false);

    public void Update(PwUuid id, string title, string username, string password, bool preservePrevious,
        IReadOnlyList<Guid> inputSchemeIds, PasswordGeneratorSettings? generatorSettings)
        => Update(id, title, username, password, preservePrevious, inputSchemeIds, generatorSettings, true);

    private void Update(PwUuid id, string title, string username, string password, bool preservePrevious,
        IReadOnlyList<Guid> inputSchemeIds, PasswordGeneratorSettings? generatorSettings, bool updateGeneratorSettings)
    {
        if (string.IsNullOrWhiteSpace(title)) throw new ArgumentException("Podaj nazwę wpisu.");
        if (string.IsNullOrEmpty(password)) throw new ArgumentException("Podaj hasło.");
        var ids = NormalizeEntryInputSchemeIds(inputSchemeIds);
        ValidateGeneratorSettings(generatorSettings);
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
            entry.Strings.Set(EntryInputSchemeIdsField,
                new ProtectedString(true, JsonSerializer.Serialize(ids)));
            if (updateGeneratorSettings) WritePasswordGeneratorSettings(entry, generatorSettings);
            entry.Touch(true, false);
            Save(db, true);
        }
        catch { entry.AssignProperties(snapshot, false, true, true); throw; }
    }

    public bool ReorderInputSchemes(PwUuid id, IReadOnlyList<Guid> expectedIds, IReadOnlyList<Guid> orderedIds)
    {
        var ids = NormalizeEntryInputSchemeIds(orderedIds);
        var db = Database;
        var entry = Find(id);
        var current = ReadEntryInputSchemeIds(entry) ?? Array.Empty<Guid>();
        if (!current.SequenceEqual(expectedIds))
            throw new InvalidOperationException("Przypisania schematów wpisu uległy zmianie.");
        if (ids.Count != current.Count || !ids.ToHashSet().SetEquals(current))
            throw new ArgumentException("Można zmieniać tylko kolejność schematów tego wpisu.");
        if (current.SequenceEqual(ids)) return false;
        var snapshot = entry.CloneDeep();
        try
        {
            entry.Strings.Set(EntryInputSchemeIdsField,
                new ProtectedString(true, JsonSerializer.Serialize(ids)));
            entry.Touch(true, false);
            Save(db, true);
            return true;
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
                ValidateInputSchemes(validation);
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
                    EnsureInputSchemesAndEntryDefaults(restored, true);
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
    private static bool IsSavedTextContentEntry(PwEntry entry) =>
        entry.Strings.ReadSafe(EntryTypeField) == SavedTextContentEntryType;
    private static bool IsInputSchemeEntry(PwEntry entry) =>
        entry.Strings.ReadSafe(EntryTypeField) == InputSchemeEntryType;

    private void EnsureInputSchemesAndEntryDefaults(PwDatabase db, bool replace)
    {
        var schemes = db.RootGroup.GetEntries(true).Where(IsInputSchemeEntry).Select(ReadInputScheme).ToArray();
        if (schemes.Select(scheme => scheme.Id).Distinct().Count() != schemes.Length)
            throw new InvalidOperationException("Baza zawiera powielone identyfikatory schematów wpisywania.");
        var schemeIds = schemes.Select(scheme => scheme.Id).ToHashSet();
        var imported = ReadGuidList(db.CustomData.Get(ImportedFactorySchemeIdsField), ImportedFactorySchemeIdsField);
        var importedIds = imported?.ToHashSet() ?? new HashSet<Guid>();
        var changed = false;
        var lastOrder = schemes.Length == 0 ? -1 : schemes.Max(scheme => scheme.Order);
        foreach (var factoryScheme in InputSchemeRules.CreateDefaults())
        {
            if (!importedIds.Add(factoryScheme.Id)) continue;
            if (schemeIds.Add(factoryScheme.Id))
            {
                var scheme = factoryScheme with { Order = lastOrder = checked(lastOrder + 1), Operations = factoryScheme.Operations.ToArray() };
                var entry = new PwEntry(true, true);
                entry.Strings.Set(PwDefs.TitleField, new ProtectedString(false, "PassMgr Input Scheme"));
                entry.Strings.Set(PwDefs.UserNameField, new ProtectedString(false, ""));
                entry.Strings.Set(PwDefs.PasswordField, new ProtectedString(true, ""));
                entry.Strings.Set(EntryTypeField, new ProtectedString(false, InputSchemeEntryType));
                entry.Strings.Set(InputSchemeDataField,
                    new ProtectedString(true, JsonSerializer.Serialize(scheme)));
                db.RootGroup.AddEntry(entry, true);
            }
            changed = true;
        }
        if (changed || imported is null)
        {
            db.CustomData.Set(ImportedFactorySchemeIdsField, JsonSerializer.Serialize(importedIds));
            changed = true;
        }

        var defaults = ReadGuidList(db.CustomData.Get(DefaultEntrySchemeIdsField), DefaultEntrySchemeIdsField);
        if (defaults is null)
        {
            defaults = new[] { InputSchemeRules.LoginPasswordEnterId, InputSchemeRules.PasswordId, InputSchemeRules.OldPasswordId };
            db.CustomData.Set(DefaultEntrySchemeIdsField, JsonSerializer.Serialize(defaults));
            changed = true;
        }
        foreach (var entry in db.RootGroup.GetEntries(true)
                     .Where(e => !IsQuickActionEntry(e) && !IsSavedTextContentEntry(e) && !IsInputSchemeEntry(e)))
        {
            if (entry.Strings.Get(EntryInputSchemeIdsField) is null)
            {
                entry.Strings.Set(EntryInputSchemeIdsField,
                    new ProtectedString(true, JsonSerializer.Serialize(new[]
                    {
                        InputSchemeRules.LoginPasswordEnterId, InputSchemeRules.PasswordId, InputSchemeRules.OldPasswordId
                    })));
                changed = true;
            }
        }
        if (changed || !replace) Save(db, replace);
    }

    private static IReadOnlyList<Guid>? ReadGuidList(string? value, string field)
    {
        if (value is null) return null;
        var ids = JsonSerializer.Deserialize<Guid[]>(value)
            ?? throw new InvalidOperationException($"Nieprawidłowa lista identyfikatorów: {field}.");
        InputSchemeRules.ValidateIds(ids, field == DefaultEntrySchemeIdsField ? InputSchemeRules.MaximumSchemesPerEntry : null);
        return ids;
    }

    private static IReadOnlyList<Guid>? ReadEntryInputSchemeIds(PwEntry entry)
    {
        var value = entry.Strings.Get(EntryInputSchemeIdsField);
        if (value is null) return null;
        var ids = JsonSerializer.Deserialize<IReadOnlyList<Guid>>(value.ReadString())
            ?? throw new InvalidOperationException("Nieprawidłowa lista schematów wpisu.");
        return NormalizeEntryInputSchemeIds(ids);
    }

    private static (PasswordGeneratorSettings? Settings, bool Invalid) ReadPasswordGeneratorSettings(PwEntry entry)
    {
        var value = entry.Strings.Get(PasswordGeneratorSettingsField);
        if (value is null || value.Length == 0) return (null, false);
        PasswordGeneratorSettings? settings;
        try { settings = JsonSerializer.Deserialize<PasswordGeneratorSettings>(value.ReadString()); }
        catch (JsonException) { return (null, true); }
        if (settings is null || PasswordGenerator.GetValidationError(settings) is not null)
            return (null, true);
        return (settings.IsDefault ? null : settings, false);
    }

    private static void ValidateGeneratorSettings(PasswordGeneratorSettings? settings)
    {
        if (settings is null) return;
        var error = PasswordGenerator.GetValidationError(settings);
        if (error is not null) throw new ArgumentException(error, nameof(settings));
    }

    private static void WritePasswordGeneratorSettings(PwEntry entry, PasswordGeneratorSettings? settings)
    {
        if (settings is null || settings.IsDefault)
            entry.Strings.Remove(PasswordGeneratorSettingsField);
        else
            entry.Strings.Set(PasswordGeneratorSettingsField,
                new ProtectedString(true, JsonSerializer.Serialize(settings)));
    }

    private static IReadOnlyList<Guid> NormalizeEntryInputSchemeIds(IReadOnlyList<Guid> ids)
    {
        InputSchemeRules.ValidateIds(ids, InputSchemeRules.MaximumSchemesPerEntry);
        return ids.ToArray();
    }

    private static InputScheme ReadInputScheme(PwEntry entry)
    {
        var value = entry.Strings.Get(InputSchemeDataField)
            ?? throw new InvalidOperationException("Brak szyfrowanej definicji schematu wpisywania.");
        var scheme = JsonSerializer.Deserialize<InputScheme>(value.ReadString())
            ?? throw new InvalidOperationException("Nieprawidłowa definicja schematu wpisywania.");
        InputSchemeRules.Validate(scheme);
        return scheme;
    }

    private static QuickAction ReadQuickAction(PwEntry entry)
    {
        var value = entry.Strings.Get(QuickActionDataField)
            ?? throw new InvalidOperationException("Brak szyfrowanej definicji szybkiej akcji.");
        var action = JsonSerializer.Deserialize<QuickAction>(value.ReadString())
            ?? throw new InvalidOperationException("Nieprawidłowa definicja szybkiej akcji.");
        QuickActionRules.Validate(action);
        return action;
    }

    private static SavedTextContent ReadSavedTextContent(PwEntry entry)
    {
        var value = entry.Strings.Get(SavedTextContentDataField)
            ?? throw new InvalidOperationException("Brak szyfrowanej definicji zapisanej treści.");
        var content = JsonSerializer.Deserialize<SavedTextContent>(value.ReadString())
            ?? throw new InvalidOperationException("Nieprawidłowa definicja zapisanej treści.");
        if (string.IsNullOrWhiteSpace(content.Name) || string.IsNullOrEmpty(content.Content))
            throw new InvalidOperationException("Zapisana treść zawiera nieprawidłowe dane.");
        return content;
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

    private static void ValidateInputSchemes(PwDatabase database)
    {
        var entries = database.RootGroup.GetEntries(true).Where(IsInputSchemeEntry).ToArray();
        var schemes = entries.Select(ReadInputScheme).ToArray();
        if (schemes.Select(scheme => scheme.Id).Distinct().Count() != schemes.Length)
            throw new InvalidOperationException("Backup zawiera powielone identyfikatory schematów wpisywania.");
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
