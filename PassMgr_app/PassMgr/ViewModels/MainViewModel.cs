using System;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using PassMgr.Ble;
using PassMgr.Vault;

namespace PassMgr.ViewModels;

public partial class MainViewModel : ViewModelBase
{
    private readonly IBleService? _ble;
    private readonly VaultStore _vault;
    private readonly IBiometricUnlock? _biometric;
    private VaultEntry? _selected;
    private TypingMode _typingMode;
    private VaultEntry? _editingEntry;
    private bool _generatedReplacement;
    private bool _startupBiometricsRequested;

    [ObservableProperty] public partial string Status { get; set; } = "BLE jest dostępne tylko na Androidzie.";
    [ObservableProperty] public partial string Result { get; set; } = "";
    [ObservableProperty] public partial bool Connected { get; set; }
    [ObservableProperty] public partial bool Busy { get; set; }
    [ObservableProperty] public partial bool Unlocking { get; set; }
    [ObservableProperty] public partial bool Unlocked { get; set; }
    [ObservableProperty] public partial bool Creating { get; set; }
    [ObservableProperty] public partial string MasterPassword { get; set; } = "";
    [ObservableProperty] public partial string MasterConfirmation { get; set; } = "";
    [ObservableProperty] public partial string Search { get; set; } = "";
    [ObservableProperty] public partial bool Adding { get; set; }
    [ObservableProperty] public partial bool Editing { get; set; }
    [ObservableProperty] public partial string NewTitle { get; set; } = "";
    [ObservableProperty] public partial string NewUsername { get; set; } = "";
    [ObservableProperty] public partial string NewPassword { get; set; } = "";
    [ObservableProperty] public partial bool ShowPassword { get; set; }
    [ObservableProperty] public partial bool Confirming { get; set; }
    [ObservableProperty] public partial bool Deleting { get; set; }
    [ObservableProperty] public partial string ConfirmationText { get; set; } = "";
    [ObservableProperty] public partial string CountText { get; set; } = "";
    [ObservableProperty] public partial bool EnableBiometrics { get; set; }
    [ObservableProperty] public partial bool BiometricsEnabled { get; set; }
    public ObservableCollection<EntryViewModel> Entries { get; } = new();
    public bool Locked => !Unlocked;
    public bool CanInteract => !Busy;
    public bool OtherBusy => Busy && !Unlocking;
    public bool CanType => Connected && !Busy;
    public string UnlockTitle => Creating ? "Utwórz sejf" : "Odblokuj sejf";
    public string UnlockButton => Creating ? "Utwórz sejf" : "Odblokuj";
    public string UnlockProgressText => Creating ? "Tworzenie sejfu..." : "Odblokowywanie sejfu...";
    public string EntryDialogTitle => Editing ? "Edytuj wpis" : "Nowy wpis";
    public string GenerateButtonText => Editing ? "Zmień hasło — generuj nowe" : "Generuj hasło — 20 znaków";
    public char PasswordMask => ShowPassword ? '\0' : '●';
    public bool CanConfigureBiometrics => _biometric?.IsSupported == true && !BiometricsEnabled;
    public bool CanUseBiometrics => _biometric?.IsSupported == true && !Creating && BiometricsEnabled;

    public MainViewModel() : this(new VaultStore(Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "PassMgr", "vault.kdbx")),
        App.BleService, App.BiometricUnlock) { }

    public MainViewModel(VaultStore vault, IBleService? ble, IBiometricUnlock? biometric)
    {
        _vault = vault;
        _ble = ble;
        _biometric = biometric;
        Creating = !_vault.Exists;
        BiometricsEnabled = _biometric?.IsEnabled == true;
        if (_ble is null) return;
        Status = _ble.Status;
        Connected = _ble.IsConnected;
        _ble.StateChanged += (message, connected) => Dispatcher.UIThread.Post(() =>
        {
            Status = message;
            Connected = connected;
            if (!connected) Confirming = false;
        });
    }

    partial void OnCreatingChanged(bool value)
    {
        OnPropertyChanged(nameof(UnlockTitle));
        OnPropertyChanged(nameof(UnlockButton));
        OnPropertyChanged(nameof(UnlockProgressText));
        OnPropertyChanged(nameof(CanUseBiometrics));
    }
    partial void OnBiometricsEnabledChanged(bool value)
    {
        OnPropertyChanged(nameof(CanConfigureBiometrics));
        OnPropertyChanged(nameof(CanUseBiometrics));
    }
    partial void OnUnlockedChanged(bool value) => OnPropertyChanged(nameof(Locked));
    partial void OnBusyChanged(bool value)
    {
        OnPropertyChanged(nameof(CanInteract));
        OnPropertyChanged(nameof(OtherBusy));
        OnPropertyChanged(nameof(CanType));
        foreach (var entry in Entries) entry.RefreshCanType();
    }
    partial void OnUnlockingChanged(bool value) => OnPropertyChanged(nameof(OtherBusy));
    partial void OnConnectedChanged(bool value)
    {
        OnPropertyChanged(nameof(CanType));
        foreach (var entry in Entries) entry.RefreshCanType();
    }
    partial void OnShowPasswordChanged(bool value) => OnPropertyChanged(nameof(PasswordMask));
    partial void OnEditingChanged(bool value)
    {
        OnPropertyChanged(nameof(EntryDialogTitle));
        OnPropertyChanged(nameof(GenerateButtonText));
    }
    partial void OnSearchChanged(string value) { if (Unlocked) Refresh(); }

    public async Task StartBiometricUnlockAsync()
    {
        if (_startupBiometricsRequested) return;
        _startupBiometricsRequested = true;
        if (!CanUseBiometrics || _biometric is null) return;
        try
        {
            await _biometric.WaitUntilReadyAsync();
            if (!Unlocked && !Busy && CanUseBiometrics) await UnlockBiometricAsync();
        }
        catch (OperationCanceledException)
        {
            // The activity was destroyed before it became ready.
        }
        catch (Exception ex) { Result = "Nie udało się uruchomić biometrii: " + ex.Message; }
    }

    [RelayCommand]
    private async Task UnlockAsync()
    {
        if (Busy || Unlocked) return;
        if (Creating && (MasterPassword.Length < 8 || MasterPassword != MasterConfirmation))
        {
            Result = "Hasło główne musi mieć co najmniej 8 znaków i zgadzać się z powtórzeniem.";
            return;
        }
        Busy = true;
        Result = "";
        var password = MasterPassword;
        MasterPassword = MasterConfirmation = "";
        var enableBiometrics = EnableBiometrics;
        EnableBiometrics = false;
        try
        {
            Unlocking = true;
            await Task.Run(() => { if (Creating) _vault.Create(password); else _vault.Open(password); });
            Unlocked = true;
            Creating = false;
            Refresh();
            Unlocking = false;
            if (enableBiometrics && _biometric is not null)
            {
                try
                {
                    await _biometric.EnableAsync(password);
                    BiometricsEnabled = _biometric.IsEnabled;
                    Result = "Odblokowanie biometryczne zostało włączone.";
                }
                catch (Exception ex)
                {
                    BiometricsEnabled = _biometric.IsEnabled;
                    Result = "Sejf jest otwarty, ale nie udało się włączyć biometrii: " + ex.Message;
                }
            }
        }
        catch (Exception ex) { Result = "Nie udało się otworzyć sejfu: " + ex.Message; Creating = !_vault.Exists; }
        finally { Unlocking = false; Busy = false; }
    }

    [RelayCommand]
    private async Task UnlockBiometricAsync()
    {
        if (Busy || Unlocked || !CanUseBiometrics || _biometric is null) return;
        Busy = true;
        Result = "";
        try
        {
            var password = await _biometric.AuthenticateAsync();
            Unlocking = true;
            await Task.Run(() => _vault.Open(password));
            Unlocked = true;
            Refresh();
        }
        catch (Exception ex)
        {
            Result = "Nie udało się odblokować biometrycznie: " + ex.Message
                + " Użyj hasła głównego; w razie potrzeby wyłącz i ponownie włącz biometrię.";
        }
        finally { Unlocking = false; Busy = false; }
    }

    [RelayCommand]
    private void DisableBiometrics()
    {
        if (Busy || _biometric is null) return;
        try
        {
            _biometric.Disable();
            BiometricsEnabled = _biometric.IsEnabled;
            Result = "Odblokowanie biometryczne wyłączone. Użyj hasła głównego.";
        }
        catch (Exception ex)
        {
            BiometricsEnabled = _biometric.IsEnabled;
            Result = "Nie udało się wyłączyć biometrii: " + ex.Message;
        }
    }

    [RelayCommand]
    private void Lock()
    {
        if (Busy) return;
        _vault.Lock();
        Entries.Clear();
        _selected = null;
        Search = "";
        Adding = Confirming = Deleting = false;
        ClearForm();
        Unlocked = false;
        Result = "";
    }

    [RelayCommand]
    private void BeginAdd()
    {
        if (!Unlocked || Busy) return;
        ClearForm();
        Editing = false;
        Result = "";
        Adding = true;
    }

    public void BeginEdit(VaultEntry entry)
    {
        if (!Unlocked || Busy) return;
        ClearForm();
        _editingEntry = entry;
        Editing = true;
        NewTitle = entry.Title;
        NewUsername = entry.Username;
        NewPassword = _vault.Password(entry.Id);
        Result = "";
        Adding = true;
    }

    [RelayCommand]
    private void CancelAdd() { Adding = false; ClearForm(); }

    [RelayCommand]
    private void Generate()
    {
        NewPassword = PasswordGenerator.Generate();
        if (Editing)
        {
            _generatedReplacement = true;
            Result = "Nowe hasło zostanie zapisane po zatwierdzeniu. Zmień je również w serwisie.";
        }
    }

    [RelayCommand]
    private async Task AddAsync()
    {
        if (Busy) return;
        try
        {
            if (string.IsNullOrWhiteSpace(NewTitle) || string.IsNullOrEmpty(NewPassword))
                throw new ArgumentException("Podaj nazwę wpisu i hasło.");
            Protocol.TypeCommand(1, NewUsername, NewPassword, 517);
            Busy = true;
            var title = NewTitle;
            var username = NewUsername;
            var password = NewPassword;
            var entry = _editingEntry;
            var preservePrevious = _generatedReplacement;
            await Task.Run(() =>
            {
                if (entry is null) _vault.Add(title, username, password);
                else _vault.Update(entry.Id, title, username, password, preservePrevious);
            });
            Adding = false;
            ClearForm();
            Refresh();
            Result = "Wpis zapisany.";
        }
        catch (Exception ex) { Result = "Nie udało się zapisać wpisu: " + ex.Message; }
        finally { Busy = false; }
    }

    public void PrepareTyping(VaultEntry entry, TypingMode mode)
    {
        if (!CanType || !Unlocked) return;
        _selected = entry;
        _typingMode = mode;
        ConfirmationText = mode switch
        {
            TypingMode.PreviousPassword => $"Wysłać stare hasło dla „{entry.Title}”, bez TAB i ENTER?",
            TypingMode.Password => $"Wysłać tylko hasło dla „{entry.Title}”, bez TAB i ENTER?",
            _ => $"Wysłać login, TAB, hasło i ENTER dla „{entry.Title}”?"
        };
        Result = "";
        Confirming = true;
    }

    public void PrepareDelete(VaultEntry entry)
    {
        if (Busy || !Unlocked) return;
        _selected = entry;
        ConfirmationText = $"Usunąć wpis „{entry.Title}” bez możliwości cofnięcia?";
        Result = "";
        Deleting = true;
    }

    [RelayCommand]
    private void CancelConfirmation() { Confirming = Deleting = false; _selected = null; }

    [RelayCommand]
    private async Task ConfirmTypingAsync()
    {
        var entry = _selected;
        Confirming = false;
        _selected = null;
        if (entry is null || _ble is null || !CanType || !Unlocked) return;
        Busy = true;
        try
        {
            var password = _typingMode == TypingMode.PreviousPassword
                ? _vault.PreviousPassword(entry.Id) : _vault.Password(entry.Id);
            Result = await _ble.TypeAsync(entry.Username, password, _typingMode != TypingMode.LoginAndPassword);
        }
        catch (Exception ex) { Result = ex.Message; }
        finally { Busy = false; }
    }

    [RelayCommand]
    private async Task ConfirmDeleteAsync()
    {
        var entry = _selected;
        Deleting = false;
        _selected = null;
        if (entry is null || Busy || !Unlocked) return;
        Busy = true;
        try
        {
            await Task.Run(() => _vault.Delete(entry.Id));
            Refresh();
            Result = "Wpis usunięty.";
        }
        catch (Exception ex) { Result = "Nie udało się usunąć wpisu: " + ex.Message; }
        finally { Busy = false; }
    }

    public byte[] GetExport()
    {
        using var buffer = new MemoryStream();
        _vault.Export(buffer);
        return buffer.ToArray();
    }

    public void SetResult(string message) => Result = message;

    private void ClearForm()
    {
        NewTitle = NewUsername = NewPassword = "";
        ShowPassword = false;
        Editing = false;
        _editingEntry = null;
        _generatedReplacement = false;
    }

    private void Refresh()
    {
        var all = _vault.Entries();
        var filtered = all.Where(e => e.Title.Contains(Search, StringComparison.CurrentCultureIgnoreCase)
            || e.Username.Contains(Search, StringComparison.CurrentCultureIgnoreCase));
        Entries.Clear();
        foreach (var entry in filtered) Entries.Add(new EntryViewModel(this, entry));
        CountText = $"{Entries.Count} / {all.Count}";
    }
}

public enum TypingMode { LoginAndPassword, Password, PreviousPassword }

public partial class EntryViewModel : ObservableObject
{
    private readonly MainViewModel _owner;
    private readonly VaultEntry _entry;
    public string Title => _entry.Title;
    public string Username => _entry.Username;
    public string Initial => Title.Length == 0 ? "?" : Title[..1].ToUpperInvariant();
    public bool CanType => _owner.CanType;
    public bool HasPreviousPassword => _entry.HasPreviousPassword;
    public bool HasNoPreviousPassword => !HasPreviousPassword;
    [ObservableProperty] public partial bool Expanded { get; set; }

    public EntryViewModel(MainViewModel owner, VaultEntry entry) { _owner = owner; _entry = entry; }
    public void RefreshCanType() => OnPropertyChanged(nameof(CanType));

    [RelayCommand] private void Toggle() => Expanded = !Expanded;
    [RelayCommand] private void TypeBoth() => _owner.PrepareTyping(_entry, TypingMode.LoginAndPassword);
    [RelayCommand] private void TypePassword() => _owner.PrepareTyping(_entry, TypingMode.Password);
    [RelayCommand] private void TypePreviousPassword() => _owner.PrepareTyping(_entry, TypingMode.PreviousPassword);
    [RelayCommand] private void Edit() => _owner.BeginEdit(_entry);
    [RelayCommand] private void Delete() => _owner.PrepareDelete(_entry);
}
