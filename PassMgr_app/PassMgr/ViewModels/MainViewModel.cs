using Avalonia.Collections;
using System;
using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.IO;
using System.Diagnostics;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using System.Threading;
using System.Globalization;
using Avalonia.Threading;
using Avalonia.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using PassMgr.Ble;
using PassMgr.Vault;
using PassMgr.AiShell;

namespace PassMgr.ViewModels;

public enum OperationMessageKind { Information, Success, Warning, Error }
internal sealed class AiShellEndMarker;

public sealed record AiShellMessage(string Kind, string Text)
{
    public bool DeniedByUser { get; init; }
    public string Label => DeniedByUser ? "COMMAND — ODRZUCONE PRZEZ UŻYTKOWNIKA" : Kind.ToUpperInvariant();
    public bool CanCopy => Kind is "model" or "result" or "command";
}

public partial class MainViewModel : ViewModelBase
{
    public string ApplicationVersion => typeof(MainViewModel).Assembly.GetName().Version!.ToString(3);

    private readonly IBleService? _ble;
    private readonly VaultStore _vault;
    private readonly IBiometricUnlock? _biometric;
    private readonly IScreenCaptureProtection? _screenCaptureProtection;
    private readonly Action<bool>? _onVaultStateChanged;
    private readonly PendingShareService? _pendingShares;
    private readonly IAutoPasteSettings? _autoPasteSettings;
    private VaultEntry? _selected;
    private TypingMode _typingMode;
    private VaultEntry? _editingEntry;
    private PasswordGeneratorSettings? _formGeneratorSettings;
    private bool _generatorSettingsConfirmed;
    private bool _generatedReplacement;
    private bool _blockScreenCaptures;
    private bool _startupBiometricsRequested;
    private QuickAction? _contextQuickAction;
    private QuickAction? _editingQuickAction;
    private byte[]? _restoreData;
    private double _screenWidth = 360;
    private long _resultVersion;
    private string? _confirmedDeviceId;
    private string? _deviceToDeleteId;
    private string _lastActiveDeviceId = "";
    private string? _pendingSavedContentDeleteName;
    private DeviceSettingsSnapshot? _deviceSettingsSnapshot;
    private string? _settingsDeviceId;
    private BondedBleDevice? _bondedDeviceToDelete;
    private long _deviceSettingsRequestVersion;
    private bool _unconfirmedDeviceSettingsDraft;
    private CancellationTokenSource? _deviceSettingsLoadCancellation;
    private CancellationTokenSource? _diagnosticsCancellation;
    private long _diagnosticsRequestVersion;
    private CancellationTokenSource? _textCancellation;
    private double _drawerHeight = 400;
    private bool _drawerTextLoadedFromVault;
    private bool _drawerTextFromShare;
    private long _clipboardReadVersion;
    private long _automaticClipboardReadVersion;
    private bool _autoPasteOnDrawerOpen = true;
    private bool _appendEnterOnSend;
    private int _preferredTextDelay = 10;
    private double _textDelay = 10;
    private double _textDelayMinimum = 10;
    private double _textDelayMaximum = 50;
    private bool _updatingTextDelay;
    private InputScheme? _pendingScheme;
    private VaultEntry? _schemeEntry;
    private IReadOnlyList<Guid> _initialSchemeIds = Array.Empty<Guid>();
    private readonly IReceivedDataStore? _receivedDataStore;
    private readonly IApiKeyStore? _apiKeyStore;
    private bool _hideAiShellTechnicalMessages = true;
    private bool _clearAiShellConsole = true;
    private bool _keepAiShellScreenOn = true;
    private bool _autoApproveAiShellCommands = true;
    private TaskCompletionSource<bool>? _aiCommandApproval;
    private readonly ReceiveBuffer _receiveBuffer;
    private readonly object _receiveSync = new();
    private readonly SemaphoreSlim _sendReceiveGate = new(1, 1);
    private uint? _receiveTransferId;
    private readonly HashSet<uint> _receivedTransferIds = new();
    private readonly HashSet<uint> _readingTransferIds = new();
    private readonly LmStudioClient _lmStudioClient = new();
    private AiShellSession? _aiShellSession;
    private string? _aiShellDeviceId;
    private CancellationTokenSource? _aiShellSessionCts;
    private CancellationTokenSource? _aiShellCts;
    private CancellationTokenSource? _aiContextMetadataCts;
    private int? _aiContextLength;
    private TaskCompletionSource<string>? _aiEotCompletion;
    private EotParser? _aiEotParser;
    private readonly SemaphoreSlim _aiShellGate = new(1, 1);
    private readonly HashSet<uint> _aiCommittedTransferIds = new();
    private int _aiReceivedBytes;
    private int _aiCurrentFrameBytes;
    private int _aiLastReportedFrameBytes = -1;
    private TimeSpan _aiShellResultTimeout = TimeSpan.FromSeconds(120);
    private bool _aiEnterMayHaveBeenSent;
    private bool _aiShellClosing;
    private Task _aiReceiverCleanup = Task.CompletedTask;
    private readonly HashSet<string> _aiDevicesWithAbandonedResult = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _aiDevicesNeedingShellRecovery = new(StringComparer.OrdinalIgnoreCase);
    private bool _aiLateMonitorRunning;
    private bool _aiLateReadFailed;
    private bool _aiHttpRequestFailed;
    private bool _aiStopRequested;
    private bool _aiEmergencyStop;
    private CancellationTokenSource? _aiCommandReceiveCts;
    private TaskCompletionSource<long>? _aiCommandCancel;
    private Stopwatch? _aiCommandClock;
    private DispatcherTimer? _aiCommandTimer;
    private string? _aiReceiveDeviceId;
    private TaskCompletionSource<bool>? _aiTimeoutDecision;
    private readonly HashSet<string> _aiExecutedCommands = new(StringComparer.Ordinal);

    [ObservableProperty] public partial string Status { get; set; } = "BLE jest dostępne tylko na Androidzie.";
    [ObservableProperty] public partial string ActiveDeviceName { get; private set; } = "Brak aktywnego dongla";
    [ObservableProperty] public partial string ActiveRssiText { get; private set; } = "RSSI: —";
    [ObservableProperty] public partial int ActiveSignalStrength { get; private set; }
    [ObservableProperty] public partial string DeviceRangeText { get; private set; } = "W zasięgu: 0 / 0";
    [ObservableProperty] public partial string SelectionModeText { get; private set; } = "Tryb: automatyczny";
    [ObservableProperty] public partial bool DeviceManagerOpen { get; set; }
    [ObservableProperty] public partial bool DeviceSettingsOpen { get; private set; }
    [ObservableProperty] public partial bool DiagnosticsOpen { get; private set; }
    [ObservableProperty] public partial bool DiagnosticsLoading { get; private set; }
    [ObservableProperty] public partial string DiagnosticsReport { get; private set; } = "";
    [ObservableProperty] public partial bool DeviceSettingsLoading { get; private set; }
    [ObservableProperty] public partial bool DeviceSettingsSaving { get; private set; }
    [ObservableProperty] public partial bool BondDeleteConfirming { get; private set; }
    [ObservableProperty] public partial bool BondDeleteRunning { get; private set; }
    [ObservableProperty] public partial bool BondManagementAvailable { get; private set; } = true;
    [ObservableProperty] public partial bool BondedDevicesExpanded { get; set; }
    [ObservableProperty] public partial string SettingsDeviceName { get; private set; } = "";
    [ObservableProperty] public partial string SettingsDeviceId { get; private set; } = "";
    [ObservableProperty] public partial string DeviceSettingsMessage { get; private set; } = "";
    [ObservableProperty] public partial string DeviceSettingsMessageKind { get; private set; } = "";
    [ObservableProperty] public partial string BondDeleteConfirmationText { get; private set; } = "";
    [ObservableProperty] public partial string UsbVidText { get; set; } = "";
    [ObservableProperty] public partial string UsbPidText { get; set; } = "";
    [ObservableProperty] public partial bool BootloaderLocked { get; set; }
    [ObservableProperty] public partial bool PairingLocked { get; set; }
    [ObservableProperty] public partial bool CdcDiagnosticsEnabled { get; set; }
    [ObservableProperty] public partial bool LedStatusEnabled { get; set; }
    [ObservableProperty] public partial int LedBrightness { get; set; } = 10;
    [ObservableProperty] public partial bool DeviceScanRunning { get; private set; }
    [ObservableProperty] public partial bool DeviceSearchCompleted { get; private set; }
    [ObservableProperty] public partial string ScreenCaptureSettingsError { get; private set; } = "";
    [ObservableProperty] public partial bool EditingDeviceName { get; private set; }
    [ObservableProperty] public partial bool ConfirmingDeviceDelete { get; private set; }
    [ObservableProperty] public partial string DeviceNameEdit { get; set; } = "";
    [ObservableProperty] public partial string DeviceDeleteConfirmationText { get; private set; } = "";
    [ObservableProperty] public partial bool AutomaticSelection { get; set; } = true;
    [ObservableProperty] public partial string Result { get; private set; } = "";
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ResultIsSuccess), nameof(ResultIsWarning), nameof(ResultIsError))]
    public partial OperationMessageKind ResultKind { get; private set; }
    public bool ResultIsSuccess => ResultKind == OperationMessageKind.Success;
    public bool ResultIsWarning => ResultKind == OperationMessageKind.Warning;
    public bool ResultIsError => ResultKind == OperationMessageKind.Error;
    [ObservableProperty] public partial bool Connected { get; set; }
    [ObservableProperty] public partial bool Busy { get; set; }
    [ObservableProperty] public partial bool Unlocking { get; set; }
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShouldKeepAiShellScreenOn))]
    public partial bool Unlocked { get; set; }
    [ObservableProperty] public partial bool Creating { get; set; }
    [ObservableProperty] public partial string MasterPassword { get; set; } = "";
    [ObservableProperty] public partial string MasterConfirmation { get; set; } = "";
    [ObservableProperty] public partial string Search { get; set; } = "";
    [ObservableProperty] public partial bool Adding { get; set; }
    [ObservableProperty] public partial bool Editing { get; set; }
    [ObservableProperty] public partial bool GeneratorSettingsOpen { get; set; }
    [ObservableProperty] public partial bool GeneratorIncludeLowercase { get; set; } = true;
    [ObservableProperty] public partial bool GeneratorIncludeUppercase { get; set; } = true;
    [ObservableProperty] public partial bool GeneratorIncludeDigits { get; set; } = true;
    [ObservableProperty] public partial bool GeneratorIncludeSpecial { get; set; } = true;
    [ObservableProperty] public partial string GeneratorCustomCharacters { get; set; } = "";
    [ObservableProperty] public partial double GeneratorLength { get; set; } = 20;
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
    [ObservableProperty] public partial bool EditingQuickAction { get; set; }
    [ObservableProperty] public partial string QuickActionLabel { get; set; } = "";
    [ObservableProperty] public partial bool QuickActionMenuVisible { get; set; }
    [ObservableProperty] public partial bool QuickActionDeleting { get; set; }
    [ObservableProperty] public partial bool RestoreConfirming { get; set; }
    [ObservableProperty] public partial bool QuickActionExecuting { get; set; }
    [ObservableProperty] public partial string RestoreMasterPassword { get; set; } = "";
    [ObservableProperty] public partial string RestoreFileName { get; set; } = "";
    [ObservableProperty] public partial string QuickActionConfirmationText { get; set; } = "";
    [ObservableProperty] public partial bool TextDrawerOpen { get; set; }
    public bool AutoPasteOnDrawerOpen
    {
        get => _autoPasteOnDrawerOpen;
        private set => SetProperty(ref _autoPasteOnDrawerOpen, value);
    }
    public bool AppendEnterOnSend
    {
        get => _appendEnterOnSend;
        set
        {
            if (value == _appendEnterOnSend) return;
            if (Busy || TextSending)
            {
                OnPropertyChanged();
                return;
            }
            try
            {
                _autoPasteSettings?.SetAppendEnterOnSend(value);
                SetProperty(ref _appendEnterOnSend, value);
            }
            catch (Exception ex)
            {
                OnPropertyChanged();
                TextTransferMessage = "Nie udało się zapisać ustawienia automatycznego ENTER: " + ex.Message;
            }
        }
    }
    [ObservableProperty] public partial bool TextSending { get; private set; }
    [ObservableProperty] public partial bool InterpretTextShortcuts { get; set; } = true;
    [ObservableProperty] public partial bool TextShortcutsHelpOpen { get; set; }
    [ObservableProperty] public partial string DrawerText { get; set; } = "";
    [ObservableProperty] public partial bool ShareOverwriteConfirming { get; private set; }
    [ObservableProperty] public partial bool SavedContentsOpen { get; set; }
    [ObservableProperty] public partial string SavedContentName { get; set; } = "";
    [ObservableProperty] public partial string SavedContentMessage { get; private set; } = "";
    [ObservableProperty] public partial bool SavedContentOverwriteConfirming { get; private set; }
    [ObservableProperty] public partial bool SavedContentDeleteConfirming { get; private set; }
    [ObservableProperty] public partial string SavedContentConfirmationText { get; private set; } = "";
    [ObservableProperty] public partial string TextTransferMessage { get; set; } = "";
    [ObservableProperty] public partial int TextSent { get; private set; }
    public double TextDelay
    {
        get => _textDelay;
        set
        {
            if (value == _textDelay) return;
            if (!double.IsFinite(value) || value is < 0 or > 50 || value % 5 != 0 ||
                (!_updatingTextDelay && (value < TextDelayMinimum || value > TextDelayMaximum)))
            {
                OnPropertyChanged();
                return;
            }
            if (!_updatingTextDelay)
            {
                try
                {
                    _autoPasteSettings?.SetTextDelay((int)value);
                    _preferredTextDelay = (int)value;
                }
                catch (Exception ex)
                {
                    OnPropertyChanged();
                    TextTransferMessage = "Nie udało się zapisać opóźnienia wysyłania tekstu: " + ex.Message;
                    return;
                }
            }
            if (SetProperty(ref _textDelay, value))
            {
                OnPropertyChanged(nameof(TextDelayLabel));
                OnPropertyChanged(nameof(TextDelayUnsupported));
                OnPropertyChanged(nameof(CanSendText));
            }
        }
    }
    public double TextDelayMinimum => _textDelayMinimum;
    public double TextDelayMaximum => _textDelayMaximum;
    [ObservableProperty] public partial double GlobalTypingDelay { get; set; } = 30;
    [ObservableProperty] public partial bool ReceivedDataOpen { get; set; }
    [ObservableProperty] public partial bool ReceiveActive { get; private set; }
    [ObservableProperty] public partial bool ReceiveReceiving { get; private set; }
    [ObservableProperty] public partial bool ReceiveError { get; private set; }
    [ObservableProperty] public partial bool ReceiveBusy { get; private set; }
    [ObservableProperty] public partial string ReceivedText { get; private set; } = "";
    [ObservableProperty] public partial string ReceiveStatusText { get; set; } = "Odbiór wyłączony";
    [ObservableProperty] public partial string ReceiveBufferText { get; private set; } = "0 bajtów / 256 KiB";
    [ObservableProperty] public partial string ReceiveToggleText { get; private set; } = "Włącz odbiór";
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShouldKeepAiShellScreenOn))]
    public partial bool AiShellOpen { get; private set; }
    [ObservableProperty] public partial string AiShellServerAddress { get; set; } = "";
    [ObservableProperty] public partial string AiShellApiKey { get; set; } = "";
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(AiShellModelSummary))]
    [NotifyPropertyChangedFor(nameof(CanInitializeAiShellEnvironment))]
    [NotifyPropertyChangedFor(nameof(CanSendAiShellPrompt), nameof(CanUseAiShellSendButton))]
    public partial string? AiShellSelectedModel { get; set; }
    [ObservableProperty] public partial AiShellKind AiShellKind { get; set; } = AiShellKind.PowerShell;
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(AiShellKindSummary))]
    public partial int AiShellKindIndex { get; set; }
    [ObservableProperty] public partial string AiShellStatus { get; private set; } = "AI Shell jest wyłączony";
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanEditAiShellConfiguration))]
    [NotifyPropertyChangedFor(nameof(CanSelectAiShellModel))]
    [NotifyPropertyChangedFor(nameof(CanInitializeAiShellEnvironment))]
    [NotifyPropertyChangedFor(nameof(CanSendAiShellPrompt), nameof(CanUseAiShellSendButton))]
    public partial bool AiShellBusy { get; private set; }
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanEditAiShellConfiguration))]
    [NotifyPropertyChangedFor(nameof(CanSelectAiShellModel))]
    [NotifyPropertyChangedFor(nameof(CanInitializeAiShellEnvironment))]
    [NotifyPropertyChangedFor(nameof(CanSendAiShellPrompt), nameof(CanUseAiShellSendButton))]
    public partial bool AiShellAgentRunning { get; private set; }
    [ObservableProperty] public partial bool AiShellStopVisible { get; private set; }
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(AiShellContextVisible))]
    public partial bool AiShellCommandStatusVisible { get; private set; }
    private const string AiShellInterruptStatus = "Przerywanie polecenia…";
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(AiShellCommandStatusFontSize))]
    public partial string AiShellCommandStatus { get; private set; } = "";
    public double AiShellCommandStatusFontSize => AiShellCommandStatus == AiShellInterruptStatus ? 12 : 14;
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(AiShellContextVisible))]
    public partial bool AiShellWaitingForLlm { get; private set; }
    [ObservableProperty] public partial bool AiShellTimeoutDecisionVisible { get; private set; }
    [ObservableProperty] public partial bool AiShellRetryAvailable { get; private set; }
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanInitializeAiShellEnvironment))]
    [NotifyPropertyChangedFor(nameof(CanSendAiShellPrompt), nameof(CanUseAiShellSendButton))]
    [NotifyPropertyChangedFor(nameof(CanToggleReceive))]
    public partial bool AiShellAwaitingLateResult { get; private set; }
    [ObservableProperty] public partial string AiShellContextText { get; private set; } = "Kontekst: zajętość i pojemność nieznane";
    [ObservableProperty] public partial double AiShellContextPercent { get; private set; }
    [ObservableProperty] public partial IBrush AiShellContextBrush { get; private set; } = Brushes.DodgerBlue;
    [ObservableProperty] public partial string AiShellPrompt { get; set; } = "";
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(AiShellLlmConnectionText))]
    [NotifyPropertyChangedFor(nameof(CanSelectAiShellModel))]
    [NotifyPropertyChangedFor(nameof(CanInitializeAiShellEnvironment))]
    [NotifyPropertyChangedFor(nameof(CanSendAiShellPrompt), nameof(CanUseAiShellSendButton))]
    public partial bool AiShellConnected { get; private set; }
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(AiShellDongleConnectionText))]
    [NotifyPropertyChangedFor(nameof(CanInitializeAiShellEnvironment))]
    [NotifyPropertyChangedFor(nameof(CanSendAiShellPrompt), nameof(CanUseAiShellSendButton))]
    public partial bool AiShellDongleConnected { get; private set; }
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(AiShellLlmConnectionText))]
    public partial bool AiShellLlmError { get; private set; }
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(AiShellDongleConnectionText))]
    public partial bool AiShellDongleError { get; private set; }
    [ObservableProperty] public partial bool AiShellConfigurationExpanded { get; set; } = true;
    [ObservableProperty] public partial bool AiShellExecutionActive { get; private set; }
    [ObservableProperty] public partial string AiShellEnvironmentStatus { get; private set; } = "Środowisko niezainicjalizowane.";
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanSendAiShellPrompt), nameof(CanUseAiShellSendButton))]
    public partial bool AiShellEnvironmentReady { get; private set; }
    public bool AiShellContextVisible => !AiShellWaitingForLlm && !AiShellCommandStatusVisible;
    public bool CanEditAiShellConfiguration => !AiShellBusy && !AiShellAgentRunning;
    public bool CanSelectAiShellModel => AiShellConnected && CanEditAiShellConfiguration;
    public bool CanInitializeAiShellEnvironment => AiShellConnected && AiShellDongleConnected &&
        !AiShellAwaitingLateResult && !string.IsNullOrWhiteSpace(AiShellSelectedModel) && CanEditAiShellConfiguration;
    // After an unconfirmed interruption the conversation can continue, but
    // RunAiShellLoopAsync still requires a ready environment before any HID command.
    public bool CanUseAiShellSendButton => AiShellAwaitingCommandApproval || CanSendAiShellPrompt;
    public bool CanSendAiShellPrompt => CanInitializeAiShellEnvironment &&
        (AiShellEnvironmentReady ||
         _aiShellSession?.CurrentEnvironmentState == AiShellSession.EnvironmentState.InterruptUnconfirmed);
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(AiShellSendButtonText))]
    [NotifyPropertyChangedFor(nameof(CanUseAiShellSendButton))]
    public partial bool AiShellAwaitingCommandApproval { get; private set; }
    public string AiShellSendButtonText => AiShellAwaitingCommandApproval ? "Akceptuj" : "Wyślij";

    public string AiShellModelSummary => string.IsNullOrWhiteSpace(AiShellSelectedModel) ? "Wybierz model" : AiShellSelectedModel;
    public string AiShellKindSummary => AiShellKindIndex == 1 ? "Bash" : "PowerShell";
    public string AiShellLlmConnectionText => "LLM: " + (AiShellLlmError ? "błąd" : AiShellConnected ? "połączony" : "rozłączony");
    public string AiShellDongleConnectionText => "Dongiel: " + (AiShellDongleError ? "błąd" : AiShellDongleConnected ? "połączony" : "rozłączony");
    public ObservableCollection<string> AiShellModels { get; } = new();
    public IReadOnlyList<int> AiShellResultTimeoutOptions { get; } = Enumerable.Range(1, 20).Select(i => i * 30).ToArray();
    public int AiShellResultTimeoutSeconds
    {
        get => (int)_aiShellResultTimeout.TotalSeconds;
        set
        {
            if (value is < 30 or > 600 || value % 30 != 0 || value == AiShellResultTimeoutSeconds) return;
            try
            {
                _autoPasteSettings?.SetAiShellResultTimeoutSeconds(value);
            }
            catch (Exception ex)
            {
                AiShellMessages.Add(new AiShellMessage("error", "Nie udało się zapisać czasu oczekiwania: " + ex.Message));
                OnPropertyChanged();
                return;
            }
            _aiShellResultTimeout = TimeSpan.FromSeconds(value);
            OnPropertyChanged();
        }
    }
    public ObservableCollection<AiShellMessage> AiShellMessages { get; } = new();
    public ObservableCollection<AiShellMessage> VisibleAiShellMessages { get; } = new();
    public AvaloniaList<object> AiShellRows { get; } = new();
    public bool HideAiShellTechnicalMessages
    {
        get => _hideAiShellTechnicalMessages;
        set
        {
            if (_hideAiShellTechnicalMessages == value) return;
            try
            {
                _autoPasteSettings?.SetHideAiShellTechnicalMessages(value);
            }
            catch (Exception ex)
            {
                AiShellMessages.Add(new AiShellMessage("error",
                    "Nie udało się zapisać ustawienia ukrywania komunikatów TECHNICAL: " + ex.Message));
                OnPropertyChanged();
                return;
            }

            _hideAiShellTechnicalMessages = value;
            OnPropertyChanged();
            RefreshVisibleAiShellMessages();
        }
    }
    public bool AutoApproveAiShellCommands
    {
        get => _autoApproveAiShellCommands;
        set
        {
            if (_autoApproveAiShellCommands == value) return;
            try
            {
                _autoPasteSettings?.SetAutoApproveAiShellCommands(value);
                _autoApproveAiShellCommands = value;
            }
            catch (Exception ex)
            {
                AiShellMessages.Add(new AiShellMessage("error",
                    "Nie udało się zapisać ustawienia automatycznego zatwierdzania poleceń: " + ex.Message));
            }
            OnPropertyChanged();
        }
    }

    public bool ClearAiShellConsole
    {
        get => _clearAiShellConsole;
        set
        {
            if (_clearAiShellConsole == value) return;
            try
            {
                _autoPasteSettings?.SetClearAiShellConsole(value);
                _clearAiShellConsole = value;
            }
            catch (Exception ex)
            {
                AiShellMessages.Add(new AiShellMessage("error",
                    "Nie udało się zapisać ustawienia czyszczenia konsoli: " + ex.Message));
            }
            OnPropertyChanged();
        }
    }
    public bool KeepAiShellScreenOn
    {
        get => _keepAiShellScreenOn;
        set
        {
            if (_keepAiShellScreenOn == value) return;
            try
            {
                _autoPasteSettings?.SetKeepAiShellScreenOn(value);
                _keepAiShellScreenOn = value;
            }
            catch (Exception ex)
            {
                AiShellMessages.Add(new AiShellMessage("error",
                    "Nie udało się zapisać ustawienia pozostawiania włączonego ekranu: " + ex.Message));
            }
            OnPropertyChanged();
            OnPropertyChanged(nameof(ShouldKeepAiShellScreenOn));
        }
    }

    public bool ShouldKeepAiShellScreenOn => AiShellOpen && Unlocked && KeepAiShellScreenOn;

    [ObservableProperty] public partial bool SchemeActionOverlayOpen { get; set; }
    [ObservableProperty] public partial string SchemeConfirmationSequence { get; private set; } = "";
    [ObservableProperty] public partial string SchemeConfirmationColor { get; private set; } = "#2563EB";
    [ObservableProperty] public partial InputScheme? SchemeConfirmation { get; private set; }
    [ObservableProperty] public partial bool SchemeMissingOldPassword { get; private set; }
    public double DrawerHeight => _drawerHeight;
    public double DrawerOffset => TextDrawerOpen ? 0 : Math.Max(0, _drawerHeight - 36);
    public double DrawerArrowAngle => TextDrawerOpen ? 180 : 0;
    public string TextShortcutsHelp => _ble?.TextShortcutHelp ?? "Połącz dongiel, aby sprawdzić obsługiwane klawisze.";
    public bool CanSendText => CanType && DrawerText.Length > 0 && !TextDelayUnsupported;
    public bool CanReceiveClipboardActions => ReceivedText.Length > 0 && Unlocked;
    public bool SupportsUsbRx => _ble?.SupportsUsbRx == true;
    public bool CanToggleReceive => !ReceiveBusy && !TextSending && Unlocked && !AiShellAwaitingLateResult;
    public bool ReceiveHasData => ReceivedText.Length > 0;
    public bool ReceiveIndicatorError => ReceiveError;
    public bool ReceiveIndicatorReceiving => !ReceiveError && ReceiveReceiving;
    public bool ReceiveIndicatorActive => !ReceiveError && !ReceiveReceiving && ReceiveActive;
    public bool ReceiveIndicatorHasData => !ReceiveError && !ReceiveReceiving && !ReceiveActive && ReceiveHasData;
    public bool ReceiveIndicatorActiveWithData => ReceiveIndicatorActive && ReceiveHasData;
    public string ReceiveIndicatorDescription =>
        $"Odebrane dane. {(ReceiveError ? "Błąd odbioru. " : ReceiveReceiving ? "Trwa odbieranie. " : "")}" +
        $"{(ReceiveActive ? "Odbiór włączony" : "Odbiór wyłączony")}, " +
        $"{(ReceiveHasData ? "bufor zawiera dane" : "bufor pusty")}.";
    public string TextCount => $"{DrawerText.Length} znaków";
    public string TextProgress => $"{TextSent} / {DrawerText.Length} znaków — {(DrawerText.Length == 0 ? 0 : TextSent * 100L / DrawerText.Length)}%";
    public double TextProgressPercent => DrawerText.Length == 0 ? 0 : (double)TextSent * 100 / DrawerText.Length;
    public string TextDelayLabel => $"{TextDelay:0} ms";
    public bool TextDelayUnsupported =>
        !(_ble?.KeyIntervalCapabilities ?? KeyIntervalCapabilities.Legacy).Supports((int)TextDelay);
    public string TextDelayUnsupportedMessage =>
        $"Dongiel obsługuje interwał {_ble?.KeyIntervalCapabilities.MinimumMs ?? 10}–" +
        $"{_ble?.KeyIntervalCapabilities.MaximumMs ?? 500} ms.";
    public ObservableCollection<EntryViewModel> Entries { get; } = new();
    public ObservableCollection<QuickActionViewModel> QuickActions { get; } = new();
    public ObservableCollection<QuickActionStepViewModel> QuickActionSteps { get; } = new();
    public ObservableCollection<SavedTextContent> SavedContents { get; } = new();
    public ObservableCollection<HidDeviceRowViewModel> HidDevices { get; } = new();
    public ObservableCollection<BondedBleDevice> BondedDevices { get; } = new();
    public ObservableCollection<HidDeviceCandidateRowViewModel> DiscoveredHidDevices { get; } = new();
    private string? _pairingBluetoothAddress;
    public ObservableCollection<InputScheme> InputSchemes { get; } = new();
    public ObservableCollection<InputSchemeSelectionViewModel> InputSchemeSelections { get; } = new();
    public bool Locked => !Unlocked;
    public bool HasPendingShare => _pendingShares?.HasPending == true;
    public bool CanInteract => !Busy && !AiShellOpen;
    public bool OtherBusy => Busy && !Unlocking && !TextSending;
    public bool CanType => Connected && _ble?.IsReady == true && !Busy && !AiShellOpen;
    public bool QuickActionsDisconnected => !Connected;
    public bool HasBleDeviceManager => _ble is not null;
    public bool CanEditDeviceSettings => _deviceSettingsSnapshot?.Writable == true &&
        !DeviceSettingsLoading && !DeviceSettingsSaving && !BondDeleteRunning;
    public bool CanEditCdcDiagnostics => CanEditDeviceSettings && _deviceSettingsSnapshot?.CdcDiagnosticsEnabled is not null;
    public bool CdcDiagnosticsUnavailable => _deviceSettingsSnapshot is not null && _deviceSettingsSnapshot.CdcDiagnosticsEnabled is null;
    public bool LedSettingsVisible => _deviceSettingsSnapshot?.Led is not null;
    public bool CanIdentifyDongle => _deviceSettingsSnapshot?.Led?.Supported == true &&
        !DeviceSettingsLoading && !DeviceSettingsSaving && !BondDeleteRunning;
    public string SettingsFirmwareVersion => "Wersja firmware: " + (_deviceSettingsSnapshot?.FirmwareVersion ?? "niedostępna");
    public bool HasDeviceSettingsChanges => _deviceSettingsSnapshot is not null &&
        DeviceManagementProtocol.TryParseUsbId(UsbVidText, out var vid) &&
        DeviceManagementProtocol.TryParseUsbId(UsbPidText, out var pid) &&
        (vid != _deviceSettingsSnapshot.UsbVid || pid != _deviceSettingsSnapshot.UsbPid ||
         BootloaderLocked != _deviceSettingsSnapshot.BootloaderLocked ||
         PairingLocked != _deviceSettingsSnapshot.PairingLocked ||
         (_deviceSettingsSnapshot.CdcDiagnosticsEnabled is bool enabled && CdcDiagnosticsEnabled != enabled) ||
         (_deviceSettingsSnapshot.Led is { } led &&
          (LedStatusEnabled != led.Enabled || LedBrightness != led.Brightness)));
    public bool CanSaveDeviceSettings => CanEditDeviceSettings && HasDeviceSettingsChanges &&
        string.IsNullOrEmpty(DeviceSettingsValidationMessage);
    public bool CanRetryDeviceSettingsRead => DeviceSettingsOpen && !DeviceSettingsLoading &&
        !DeviceSettingsSaving && !string.IsNullOrEmpty(_settingsDeviceId);
    public bool ShowDeviceSettingsRetry => DeviceSettingsOpen && _deviceSettingsSnapshot is null &&
        !DeviceSettingsLoading && !string.IsNullOrEmpty(_settingsDeviceId);
    public bool CanDeleteBondedDevice => !BondDeleteRunning && !DeviceSettingsLoading && !DeviceSettingsSaving;
    public bool CanCloseDeviceSettings => !BondDeleteRunning && !DeviceSettingsSaving;
    public string DeviceSettingsValidationMessage
    {
        get
        {
            if (_deviceSettingsSnapshot is null) return "";
            if (!DeviceManagementProtocol.TryParseUsbId(UsbVidText, out _))
                return "VID musi zawierać cztery cyfry HEX z zakresu 0001–FFFE.";
            if (!DeviceManagementProtocol.TryParseUsbId(UsbPidText, out _))
                return "PID musi zawierać cztery cyfry HEX z zakresu 0001–FFFE.";
            if (_deviceSettingsSnapshot is { Writable: false })
                return "Pamięć konfiguracji dongla jest niedostępna lub ma nieobsługiwaną wersję.";
            return "";
        }
    }
    public string BondedDevicesHeader => $"SPAROWANE URZĄDZENIA ({BondedDevices.Count})";
    public bool DeviceSettingsMessageIsError => DeviceSettingsMessageKind == "error";
    public bool DeviceSettingsMessageIsWarning => DeviceSettingsMessageKind == "warning";
    public bool DeviceSettingsMessageIsSuccess => DeviceSettingsMessageKind == "success";
    public bool CanScanForDevices => !DeviceScanRunning && _pairingBluetoothAddress is null;
    public bool CanChangeSelectionMode => CanScanForDevices;
    public bool HasNoDiscoveredHidDevices => DiscoveredHidDevices.Count == 0;
    public bool HasSavedContents => SavedContents.Count > 0;
    public bool SavedContentsEmpty => SavedContents.Count == 0;
    public bool HasSavedContentMessage => SavedContentMessage.Length > 0;
    public bool ShowNoDiscoveredHidDevices => DeviceSearchCompleted && HasNoDiscoveredHidDevices && CanScanForDevices;
    public bool ShowNoBondedDevices => BondManagementAvailable && BondedDevices.Count == 0;
    public string DeviceManagerModeText => AutomaticSelection ? "Automatyczny wybór dongla" : "Ręczny wybór";
    public double QuickActionButtonSize => Math.Max(40, (Math.Min(Math.Max(_screenWidth - 32, 240), 720) - 32) / 5);
    public double InputSchemeButtonSize => Math.Max(44, (Math.Min(Math.Max(_screenWidth - 56, 240), 720) - 32) / 5);
    public bool CanAddQuickAction => QuickActions.Count < QuickActionRules.MaximumActions;
    public int QuickActionCount => QuickActions.Count;
    public bool CanAddQuickActionStep => QuickActionSteps.Count < QuickActionRules.MaximumSteps;
    public bool CanSaveQuickAction => !Busy && !string.IsNullOrWhiteSpace(QuickActionLabel) && QuickActionSteps.Count is > 0 and <= QuickActionRules.MaximumSteps;
    public bool CanSaveTextContent => Unlocked && !Busy && !string.IsNullOrWhiteSpace(SavedContentName) && DrawerText.Length > 0;
    public bool CanRestore => !Busy && RestoreMasterPassword.Length > 0;
    public string UnlockTitle => Creating ? "Utwórz sejf" : "Odblokuj sejf";
    public string UnlockButton => Creating ? "Utwórz sejf" : "Odblokuj";
    public string UnlockProgressText => Creating ? "Tworzenie sejfu..." : "Odblokowywanie sejfu...";
    public string EntryDialogTitle => Editing ? "Edytuj wpis" : "Nowy wpis";
    private PasswordGeneratorSettings? FormGeneratorSettings
    {
        get => _formGeneratorSettings;
        set
        {
            if (SetProperty(ref _formGeneratorSettings, value))
                OnPropertyChanged(nameof(GenerateButtonText));
        }
    }

    private PasswordGeneratorSettings EffectiveGeneratorSettings => FormGeneratorSettings ?? PasswordGeneratorSettings.Default;

    public string GenerateButtonText
    {
        get
        {
            var length = EffectiveGeneratorSettings.Length;
            var unit = length % 10 is >= 2 and <= 4 && length % 100 is not (>= 12 and <= 14) ? "znaki" : "znaków";
            return $"Generuj hasło — {length} {unit}";
        }
    }
    public string GeneratorSettingsError => PasswordGenerator.GetValidationError(CreateGeneratorSettings()) ?? "";
    public bool CanGenerateConfiguredPassword => GeneratorSettingsError.Length == 0;
    public char PasswordMask => ShowPassword ? '\0' : '●';
    public bool CanConfigureBiometrics => _biometric?.IsSupported == true && !BiometricsEnabled;
    public bool CanUseBiometrics => _biometric?.IsSupported == true && !Creating && BiometricsEnabled;
    public bool CanConfigureScreenCaptureProtection => _screenCaptureProtection is not null;
    public bool BlockScreenCaptures
    {
        get => _blockScreenCaptures;
        set
        {
            if (_screenCaptureProtection is null || _blockScreenCaptures == value) return;
            try
            {
                _screenCaptureProtection.SetEnabled(value);
                SetProperty(ref _blockScreenCaptures, value);
                ScreenCaptureSettingsError = "";
            }
            catch (Exception ex)
            {
                OnPropertyChanged();
                ScreenCaptureSettingsError = "Nie udało się zapisać ustawienia: " + ex.Message;
                SetResult(ScreenCaptureSettingsError, OperationMessageKind.Warning);
            }
        }
    }

    public MainViewModel() : this(new VaultStore(Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "PassMgr", "vault.kdbx")),
        App.BleService, App.BiometricUnlock, App.ReportVaultState, App.ScreenCaptureProtection, App.PendingShares,
        App.ReceivedDataStore, App.AutoPasteSettings, App.LmStudioApiKeyStore)
    {
        App.ReportVaultState(false);
    }

    public MainViewModel(VaultStore vault, IBleService? ble, IBiometricUnlock? biometric,
        Action<bool>? onVaultStateChanged = null, IScreenCaptureProtection? screenCaptureProtection = null,
        PendingShareService? pendingShares = null, IReceivedDataStore? receivedDataStore = null,
        IAutoPasteSettings? autoPasteSettings = null, IApiKeyStore? apiKeyStore = null)
    {
        _vault = vault;
        _ble = ble;
        _biometric = biometric;
        _screenCaptureProtection = screenCaptureProtection;
        _blockScreenCaptures = screenCaptureProtection?.IsEnabled ?? true;
        _onVaultStateChanged = onVaultStateChanged;
        _pendingShares = pendingShares;
        _receivedDataStore = receivedDataStore;
        _autoPasteSettings = autoPasteSettings;
        _apiKeyStore = apiKeyStore;
        _hideAiShellTechnicalMessages = autoPasteSettings?.HideAiShellTechnicalMessages ?? true;
        _clearAiShellConsole = autoPasteSettings?.ClearAiShellConsole ?? true;
        _keepAiShellScreenOn = autoPasteSettings?.KeepAiShellScreenOn ?? true;
        _autoApproveAiShellCommands = autoPasteSettings?.AutoApproveAiShellCommands ?? true;
        var resultTimeout = autoPasteSettings?.AiShellResultTimeoutSeconds ?? 120;
        _aiShellResultTimeout = TimeSpan.FromSeconds(resultTimeout is >= 30 and <= 600 && resultTimeout % 30 == 0 ? resultTimeout : 120);
        _autoPasteOnDrawerOpen = autoPasteSettings?.AutoPasteOnDrawerOpen ?? true;
        _appendEnterOnSend = autoPasteSettings?.AppendEnterOnSend ?? false;
        _preferredTextDelay = autoPasteSettings?.TextDelay ?? 10;
        AiShellServerAddress = autoPasteSettings?.LmStudioServerAddress ?? "";
        UpdateTextDelayRange();
        _receiveBuffer = new ReceiveBuffer();
        // The configuration and the end anchor share the virtualized viewport with messages.
        AiShellRows.Add(this);
        AiShellRows.Add(new AiShellEndMarker());
        AiShellMessages.CollectionChanged += AiShellMessagesCollectionChanged;
        Creating = !_vault.Exists;
        BiometricsEnabled = _biometric?.IsEnabled == true;
        if (_ble is not null) GlobalTypingDelay = _ble.GlobalTypingDelay;
        if (_ble is null) return;
        Status = _ble.Status;
        Connected = _ble.IsConnected;
        _ble.StateChanged += (message, connected) => Dispatcher.UIThread.Post(() =>
        {
            var wasConnected = Connected;
            Status = message;
            Connected = connected;
            if (connected && !wasConnected && AiShellOpen)
                _ = UpdateAiShellLedAsync(_aiShellDeviceId, true);
            if (!connected)
            {
                if (AiShellOpen)
                    ReportAiShellDiagnostic("ble-connection-loss",
                        $"BLE disconnected while receive owner was {GetAiShellReceiveOwner()}.");
                EndReceiveSession(false);
                if (AiShellOpen)
                {
                    if (_aiCommandCancel?.Task.IsCompletedSuccessfully != true)
                        StopAiShellIteration(emergency: false);
                    AiShellRetryAvailable = false;
                    SetAiShellEnvironmentState(AiShellSession.EnvironmentState.Uninitialized);
                    AiShellDongleConnected = false;
                    AiShellDongleError = true;
                    AiShellStatus = "Utracono połączenie z donglem.";
                    if (AiShellAwaitingLateResult)
                    {
                        AiShellStatus += " Wynik polecenia mógł zostać utracony; polecenie może nadal działać.";
                        AiShellMessages.Add(new AiShellMessage("error", AiShellStatus));
                    }
                }
            }
            if (connected && AiShellOpen && AiShellDongleError &&
                string.Equals(_aiShellDeviceId, _ble.ActiveDeviceId, StringComparison.OrdinalIgnoreCase))
                AiShellStatus = "Dongiel ponownie połączony. Użyj przycisku Połącz, aby wznowić kanał zwrotny.";
            if (!connected && Confirming)
                InvalidateTypingConfirmation();
            UpdateTextDelayRange();
            UpdateDeviceSummary();
        });
        _ble.DevicesChanged += () => Dispatcher.UIThread.Post(() =>
        {
            RefreshDeviceManager();
            UpdateTextDelayRange();
            if (Confirming && !string.Equals(_confirmedDeviceId, _ble.ActiveDeviceId, StringComparison.Ordinal))
                InvalidateTypingConfirmation();
        });
        _ble.DeviceOperationChanged += message => Dispatcher.UIThread.Post(() =>
        {
            if (_pairingBluetoothAddress is not null) SetResult(message, OperationMessageKind.Information);
        });
        _ble.RxEventReceived += receiveEvent =>
        {
            var receiverSession = _aiShellSession;
            Dispatcher.UIThread.Post(() =>
            {
                if (!ReferenceEquals(receiverSession, _aiShellSession) || _aiShellClosing) return;
                if (AiShellOpen)
                    ReportAiShellDiagnostic("ble-rx-event",
                        $"{receiveEvent.Type}, code={receiveEvent.Code ?? "none"}, " +
                        $"transferId={receiveEvent.TransferId?.ToString() ?? "none"}, " +
                        $"totalBytes={receiveEvent.TotalBytes?.ToString() ?? "none"}, " +
                        $"owner={GetAiShellReceiveOwner()}.");
                HandleReceiveEvent(receiveEvent);
            });
        };
        AutomaticSelection = _ble.AutomaticSelection;
        RefreshDeviceManager();
        UpdateDeviceSummary();
    }

    partial void OnReceiveActiveChanged(bool value)
    {
        ReceiveToggleText = value ? "Wyłącz odbiór" : "Włącz odbiór";
        RefreshReceiveIndicator();
    }
    partial void OnReceiveReceivingChanged(bool value) => RefreshReceiveIndicator();
    partial void OnReceiveErrorChanged(bool value) => RefreshReceiveIndicator();
    partial void OnReceivedTextChanged(string value)
    {
        OnPropertyChanged(nameof(CanReceiveClipboardActions));
        RefreshReceiveIndicator();
    }
    private void RefreshReceiveIndicator()
    {
        OnPropertyChanged(nameof(ReceiveHasData));
        OnPropertyChanged(nameof(ReceiveIndicatorError));
        OnPropertyChanged(nameof(ReceiveIndicatorReceiving));
        OnPropertyChanged(nameof(ReceiveIndicatorActive));
        OnPropertyChanged(nameof(ReceiveIndicatorHasData));
        OnPropertyChanged(nameof(ReceiveIndicatorActiveWithData));
        OnPropertyChanged(nameof(ReceiveIndicatorDescription));
    }
    partial void OnReceiveBusyChanged(bool value) => OnPropertyChanged(nameof(CanToggleReceive));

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
    partial void OnUnlockedChanged(bool value)
    {
        BlockScreenCaptures = true;
        _onVaultStateChanged?.Invoke(value);
        OnPropertyChanged(nameof(Locked));
        OnPropertyChanged(nameof(CanSaveTextContent));
        OnPropertyChanged(nameof(CanToggleReceive));
        if (!value)
        {
            _ = CloseAiShellAsync();
            if (DeviceSettingsOpen && !DeviceSettingsSaving && !BondDeleteRunning)
                CloseDeviceSettings();
            _clipboardReadVersion++;
            EndReceiveSession(false);
            ReceivedText = "";
            ReceiveStatusText = "Odbiór niedostępny po zablokowaniu";
            RefreshReceiveBufferText();
            ShareOverwriteConfirming = false;
            if (_drawerTextFromShare || _drawerTextLoadedFromVault || SavedContents.Any(item => item.Content == DrawerText))
                DrawerText = "";
            _drawerTextFromShare = false;
            _drawerTextLoadedFromVault = false;
            SavedContents.Clear();
            OnPropertyChanged(nameof(HasSavedContents));
            OnPropertyChanged(nameof(SavedContentsEmpty));
            SavedContentsOpen = false;
            SavedContentName = "";
            SavedContentMessage = "";
            CancelSavedContentConfirmation();
        }
        else
        {
            try
            {
                var stored = _receivedDataStore?.Load() ?? "";
                _receiveBuffer.Clear();
                if (stored.Length > 0 && Encoding.UTF8.GetByteCount(stored) <= ReceiveBuffer.MaximumBufferBytes)
                    _receiveBuffer.TryAppend(stored);
                ReceivedText = _receiveBuffer.Text;
                ReceiveStatusText = ReceiveActive ? "Odbiór włączony" : "Odbiór wyłączony";
                RefreshReceiveBufferText();
            }
            catch (Exception ex)
            {
                ReceivedText = "";
                ReceiveStatusText = "Nie udało się odczytać bufora: " + ex.Message;
            }
        }
    }
    partial void OnBusyChanged(bool value)
    {
        if (value) SetResult("");
        OnPropertyChanged(nameof(CanInteract));
        OnPropertyChanged(nameof(OtherBusy));
        OnPropertyChanged(nameof(CanType));
        OnPropertyChanged(nameof(CanSendText));
        OnPropertyChanged(nameof(CanSaveQuickAction));
        OnPropertyChanged(nameof(CanSaveTextContent));
        OnPropertyChanged(nameof(CanRestore));
        foreach (var entry in Entries)
        {
            entry.RefreshCanType();
            foreach (var scheme in entry.Schemes) scheme.Refresh();
        }
        foreach (var action in QuickActions) action.RefreshButtonState();
    }
    partial void OnUnlockingChanged(bool value) => OnPropertyChanged(nameof(OtherBusy));
    partial void OnTextSendingChanged(bool value)
    {
        OnPropertyChanged(nameof(OtherBusy));
        OnPropertyChanged(nameof(CanToggleReceive));
    }
    partial void OnConnectedChanged(bool value)
    {
        if (!value) SchemeActionOverlayOpen = false;
        OnPropertyChanged(nameof(CanType));
        OnPropertyChanged(nameof(CanSendText));
        OnPropertyChanged(nameof(QuickActionsDisconnected));
        foreach (var entry in Entries)
        {
            entry.RefreshCanType();
            foreach (var scheme in entry.Schemes) scheme.Refresh();
        }
        foreach (var action in QuickActions) action.RefreshButtonState();
    }
    partial void OnShowPasswordChanged(bool value) => OnPropertyChanged(nameof(PasswordMask));
    partial void OnEditingChanged(bool value)
    {
        OnPropertyChanged(nameof(EntryDialogTitle));
    }
    partial void OnGeneratorIncludeLowercaseChanged(bool value) => RefreshGeneratorSettingsState();
    partial void OnGeneratorIncludeUppercaseChanged(bool value) => RefreshGeneratorSettingsState();
    partial void OnGeneratorIncludeDigitsChanged(bool value) => RefreshGeneratorSettingsState();
    partial void OnGeneratorIncludeSpecialChanged(bool value) => RefreshGeneratorSettingsState();
    partial void OnGeneratorCustomCharactersChanged(string value) => RefreshGeneratorSettingsState();
    partial void OnGeneratorLengthChanged(double value) => RefreshGeneratorSettingsState();
    partial void OnSearchChanged(string value) { if (Unlocked) Refresh(); }
    partial void OnQuickActionLabelChanged(string value) => OnPropertyChanged(nameof(CanSaveQuickAction));
    partial void OnSavedContentNameChanged(string value)
    {
        OnPropertyChanged(nameof(CanSaveTextContent));
        SavedContentMessage = "";
    }
    partial void OnSavedContentMessageChanged(string value) => OnPropertyChanged(nameof(HasSavedContentMessage));
    partial void OnRestoreMasterPasswordChanged(string value) => OnPropertyChanged(nameof(CanRestore));
    partial void OnEditingQuickActionChanged(bool value) => OnPropertyChanged(nameof(CanSaveQuickAction));
    partial void OnUsbVidTextChanged(string value)
    {
        var uppercase = value.ToUpperInvariant();
        if (!string.Equals(value, uppercase, StringComparison.Ordinal))
        {
            UsbVidText = uppercase;
            return;
        }
        RefreshDeviceSettingsState();
    }
    partial void OnUsbPidTextChanged(string value)
    {
        var uppercase = value.ToUpperInvariant();
        if (!string.Equals(value, uppercase, StringComparison.Ordinal))
        {
            UsbPidText = uppercase;
            return;
        }
        RefreshDeviceSettingsState();
    }
    partial void OnBootloaderLockedChanged(bool value) => RefreshDeviceSettingsState();
    partial void OnPairingLockedChanged(bool value) => RefreshDeviceSettingsState();
    partial void OnCdcDiagnosticsEnabledChanged(bool value) => RefreshDeviceSettingsState();
    partial void OnLedStatusEnabledChanged(bool value) => RefreshDeviceSettingsState();
    partial void OnLedBrightnessChanged(int value) => RefreshDeviceSettingsState();
    partial void OnDeviceSettingsLoadingChanged(bool value) => RefreshDeviceSettingsState();
    partial void OnDeviceSettingsSavingChanged(bool value) => RefreshDeviceSettingsState();
    partial void OnBondDeleteRunningChanged(bool value) => RefreshDeviceSettingsState();
    partial void OnBondManagementAvailableChanged(bool value) =>
        OnPropertyChanged(nameof(ShowNoBondedDevices));
    partial void OnTextDrawerOpenChanged(bool value)
    {
        OnPropertyChanged(nameof(DrawerOffset));
        OnPropertyChanged(nameof(DrawerArrowAngle));
        if (value) InterpretTextShortcuts = true;
    }
    partial void OnAiShellKindIndexChanged(int value) =>
        AiShellKind = value == 1 ? AiShellKind.Bash : AiShellKind.PowerShell;

    private void AiShellMessagesCollectionChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        if (e.Action == NotifyCollectionChangedAction.Add &&
            e.NewStartingIndex + e.NewItems!.Count == AiShellMessages.Count)
        {
            foreach (AiShellMessage message in e.NewItems)
                if (!HideAiShellTechnicalMessages || message.Kind != "technical")
                {
                    VisibleAiShellMessages.Add(message);
                    AiShellRows.Insert(AiShellRows.Count - 1, message);
                }
        }
        else
        {
            RefreshVisibleAiShellMessages();
        }
    }

    private void RefreshVisibleAiShellMessages()
    {
        VisibleAiShellMessages.Clear();
        foreach (var message in AiShellMessages)
            if (!HideAiShellTechnicalMessages || message.Kind != "technical")
                VisibleAiShellMessages.Add(message);
        AiShellRows.RemoveRange(1, AiShellRows.Count - 2);
        AiShellRows.InsertRange(1, VisibleAiShellMessages);
    }

    partial void OnAiShellKindChanged(AiShellKind value) =>
        SetAiShellEnvironmentState(AiShellSession.EnvironmentState.Uninitialized);

    partial void OnAiShellSelectedModelChanged(string? value)
    {
        _aiContextMetadataCts?.Cancel();
        _aiContextLength = null;
        _aiShellSession?.ResetUsage();
        UpdateAiShellContext();
        if (AiShellConnected && !string.IsNullOrWhiteSpace(value))
        {
            AiShellConfigurationExpanded = false;
            RefreshAiShellContextLength();
        }
    }

    private void UpdateAiShellContext()
    {
        var usage = _aiShellSession?.LastUsage;
        var culture = CultureInfo.GetCultureInfo("pl-PL");
        var used = usage is null ? "nieznana" : "~" + usage.TotalTokens.ToString("N0", culture);
        var capacity = _aiContextLength?.ToString("N0", culture) ?? "nieznana";
        var stale = _aiShellSession?.UsageIsStale == true ? " (poprz.)" : "";
        AiShellContextPercent = usage is not null && _aiContextLength is > 0
            ? 100.0 * usage.TotalTokens / _aiContextLength.Value : 0;
        AiShellContextBrush = AiShellContextPercent < 70 ? Brushes.DodgerBlue :
            AiShellContextPercent < 90 ? Brushes.DarkOrange : Brushes.Red;
        var percent = usage is not null && _aiContextLength is > 0
            ? $" ({AiShellContextPercent.ToString("N1", culture)}%)" : "";
        AiShellContextText = $"Kontekst{stale}: {used} / {capacity} tokenów{percent}";
    }

    private void RefreshAiShellContextLength()
    {
        _aiContextMetadataCts?.Cancel();
        if (!AiShellOpen || !AiShellConnected || string.IsNullOrWhiteSpace(AiShellSelectedModel)) return;
        if (_aiShellSessionCts is null) return;
        var cancellation = _aiContextMetadataCts = CancellationTokenSource.CreateLinkedTokenSource(_aiShellSessionCts.Token);
        _ = RefreshAiShellContextLengthAsync(AiShellServerAddress, AiShellApiKey, AiShellSelectedModel, cancellation);
    }

    private async Task RefreshAiShellContextLengthAsync(string address, string apiKey, string model,
        CancellationTokenSource cancellation)
    {
        try
        {
            var length = await _lmStudioClient.GetContextLengthAsync(address, apiKey, model, cancellation.Token);
            if (ReferenceEquals(_aiContextMetadataCts, cancellation))
            {
                _aiContextLength = length;
                UpdateAiShellContext();
            }
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested) { }
        catch (Exception ex) when (ex is HttpRequestException or JsonException or TimeoutException or ArgumentException)
        {
            if (ReferenceEquals(_aiContextMetadataCts, cancellation))
                ReportAiShellDiagnostic("context-metadata", "Nie udało się pobrać pojemności kontekstu.");
        }
        finally
        {
            if (ReferenceEquals(_aiContextMetadataCts, cancellation)) _aiContextMetadataCts = null;
            cancellation.Dispose();
        }
    }
    partial void OnDrawerTextChanged(string value)
    {
        OnPropertyChanged(nameof(CanSendText));
        OnPropertyChanged(nameof(CanSaveTextContent));
        OnPropertyChanged(nameof(TextCount));
        OnPropertyChanged(nameof(TextProgress));
        OnPropertyChanged(nameof(TextProgressPercent));
    }
    partial void OnTextSentChanged(int value)
    {
        OnPropertyChanged(nameof(TextProgress));
        OnPropertyChanged(nameof(TextProgressPercent));
    }
    partial void OnGlobalTypingDelayChanged(double value)
    {
        OnPropertyChanged(nameof(GlobalTypingDelayLabel));
        if (_ble is not null && value is >= 10 and <= 100 && value % 5 == 0)
            _ = SetGlobalTypingDelayAsync((int)value);
    }

    public string GlobalTypingDelayLabel => $"{GlobalTypingDelay:0} ms";
    private async Task SetGlobalTypingDelayAsync(int value)
    {
        if (_ble is null) return;
        try { await _ble.SetGlobalTypingDelayAsync(value); }
        catch (Exception ex) { SetResult("Nie udało się ustawić opóźnienia: " + ex.Message); }
    }

    private void UpdateTextDelayRange()
    {
        var capabilities = _ble?.KeyIntervalCapabilities ?? KeyIntervalCapabilities.Legacy;
        var minimum = Math.Clamp(((long)capabilities.MinimumMs + 4) / 5 * 5, 5, 50);
        var maximum = Math.Clamp((long)capabilities.MaximumMs / 5 * 5, 5, 50);
        if (minimum > maximum) minimum = maximum;
        // The negotiated firmware offers 0 ms in addition to the 5 ms grid.
        if (capabilities.SupportsMaxSpeed && minimum == 5) minimum = 0;
        var widening = minimum < _textDelayMinimum || maximum > _textDelayMaximum;
        _updatingTextDelay = true;
        try
        {
            if (widening)
            {
                _textDelayMinimum = minimum;
                _textDelayMaximum = maximum;
                OnPropertyChanged(nameof(TextDelayMinimum));
                OnPropertyChanged(nameof(TextDelayMaximum));
            }
            TextDelay = Math.Clamp(_preferredTextDelay, minimum, maximum);
            if (!widening)
            {
                _textDelayMinimum = minimum;
                _textDelayMaximum = maximum;
                OnPropertyChanged(nameof(TextDelayMinimum));
                OnPropertyChanged(nameof(TextDelayMaximum));
            }
        }
        finally { _updatingTextDelay = false; }
        OnPropertyChanged(nameof(TextDelayUnsupported));
        OnPropertyChanged(nameof(TextDelayUnsupportedMessage));
        OnPropertyChanged(nameof(CanSendText));
    }
    public async Task PasteDrawerTextAsync(Func<Task<string?>> readTextAsync, Func<string?>? fallback,
        bool automatic = false)
    {
        var previousText = DrawerText;
        var version = _clipboardReadVersion;
        var automaticVersion = _automaticClipboardReadVersion;
        var text = await readTextAsync();
        if (!IsClipboardReadCurrent(version, automatic, automaticVersion)) return;
        if (string.IsNullOrEmpty(text) && fallback is not null)
            text = fallback() ?? text;
        if (!IsClipboardReadCurrent(version, automatic, automaticVersion)) return;
        if (text is not null && App.ClipboardTextIsOwn?.Invoke(text) == true)
            return;
        if (text is not null && IsClipboardReadCurrent(version, automatic, automaticVersion) &&
            TextDrawerOpen && !Busy && DrawerText == previousText)
            ReplaceDrawerTextFromClipboard(text);
    }

    private bool IsClipboardReadCurrent(long version, bool automatic, long automaticVersion) =>
        version == _clipboardReadVersion &&
        (!automatic || AutoPasteOnDrawerOpen && automaticVersion == _automaticClipboardReadVersion);

    public void ToggleAutoPasteOnDrawerOpen()
    {
        if (Busy || TextSending) return;
        var enabled = !AutoPasteOnDrawerOpen;
        try
        {
            _autoPasteSettings?.SetAutoPasteOnDrawerOpen(enabled);
        }
        catch (Exception ex)
        {
            SetResult("Nie udało się zapisać ustawienia automatycznego wklejania: " + ex.Message,
                OperationMessageKind.Warning);
            return;
        }

        AutoPasteOnDrawerOpen = enabled;
        if (!enabled) _automaticClipboardReadVersion++;
        SetResult(enabled ? "Automatyczne wklejanie włączone" : "Automatyczne wklejanie wyłączone",
            OperationMessageKind.Success);
    }

    public void ReplaceDrawerTextFromClipboard(string text)
    {
        _drawerTextFromShare = false;
        _drawerTextLoadedFromVault = false;
        if (DrawerText == text) return;
        DrawerText = text;
    }
    public void ClearDrawerText()
    {
        _drawerTextFromShare = false;
        _drawerTextLoadedFromVault = false;
        DrawerText = "";
    }
    public void SetDrawerHeight(double height, double statusBottom = 0)
    {
        _drawerHeight = Math.Max(44, Math.Min(height * 2 / 3, height - statusBottom - 16));
        OnPropertyChanged(nameof(DrawerHeight));
        OnPropertyChanged(nameof(DrawerOffset));
    }
    public void ShowTextShortcutsHelp()
    {
        OnPropertyChanged(nameof(TextShortcutsHelp));
        TextShortcutsHelpOpen = true;
    }
    public void OpenReceivedData() => ReceivedDataOpen = true;
    public bool CloseReceivedData()
    {
        if (!ReceivedDataOpen) return false;
        ReceivedDataOpen = false;
        return true;
    }

    public async Task OpenAiShellAsync()
    {
        await _aiReceiverCleanup;
        if (AiShellOpen || _ble is null || !Unlocked || !Connected || !SupportsUsbRx)
            return;
        var manualReceiveWasActive = ReceiveActive;
        if (!await _sendReceiveGate.WaitAsync(0))
            return;
        var deviceId = _ble.ActiveDeviceId;
        if (!_ble.TryPinActiveDevice(deviceId))
        {
            _sendReceiveGate.Release();
            return;
        }

        _aiShellDeviceId = deviceId;
        try
        {
            if (ReceiveActive)
            {
                await _aiShellGate.WaitAsync();
                try
                {
                    await _ble.DisableUsbRxAsync(CancellationToken.None);
                    EndReceiveSession(true);
                    ReceiveStatusText = "Odbiór wyłączony";
                }
                finally { _aiShellGate.Release(); }
            }
            if (!Unlocked || !_ble.IsReady) return;
            AiShellOpen = true;
            _ = UpdateAiShellLedAsync(deviceId, true);
            AiShellDongleConnected = _ble.IsReady;
            AiShellConnected = false;
            AiShellLlmError = false;
            AiShellDongleError = false;
            AiShellConfigurationExpanded = true;
            AiShellStatus = "Nowa sesja AI Shell. Połącz z LM Studio.";
            AiShellMessages.Clear();
            AiShellRetryAvailable = false;
            _aiExecutedCommands.Clear();
            ReportAiShellDiagnostic("rx-owner",
                $"AI Shell opened; manual receiver was active={manualReceiveWasActive}; " +
                $"owner={GetAiShellReceiveOwner()}.");
            AiShellModels.Clear();
            AiShellSelectedModel = null;
            _aiContextLength = null;
            UpdateAiShellContext();
            AiShellApiKey = "";
            try
            {
                if (_apiKeyStore is not null) AiShellApiKey = _apiKeyStore.Load();
            }
            catch (Exception)
            {
                AiShellStatus = "Nie udało się odczytać zapisanego klucza API.";
                AiShellMessages.Add(new AiShellMessage("error", AiShellStatus));
            }
            _aiShellSession?.Dispose();
            _aiShellSessionCts?.Dispose();
            _aiShellSessionCts = new CancellationTokenSource();
            var session = _aiShellSession = new AiShellSession(_lmStudioClient);
            session.HttpRetrying += (attempt, seconds) =>
            {
                if (ReferenceEquals(_aiShellSession, session) && AiShellOpen)
                    ReportAiShellDiagnostic("http-retry",
                        $"Ponawianie zapytania do modelu: próba {attempt}/3 za {seconds} s.");
            };
            session.ContextChanged += () =>
            {
                if (ReferenceEquals(_aiShellSession, session)) UpdateAiShellContext();
            };
            UpdateAiShellContext();
            SetAiShellEnvironmentState(AiShellSession.EnvironmentState.Uninitialized);
            session.StateChanged += (state, description) => Dispatcher.UIThread.Post(() =>
            {
                if (state != AiShellSession.State.WaitingForEot &&
                    ReferenceEquals(_aiShellSession, session) && session.CurrentState == state)
                    AiShellStatus = description;
            });
        }
        catch
        {
            if (AiShellOpen) await CloseAiShellAsync();
        }
        finally
        {
            if (!AiShellOpen && !_aiShellClosing && _aiShellDeviceId is not null)
            {
                _aiShellDeviceId = null;
                _ble.UnpinActiveDevice();
                _sendReceiveGate.Release();
            }
        }
    }

    public async Task ConnectAiShellAsync()
    {
        if (!AiShellOpen || _ble is null || _aiShellSession is not { } session ||
            _aiShellSessionCts is not { } lifetime || !CanEditAiShellConfiguration)
            return;
        _aiShellCts?.Dispose();
        _aiShellCts = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
        var token = _aiShellCts.Token;
        _aiStopRequested = false;
        _aiEmergencyStop = false;
        AiShellBusy = true;
        AiShellConnected = false;
        _aiContextMetadataCts?.Cancel();
        _aiContextLength = null;
        session.ResetUsage();
        AiShellStopVisible = true;
        AiShellLlmError = false;
        AiShellDongleError = false;
        SetAiShellEnvironmentState(AiShellSession.EnvironmentState.Uninitialized);
        var modelsFetched = false;
        var settingsSaved = false;
        try
        {
            _autoPasteSettings?.SetLmStudioServerAddress(AiShellServerAddress);
            if (_apiKeyStore is not null)
            {
                if (AiShellApiKey.Length == 0) _apiKeyStore.Clear();
                else _apiKeyStore.Save(AiShellApiKey);
            }
            settingsSaved = true;
            var models = await session.ConnectAsync(AiShellServerAddress, AiShellApiKey, token);
            token.ThrowIfCancellationRequested();
            modelsFetched = true;
            AiShellModels.Clear();
            foreach (var model in models) AiShellModels.Add(model);
            AiShellSelectedModel = AiShellModels.FirstOrDefault() ?? "";
            await _aiShellGate.WaitAsync(token);
            try
            {
                if (!_ble.IsReady || !string.Equals(_aiShellDeviceId, _ble.ActiveDeviceId, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException("Dongiel przypisany do AI Shell nie jest połączony.");
                await _ble.EnableUsbRxAsync(token);
                token.ThrowIfCancellationRequested();
            }
            finally { _aiShellGate.Release(); }
            if (AiShellAwaitingLateResult && string.Equals(_aiReceiveDeviceId, _ble.ActiveDeviceId, StringComparison.OrdinalIgnoreCase))
            {
                _aiLateReadFailed = false;
                _ = MonitorLateAiShellResultAsync();
            }
            AiShellDongleConnected = true;
            AiShellConnected = true;
            RefreshAiShellContextLength();
            ReportAiShellDiagnostic("rx-owner",
                $"USB RX enabled after LM Studio connected; owner={GetAiShellReceiveOwner()}.");
            if (!string.IsNullOrWhiteSpace(AiShellSelectedModel))
                AiShellConfigurationExpanded = false;
            AiShellStatus = AiShellAwaitingLateResult
                ? "Oczekiwanie na spóźniony wynik poprzedniego polecenia; nowe operacje są zablokowane."
                : "Połączono z LM Studio i kanałem zwrotnym dongla.";
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception ex)
        {
            if (!ReferenceEquals(_aiShellSession, session)) return;
            AiShellConnected = false;
            AiShellLlmError = !modelsFetched;
            AiShellDongleError = modelsFetched;
            AiShellStatus = "Błąd połączenia. Szczegóły w rozmowie.";
            var details = !settingsSaved ? "Nie udało się zapisać ustawień AI Shell." : modelsFetched ? ex.Message :
                LmStudioClient.FormatConnectionError(AiShellServerAddress, AiShellApiKey, ex);
            AiShellMessages.Add(new AiShellMessage("error", details));
        }
        finally
        {
            if (ReferenceEquals(_aiShellSession, session))
            {
                AiShellBusy = false;
                AiShellStopVisible = false;
            }
        }
    }

    public Task CloseAiShellAsync()
    {
        if (!AiShellOpen || _aiShellClosing) return Task.CompletedTask;
        _aiShellClosing = true;
        var deviceId = _aiShellDeviceId;
        _aiShellDeviceId = null;
        try
        {
            if (_aiEnterMayHaveBeenSent && _aiEotCompletion is { Task.IsCompletedSuccessfully: false } &&
                _aiReceiveDeviceId is { } abandonedDevice)
                _aiDevicesWithAbandonedResult.Add(abandonedDevice);

            // Detach ownership before cancellation: outstanding continuations must see a closed session.
            var session = _aiShellSession;
            var lifetime = _aiShellSessionCts;
            var execution = _aiShellCts;
            _aiShellSession = null;
            _aiShellSessionCts = null;
            _aiShellCts = null;
            AiShellOpen = false;
            _ = UpdateAiShellLedAsync(deviceId, false);
            lifetime?.Cancel();
            _aiCommandApproval = null;
            AiShellAwaitingCommandApproval = false;
            _aiCommandCancel = null;
            ResetAiShellCommandStatus();
            execution?.Cancel();
            _aiContextMetadataCts?.Cancel();
            _aiContextMetadataCts = null;
            _aiTimeoutDecision?.TrySetCanceled();
            _aiTimeoutDecision = null;
            _aiEotCompletion?.TrySetCanceled();
            _aiEotCompletion = null;
            _aiEotParser = null;
            _aiReceiveDeviceId = null;
            _aiEnterMayHaveBeenSent = false;
            _aiLateMonitorRunning = false;
            _aiLateReadFailed = false;
            _aiCommittedTransferIds.Clear();
            AiShellAwaitingLateResult = false;
            AiShellTimeoutDecisionVisible = false;
            AiShellExecutionActive = false;
            AiShellStopVisible = false;
            AiShellWaitingForLlm = false;
            AiShellRetryAvailable = false;
            AiShellBusy = false;
            AiShellAgentRunning = false;
            AiShellConnected = false;
            AiShellDongleConnected = false;
            AiShellStatus = "AI Shell jest wyłączony";
            AiShellPrompt = "";
            AiShellMessages.Clear();
            AiShellModels.Clear();
            AiShellApiKey = "";
            AiShellSelectedModel = null;
            SetAiShellEnvironmentState(AiShellSession.EnvironmentState.Uninitialized);
            session?.Dispose();
            execution?.Dispose();
            lifetime?.Dispose();
            EndReceiveSession(false);
        }
        finally
        {
            _aiReceiverCleanup = ReleaseAiShellReceiverAsync(deviceId);
        }
        return Task.CompletedTask;
    }

    private async Task UpdateAiShellLedAsync(string? deviceId, bool active)
    {
        if (_ble is null || deviceId is null ||
            !string.Equals(deviceId, _ble.ActiveDeviceId, StringComparison.OrdinalIgnoreCase)) return;
        try { await _ble.SetAiShellLedAsync(deviceId, active); }
        catch (Exception ex) { System.Diagnostics.Debug.WriteLine($"AI Shell LED: {ex.Message}"); }
    }

    private async Task ReleaseAiShellReceiverAsync(string? deviceId)
    {
        try
        {
            if (_ble is null || deviceId is null) return;
            // Keep the receiver gate until pending reads/enables are canceled and teardown is done.
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            await _aiShellGate.WaitAsync(timeout.Token);
            try
            {
                if (!string.Equals(deviceId, _ble.ActiveDeviceId, StringComparison.OrdinalIgnoreCase)) return;
                using var cancelTimeout = CancellationTokenSource.CreateLinkedTokenSource(timeout.Token);
                cancelTimeout.CancelAfter(TimeSpan.FromSeconds(2));
                try { await _ble.CancelUsbRxAsync(cancelTimeout.Token).WaitAsync(cancelTimeout.Token); }
                catch when (!timeout.IsCancellationRequested) { }
                if (string.Equals(deviceId, _ble.ActiveDeviceId, StringComparison.OrdinalIgnoreCase))
                    await _ble.DisableUsbRxAsync(timeout.Token).WaitAsync(timeout.Token);
            }
            finally { _aiShellGate.Release(); }
        }
        catch (Exception)
        {
            // The dongle can disconnect during cleanup; the closed UI must not reopen.
        }
        finally
        {
            _ble?.UnpinActiveDevice();
            _aiShellClosing = false;
            _sendReceiveGate.Release();
        }
    }

    internal Action CaptureAiShellShortStop()
    {
        var execution = _aiShellCts;
        var state = _aiShellSession?.CurrentState;
        var command = _aiCommandCancel;
        var approval = _aiCommandApproval;
        if (approval is not null)
            return () => approval.TrySetResult(false);

        var elapsed = _aiCommandClock?.ElapsedMilliseconds;
        return () =>
        {
            if (ReferenceEquals(execution, _aiShellCts) && state == _aiShellSession?.CurrentState &&
                ReferenceEquals(command, _aiCommandCancel))
                StopAiShell(elapsed);
        };
    }

    public void StopAiShell() => StopAiShell(null);

    private void StopAiShell(long? elapsedAtPress)
    {
        if (!AiShellOpen || !AiShellStopVisible || _aiStopRequested) return;
        if (TryDenyAiShellCommand()) return;
        if (_aiCommandCancel is { } cancel && _aiCommandClock is { } clock)
        {
            // A committed prompt frame wins if it was processed before the click.
            if (_aiEotCompletion?.Task.IsCompleted != false || cancel.Task.IsCompleted) return;
            clock.Stop();
            _aiCommandTimer?.Stop();
            AiShellCommandStatus = AiShellInterruptStatus;
            _aiShellSession?.SetState(AiShellSession.State.CancellingCommand, AiShellCommandStatus);
            AiShellTimeoutDecisionVisible = false;
            cancel.TrySetResult(elapsedAtPress ?? clock.ElapsedMilliseconds);
            return;
        }
        StopAiShellIteration(emergency: false);
    }

    private bool TryDenyAiShellCommand()
    {
        if (_aiCommandApproval is not { } approval) return false;
        approval.TrySetResult(false);
        return true;
    }

    public void EmergencyStopAiShell()
    {
        if (!TryDenyAiShellCommand()) StopAiShellIteration(emergency: true);
    }

    private void StopAiShellIteration(bool emergency)
    {
        if (!AiShellOpen || !AiShellStopVisible || _aiStopRequested) return;
        ReportAiShellDiagnostic("cancellation", $"Stop requested; emergency={emergency}; owner={GetAiShellReceiveOwner()}.");
        _aiEmergencyStop = emergency;
        _aiStopRequested = true;
        AiShellExecutionActive = false;
        AiShellStopVisible = false;
        AiShellWaitingForLlm = false;
        AiShellRetryAvailable = false;
        _aiShellCts?.Cancel();
        _aiShellSession?.Stop();
        _aiContextMetadataCts?.Cancel();
        ResetAiShellCommandStatus();
        AiShellStatus = emergency ? "Sesja wykonawcza została przerwana." : "Praca modelu zatrzymana przez użytkownika";
        AiShellMessages.Add(new AiShellMessage("status", AiShellStatus));
    }

    internal static string FormatAiShellElapsed(TimeSpan elapsed)
    {
        var hours = (long)elapsed.TotalHours;
        return hours > 0
            ? FormattableString.Invariant($"{hours:00}:{elapsed.Minutes:00}:{elapsed.Seconds:00}")
            : FormattableString.Invariant($"{elapsed.Minutes:00}:{elapsed.Seconds:00}");
    }

    private void UpdateAiShellCommandClock()
    {
        if (_aiCommandClock is { IsRunning: true } clock)
            AiShellCommandStatus = FormatAiShellElapsed(clock.Elapsed);
    }

    private void ResetAiShellCommandStatus()
    {
        _aiCommandTimer?.Stop();
        _aiCommandClock = null;
        AiShellCommandStatusVisible = false;
        AiShellCommandStatus = "";
    }

    private void SetAiShellEnvironmentState(AiShellSession.EnvironmentState state,
        string? functionName = null, string? deviceId = null)
    {
        _aiShellSession?.SetEnvironmentState(state, functionName, deviceId);
        if (state == AiShellSession.EnvironmentState.Ready && deviceId is not null)
            _aiDevicesNeedingShellRecovery.Remove(deviceId);
        var requiresRecovery = _aiShellDeviceId is { } target && _aiDevicesNeedingShellRecovery.Contains(target);
        AiShellEnvironmentReady = state == AiShellSession.EnvironmentState.Ready;
        AiShellEnvironmentStatus = state switch
        {
            AiShellSession.EnvironmentState.Initializing => "Inicjalizacja środowiska…",
            AiShellSession.EnvironmentState.Ready => "Środowisko gotowe.",
            AiShellSession.EnvironmentState.Error => "Błąd inicjalizacji środowiska.",
            _ when requiresRecovery => "Sprawdź gotowość terminala.",
            _ => "Środowisko niezainicjalizowane."
        };
        OnPropertyChanged(nameof(CanSendAiShellPrompt));
    }

    public async Task InitializeAiShellEnvironmentAsync(TimeSpan? waitTimeout = null)
    {
        if (!AiShellOpen || !CanInitializeAiShellEnvironment || _ble is null || _aiShellSession is null)
            return;
        var session = _aiShellSession;
        var target = _aiShellDeviceId;
        var functionName = ShellCommandWrapper.CreateFunctionName();
        var executionId = ShellCommandWrapper.CreateExecutionId();
        var script = ShellCommandWrapper.CreateInitialization(AiShellKind, functionName, executionId, ClearAiShellConsole, confirmAtPrompt: true);
        AiShellBusy = true;
        AiShellAgentRunning = true;
        AiShellStopVisible = true;
        AiShellExecutionActive = true;
        _aiStopRequested = false;
        _aiEmergencyStop = false;
        _aiShellCts?.Dispose();
        _aiShellCts = CancellationTokenSource.CreateLinkedTokenSource(_aiShellSessionCts!.Token);
        var token = _aiShellCts.Token;
        SetAiShellEnvironmentState(AiShellSession.EnvironmentState.Initializing);
        ReportAiShellDiagnostic("initialization",
            $"Starting one-time environment initialization; receiver owner={GetAiShellReceiveOwner()}.");
        try
        {
            ReportAiShellProgress("Inicjalizacja środowiska…");
            var result = await ExecuteAiShellScriptAsync(session, script, executionId, token,
                waitTimeout ?? TimeSpan.FromSeconds(60));
            var expected = "PASSMGR_READY_" + executionId;
            if (AiShellKind == AiShellKind.Bash) expected += "\n[exit code: 0]";
            if (!string.Equals(result.Output.Trim(), expected, StringComparison.Ordinal) ||
                !string.Equals(target, _ble.ActiveDeviceId, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("Nieprawidłowe potwierdzenie środowiska lub zmiana dongla.");
            token.ThrowIfCancellationRequested();
            if (!ReferenceEquals(_aiShellSession, session) || !AiShellOpen) return;
            SetAiShellEnvironmentState(AiShellSession.EnvironmentState.Ready, functionName, target);
            session.SetState(AiShellSession.State.Ready, "Środowisko gotowe.");
            ReportAiShellProgress("Środowisko gotowe.");
        }
        catch (OperationCanceledException)
        {
            if (!ReferenceEquals(_aiShellSession, session)) return;
            ReportAiShellDiagnostic("cancellation",
                $"Initialization canceled; tokenRequested={token.IsCancellationRequested}; " +
                $"owner={GetAiShellReceiveOwner()}.");
            if (ReferenceEquals(_aiShellSession, session) && AiShellOpen)
            {
                SetAiShellEnvironmentState(AiShellSession.EnvironmentState.Uninitialized);
                AiShellStatus = _aiEmergencyStop ? "Sesja wykonawcza została przerwana." : "Inicjalizacja zatrzymana.";
            }
        }
        catch (Exception ex)
        {
            if (!ReferenceEquals(_aiShellSession, session)) return;
            ReportAiShellDiagnostic(!_ble.IsConnected ? "ble-connection-loss" : "initialization-failure",
                $"{ex.GetType().Name}: {ex.Message}; tokenRequested={token.IsCancellationRequested}; " +
                $"owner={GetAiShellReceiveOwner()}.");
            if (ReferenceEquals(_aiShellSession, session) && AiShellOpen)
            {
                SetAiShellEnvironmentState(AiShellSession.EnvironmentState.Error);
                session.SetState(AiShellSession.State.Error, "Błąd inicjalizacji środowiska.");
                AiShellStatus = "Błąd inicjalizacji: " + ex.Message;
                AiShellMessages.Add(new AiShellMessage("error", AiShellStatus));
            }
        }
        finally
        {
            if (ReferenceEquals(_aiShellSession, session))
            {
                AiShellBusy = false;
                AiShellAgentRunning = false;
                AiShellStopVisible = false;
                AiShellExecutionActive = false;
            }
        }
    }

    public Task SendAiShellPromptAsync()
    {
        if (_aiCommandApproval is not { } approval) return SendAiShellPromptAsync(false);
        approval.TrySetResult(true);
        return Task.CompletedTask;
    }
    public Task RetryAiShellAsync() => SendAiShellPromptAsync(true);

    private async Task SendAiShellPromptAsync(bool retry)
    {
        if (!AiShellOpen || !CanSendAiShellPrompt || _ble is null ||
            (retry ? !AiShellRetryAvailable : string.IsNullOrWhiteSpace(AiShellPrompt)))
            return;
        if (_aiShellSession is null || !string.Equals(_aiShellDeviceId, _ble.ActiveDeviceId,
                StringComparison.OrdinalIgnoreCase) || (AiShellEnvironmentReady &&
                !string.Equals(_aiShellSession.EnvironmentDeviceId, _ble.ActiveDeviceId, StringComparison.OrdinalIgnoreCase)))
        {
            SetAiShellEnvironmentState(AiShellSession.EnvironmentState.Uninitialized);
            AiShellStatus = "Zmieniono dongiel. Zainicjalizuj środowisko ponownie.";
            return;
        }
        var session = _aiShellSession;
        var prompt = AiShellPrompt;
        if (!retry)
        {
            AiShellPrompt = "";
            AiShellMessages.Add(new AiShellMessage("user", prompt));
            _aiExecutedCommands.Clear();
        }
        AiShellRetryAvailable = false;
        _aiHttpRequestFailed = false;
        AiShellBusy = true;
        AiShellAgentRunning = true;
        AiShellStopVisible = true;
        AiShellExecutionActive = true;
        _aiStopRequested = false;
        _aiEmergencyStop = false;
        _aiShellCts?.Dispose();
        _aiShellCts = CancellationTokenSource.CreateLinkedTokenSource(_aiShellSessionCts!.Token);
        var cancellationToken = _aiShellCts.Token;
        try
        {
            await RunAiShellLoopAsync(prompt, cancellationToken, retry);
        }
        catch (OperationCanceledException)
        {
            if (AiShellOpen && ReferenceEquals(_aiShellSession, session))
            {
                AiShellStatus = "Praca modelu zatrzymana przez użytkownika";
                _aiShellSession?.SetState(AiShellSession.State.Ready, AiShellStatus);
            }
        }
        catch (Exception ex) when (cancellationToken.IsCancellationRequested && (ex is HttpRequestException or IOException))
        {
            if (AiShellOpen && ReferenceEquals(_aiShellSession, session))
                AiShellStatus = "Praca modelu zatrzymana przez użytkownika";
        }
        catch (Exception ex) when (_aiHttpRequestFailed && (ex is HttpRequestException or IOException))
        {
            if (AiShellOpen && ReferenceEquals(_aiShellSession, session))
            {
                AiShellRetryAvailable = true;
                AiShellStatus = "Połączenie HTTP z LM Studio zostało przerwane. Możesz ponowić zapytanie.";
                AiShellMessages.Add(new AiShellMessage("error", AiShellStatus));
                session.SetState(AiShellSession.State.Error, AiShellStatus);
            }
        }
        catch (Exception ex)
        {
            if (AiShellOpen && ReferenceEquals(_aiShellSession, session))
            {
                AiShellStatus = "Błąd AI Shell: " + ex.Message;
                _aiShellSession?.SetState(AiShellSession.State.Error, AiShellStatus);
                AiShellMessages.Add(new AiShellMessage("error", ex.Message));
                AiShellExecutionActive = false;
            }
        }
        finally
        {
            if (ReferenceEquals(_aiShellSession, session))
            {
                AiShellBusy = false;
                AiShellAgentRunning = false;
                AiShellStopVisible = false;
                AiShellExecutionActive = false;
            }
        }
    }

    private async Task RunAiShellLoopAsync(string prompt, CancellationToken cancellationToken, bool retry)
    {
        var session = _aiShellSession ?? throw new InvalidOperationException("Sesja AI Shell nie jest aktywna.");
        var oversizedCommands = new HashSet<string>(StringComparer.Ordinal);
        var response = await RequestAiShellResponseAsync(session, prompt, cancellationToken, retry);
        while (response is not null)
        {
            cancellationToken.ThrowIfCancellationRequested();
            session.SetState(AiShellSession.State.Ready, "Odpowiedź LLM odebrana.");
            ReportAiShellProgress("Odpowiedź LLM odebrana.");
            if (!string.IsNullOrWhiteSpace(response.Message))
                AiShellMessages.Add(new AiShellMessage("model", response.Message));
            if (response.Action == AiShellAction.Wait)
            {
                session.SetState(AiShellSession.State.Ready, "Oczekiwanie na decyzję użytkownika.");
                AiShellStatus = "Oczekiwanie na decyzję użytkownika.";
                return;
            }
            if (response.Action == AiShellAction.Finish)
            {
                session.SetState(AiShellSession.State.Ready, "Zadanie zakończone.");
                AiShellStatus = "Zadanie zakończone.";
                return;
            }
            if (!AiShellEnvironmentReady)
            {
                AiShellStatus = "Polecenie zablokowane: najpierw odzyskaj powłokę i zainicjalizuj środowisko.";
                AiShellMessages.Add(new AiShellMessage("error", AiShellStatus));
                return;
            }
            if (string.IsNullOrWhiteSpace(response.Command))
                throw new InvalidOperationException("Nieprawidłowa akcja execute.");
            if (oversizedCommands.Contains(response.Command.Trim()))
            {
                AiShellStatus = "Nie ponowiono automatycznie wykonanego polecenia.";
                AiShellMessages.Add(new AiShellMessage("error", AiShellStatus));
                session.SetState(AiShellSession.State.Ready, AiShellStatus);
                return;
            }
            if ((retry || session.LastRequestHadTransportRetry) && _aiExecutedCommands.Contains(response.Command.Trim()))
            {
                AiShellStatus = "Nie powtórzono polecenia wykonanego przed błędem HTTP.";
                AiShellMessages.Add(new AiShellMessage("error", AiShellStatus));
                return;
            }
            var commandMessage = new AiShellMessage("command", response.Command);
            var commandIndex = AiShellMessages.Count;
            AiShellMessages.Add(commandMessage);
            if (!AutoApproveAiShellCommands)
            {
                var approved = await WaitForAiShellCommandApprovalAsync(session, cancellationToken);
                cancellationToken.ThrowIfCancellationRequested();
                if (!approved)
                {
                    AiShellMessages[commandIndex] = commandMessage with { DeniedByUser = true };
                    response = await RequestAiShellResponseAsync(session,
                        "Command execution denied by the user. The command was not executed.", cancellationToken);
                    continue;
                }
            }

            var executionId = ShellCommandWrapper.CreateExecutionId();
            var functionName = session.FunctionName ?? throw new InvalidOperationException("Środowisko nie jest gotowe.");
            var wrapped = ShellCommandWrapper.CreateInvocation(functionName, response.Command, executionId, ClearAiShellConsole);
            AiShellExecutionResult execution;
            try
            {
                _aiExecutedCommands.Add(response.Command.Trim());
                execution = await ExecuteAiShellScriptAsync(session, wrapped, executionId, cancellationToken);
                cancellationToken.ThrowIfCancellationRequested();
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested && _aiStopRequested)
            {
                throw;
            }
            catch
            {
                if (ReferenceEquals(_aiShellSession, session) && AiShellOpen)
                    SetAiShellEnvironmentState(AiShellSession.EnvironmentState.Uninitialized);
                throw;
            }
            cancellationToken.ThrowIfCancellationRequested();
            var terminalResult = execution.Output;
            if (execution.CancelledAfterMs is long elapsedMs)
            {
                if (!execution.ShellReady)
                    RequireAiShellRecovery(AiShellSession.EnvironmentState.InterruptUnconfirmed);
                terminalResult = JsonSerializer.Serialize(new
                {
                    status = "cancelled",
                    reason = "user_cancelled",
                    message = "The user interrupted the command because it was taking too long.",
                    elapsed_ms = elapsedMs,
                    shell_ready = execution.ShellReady
                });
                AiShellMessages.Add(new AiShellMessage("result", terminalResult));
                session.AddTerminalResult(terminalResult);
                response = await RequestAiShellResponseAsync(session, execution.ShellReady
                    ? "Przerwano polecenie. Zmień strategię zamiast ponawiać identyczne polecenie."
                    : "Nie potwierdzono gotowości powłoki. Nie wykonuj poleceń; poinformuj użytkownika i zaczekaj.",
                    cancellationToken);
                continue;
            }
            if (terminalResult == ShellCommandWrapper.InterruptedAtPrompt)
                terminalResult = "Polecenie zostało przerwane w terminalu; powłoka wróciła do gotowości.";
            ReportAiShellProgress($"Odebrano {_aiReceivedBytes} bajtów.");
            session.SetState(AiShellSession.State.Ready, "Odebrano prawidłowy EOT.");
            ReportAiShellProgress("Odebrano prawidłowy EOT.");
            if (ShellCommandWrapper.TryParseOversizedResult(terminalResult, executionId, out var resultBytes, out var payloadBytes))
            {
                var message = $"Wynik jest zbyt duży: {resultBytes} bajtów UTF-8 " +
                    $"({payloadBytes} bajtów z narzutem); limit wynosi {ShellCommandWrapper.MaximumPayloadBytes} bajtów. " +
                    "Wynik nie został dostarczony w całości. Polecenie zostało wykonane i nie będzie automatycznie ponowione.";
                AiShellMessages.Add(new AiShellMessage("error", message));
                session.AddTerminalResult(message);
                ReportAiShellProgress("Przekazywanie błędu rozmiaru wyniku do LLM.");
                oversizedCommands.Add(response.Command.Trim());
                response = await RequestAiShellResponseAsync(session,
                    "Wynik nie został dostarczony w całości. Zdecyduj, co zrobić; możesz zmodyfikować " +
                    "polecenie, aby zwróciło mniej danych. Nie ponawiaj wykonanego polecenia.",
                    cancellationToken);
                continue;
            }
            AiShellMessages.Add(new AiShellMessage("result", terminalResult));
            session.AddTerminalResult(terminalResult);
            ReportAiShellProgress("Przekazywanie wyniku do LLM.");
            response = await RequestAiShellResponseAsync(session,
                "Terminal zwrócił wynik poprzedniego polecenia. Kontynuuj zadanie.",
                cancellationToken);
        }
    }

    private async Task<bool> WaitForAiShellCommandApprovalAsync(AiShellSession session, CancellationToken cancellationToken)
    {
        var approval = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        _aiCommandApproval = approval;
        session.SetState(AiShellSession.State.AwaitingCommandApproval, "Oczekiwanie na zatwierdzenie polecenia…");
        AiShellAwaitingCommandApproval = true;
        try
        {
            return await approval.Task.WaitAsync(cancellationToken);
        }
        finally
        {
            if (ReferenceEquals(_aiCommandApproval, approval))
            {
                _aiCommandApproval = null;
                AiShellAwaitingCommandApproval = false;
            }
        }
    }

    private async Task<AiShellResponse> RequestAiShellResponseAsync(
        AiShellSession session, string prompt, CancellationToken cancellationToken, bool retry = false)
    {
        cancellationToken.ThrowIfCancellationRequested();
        AiShellWaitingForLlm = true;
        try
        {
            return retry
                ? await session.RetryRequestAsync(AiShellServerAddress, AiShellApiKey,
                    AiShellSelectedModel!, AiShellKind, cancellationToken)
                : await session.RequestAsync(AiShellServerAddress, AiShellApiKey,
                    AiShellSelectedModel!, AiShellKind, prompt, cancellationToken);
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException)
        {
            if (ReferenceEquals(_aiShellSession, session)) _aiHttpRequestFailed = true;
            throw;
        }
        finally
        {
            if (ReferenceEquals(_aiShellSession, session))
            {
                AiShellWaitingForLlm = false;
                if (_aiContextLength is null && !cancellationToken.IsCancellationRequested)
                    RefreshAiShellContextLength();
            }
        }
    }

    private async Task<AiShellExecutionResult> ExecuteAiShellScriptAsync(AiShellSession session, string script, string executionId,
        CancellationToken cancellationToken, TimeSpan? waitTimeout = null)
    {
        if (ContainsForbiddenShortcut(script))
            throw new InvalidOperationException("Polecenie zostało odrzucone przez zabezpieczenie.");
        var target = _aiShellDeviceId;
        if (_ble is null || target is null || !_ble.IsReady)
            throw new InvalidOperationException("Dongiel przypisany do AI Shell nie jest połączony.");
        if (!string.Equals(target, _ble.ActiveDeviceId, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Zmieniono dongiel. Zainicjalizuj środowisko ponownie.");
        if (session.CurrentEnvironmentState == AiShellSession.EnvironmentState.Ready &&
            !string.Equals(target, session.EnvironmentDeviceId, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Zmieniono dongiel. Zainicjalizuj środowisko ponownie.");
        var receiveStatus = await _ble.ReadUsbRxStatusAsync(cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();
        ReportAiShellDiagnostic("rx-preflight",
            $"enabled={receiveStatus.Enabled}, receiving={receiveStatus.Receiving}, " +
            $"pending={receiveStatus.Pending}, bleReady={_ble.IsReady}, " +
            $"owner={GetAiShellReceiveOwner()}.");
        if (!receiveStatus.Enabled)
            ReportAiShellDiagnostic("rx-disabled",
                "USB RX was already disabled before HID script execution.");
        if (!receiveStatus.Enabled || !_ble.IsReady || !AiShellDongleConnected ||
            !string.Equals(target, _ble.ActiveDeviceId, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Kanał zwrotny dongla nie jest aktywny.");
        if (receiveStatus.Pending || (receiveStatus.Receiving && _aiDevicesWithAbandonedResult.Contains(target)))
        {
            // No frame already pending before this execution can belong to it.
            // Also reset any partial frame from a previously abandoned execution.
            await _aiShellGate.WaitAsync(cancellationToken);
            try
            {
                if (!string.Equals(target, _ble.ActiveDeviceId, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException("Zmieniono dongiel. Zainicjalizuj środowisko ponownie.");
                await _ble.CancelUsbRxAsync(cancellationToken);
                receiveStatus = await _ble.ReadUsbRxStatusAsync(cancellationToken);
                cancellationToken.ThrowIfCancellationRequested();
            }
            finally { _aiShellGate.Release(); }
        }
        if (!receiveStatus.Enabled || receiveStatus.Pending || receiveStatus.Receiving ||
            !string.Equals(target, _ble.ActiveDeviceId, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Kanał zwrotny nie jest gotowy. Połącz ponownie AI Shell.");
        if (TextDelayUnsupported)
            throw new InvalidOperationException(TextDelayUnsupportedMessage);
        _aiEotParser = new EotParser(executionId);
        var completion = _aiEotCompletion = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        _aiReceiveDeviceId = target;
        _aiEnterMayHaveBeenSent = false;
        _aiReceivedBytes = 0;
        _aiCurrentFrameBytes = 0;
        _aiLastReportedFrameBytes = -1;
        _aiCommittedTransferIds.Clear();
        using var hid = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        using var receive = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        _aiCommandReceiveCts = receive;
        var transmissionStarted = false;
        var cancellationHandled = false;
        try
        {
            var interval = (int)TextDelay;
            ReportAiShellDiagnostic("hid-execution",
                $"Sending script ({Encoding.UTF8.GetByteCount(script)} UTF-8 bytes) to terminal.");
            session.SetState(AiShellSession.State.SendingCommand, "Wysyłanie polecenia przez HID.");
            ReportAiShellProgress("Wysyłanie polecenia przez HID.");
            transmissionStarted = true;
            await _ble.SendTextAsync(TextShortcutParser.Parse(script, false, hid.Token),
                interval, target, new Progress<int>(_ => { }), hid.Token);
            cancellationToken.ThrowIfCancellationRequested();
            if (completion.Task.IsCompleted)
                throw new InvalidOperationException("Kanał zwrotny zakończył odbiór przed wysłaniem Entera.",
                    completion.Task.Exception);
            ReportAiShellProgress("Polecenie wysłane.");
            cancellationToken.ThrowIfCancellationRequested();
            _aiEnterMayHaveBeenSent = true;
            await _ble.SendTextAsync(TextShortcutParser.Parse("\n", false, hid.Token),
                interval, target, new Progress<int>(_ => { }), hid.Token);
            cancellationToken.ThrowIfCancellationRequested();
            ReportAiShellDiagnostic("hid-execution",
                "Enter sent; waiting for the terminal's USB CDC response.");
            ReportAiShellProgress("Enter wysłany.");
            session.SetState(AiShellSession.State.WaitingForEot, "Oczekiwanie na dane zwrotne.");
            ReportAiShellProgress("Oczekiwanie na dane zwrotne. Odebrano 0 bajtów.");
            if (waitTimeout is not null || completion.Task.IsCompleted)
                return new(await WaitForAiShellResultAsync(completion, receive.Token, waitTimeout));

            _aiCommandClock = Stopwatch.StartNew();
            var cancel = _aiCommandCancel = new TaskCompletionSource<long>(TaskCreationOptions.RunContinuationsAsynchronously);
            AiShellCommandStatusVisible = true;
            UpdateAiShellCommandClock();
            if (_aiCommandTimer is null)
            {
                _aiCommandTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
                _aiCommandTimer.Tick += (_, _) => UpdateAiShellCommandClock();
            }
            _aiCommandTimer.Start();
            var result = WaitForAiShellResultAsync(completion, receive.Token);
            if (await Task.WhenAny(result, cancel.Task) == result && !cancel.Task.IsCompleted)
                return new(await result);

            bool ready;
            try
            {
                cancellationToken.ThrowIfCancellationRequested();
                ready = await InterruptAiShellCommandAsync(completion.Task, target, cancellationToken);
            }
            finally
            {
                receive.Cancel();
                try { await result; }
                catch (Exception) when (!result.IsCompletedSuccessfully) { }
            }
            cancellationToken.ThrowIfCancellationRequested();
            cancellationHandled = true;
            ready &= AiShellDongleConnected && _ble.IsReady &&
                string.Equals(target, _ble.ActiveDeviceId, StringComparison.OrdinalIgnoreCase);
            if (ready && ClearAiShellConsole)
            {
                try
                {
                    // This is a local shell action, not an agent command: no wrapper or CDC result.
                    var clear = ShellCommandWrapper.CreateConsoleClear(AiShellKind);
                    await _ble.SendTextAsync(TextShortcutParser.Parse(clear + "\n", false, hid.Token),
                        interval, target, new Progress<int>(_ => { }), hid.Token);
                    cancellationToken.ThrowIfCancellationRequested();
                }
                catch (Exception ex)
                {
                    // A partial line must never be followed by another agent command.
                    if (ReferenceEquals(_aiShellSession, session) && AiShellOpen)
                    {
                        RequireAiShellRecovery();
                        ReportAiShellDiagnostic("cancel-clear", ex.Message);
                    }
                    cancellationToken.ThrowIfCancellationRequested();
                    ready = false;
                }
            }
            return new("", await cancel.Task, ready);
        }
        finally
        {
            if (ReferenceEquals(_aiEotCompletion, completion))
            {
                _aiCommandCancel = null;
                _aiCommandReceiveCts = null;
                ResetAiShellCommandStatus();
                if (transmissionStarted && (_aiStopRequested || !_aiEnterMayHaveBeenSent) &&
                    !completion.Task.IsCompletedSuccessfully)
                    RequireAiShellRecovery();
                if (_aiStopRequested || cancellationHandled)
                {
                    if (_aiEnterMayHaveBeenSent && !completion.Task.IsCompletedSuccessfully)
                        _aiDevicesWithAbandonedResult.Add(target);
                    if (_aiEmergencyStop && _aiEnterMayHaveBeenSent &&
                        !completion.Task.IsCompletedSuccessfully && _aiShellSessionCts is { } lifetime)
                    {
                        using var emergency = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
                        emergency.CancelAfter(TimeSpan.FromSeconds(3));
                        try { await SendAiShellInterruptAsync(target, emergency.Token); }
                        catch (Exception ex)
                        {
                            if (ReferenceEquals(_aiShellSession, session))
                                ReportAiShellDiagnostic("emergency-interrupt", ex.Message);
                        }
                    }
                }
                else if (_aiEnterMayHaveBeenSent && !completion.Task.IsCompletedSuccessfully)
                {
                    RequireAiShellRecovery();
                    AbandonAiShellResult();
                }
            }
            await _aiShellGate.WaitAsync();
            try
            {
                if (ReferenceEquals(_aiEotCompletion, completion) && !AiShellAwaitingLateResult)
                {
                    _aiEotCompletion = null;
                    _aiEotParser = null;
                    _aiReceiveDeviceId = null;
                    _aiEnterMayHaveBeenSent = false;
                }
            }
            finally { _aiShellGate.Release(); }
        }
    }

    private sealed record AiShellExecutionResult(string Output, long? CancelledAfterMs = null, bool ShellReady = true);

    private void RequireAiShellRecovery(
        AiShellSession.EnvironmentState state = AiShellSession.EnvironmentState.Uninitialized)
    {
        if (_aiShellDeviceId is { } target && _aiDevicesNeedingShellRecovery.Add(target))
            AiShellMessages.Add(new AiShellMessage("status",
                "Przed ponowną inicjalizacją sprawdź, czy terminal wyświetla prompt, i usuń ewentualny niekompletny tekst."));
        SetAiShellEnvironmentState(state);
    }

    private Task SendAiShellInterruptAsync(string target, CancellationToken token)
    {
        // A fixed application shortcut, never sourced from model output.
        var interrupt = TextShortcutParser.Parse("{{@SRT:CTRL+C}}", true, token);
        return _ble!.SendTextAsync(interrupt, (int)TextDelay, target, new Progress<int>(_ => { }), token);
    }

    private async Task<bool> InterruptAiShellCommandAsync(Task<string> promptResult, string target,
        CancellationToken executionToken)
    {
        using var recovery = CancellationTokenSource.CreateLinkedTokenSource(executionToken);
        recovery.CancelAfter(TimeSpan.FromSeconds(10));
        var token = recovery.Token;
        try
        {
            for (var attempt = 0; attempt < 5 && !promptResult.IsCompleted; attempt++)
            {
                token.ThrowIfCancellationRequested();
                if (_ble is not { IsReady: true } || !AiShellDongleConnected) return false;
                try { await SendAiShellInterruptAsync(target, token); }
                catch (Exception ex) when (!token.IsCancellationRequested)
                {
                    ReportAiShellDiagnostic("command-interrupt", ex.Message);
                }
                var pause = Task.Delay(attempt == 4 ? TimeSpan.FromSeconds(3) : TimeSpan.FromSeconds(1), token);
                await Task.WhenAny(promptResult, pause);
            }
        }
        catch (Exception ex) when (!executionToken.IsCancellationRequested)
        {
            ReportAiShellDiagnostic("command-interrupt", ex.Message);
        }
        // A proven, committed prompt is stronger evidence than a delayed HID ACK.
        executionToken.ThrowIfCancellationRequested();
        return promptResult.IsCompletedSuccessfully && AiShellDongleConnected &&
            _ble is { IsReady: true } &&
            string.Equals(target, _ble.ActiveDeviceId, StringComparison.OrdinalIgnoreCase);
    }

    private void ReportAiShellProgress(string message)
    {
        AiShellStatus = message;
        ReportAiShellDiagnostic("progress", message);
    }

    private void ReportAiShellDiagnostic(string category, string message)
    {
        var timestamp = DateTimeOffset.Now.ToString("HH:mm:ss.fff", CultureInfo.InvariantCulture);
        AiShellMessages.Add(new AiShellMessage("technical", $"[{timestamp}] [{category}] {message}"));
    }

    private string GetAiShellReceiveOwner()
    {
        if (!AiShellOpen)
            return ReceiveActive ? "manual drawer" : "none";
        return _aiEotCompletion is { Task.IsCompleted: false }
            ? "AI Shell waiting"
            : "AI Shell idle";
    }

    private async Task<string> WaitForAiShellResultAsync(TaskCompletionSource<string> completion,
        CancellationToken cancellationToken, TimeSpan? waitTimeout = null)
    {
        var lifetime = _aiShellSessionCts;
        try
        {
            while (true)
            {
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                if (_aiTimeoutDecision is null && _aiCommandCancel?.Task.IsCompleted != true)
                    timeout.CancelAfter(waitTimeout ?? _aiShellResultTimeout);
                try
                {
                    while (!completion.Task.IsCompleted)
                    {
                        if (_aiTimeoutDecision?.Task.IsCompleted == true)
                        {
                            if (!await _aiTimeoutDecision.Task)
                                throw new OperationCanceledException("Zakończono oczekiwanie na wynik.", cancellationToken);
                            _aiTimeoutDecision = null;
                            AiShellTimeoutDecisionVisible = false;
                            break;
                        }
                        var status = await _ble!.ReadUsbRxStatusAsync(timeout.Token);
                        timeout.Token.ThrowIfCancellationRequested();
                        if (!status.Enabled)
                            throw new InvalidOperationException("Kanał zwrotny dongla został wyłączony.");
                        if (status.Pending && status.TransferId is uint id &&
                            status.TotalBytes is int total && status.Crc32 is uint crc &&
                            !_aiCommittedTransferIds.Contains(id))
                        {
                            _aiCurrentFrameBytes = total;
                            _ = ReadAiShellReadyMessageAsync(id, total, crc);
                        }
                        else if (status.Receiving)
                        {
                            _aiCurrentFrameBytes = status.ReceivedBytes ?? 0;
                            if (_aiCurrentFrameBytes != _aiLastReportedFrameBytes)
                            {
                                _aiLastReportedFrameBytes = _aiCurrentFrameBytes;
                                ReportAiShellDiagnostic("ble-rx-progress",
                                    $"rxStatus reports {_aiCurrentFrameBytes}/{status.TotalBytes?.ToString() ?? "unknown"} " +
                                    $"frame bytes; committedToAiShell={_aiReceivedBytes}.");
                            }
                        }
                        if (_aiTimeoutDecision is null && !completion.Task.IsCompleted &&
                            _aiCommandCancel?.Task.IsCompleted != true)
                            AiShellStatus = $"Oczekiwanie na dane zwrotne. Odebrano {_aiReceivedBytes + _aiCurrentFrameBytes} bajtów.";
                        var delay = Task.Delay(750, timeout.Token);
                        if (_aiTimeoutDecision is null)
                            await Task.WhenAny(completion.Task, delay);
                        else
                            await Task.WhenAny(completion.Task, _aiTimeoutDecision.Task, delay);
                        timeout.Token.ThrowIfCancellationRequested();
                    }
                    if (completion.Task.IsCompleted) return await completion.Task;
                }
                catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested && timeout.IsCancellationRequested)
                {
                    if (completion.Task.IsCompleted) return await completion.Task;
                    if (_aiCommandCancel?.Task.IsCompleted == true) continue;
                    var received = _aiReceivedBytes + _aiCurrentFrameBytes;
                    ReportAiShellDiagnostic("receive-timeout",
                        $"No complete EOT before timeout; observed={received} bytes, " +
                        $"committedToAiShell={_aiReceivedBytes}, frameProgress={_aiCurrentFrameBytes}.");
                    if (waitTimeout is not null || _aiShellSession is null)
                        throw new TimeoutException(received == 0
                            ? "Przekroczono czas oczekiwania: nie odebrano żadnych danych z kanału zwrotnego."
                            : $"Przekroczono czas oczekiwania: odebrano {received} bajtów bez prawidłowego EOT.");
                    AiShellStatus = "Przekroczono czas oczekiwania. Polecenie może nadal wykonywać się na komputerze.";
                    AiShellMessages.Add(new AiShellMessage("error", AiShellStatus));
                    _aiTimeoutDecision = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                    AiShellTimeoutDecisionVisible = true;
                }
            }
        }
        finally
        {
            if (ReferenceEquals(_aiShellSessionCts, lifetime))
            {
                _aiTimeoutDecision = null;
                AiShellTimeoutDecisionVisible = false;
            }
        }
    }

    public void ContinueAiShellWaiting() => _aiTimeoutDecision?.TrySetResult(true);
    public void EndAiShellWaiting()
    {
        if (_aiTimeoutDecision is null || _aiCommandCancel?.Task.IsCompleted == true) return;
        AbandonAiShellResult();
        _aiTimeoutDecision.TrySetResult(false);
    }

    private void AbandonAiShellResult()
    {
        if (!AiShellOpen || !_aiEnterMayHaveBeenSent || _aiEotCompletion is null || AiShellAwaitingLateResult) return;
        AiShellAwaitingLateResult = true;
        _aiLateReadFailed = false;
        if (_aiEotCompletion.Task.IsCompletedSuccessfully)
        {
            PublishLateAiShellResult(_aiEotCompletion.Task.Result);
            return;
        }
        _ = MonitorLateAiShellResultAsync();
    }

    private void PublishLateAiShellResult(string result)
    {
        var message = "Odebrano spóźniony wynik poprzedniego polecenia. Nie przekazano go modelowi.\n" + result;
        AiShellMessages.Add(new AiShellMessage("result", message));
        SetResult("Odebrano spóźniony wynik AI Shell.", OperationMessageKind.Information);
        AiShellAwaitingLateResult = false;
        _aiEotCompletion = null;
        _aiEotParser = null;
        _aiReceiveDeviceId = null;
        _aiEnterMayHaveBeenSent = false;
    }

    private async Task MonitorLateAiShellResultAsync()
    {
        if (_aiLateMonitorRunning || _ble is null || _aiShellSessionCts is not { } lifetime) return;
        var token = lifetime.Token;
        _aiLateMonitorRunning = true;
        try
        {
            while (!token.IsCancellationRequested && AiShellAwaitingLateResult && !_aiLateReadFailed && _ble.IsConnected &&
                   string.Equals(_aiReceiveDeviceId, _ble.ActiveDeviceId, StringComparison.OrdinalIgnoreCase))
            {
                var status = await _ble.ReadUsbRxStatusAsync(token);
                token.ThrowIfCancellationRequested();
                if (!status.Enabled) break;
                if (status.Pending && status.TransferId is uint id &&
                    status.TotalBytes is int total && status.Crc32 is uint crc)
                    await ReadAiShellReadyMessageAsync(id, total, crc);
                if (AiShellAwaitingLateResult && !_aiLateReadFailed) await Task.Delay(5000, token);
            }
        }
        catch (Exception ex)
        {
            if (token.IsCancellationRequested || !ReferenceEquals(_aiShellSessionCts, lifetime)) return;
            var message = "Nie udało się odebrać spóźnionego wyniku: " + ex.Message;
            AiShellMessages.Add(new AiShellMessage("error", message));
            SetResult(message, OperationMessageKind.Warning);
        }
        finally
        {
            if (ReferenceEquals(_aiShellSessionCts, lifetime)) _aiLateMonitorRunning = false;
        }
    }

    private static bool ContainsForbiddenShortcut(string command)
    {
        var upper = command.ToUpperInvariant();
        return upper.Contains("CTRL+", StringComparison.Ordinal) ||
               upper.Contains("ALT+", StringComparison.Ordinal) ||
               upper.Contains("WIN+", StringComparison.Ordinal) ||
               upper.Contains("RALT+", StringComparison.Ordinal);
    }

    private async Task ReadAiShellReadyMessageAsync(uint transferId, int totalBytes, uint crc32)
    {
        var completion = _aiEotCompletion;
        var parser = _aiEotParser;
        if (_ble is null || _aiShellSessionCts is not { } lifetime || parser is null || completion is null ||
            ((_aiStopRequested || completion.Task.IsCompleted) && !AiShellAwaitingLateResult) ||
            _aiCommittedTransferIds.Contains(transferId))
        {
            if (AiShellOpen)
                ReportAiShellDiagnostic("rx-owner-mismatch",
                    $"rxReady transfer={transferId} ignored; no active EOT receiver; " +
                    $"owner={GetAiShellReceiveOwner()}.");
            return;
        }
        if (!await _aiShellGate.WaitAsync(0))
        {
            ReportAiShellDiagnostic("rx-owner-mismatch",
                $"rxReady transfer={transferId} not read because another frame read owns the receiver.");
            return;
        }
        var cancellationToken = lifetime.Token;
        var executionReceive = _aiCommandReceiveCts;
        var bytesReadToken = executionReceive?.Token ?? lifetime.Token;
        var bytesRead = 0;
        try
        {
            if (totalBytes < 0 || totalBytes > 32768)
                throw new InvalidOperationException("Nieprawidłowa długość wyniku terminala.");
            _aiCurrentFrameBytes = totalBytes;
            var bytes = new byte[totalBytes];
            var offset = 0;
            while (true)
            {
                var chunk = await _ble.ReadUsbRxChunkAsync(transferId, offset, bytesReadToken);
                cancellationToken.ThrowIfCancellationRequested();
                if (chunk.TransferId != transferId || chunk.Offset != offset ||
                    chunk.NextOffset != offset + chunk.Data.Length || chunk.NextOffset > totalBytes)
                    throw new InvalidOperationException("Nieprawidłowa kolejność fragmentów EOT.");
                Array.Copy(chunk.Data, 0, bytes, offset, chunk.Data.Length);
                offset = chunk.NextOffset;
                bytesRead = offset;
                if (chunk.Eof) break;
                if (chunk.Data.Length == 0)
                    throw new InvalidOperationException("Kanał zwrotny zwrócił pusty fragment.");
            }
            if (offset != totalBytes || ReceiveBuffer.Crc32(bytes) != crc32)
                throw new InvalidOperationException("Niepoprawna długość lub CRC32 wyniku terminala.");
            ReportAiShellDiagnostic("ble-data-read",
                $"Read {offset}/{totalBytes} bytes from BLE and verified CRC; not yet committed to AI Shell.");
            await _ble.CommitUsbRxAsync(transferId, totalBytes, crc32, bytesReadToken);
            cancellationToken.ThrowIfCancellationRequested();
            if (_aiStopRequested && bytesReadToken.IsCancellationRequested) return;
            if (!ReferenceEquals(_aiEotCompletion, completion)) return;
            if (completion.Task.IsCompleted && !completion.Task.IsCompletedSuccessfully)
                AbandonAiShellResult();
            _aiCommittedTransferIds.Add(transferId);
            _aiCurrentFrameBytes = 0;
            var text = Encoding.UTF8.GetString(bytes);
            if (!parser.TryReadFrame(text, out var result))
            {
                _aiReceivedBytes += totalBytes;
                ReportAiShellDiagnostic("ai-shell-buffer",
                    $"Committed {totalBytes} bytes; EOT marker not present yet; total committed={_aiReceivedBytes}.");
                return;
            }
            _aiReceivedBytes += totalBytes;
            ReportAiShellDiagnostic("ai-shell-buffer",
                $"Committed {totalBytes} bytes and completed EOT; total committed={_aiReceivedBytes}.");
            if (AiShellAwaitingLateResult)
                PublishLateAiShellResult(result);
            else
            {
                _aiCommandClock?.Stop();
                _aiCommandTimer?.Stop();
                completion.TrySetResult(result);
            }
        }
        catch (OperationCanceledException) when (bytesReadToken.IsCancellationRequested)
        {
            if (!AiShellAwaitingLateResult) completion.TrySetCanceled(bytesReadToken);
        }
        catch (Exception ex)
        {
            if (!ReferenceEquals(_aiEotCompletion, completion)) return;
            ReportAiShellDiagnostic("ble-data-delivery-failure",
                $"Transfer={transferId}, BLE bytesRead={bytesRead}/{totalBytes}, " +
                $"committedToAiShell={_aiReceivedBytes}, exception={ex.GetType().Name}: {ex.Message}.");
            if (AiShellAwaitingLateResult)
            {
                _aiLateReadFailed = true;
                var message = "Nie udało się odebrać spóźnionego wyniku: " + ex.Message;
                AiShellMessages.Add(new AiShellMessage("error", message));
                SetResult(message, OperationMessageKind.Warning);
            }
            else if (_aiCommandCancel?.Task.IsCompleted != true)
                completion.TrySetException(ex); // Recovery can still receive a fresh, matching prompt frame.
        }
        finally { _aiShellGate.Release(); }
    }

    public async Task ToggleReceiveAsync()
    {
        if (!CanToggleReceive || _ble is null) return;
        if (!await _sendReceiveGate.WaitAsync(0)) return;
        if (!CanToggleReceive)
        {
            _sendReceiveGate.Release();
            return;
        }
        if (!SupportsUsbRx)
        {
            SetReceiveError("Ten dongiel nie obsługuje kanału odbiorczego USB.");
            _sendReceiveGate.Release();
            return;
        }
        ReceiveBusy = true;
        try
        {
            if (ReceiveActive)
            {
                await _ble.DisableUsbRxAsync(CancellationToken.None);
                EndReceiveSession(true);
                ReceiveStatusText = "Odbiór wyłączony";
            }
            else
            {
                await _ble.EnableUsbRxAsync(CancellationToken.None);
                _receiveBuffer.Clear();
                _receivedDataStore?.Clear();
                lock (_receiveSync) _receivedTransferIds.Clear();
                ReceiveActive = true;
                ReceiveError = false;
                ReceiveReceiving = false;
                ReceiveStatusText = "Odbiór włączony";
                ReceivedText = "";
                RefreshReceiveBufferText();
                try
                {
                    var status = await _ble.ReadUsbRxStatusAsync(CancellationToken.None);
                    if (status.Pending && status.TransferId is uint pendingId &&
                        status.TotalBytes is int pendingTotal && status.Crc32 is uint pendingCrc)
                        _ = ReadReadyMessageAsync(pendingId, pendingTotal, pendingCrc);
                }
                catch { }
            }
        }
        catch (Exception ex)
        {
            SetReceiveError(ex.Message);
        }
        finally
        {
            ReceiveBusy = false;
            _sendReceiveGate.Release();
        }
    }

    public void ClearReceivedData()
    {
        if (!Unlocked) return;
        lock (_receiveSync)
        {
            _receiveTransferId = null;
            _receivedTransferIds.Clear();
        }
        _receiveBuffer.Clear();
        _receivedDataStore?.Clear();
        ReceivedText = "";
        ReceiveError = false;
        ReceiveStatusText = ReceiveActive ? "Odbiór włączony" : "Odbiór wyłączony";
        RefreshReceiveBufferText();
    }

    private void EndReceiveSession(bool statusOnly)
    {
        lock (_receiveSync)
        {
            _receiveTransferId = null;
        }
        ReceiveActive = false;
        ReceiveReceiving = false;
        if (!statusOnly)
            ReceiveStatusText = "Odbiór wyłączony";
    }

    private void SetReceiveError(string message)
    {
        ReceiveError = true;
        ReceiveReceiving = false;
        ReceiveStatusText = "Błąd odbioru: " + message;
    }

    private void RefreshReceiveBufferText()
    {
        var bytes = Encoding.UTF8.GetByteCount(_receiveBuffer.Text);
        ReceiveBufferText = bytes >= 1024
            ? $"{bytes / 1024.0:0.0} KiB / 256 KiB"
            : $"{bytes} bajtów / 256 KiB";
        OnPropertyChanged(nameof(CanReceiveClipboardActions));
    }

    private void HandleReceiveEvent(RxEvent receiveEvent)
    {
        if (AiShellOpen || AiShellAwaitingLateResult)
        {
            if (_aiEotCompletion is null ||
                ((_aiStopRequested || _aiEotCompletion.Task.IsCompleted) && !AiShellAwaitingLateResult))
            {
                ReportAiShellDiagnostic("rx-owner-mismatch",
                    $"Discarded {receiveEvent.Type} event because AI Shell is not awaiting EOT; " +
                    $"owner={GetAiShellReceiveOwner()}.");
                return;
            }
            if (receiveEvent.Type == "rxReceiving")
            {
                AiShellStatus = $"Oczekiwanie na dane zwrotne. Odebrano {_aiReceivedBytes} bajtów.";
                return;
            }
            if (receiveEvent.Type == "rxError")
            {
                var category = receiveEvent.Code == "interrupted"
                    ? "firmware-interruption"
                    : "firmware-rx-error";
                ReportAiShellDiagnostic(category,
                    $"Dongle rxError code={receiveEvent.Code ?? "unknown"}; " +
                    $"committedToAiShell={_aiReceivedBytes}, frameProgress={_aiCurrentFrameBytes}, " +
                    $"owner={GetAiShellReceiveOwner()}.");
                // Ctrl+C can interrupt a CDC frame from the prompt itself. The hook
                // retains its execution ID until a successful send; keep listening.
                if (_aiCommandCancel?.Task.IsCompleted == true) return;
                AiShellStatus = "Błąd kanału zwrotnego: " + (receiveEvent.Code ?? "nieznany");
                _aiEotCompletion?.TrySetException(new InvalidOperationException(AiShellStatus));
                return;
            }
            if (receiveEvent.Type == "rxReady" &&
                receiveEvent.TransferId is uint aiTransferId &&
                receiveEvent.TotalBytes is int aiTotalBytes &&
                receiveEvent.Crc32 is uint aiCrc32)
                _ = ReadAiShellReadyMessageAsync(aiTransferId, aiTotalBytes, aiCrc32);
            return;
        }
        if (!ReceiveActive)
        {
            if (receiveEvent.Type is "rxReady" or "rxError")
                ReportAiShellDiagnostic("rx-owner-mismatch",
                    $"Discarded {receiveEvent.Type} event; AI Shell closed and manual receiver inactive.");
            return;
        }
        if (receiveEvent.Type == "rxReceiving")
        {
            ReceiveReceiving = true;
            ReceiveError = false;
            lock (_receiveSync) _receiveTransferId = receiveEvent.TransferId;
            ReceiveStatusText = "Trwa odbieranie wiadomości";
            return;
        }
        if (receiveEvent.Type == "rxError")
        {
            SetReceiveError(receiveEvent.Code ?? "błąd przesyłania");
            return;
        }
        if (receiveEvent.Type == "rxReady" &&
            receiveEvent.TransferId is uint transferId &&
            receiveEvent.TotalBytes is int totalBytes &&
            receiveEvent.Crc32 is uint crc32)
            _ = ReadReadyMessageAsync(transferId, totalBytes, crc32);
    }

    private async Task ReadReadyMessageAsync(uint transferId, int totalBytes, uint crc32)
    {
        if (!Unlocked || _ble is null) return;
        await _aiShellGate.WaitAsync();
        if (!ReceiveActive || AiShellOpen || AiShellAwaitingLateResult)
        {
            _aiShellGate.Release();
            return;
        }
        lock (_receiveSync)
        {
            if (_receivedTransferIds.Contains(transferId) || !_readingTransferIds.Add(transferId))
            {
                _aiShellGate.Release();
                return;
            }
            _receiveTransferId = transferId;
        }
        ReceiveReceiving = true;
        ReceiveError = false;
        var bytes = new List<byte>(totalBytes);
        var offset = 0;
        try
        {
            var progressRetry = 0;
            while (true)
            {
                var chunk = await _ble.ReadUsbRxChunkAsync(transferId, offset, CancellationToken.None);
                if (chunk.TransferId != transferId || chunk.Offset != offset)
                    throw new InvalidOperationException("Nieprawidłowa kolejność fragmentów odbiornika.");
                bytes.AddRange(chunk.Data);
                offset = chunk.NextOffset;
                if (chunk.Eof) break;
                if (chunk.Data.Length == 0)
                {
                    progressRetry++;
                    if (progressRetry >= 3)
                        throw new InvalidOperationException("Osiągnięto limit ponowień fragmentu odbiornika.");
                }
                else progressRetry = 0;
            }
            if (bytes.Count != totalBytes)
                throw new InvalidOperationException("Nieprawidłowa długość odebranej wiadomości.");
            if (ReceiveBuffer.Crc32(bytes.ToArray()) != crc32)
                throw new InvalidOperationException("Niepoprawna suma CRC32 odebranej wiadomości.");
            var message = Encoding.UTF8.GetString(bytes.ToArray());
            if (!_receiveBuffer.TryAppend(message))
            {
                ReceiveError = true;
                ReceiveStatusText = "Przepełnienie bufora odbiorczego";
                await _ble.CancelUsbRxAsync(CancellationToken.None);
                await _ble.DisableUsbRxAsync(CancellationToken.None);
                EndReceiveSession(false);
                lock (_receiveSync) _readingTransferIds.Remove(transferId);
                return;
            }
            ReceivedText = _receiveBuffer.Text;
            _receivedDataStore?.Save(ReceivedText);
            await _ble.CommitUsbRxAsync(transferId, totalBytes, crc32, CancellationToken.None);
            lock (_receiveSync) _receivedTransferIds.Add(transferId);
            lock (_receiveSync) _readingTransferIds.Remove(transferId);
            ReceiveReceiving = false;
            ReceiveStatusText = ReceiveActive ? "Odbiór włączony" : "Odbiór wyłączony";
            RefreshReceiveBufferText();
        }
        catch (Exception ex)
        {
            lock (_receiveSync) _readingTransferIds.Remove(transferId);
            SetReceiveError(ex.Message);
        }
        finally { _aiShellGate.Release(); }
    }
    public bool CloseTextDrawer()
    {
        if (ShareOverwriteConfirming) { CancelSharedText(); return true; }
        if (TextShortcutsHelpOpen) { TextShortcutsHelpOpen = false; return true; }
        if (SavedContentOverwriteConfirming || SavedContentDeleteConfirming)
        {
            CancelSavedContentConfirmation();
            return true;
        }
        if (SavedContentsOpen) { SavedContentsOpen = false; return true; }
        if (!TextDrawerOpen) return false;
        if (!TextSending)
        {
            TextDrawerOpen = false;
            if (ReceiveActive && _ble is not null)
            {
                _ = DisableReceiveWhenDrawerClosesAsync();
            }
        }
        return true;
    }

    private async Task DisableReceiveWhenDrawerClosesAsync()
    {
        if (!await _sendReceiveGate.WaitAsync(0)) return;
        try
        {
            await _ble!.DisableUsbRxAsync(CancellationToken.None);
            EndReceiveSession(true);
            ReceiveStatusText = "Odbiór wyłączony";
        }
        catch (Exception ex)
        {
            SetReceiveError(ex.Message);
        }
        finally
        {
            _sendReceiveGate.Release();
        }
    }

    public void PendingSharesChanged() => OnPropertyChanged(nameof(HasPendingShare));

    public void ProcessPendingShare()
    {
        if (_pendingShares is not { IsReady: true, Current: { } text } ||
            !Unlocked || Busy || ShareOverwriteConfirming) return;
        _clipboardReadVersion++;
        if (TextDrawerOpen && DrawerText.Length > 0 && DrawerText != text)
        {
            ShareOverwriteConfirming = true;
            return;
        }
        ApplySharedText(text);
    }

    public void ConfirmSharedText()
    {
        if (!ShareOverwriteConfirming || !Unlocked || Busy || _pendingShares is not { IsReady: true, Current: { } text }) return;
        ShareOverwriteConfirming = false;
        ApplySharedText(text);
    }

    public void CancelSharedText()
    {
        ShareOverwriteConfirming = false;
        _pendingShares?.RemoveCurrent();
    }

    public void CancelPendingShares() => _pendingShares?.Clear();

    private void ApplySharedText(string text)
    {
        _clipboardReadVersion++;
        _drawerTextLoadedFromVault = false;
        _drawerTextFromShare = true;
        if (DrawerText != text)
        {
            DrawerText = text;
        }
        TextDrawerOpen = true;
        _pendingShares?.RemoveCurrent();
    }

    public void OpenSavedContents()
    {
        if (!Unlocked || Busy) return;
        SavedContentMessage = "";
        SavedContentsOpen = true;
        try
        {
            RefreshSavedContents();
        }
        catch (Exception ex) { SavedContentMessage = "Nie udało się odczytać zapisanych treści: " + ex.Message; }
    }

    public void CloseSavedContents()
    {
        SavedContentsOpen = false;
        CancelSavedContentConfirmation();
    }

    public async Task SaveSavedTextContentAsync()
    {
        if (!Unlocked || Busy || !SavedContentsOpen) return;
        var name = SavedContentName;
        var content = DrawerText;
        if (string.IsNullOrWhiteSpace(name))
        {
            SavedContentMessage = "Podaj nazwę treści.";
            return;
        }
        if (content.Length == 0)
        {
            SavedContentMessage = "Nie można zapisać pustej treści.";
            return;
        }
        if (SavedContents.Any(item => string.Equals(item.Name, name, StringComparison.OrdinalIgnoreCase)))
        {
            SavedContentConfirmationText = $"Nadpisać treść „{name}”?";
            SavedContentOverwriteConfirming = true;
            return;
        }
        await PersistSavedTextContentAsync(name, content, false);
    }

    public async Task ConfirmSavedTextContentOverwriteAsync()
    {
        if (!SavedContentOverwriteConfirming || !Unlocked || Busy) return;
        CancelSavedContentConfirmation();
        await PersistSavedTextContentAsync(SavedContentName, DrawerText, true);
    }

    public void PrepareSavedTextContentDelete(SavedTextContent content)
    {
        if (!Unlocked || Busy || !SavedContentsOpen) return;
        _pendingSavedContentDeleteName = content.Name;
        SavedContentConfirmationText = $"Usunąć treść „{content.Name}”?";
        SavedContentDeleteConfirming = true;
    }

    public async Task ConfirmSavedTextContentDeleteAsync()
    {
        var name = _pendingSavedContentDeleteName;
        if (!SavedContentDeleteConfirming || name is null || !Unlocked || Busy) return;
        CancelSavedContentConfirmation();
        Busy = true;
        try
        {
            await Task.Run(() => _vault.DeleteTextContent(name));
            RefreshSavedContents();
            SavedContentMessage = "Treść usunięto.";
        }
        catch (Exception ex) { SavedContentMessage = "Nie udało się usunąć treści: " + ex.Message; }
        finally { Busy = false; }
    }

    public void CancelSavedContentConfirmation()
    {
        SavedContentOverwriteConfirming = false;
        SavedContentDeleteConfirming = false;
        _pendingSavedContentDeleteName = null;
        SavedContentConfirmationText = "";
    }

    public void LoadSavedTextContent(SavedTextContent content)
    {
        if (!Unlocked || !SavedContentsOpen) return;
        _drawerTextLoadedFromVault = true;
        DrawerText = content.Content;
        SavedContentsOpen = false;
    }
    public async Task SendDrawerTextAsync()
    {
        if (!CanSendText || _ble is null) return;
        await _sendReceiveGate.WaitAsync();
        if (!CanSendText || TextSending)
        {
            _sendReceiveGate.Release();
            return;
        }
        var target = _ble.ActiveDeviceId;
        var text = DrawerText;
        var interpret = InterpretTextShortcuts;
        var appendEnter = AppendEnterOnSend;
        TextTransferMessage = "";
        TextSent = 0;
        using var cancellation = new CancellationTokenSource();
        _textCancellation = cancellation;
        TextSending = true;
        Busy = true;
        try
        {
            var parsed = await Task.Run(() => TextShortcutParser.Parse(text, interpret, cancellation.Token), cancellation.Token);
            if (appendEnter) parsed = TextTransfer.AppendEnter(parsed, text.Length);
            await _ble.SendTextAsync(parsed, (int)TextDelay, target,
                new Progress<int>(value => TextSent = value), cancellation.Token);
            TextTransferMessage = "Wysyłanie zakończone.";
        }
        catch (OperationCanceledException)
        {
            TextTransferMessage = "Wysyłanie zatrzymano. Część bieżącego fragmentu mogła zostać wpisana.";
        }
        catch (Exception ex)
        {
            TextTransferMessage = "Nie udało się wysłać tekstu: " + ex.Message + " Sprawdź tekst na komputerze przed ponowieniem.";
        }
        finally
        {
            _textCancellation = null;
            Busy = false;
            TextSending = false;
            _sendReceiveGate.Release();
        }
    }
    public void StopDrawerText() => _textCancellation?.Cancel();
    partial void OnAutomaticSelectionChanged(bool value)
    {
        OnPropertyChanged(nameof(DeviceManagerModeText));
        if (_ble is not null && _ble.AutomaticSelection != value) _ble.SetAutomaticSelection(value);
        UpdateDeviceSummary();
    }
    partial void OnDeviceScanRunningChanged(bool value)
    {
        OnPropertyChanged(nameof(CanScanForDevices));
        OnPropertyChanged(nameof(CanChangeSelectionMode));
        OnPropertyChanged(nameof(ShowNoDiscoveredHidDevices));
    }
    partial void OnDeviceSearchCompletedChanged(bool value) =>
        OnPropertyChanged(nameof(ShowNoDiscoveredHidDevices));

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
        catch (Exception ex) { SetResult("Nie udało się uruchomić biometrii: " + ex.Message); }
    }

    [RelayCommand]
    private async Task UnlockAsync()
    {
        if (Busy || Unlocked) return;
        if (Creating && (MasterPassword.Length < 8 || MasterPassword != MasterConfirmation))
        {
            SetResult("Hasło główne musi mieć co najmniej 8 znaków i zgadzać się z powtórzeniem.");
            return;
        }
        Busy = true;
        SetResult("");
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
            var invalidGeneratorSettings = Refresh();
            Unlocking = false;
            if (enableBiometrics && _biometric is not null)
            {
                try
                {
                    await _biometric.EnableAsync(password);
                    BiometricsEnabled = _biometric.IsEnabled;
                    SetResult("Odblokowanie biometryczne zostało włączone.", OperationMessageKind.Success);
                }
                catch (Exception ex)
                {
                    BiometricsEnabled = _biometric.IsEnabled;
                    SetResult("Sejf jest otwarty, ale nie udało się włączyć biometrii: " + ex.Message, OperationMessageKind.Warning);
                }
            }
            if (invalidGeneratorSettings) ShowInvalidGeneratorSettingsWarning();
        }
        catch (Exception ex)
        {
            if (_vault.IsOpen || Unlocked) LockCore();
            SetResult("Nie udało się otworzyć sejfu: " + ex.Message);
            Creating = !_vault.Exists;
        }
        finally { Unlocking = false; Busy = false; }
    }

    [RelayCommand]
    private async Task UnlockBiometricAsync()
    {
        if (Busy || Unlocked || !CanUseBiometrics || _biometric is null) return;
        Busy = true;
        SetResult("");
        try
        {
            var password = await _biometric.AuthenticateAsync();
            Unlocking = true;
            await Task.Run(() => _vault.Open(password));
            Unlocked = true;
            if (Refresh()) ShowInvalidGeneratorSettingsWarning();
        }
        catch (OperationCanceledException)
        {
            _pendingShares?.Clear();
            if (_vault.IsOpen || Unlocked) LockCore();
            SetResult("Anulowano odblokowanie biometryczne.", OperationMessageKind.Information);
        }
        catch (Exception ex)
        {
            if (_vault.IsOpen || Unlocked) LockCore();
            SetResult("Nie udało się odblokować biometrycznie: " + ex.Message
                + " Użyj hasła głównego; w razie potrzeby wyłącz i ponownie włącz biometrię.");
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
            SetResult("Odblokowanie biometryczne wyłączone. Użyj hasła głównego.", OperationMessageKind.Information);
        }
        catch (Exception ex)
        {
            BiometricsEnabled = _biometric.IsEnabled;
            SetResult("Nie udało się wyłączyć biometrii: " + ex.Message);
        }
    }

    [RelayCommand]
    private void Lock()
    {
        if (Busy) return;
        LockCore();
    }

    private void LockCore()
    {
        _vault.Lock();
        Unlocked = false;
        Entries.Clear();
        QuickActions.Clear();
        QuickActionSteps.Clear();
        _selected = null;
        Search = "";
        Adding = Confirming = Deleting = false;
        EditingQuickAction = QuickActionMenuVisible = QuickActionDeleting = RestoreConfirming = false;
        ClearRestoreData();
        ClearForm();
        SetResult("");
    }

    [RelayCommand]
    private void BeginAdd()
    {
        if (!Unlocked || Busy) return;
        ClearForm();
        Editing = false;
        PrepareSchemeSelections(null);
        SetResult("");
        Adding = true;
    }

    public void OpenGeneratorSettings()
    {
        if (!Adding || Busy) return;
        var settings = EffectiveGeneratorSettings;
        GeneratorIncludeLowercase = settings.IncludeLowercase;
        GeneratorIncludeUppercase = settings.IncludeUppercase;
        GeneratorIncludeDigits = settings.IncludeDigits;
        GeneratorIncludeSpecial = settings.IncludeSpecial;
        GeneratorCustomCharacters = settings.CustomCharacters;
        GeneratorLength = settings.Length;
        GeneratorSettingsOpen = true;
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
        FormGeneratorSettings = entry.GeneratorSettings;
        PrepareSchemeSelections(entry.InputSchemeIds);
        SetResult("");
        Adding = true;
    }

    [RelayCommand]
    private void CancelAdd() { GeneratorSettingsOpen = false; Adding = false; ClearForm(); }

    [RelayCommand]
    private void ResetGeneratorSettings()
    {
        var settings = PasswordGeneratorSettings.Default;
        GeneratorIncludeLowercase = settings.IncludeLowercase;
        GeneratorIncludeUppercase = settings.IncludeUppercase;
        GeneratorIncludeDigits = settings.IncludeDigits;
        GeneratorIncludeSpecial = settings.IncludeSpecial;
        GeneratorCustomCharacters = settings.CustomCharacters;
        GeneratorLength = settings.Length;
    }

    [RelayCommand]
    private void CancelGeneratorSettings() => GeneratorSettingsOpen = false;

    [RelayCommand]
    private void ConfirmGeneratorSettings()
    {
        var settings = CreateGeneratorSettings();
        if (PasswordGenerator.GetValidationError(settings) is not null) return;
        FormGeneratorSettings = settings.IsDefault ? null : settings;
        _generatorSettingsConfirmed = true;
        Generate();
        GeneratorSettingsOpen = false;
    }

    [RelayCommand]
    private void Generate()
    {
        if (!Adding || Busy) return;
        NewPassword = PasswordGenerator.Generate(EffectiveGeneratorSettings);
        if (Editing)
        {
            _generatedReplacement = true;
            SetResult("Nowe hasło zostanie zapisane po zatwierdzeniu. Zmień je również w serwisie.", OperationMessageKind.Information);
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
            var generatorSettings = _formGeneratorSettings;
            var generatorSettingsConfirmed = _generatorSettingsConfirmed;
            var preservePrevious = _generatedReplacement;
            var availableIds = InputSchemeSelections.Select(selection => selection.Scheme.Id).ToHashSet();
            var selectedIds = InputSchemeSelections.Where(selection => selection.Selected)
                .Select(selection => selection.Scheme.Id).ToHashSet();
            var schemeIds = _initialSchemeIds.Where(id => selectedIds.Contains(id) || !availableIds.Contains(id))
                .Concat(InputSchemeSelections.Where(selection => selection.Selected).Select(selection => selection.Scheme.Id))
                .Distinct().ToArray();
            await Task.Run(() =>
            {
                if (entry is null) _vault.Add(title, username, password, schemeIds, generatorSettings);
                else if (generatorSettingsConfirmed)
                    _vault.Update(entry.Id, title, username, password, preservePrevious, schemeIds, generatorSettings);
                else _vault.Update(entry.Id, title, username, password, preservePrevious, schemeIds);
            });
            Adding = false;
            ClearForm();
            Refresh();
            SetResult("Wpis zapisany.", OperationMessageKind.Success);
        }
        catch (Exception ex) { SetResult("Nie udało się zapisać wpisu: " + ex.Message); }
        finally { Busy = false; }
    }

    public void PrepareScheme(VaultEntry entry, InputScheme scheme)
    {
        if (!CanType || !Unlocked || _ble is null) return;
        _selected = entry;
        _schemeEntry = entry;
        _pendingScheme = scheme;
        _confirmedDeviceId = _ble.ActiveDeviceId;
        var unavailable = SchemeHasUnavailableData(entry, scheme);
        if (unavailable)
        {
            _pendingScheme = null;
            SchemeMissingOldPassword = true;
            SchemeConfirmationSequence = "";
            ConfirmationText = entry.Title;
            SetResult("");
            Confirming = true;
            return;
        }
        SchemeMissingOldPassword = false;
        SchemeConfirmationSequence = InputSchemeRules.Describe(scheme.Operations);
        SchemeConfirmationColor = scheme.BackgroundColor;
        SchemeConfirmation = scheme;
        ConfirmationText = $"Wykonać schemat „{scheme.Name}” dla „{entry.Title}”?  Docelowy dongiel: {_ble.ActiveDeviceName}.";
        SetResult("");
        Confirming = true;
    }

    public async Task ReorderEntrySchemesAsync(EntryViewModel item, int from, int to)
    {
        if (!item.CanReorderSchemes || !Entries.Contains(item) || from == to) return;
        Busy = true;
        var previous = item.Entry;
        try
        {
            var ids = (previous.InputSchemeIds ?? Array.Empty<Guid>()).ToArray();
            var visibleIds = item.Schemes.Select(button => button.Scheme.Id).ToList();
            var moved = visibleIds[from];
            visibleIds.RemoveAt(from);
            visibleIds.Insert(to, moved);
            var visibleSet = visibleIds.ToHashSet();
            var next = 0;
            var orderedIds = ids.Select(id => visibleSet.Contains(id) ? visibleIds[next++] : id).ToArray();
            item.SetSchemeOrder(previous with { InputSchemeIds = orderedIds }, from, to);
            await Task.Run(() => _vault.ReorderInputSchemes(previous.Id, ids, orderedIds));
            SetResult("Kolejność schematów zapisana.", OperationMessageKind.Success);
        }
        catch (Exception ex)
        {
            item.RestoreSchemeOrder(previous);
            SetResult("Nie udało się zapisać kolejności schematów: " + ex.Message);
        }
        finally { Busy = false; }
    }

    public void OpenSchemeAction(VaultEntry entry)
    {
        if (!CanType || !Unlocked) return;
        _schemeEntry = entry;
        SchemeActionOverlayOpen = true;
    }
    public void CloseSchemeAction() => SchemeActionOverlayOpen = false;
    public void ChooseSchemeAction(InputScheme scheme)
    {
        var entry = _schemeEntry;
        SchemeActionOverlayOpen = false;
        if (entry is not null) PrepareScheme(entry, scheme);
    }
    private static bool SchemeHasUnavailableData(VaultEntry entry, InputScheme scheme) =>
        scheme.Operations.Any(operation =>
            operation.Type == InputSchemeOperationType.OldPassword && !entry.HasPreviousPassword);

    public void PrepareTyping(VaultEntry entry, TypingMode mode)
    {
        if (!CanType || !Unlocked || _ble is null) return;
        SchemeConfirmationSequence = "";
        SchemeMissingOldPassword = false;
        _selected = entry;
        _typingMode = mode;
        _confirmedDeviceId = _ble.ActiveDeviceId;
        ConfirmationText = mode switch
        {
            TypingMode.PreviousPassword => $"Wysłać stare hasło dla „{entry.Title}”, bez TAB i ENTER?",
            TypingMode.Password => $"Wysłać tylko hasło dla „{entry.Title}”, bez TAB i ENTER?",
            _ => $"Wysłać login, TAB, hasło i ENTER dla „{entry.Title}”?"
        } + $"  Docelowy dongiel: {_ble.ActiveDeviceName}.";
        SetResult("");
        Confirming = true;
    }

    public void PrepareDelete(VaultEntry entry)
    {
        if (Busy || !Unlocked) return;
        _selected = entry;
        ConfirmationText = $"Usunąć wpis „{entry.Title}” bez możliwości cofnięcia?";
        SetResult("");
        Deleting = true;
    }

    [RelayCommand]
    private void CancelConfirmation()
    {
        Confirming = Deleting = false;
        _selected = null;
        _schemeEntry = null;
        _pendingScheme = null;
        SchemeConfirmationSequence = "";
        SchemeMissingOldPassword = false;
    }

    [RelayCommand]
    private async Task ConfirmTypingAsync()
    {
        if (SchemeMissingOldPassword)
        {
            Confirming = false;
            SchemeMissingOldPassword = false;
            SchemeConfirmationSequence = "";
            _selected = null;
            _pendingScheme = null;
            return;
        }
        var entry = _selected;
        var targetDeviceId = _confirmedDeviceId;
        Confirming = false;
        _selected = null;
        if (entry is null || _ble is null || !Unlocked) return;
        if (!CanType || string.IsNullOrEmpty(targetDeviceId) ||
            !string.Equals(targetDeviceId, _ble.ActiveDeviceId, StringComparison.Ordinal))
        {
            _confirmedDeviceId = null;
            SetResult("Połączenie z docelowym donglem uległo zmianie. Potwierdzenie unieważniono; wybierz wpis ponownie.",
                OperationMessageKind.Warning);
            return;
        }
        _confirmedDeviceId = null;
        Busy = true;
        try
        {
            if (_pendingScheme is not null)
            {
                var previousPassword = entry.HasPreviousPassword
                    ? _vault.PreviousPassword(entry.Id)
                    : null;
                var steps = InputSchemeRules.ToQuickActionSteps(_pendingScheme, entry.Username,
                    _vault.Password(entry.Id), previousPassword);
                SetTypingResult(await _ble.TypeQuickActionForDeviceAsync(steps, targetDeviceId));
                _pendingScheme = null;
            }
            else
            {
            var password = _typingMode == TypingMode.PreviousPassword
                ? _vault.PreviousPassword(entry.Id) : _vault.Password(entry.Id);
            SetTypingResult(await _ble.TypeForDeviceAsync(entry.Username, password,
                _typingMode != TypingMode.LoginAndPassword, targetDeviceId));
            }
        }
        catch (Exception ex) { SetResult(ex.Message); }
        finally { Busy = false; }
    }

    [RelayCommand]
    private void OpenDeviceManager()
    {
        if (_ble is null) return;
        RefreshDeviceManager();
        DeviceManagerOpen = true;
    }

    public async Task OpenHidDeviceSettingsAsync(HidDeviceStatus device)
    {
        if (_ble is null || DeviceSettingsLoading || DeviceSettingsSaving) return;
        if (!_ble.IsConnected || !_ble.IsReady || !device.Active || !device.Authenticated ||
            !string.Equals(_ble.ActiveDeviceId, device.DeviceId, StringComparison.OrdinalIgnoreCase))
        {
            SetResult("Ustawienia są dostępne tylko dla aktualnie połączonego i uwierzytelnionego dongla.",
                OperationMessageKind.Warning);
            return;
        }
        if (!device.CanOpenDeviceSettings ||
            !DeviceManagementProtocol.SupportsExtension(_ble.GetProtocolExtensionMinor(device.DeviceId)))
        {
            SetResult("Ustawienia dongla wymagają firmware EXT 1.4 lub nowszego.",
                OperationMessageKind.Warning);
            return;
        }

        var requestVersion = ++_deviceSettingsRequestVersion;
        _deviceSettingsLoadCancellation?.Cancel();
        _deviceSettingsLoadCancellation?.Dispose();
        _deviceSettingsLoadCancellation = new CancellationTokenSource();
        var cancellationToken = _deviceSettingsLoadCancellation.Token;
        _settingsDeviceId = device.DeviceId;
        SettingsDeviceId = device.DeviceId;
        SettingsDeviceName = device.Name;
        DeviceSettingsOpen = true;
        DeviceSettingsLoading = true;
        _deviceSettingsSnapshot = null;
        _unconfirmedDeviceSettingsDraft = false;
        BondedDevices.Clear();
        BondManagementAvailable = true;
        BondedDevicesExpanded = false;
        BondDeleteConfirming = false;
        SetDeviceSettingsMessage("Odczyt konfiguracji z połączonego dongla…", OperationMessageKind.Information);
        OnPropertyChanged(nameof(BondedDevicesHeader));
        RefreshDeviceSettingsState();

        try
        {
            if (requestVersion != _deviceSettingsRequestVersion) return;

            if (!DeviceManagementProtocol.SupportsExtension(_ble.GetProtocolExtensionMinor(device.DeviceId)))
            {
                DeviceSettingsOpen = false;
                _settingsDeviceId = null;
                SetResult("Ten dongiel nie obsługuje Device Management (wymagane EXT 1.4).",
                    OperationMessageKind.Warning);
                RefreshDeviceManager();
                return;
            }

            var snapshot = await _ble.ReadDeviceSettingsAsync(device.DeviceId, cancellationToken);
            if (requestVersion != _deviceSettingsRequestVersion) return;
            ApplyDeviceSettingsSnapshot(snapshot, preserveDraft: false);
            SetDeviceSettingsMessage(snapshot.Writable
                ? "Konfiguracja odczytana bezpośrednio z dongla."
                : "Dongiel zgłasza niedostępną lub nieobsługiwaną pamięć konfiguracji.",
                snapshot.Writable ? OperationMessageKind.Information : OperationMessageKind.Warning);

            try
            {
                var bonds = await _ble.ReadBondedDevicesAsync(device.DeviceId, cancellationToken);
                if (requestVersion != _deviceSettingsRequestVersion) return;
                BondedDevices.Clear();
                foreach (var bond in bonds) BondedDevices.Add(bond);
                OnPropertyChanged(nameof(BondedDevicesHeader));
                OnPropertyChanged(nameof(ShowNoBondedDevices));
            }
            catch (Exception ex)
            {
                if (requestVersion == _deviceSettingsRequestVersion)
                {
                    BondManagementAvailable = false;
                    SetDeviceSettingsMessage("Nie udało się odczytać sparowanych urządzeń: " + ex.Message,
                        OperationMessageKind.Warning);
                }
            }
        }
        catch (Exception ex)
        {
            if (requestVersion == _deviceSettingsRequestVersion)
                SetDeviceSettingsMessage("Nie udało się otworzyć ustawień dongla: " + ex.Message,
                    OperationMessageKind.Error);
        }
        finally
        {
            if (requestVersion == _deviceSettingsRequestVersion)
            {
                DeviceSettingsLoading = false;
                _deviceSettingsLoadCancellation?.Dispose();
                _deviceSettingsLoadCancellation = null;
            }
        }
    }

    private async Task WaitForDeviceReadyAsync(string deviceId, CancellationToken cancellationToken)
    {
        if (_ble is null) throw new InvalidOperationException("Usługa BLE jest niedostępna.");
        if (_ble.IsReady && string.Equals(_ble.ActiveDeviceId, deviceId, StringComparison.OrdinalIgnoreCase))
            return;

        var ready = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        void CheckReady(string _, bool __)
        {
            if (_ble.IsReady &&
                string.Equals(_ble.ActiveDeviceId, deviceId, StringComparison.OrdinalIgnoreCase))
                ready.TrySetResult(true);
        }

        _ble.StateChanged += CheckReady;
        try
        {
            CheckReady(_ble.Status, _ble.IsConnected);
            await ready.Task.WaitAsync(TimeSpan.FromSeconds(60), cancellationToken);
        }
        finally
        {
            _ble.StateChanged -= CheckReady;
        }
    }

    public void CloseDeviceSettings()
    {
        if (DeviceSettingsSaving || BondDeleteRunning) return;
        CloseDiagnostics();
        ++_deviceSettingsRequestVersion;
        _deviceSettingsLoadCancellation?.Cancel();
        _deviceSettingsLoadCancellation?.Dispose();
        _deviceSettingsLoadCancellation = null;
        DeviceSettingsLoading = false;
        DeviceSettingsOpen = false;
        BondDeleteConfirming = false;
        _bondedDeviceToDelete = null;
        _unconfirmedDeviceSettingsDraft = false;
        _settingsDeviceId = null;
        _deviceSettingsSnapshot = null;
        RefreshDeviceSettingsState();
    }

    public async Task OpenDiagnosticsAsync()
    {
        if (!DeviceSettingsOpen || _settingsDeviceId is null || _ble is null) return;
        DiagnosticsOpen = true;
        await RefreshDiagnosticsAsync();
    }

    public async Task RefreshDiagnosticsAsync()
    {
        if (!DiagnosticsOpen || DiagnosticsLoading || _settingsDeviceId is null || _ble is null) return;
        var deviceId = _settingsDeviceId;
        var version = ++_diagnosticsRequestVersion;
        var cancellation = _diagnosticsCancellation = new CancellationTokenSource();
        DiagnosticsLoading = true;
        DiagnosticsReport = "Odczyt diagnostyki…";
        var protocol = _ble.Devices.FirstOrDefault(device =>
            string.Equals(device.DeviceId, deviceId, StringComparison.OrdinalIgnoreCase))?.ProtocolDisplay
            ?? "niedostępne";
        try
        {
            var report = await CdcDiagnostics.ReadReportAsync(
                (section, token) => _ble.ReadCdcDiagnosticsSectionAsync(deviceId, section, token),
                protocol, DateTimeOffset.Now, cancellation.Token, _deviceSettingsSnapshot?.FirmwareVersion);
            if (version == _diagnosticsRequestVersion) DiagnosticsReport = report;
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested) { }
        finally
        {
            if (version == _diagnosticsRequestVersion)
            {
                DiagnosticsLoading = false;
                _diagnosticsCancellation = null;
            }
            cancellation.Dispose();
        }
    }

    public void CloseDiagnostics()
    {
        ++_diagnosticsRequestVersion;
        _diagnosticsCancellation?.Cancel();
        _diagnosticsCancellation = null;
        DiagnosticsLoading = false;
        DiagnosticsOpen = false;
    }

    [RelayCommand]
    private async Task RetryReadDeviceSettingsAsync()
    {
        if (_ble is null || _settingsDeviceId is null || DeviceSettingsLoading || DeviceSettingsSaving)
            return;
        var deviceId = _settingsDeviceId;
        var requestVersion = _deviceSettingsRequestVersion;
        _deviceSettingsLoadCancellation?.Cancel();
        _deviceSettingsLoadCancellation?.Dispose();
        _deviceSettingsLoadCancellation = new CancellationTokenSource();
        var cancellationToken = _deviceSettingsLoadCancellation.Token;
        var preserveDraft = _unconfirmedDeviceSettingsDraft;
        var currentVid = UsbVidText;
        var currentPid = UsbPidText;
        var currentBootloaderLocked = BootloaderLocked;
        var currentPairingLocked = PairingLocked;
        DeviceSettingsLoading = true;
        try
        {
            if (!_ble.IsReady ||
                !string.Equals(_ble.ActiveDeviceId, deviceId, StringComparison.OrdinalIgnoreCase))
                await WaitForDeviceReadyAsync(deviceId, cancellationToken);
            var snapshot = await _ble.ReadDeviceSettingsAsync(deviceId, cancellationToken);
            if (requestVersion != _deviceSettingsRequestVersion) return;
            if (!string.Equals(_ble.ActiveDeviceId, deviceId, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("Aktywny dongiel uległ zmianie podczas odczytu.");
            ApplyDeviceSettingsSnapshot(snapshot, preserveDraft);
            if (preserveDraft)
            {
                UsbVidText = currentVid;
                UsbPidText = currentPid;
                BootloaderLocked = currentBootloaderLocked;
                PairingLocked = currentPairingLocked;
            }
            _unconfirmedDeviceSettingsDraft = false;
            SetDeviceSettingsMessage("Odczytano aktualny stan konfiguracji dongla.",
                OperationMessageKind.Information);
        }
        catch (Exception ex)
        {
            if (requestVersion == _deviceSettingsRequestVersion)
                SetDeviceSettingsMessage("Nie udało się ponownie odczytać konfiguracji: " + ex.Message,
                    OperationMessageKind.Error);
        }
        finally
        {
            if (requestVersion == _deviceSettingsRequestVersion)
            {
                DeviceSettingsLoading = false;
                _deviceSettingsLoadCancellation?.Dispose();
                _deviceSettingsLoadCancellation = null;
            }
        }
    }

    [RelayCommand]
    private async Task SaveDeviceSettingsAsync()
    {
        if (_ble is null || _settingsDeviceId is null || _deviceSettingsSnapshot is null ||
            !CanSaveDeviceSettings || DeviceSettingsSaving)
            return;

        IReadOnlyList<DeviceSettingsWrite> changes;
        try
        {
            changes = DeviceManagementProtocol.GetChanges(_deviceSettingsSnapshot,
                UsbVidText, UsbPidText, BootloaderLocked, PairingLocked, CdcDiagnosticsEnabled,
                LedStatusEnabled, LedBrightness);
        }
        catch (ArgumentException ex)
        {
            SetDeviceSettingsMessage(ex.Message, OperationMessageKind.Warning);
            return;
        }
        if (changes.Count == 0) return;

        var deviceId = _settingsDeviceId;
        var previousVid = UsbVidText;
        var previousPid = UsbPidText;
        var previousBootloaderLocked = BootloaderLocked;
        var previousPairingLocked = PairingLocked;
        var previousCdcDiagnosticsEnabled = CdcDiagnosticsEnabled;
        var previousLedStatusEnabled = LedStatusEnabled;
        var previousLedBrightness = LedBrightness;
        var completed = 0;
        var restartRequired = _deviceSettingsSnapshot.RestartRequired;
        DeviceSettingsSaving = true;
        SetDeviceSettingsMessage("Zapisywanie zmienionych ustawień…", OperationMessageKind.Information);
        try
        {
            foreach (var change in changes)
            {
                var result = await _ble.SetDeviceSettingsAsync(deviceId, change);
                completed++;
                restartRequired = result.RestartRequired;
            }

            var actual = await _ble.ReadDeviceSettingsAsync(deviceId);
            ApplyDeviceSettingsSnapshot(actual, preserveDraft: false);
            _unconfirmedDeviceSettingsDraft = false;
            restartRequired |= actual.RestartRequired;
            SetDeviceSettingsMessage(restartRequired
                    ? "Ustawienia zapisano. Aby zastosować identyfikatory USB, odłącz dongiel od USB i podłącz go ponownie."
                    : "Ustawienia zapisano i potwierdzono odczytem z dongla.",
                restartRequired ? OperationMessageKind.Warning : OperationMessageKind.Success);
        }
        catch (Exception ex)
        {
            var saveStatus = $"Potwierdzono {completed} z {changes.Count} grup zapisu.";
            try
            {
                var actual = await _ble.ReadDeviceSettingsAsync(deviceId);
                ApplyDeviceSettingsSnapshot(actual, preserveDraft: true);
                _unconfirmedDeviceSettingsDraft = false;
                UsbVidText = previousVid;
                UsbPidText = previousPid;
                BootloaderLocked = previousBootloaderLocked;
                PairingLocked = previousPairingLocked;
                CdcDiagnosticsEnabled = previousCdcDiagnosticsEnabled;
                LedStatusEnabled = previousLedStatusEnabled;
                LedBrightness = previousLedBrightness;
                SetDeviceSettingsMessage($"{saveStatus} Zapis nie został w pełni zakończony: {ex.Message} " +
                    "Odczytano stan dongla; możesz ponowić zapis.",
                    OperationMessageKind.Error);
            }
            catch (Exception readException)
            {
                _deviceSettingsSnapshot = null;
                _unconfirmedDeviceSettingsDraft = true;
                RefreshDeviceSettingsState();
                SetDeviceSettingsMessage($"{saveStatus} Nie udało się potwierdzić stanu: {readException.Message} " +
                    "Wprowadzone wartości zachowano; ponów odczyt przed kolejną próbą.",
                    OperationMessageKind.Error);
            }
        }
        finally { DeviceSettingsSaving = false; }
    }

    [RelayCommand]
    private async Task IdentifyDongleAsync()
    {
        if (!CanIdentifyDongle || _ble is null || _settingsDeviceId is not { } deviceId)
            return;
        try
        {
            await _ble.IdentifyDongleAsync(deviceId);
            if (DeviceSettingsOpen && _settingsDeviceId == deviceId)
                SetDeviceSettingsMessage("Dongiel miga przez 10 s.", OperationMessageKind.Information);
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            if (DeviceSettingsOpen && _settingsDeviceId == deviceId)
                SetDeviceSettingsMessage(ex.Message, OperationMessageKind.Error);
        }
    }

    private void ApplyDeviceSettingsSnapshot(DeviceSettingsSnapshot snapshot, bool preserveDraft)
    {
        _deviceSettingsSnapshot = snapshot;
        if (!preserveDraft)
        {
            UsbVidText = DeviceManagementProtocol.FormatUsbId(snapshot.UsbVid);
            UsbPidText = DeviceManagementProtocol.FormatUsbId(snapshot.UsbPid);
            BootloaderLocked = snapshot.BootloaderLocked;
            PairingLocked = snapshot.PairingLocked;
            CdcDiagnosticsEnabled = snapshot.CdcDiagnosticsEnabled ?? false;
            LedStatusEnabled = snapshot.Led?.Enabled ?? false;
            LedBrightness = snapshot.Led?.Brightness ?? 10;
        }
        RefreshDeviceSettingsState();
    }

    private void RefreshDeviceSettingsState()
    {
        OnPropertyChanged(nameof(CanEditDeviceSettings));
        OnPropertyChanged(nameof(CanEditCdcDiagnostics));
        OnPropertyChanged(nameof(CdcDiagnosticsUnavailable));
        OnPropertyChanged(nameof(LedSettingsVisible));
        OnPropertyChanged(nameof(CanIdentifyDongle));
        OnPropertyChanged(nameof(SettingsFirmwareVersion));
        OnPropertyChanged(nameof(HasDeviceSettingsChanges));
        OnPropertyChanged(nameof(CanSaveDeviceSettings));
        OnPropertyChanged(nameof(CanRetryDeviceSettingsRead));
        OnPropertyChanged(nameof(ShowDeviceSettingsRetry));
        OnPropertyChanged(nameof(ShowNoBondedDevices));
        OnPropertyChanged(nameof(CanDeleteBondedDevice));
        OnPropertyChanged(nameof(CanCloseDeviceSettings));
        OnPropertyChanged(nameof(DeviceSettingsValidationMessage));
        OnPropertyChanged(nameof(DeviceSettingsMessageIsError));
        OnPropertyChanged(nameof(DeviceSettingsMessageIsWarning));
        OnPropertyChanged(nameof(DeviceSettingsMessageIsSuccess));
    }

    private void SetDeviceSettingsMessage(string message, OperationMessageKind kind)
    {
        DeviceSettingsMessage = message;
        DeviceSettingsMessageKind = kind switch
        {
            OperationMessageKind.Error => "error",
            OperationMessageKind.Warning => "warning",
            OperationMessageKind.Success => "success",
            _ => "information"
        };
        RefreshDeviceSettingsState();
    }

    public void PrepareBondedDeviceDelete(BondedBleDevice device)
    {
        if (!CanDeleteBondedDevice) return;
        _bondedDeviceToDelete = device;
        var warnings = new List<string>
        {
            $"Usunąć parowanie „{device.DisplayName}” ({device.Address})?"
        };
        if (device.Current)
        {
            warnings.Add("To jest aktualnie połączone urządzenie. Usunięcie przerwie połączenie i do ponownego połączenia będzie potrzebne ponowne parowanie.");
            if (_deviceSettingsSnapshot?.PairingLocked == true)
                warnings.Add("Blokada parowania jest obecnie włączona; wyłącz ją na donglu przed ponownym parowaniem.");
            if (HasUnsavedDeviceSettingsDraft())
                warnings.Add("Niezapisane zmiany ustawień zostaną utracone.");
        }
        BondDeleteConfirmationText = string.Join("\n\n", warnings);
        BondDeleteConfirming = true;
    }

    public void CancelBondedDeviceDelete()
    {
        BondDeleteConfirming = false;
        _bondedDeviceToDelete = null;
    }

    public async Task ConfirmBondedDeviceDeleteAsync()
    {
        if (_ble is null || _settingsDeviceId is null || _bondedDeviceToDelete is null ||
            BondDeleteRunning)
            return;

        var device = _bondedDeviceToDelete;
        var deviceId = _settingsDeviceId;
        BondDeleteConfirming = false;
        BondDeleteRunning = true;
        try
        {
            var result = await _ble.RemoveBondedDeviceAsync(deviceId, device.BondId, device.Current);
            if (device.Current)
            {
                var message = result.Acknowledged
                    ? "Bieżące parowanie usunięto; połączenie BLE zakończono. W razie potrzeby sparuj dongiel ponownie."
                    : "Połączenie BLE zakończyło się podczas usuwania. Nie można potwierdzić, czy parowanie zostało usunięte.";
                CloseAfterCurrentBondRemoval();
                SetResult(message, result.Acknowledged
                    ? OperationMessageKind.Information
                    : OperationMessageKind.Warning);
                return;
            }

            var bonds = await _ble.ReadBondedDevicesAsync(deviceId);
            BondedDevices.Clear();
            foreach (var bond in bonds) BondedDevices.Add(bond);
            OnPropertyChanged(nameof(BondedDevicesHeader));
            OnPropertyChanged(nameof(ShowNoBondedDevices));
            SetDeviceSettingsMessage(result.Acknowledged
                    ? "Parowanie usunięto. Lista została odświeżona."
                    : "Nie można potwierdzić usunięcia parowania.",
                result.Acknowledged ? OperationMessageKind.Success : OperationMessageKind.Warning);
        }
        catch (Exception ex)
        {
            BondDeleteConfirming = true;
            SetDeviceSettingsMessage("Nie udało się usunąć parowania: " + ex.Message,
                OperationMessageKind.Error);
        }
        finally
        {
            BondDeleteRunning = false;
            if (BondDeleteConfirming) OnPropertyChanged(nameof(CanDeleteBondedDevice));
        }
    }

    private bool HasUnsavedDeviceSettingsDraft() =>
        _deviceSettingsSnapshot is not null &&
        (UsbVidText != DeviceManagementProtocol.FormatUsbId(_deviceSettingsSnapshot.UsbVid) ||
         UsbPidText != DeviceManagementProtocol.FormatUsbId(_deviceSettingsSnapshot.UsbPid) ||
         BootloaderLocked != _deviceSettingsSnapshot.BootloaderLocked ||
         PairingLocked != _deviceSettingsSnapshot.PairingLocked ||
         (_deviceSettingsSnapshot.CdcDiagnosticsEnabled is bool enabled && CdcDiagnosticsEnabled != enabled));

    private void CloseAfterCurrentBondRemoval()
    {
        ++_deviceSettingsRequestVersion;
        DeviceSettingsOpen = false;
        BondDeleteConfirming = false;
        _bondedDeviceToDelete = null;
        _unconfirmedDeviceSettingsDraft = false;
        _settingsDeviceId = null;
        _deviceSettingsSnapshot = null;
        RefreshDeviceManager();
        RefreshDeviceSettingsState();
    }

    [RelayCommand]
    private void CloseDeviceManager()
    {
        DeviceManagerOpen = false;
        EditingDeviceName = ConfirmingDeviceDelete = false;
        _deviceToDeleteId = null;
    }

    [RelayCommand]
    private async Task ScanForHidDevicesAsync()
    {
        if (_ble is null || !CanScanForDevices) return;
        DeviceScanRunning = true;
        DeviceSearchCompleted = false;
        SetResult("Wyszukiwanie urządzeń…", OperationMessageKind.Information);
        var scanResultVersion = _resultVersion;
        try
        {
            await _ble.ScanForDevicesAsync();
            RefreshDeviceManager();
            DeviceSearchCompleted = true;
            if (_resultVersion == scanResultVersion)
                SetResult("Wyszukiwanie zakończone.", OperationMessageKind.Information);
        }
        catch (Exception ex)
        {
            if (_resultVersion == scanResultVersion)
                SetResult("Nie udało się wyszukać dongli: " + ex.Message);
        }
        finally { DeviceScanRunning = false; }
    }

    public async Task AddHidDeviceAsync(HidDeviceCandidate candidate)
    {
        if (_ble is null || _pairingBluetoothAddress is not null) return;
        SetPairingDevice(candidate.BluetoothAddress);
        try
        {
            SetResult("Parowanie…", OperationMessageKind.Information);
            await _ble.AddDeviceAsync(candidate.BluetoothAddress);
            SetResult("Urządzenie dodane pomyślnie", OperationMessageKind.Success);
        }
        catch (OperationCanceledException)
        {
            SetResult("Parowanie przerwano. Wróć do menedżera urządzeń i spróbuj ponownie.", OperationMessageKind.Warning);
        }
        catch (Exception ex) { SetResult("Nie udało się dodać dongla: " + ex.Message); }
        finally
        {
            SetPairingDevice(null);
            RefreshDeviceManager();
        }
    }

    private void SetPairingDevice(string? address)
    {
        _pairingBluetoothAddress = address;
        foreach (var row in DiscoveredHidDevices)
        {
            row.CanPair = address is null;
            row.IsPairing = string.Equals(row.Candidate.BluetoothAddress, address, StringComparison.OrdinalIgnoreCase);
        }
        OnPropertyChanged(nameof(CanScanForDevices));
        OnPropertyChanged(nameof(CanChangeSelectionMode));
        OnPropertyChanged(nameof(ShowNoDiscoveredHidDevices));
    }

    public void BeginRenameHidDevice(HidDeviceStatus device)
    {
        if (_ble is null) return;
        EditingDeviceName = true;
        DeviceNameEdit = device.Name;
        _deviceToDeleteId = device.DeviceId;
    }

    [RelayCommand]
    private void SaveHidDeviceName()
    {
        if (_ble is null || _deviceToDeleteId is null) return;
        var name = DeviceNameEdit.Trim();
        if (name.Length is < 1 or > 40)
        {
            SetResult("Nazwa urządzenia musi zawierać od 1 do 40 znaków.", OperationMessageKind.Warning);
            return;
        }
        try
        {
            _ble.RenameDevice(_deviceToDeleteId, name);
            EditingDeviceName = false;
            _deviceToDeleteId = null;
            RefreshDeviceManager();
        }
        catch (Exception ex) { SetResult("Nie udało się zmienić nazwy dongla: " + ex.Message); }
    }

    [RelayCommand]
    private void CancelHidDeviceName()
    {
        EditingDeviceName = false;
        _deviceToDeleteId = null;
    }

    public async Task SelectHidDeviceAsync(HidDeviceStatus device)
    {
        if (_ble is null || !device.CanSelect || _aiShellDeviceId is not null || _aiShellClosing) return;
        try
        {
            await _ble.SelectDeviceAsync(device.DeviceId);
            RefreshDeviceManager();
        }
        catch (Exception ex) { SetResult("Nie udało się wybrać dongla: " + ex.Message); }
    }

    public void PrepareHidDeviceDelete(HidDeviceStatus device)
    {
        _deviceToDeleteId = device.DeviceId;
        DeviceDeleteConfirmationText = $"Usunąć „{device.Name}” ({device.DeviceId}) z zapamiętanych urządzeń?";
        ConfirmingDeviceDelete = true;
    }

    [RelayCommand]
    private void CancelHidDeviceDelete()
    {
        ConfirmingDeviceDelete = false;
        _deviceToDeleteId = null;
    }

    [RelayCommand]
    private void ConfirmHidDeviceDelete()
    {
        if (_ble is null || _deviceToDeleteId is null) return;
        try
        {
            _ble.RemoveDevice(_deviceToDeleteId);
            ConfirmingDeviceDelete = false;
            _deviceToDeleteId = null;
            RefreshDeviceManager();
            SetResult("Urządzenie usunięto z aplikacji. Jeśli pozostaje sparowane z Androidem, usuń je w ustawieniach Bluetooth.",
                OperationMessageKind.Information);
        }
        catch (Exception ex) { SetResult("Nie udało się usunąć dongla: " + ex.Message); }
    }

    [RelayCommand]
    private void OpenBluetoothSettings()
    {
        try { _ble?.OpenBluetoothSettings(); }
        catch (Exception ex) { SetResult("Nie udało się otworzyć ustawień Bluetooth: " + ex.Message); }
    }

    private void RefreshDeviceManager()
    {
        if (_ble is null) return;
        // Keep the row (and its buttons) alive during scan/RSSI updates.
        var devices = _ble.Devices;
        var deviceIds = devices.Select(device => device.DeviceId).ToHashSet(StringComparer.OrdinalIgnoreCase);
        for (var index = HidDevices.Count - 1; index >= 0; index--)
            if (!deviceIds.Contains(HidDevices[index].Status.DeviceId)) HidDevices.RemoveAt(index);

        var rows = HidDevices.ToDictionary(row => row.Status.DeviceId, StringComparer.OrdinalIgnoreCase);
        foreach (var device in devices)
        {
            if (rows.TryGetValue(device.DeviceId, out var row)) row.Status = device;
            else HidDevices.Add(new HidDeviceRowViewModel(device));
        }
        // A live advertisement or RSSI update must not replace a button under the user's finger.
        var candidates = _ble.DiscoveredDevices.ToDictionary(candidate => candidate.BluetoothAddress,
            StringComparer.OrdinalIgnoreCase);
        for (var index = DiscoveredHidDevices.Count - 1; index >= 0; index--)
        {
            var row = DiscoveredHidDevices[index];
            var address = row.Candidate.BluetoothAddress;
            if (candidates.Remove(address, out var updated)) row.Candidate = updated;
            else if (!row.IsPairing) DiscoveredHidDevices.RemoveAt(index);
        }
        foreach (var candidate in candidates.Values)
            DiscoveredHidDevices.Add(new HidDeviceCandidateRowViewModel(candidate)
            {
                CanPair = _pairingBluetoothAddress is null
            });
        OnPropertyChanged(nameof(HasNoDiscoveredHidDevices));
        OnPropertyChanged(nameof(ShowNoDiscoveredHidDevices));
        AutomaticSelection = _ble.AutomaticSelection;
        UpdateDeviceSummary();
    }

    private void UpdateDeviceSummary()
    {
        if (_ble is null) return;
        var activeDeviceId = _ble.ActiveDeviceId;
        ActiveDeviceName = !_ble.IsReady || string.IsNullOrEmpty(activeDeviceId)
            ? "Brak aktywnego dongla" : _ble.ActiveDeviceName;
        ActiveRssiText = _ble.ActiveRssi is int rssi ? $"RSSI: {rssi} dBm" : "RSSI: —";
        ActiveSignalStrength = _ble.ActiveRssi is int signal ? Math.Clamp(signal + 100, 0, 70) * 100 / 70 : 0;
        DeviceRangeText = $"W zasięgu: {_ble.InRangeDeviceCount} / {_ble.Devices.Count}";
        SelectionModeText = AutomaticSelection ? "Tryb: automatyczny" : "Tryb: ręczny";
        if (_ble.IsReady && !string.IsNullOrEmpty(activeDeviceId) &&
            !string.Equals(activeDeviceId, _lastActiveDeviceId, StringComparison.OrdinalIgnoreCase))
        {
            _lastActiveDeviceId = activeDeviceId;
            if (!DeviceManagerOpen && _pairingBluetoothAddress is null)
                SetResult($"Aktywny dongiel HID: {ActiveDeviceName}.", OperationMessageKind.Information);
        }
        OnPropertyChanged(nameof(DeviceManagerModeText));
        OnPropertyChanged(nameof(CanType));
        OnPropertyChanged(nameof(CanSendText));
        foreach (var entry in Entries)
        {
            entry.RefreshCanType();
            foreach (var scheme in entry.Schemes) scheme.Refresh();
        }
        foreach (var action in QuickActions) action.RefreshButtonState();
    }

    private void InvalidateTypingConfirmation()
    {
        Confirming = false;
        _selected = null;
        _confirmedDeviceId = null;
        SetResult("Połączenie lub wybór dongla uległ zmianie. Potwierdzenie wysłania unieważniono.",
            OperationMessageKind.Warning);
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
            SetResult("Wpis usunięty.", OperationMessageKind.Success);
        }
        catch (Exception ex) { SetResult("Nie udało się usunąć wpisu: " + ex.Message); }
        finally { Busy = false; }
    }

    public byte[] GetExport()
    {
        using var buffer = new MemoryStream();
        _vault.Export(buffer);
        return buffer.ToArray();
    }

    public void SetResult(string message, OperationMessageKind kind = OperationMessageKind.Error)
    {
        var version = ++_resultVersion;
        ResultKind = kind;
        Result = message;
        if (kind == OperationMessageKind.Success && message.Length > 0)
            _ = ClearSuccessResultAsync(version);
    }

    private async Task ClearSuccessResultAsync(long version)
    {
        await Task.Delay(TimeSpan.FromSeconds(3));
        if (_resultVersion == version) SetResult("");
    }

    private void SetTypingResult(string message)
    {
        // The existing BLE API returns display text, not a structured operation result.
        var kind = message switch
        {
            "Pisanie zakończone." or "Szybka akcja zakończona." => OperationMessageKind.Success,
            "Szybka akcja anulowana." => OperationMessageKind.Warning,
            _ => OperationMessageKind.Error
        };
        SetResult(message, kind);
    }
    public void SetScreenWidth(double width)
    {
        _screenWidth = width;
        OnPropertyChanged(nameof(QuickActionButtonSize));
        foreach (var action in QuickActions) action.RefreshButtonState();
    }

    public void OpenQuickActionMenu(QuickActionViewModel action)
    {
        if (Busy || !Unlocked) return;
        _contextQuickAction = action.Action;
        QuickActionMenuVisible = true;
    }

    public async Task RunQuickActionAsync(QuickActionViewModel action)
    {
        if (!Unlocked) { SetResult("Odblokuj sejf, aby wykonać szybką akcję.", OperationMessageKind.Warning); return; }
        if (Busy) { SetResult("Trwa inna operacja. Szybka akcja nie została uruchomiona.", OperationMessageKind.Warning); return; }
        if (!Connected || _ble is null || !_ble.IsReady)
        { SetResult("Połącz dongiel, aby wykonać szybką akcję.", OperationMessageKind.Warning); return; }
        var targetDeviceId = _ble.ActiveDeviceId;
        if (string.IsNullOrEmpty(targetDeviceId))
        { SetResult("Brak uwierzytelnionego aktywnego dongla.", OperationMessageKind.Warning); return; }
        Busy = true;
        QuickActionExecuting = true;
        SetResult("Wykonywanie szybkiej akcji...", OperationMessageKind.Information);
        try
        {
            QuickActionRules.Validate(action.Action);
            var error = _ble.QuickActionCompatibilityError(action.Action.Steps);
            if (error is not null) { SetResult(error); return; }
            SetTypingResult(await _ble.TypeQuickActionForDeviceAsync(action.Action.Steps, targetDeviceId));
        }
        catch (Exception ex) { SetResult("Nie udało się wykonać szybkiej akcji: " + ex.Message); }
        finally { QuickActionExecuting = false; Busy = false; }
    }

    public async Task CancelQuickActionAsync()
    {
        if (!Busy || _ble is null) return;
        try { await _ble.CancelTypingAsync(); }
        catch (Exception ex) { SetResult("Nie udało się anulować akcji: " + ex.Message); }
    }

    public void BeginAddQuickAction()
    {
        if (!Unlocked || Busy || !CanAddQuickAction) return;
        SetResult("");
        _editingQuickAction = null;
        QuickActionLabel = "";
        QuickActionSteps.Clear();
        EditingQuickAction = true;
        QuickActionMenuVisible = false;
        OnPropertyChanged(nameof(CanAddQuickActionStep));
    }

    public void BeginEditQuickAction()
    {
        if (_contextQuickAction is null || Busy) return;
        SetResult("");
        _editingQuickAction = _contextQuickAction;
        QuickActionLabel = _contextQuickAction.Label;
        QuickActionSteps.Clear();
        foreach (var step in _contextQuickAction.Steps)
            QuickActionSteps.Add(FromStep(step));
        EditingQuickAction = true;
        QuickActionMenuVisible = false;
        OnPropertyChanged(nameof(CanAddQuickActionStep));
    }

    [RelayCommand]
    public void CancelQuickActionEdit()
    {
        EditingQuickAction = false;
        QuickActionSteps.Clear();
        QuickActionLabel = "";
        _editingQuickAction = null;
        OnPropertyChanged(nameof(CanAddQuickActionStep));
    }

    [RelayCommand]
    public void AddQuickActionStep()
    {
        if (!EditingQuickAction || !CanAddQuickActionStep) return;
        var step = new QuickActionStepViewModel(this);
        QuickActionSteps.Add(step);
        UpdateQuickActionStepNumbers();
    }

    public void RemoveQuickActionStep(QuickActionStepViewModel step)
    {
        QuickActionSteps.Remove(step);
        UpdateQuickActionStepNumbers();
    }

    public void MoveQuickActionStep(QuickActionStepViewModel source, QuickActionStepViewModel target)
    {
        var from = QuickActionSteps.IndexOf(source);
        var to = QuickActionSteps.IndexOf(target);
        if (from < 0 || to < 0 || from == to) return;
        QuickActionSteps.Move(from, to);
        UpdateQuickActionStepNumbers();
    }

    [RelayCommand]
    public async Task SaveQuickActionAsync()
    {
        if (Busy || !Unlocked) return;
        try
        {
            var steps = QuickActionSteps.Select(s => s.ToStep()).ToArray();
            var action = new QuickAction(_editingQuickAction?.Id ?? Guid.NewGuid(), QuickActionLabel.Trim(),
                _editingQuickAction?.Order ?? QuickActions.Count, steps);
            QuickActionRules.Validate(action);
            var actions = QuickActions.Select(a => a.Action).ToList();
            if (_editingQuickAction is null)
                actions.Add(action);
            else
            {
                var index = actions.FindIndex(a => a.Id == _editingQuickAction.Id);
                if (index < 0) throw new InvalidOperationException("Nie znaleziono szybkiej akcji do edycji.");
                actions[index] = action;
            }
            actions = actions.OrderBy(a => a.Order).Select((a, index) => a with { Order = index }).ToList();
            Busy = true;
            await Task.Run(() => _vault.SaveQuickActions(actions));
            EditingQuickAction = false;
            QuickActionSteps.Clear();
            QuickActionLabel = "";
            _editingQuickAction = null;
            RefreshQuickActions();
            SetResult("Szybka akcja zapisana.", OperationMessageKind.Success);
        }
        catch (Exception ex) { SetResult("Nie udało się zapisać szybkiej akcji: " + ex.Message); }
        finally { Busy = false; OnPropertyChanged(nameof(CanAddQuickActionStep)); }
    }

    public void PrepareQuickActionDelete()
    {
        if (_contextQuickAction is null || Busy) return;
        QuickActionConfirmationText = $"Usunąć szybką akcję „{_contextQuickAction.Label}”?";
        QuickActionDeleting = true;
        QuickActionMenuVisible = false;
    }

    public async Task ConfirmQuickActionDeleteAsync()
    {
        var selected = _contextQuickAction;
        QuickActionDeleting = false;
        if (selected is null || Busy || !Unlocked) return;
        Busy = true;
        try
        {
            var actions = QuickActions.Select(a => a.Action).Where(a => a.Id != selected.Id)
                .OrderBy(a => a.Order).Select((a, index) => a with { Order = index }).ToArray();
            await Task.Run(() => _vault.SaveQuickActions(actions));
            RefreshQuickActions();
            SetResult("Szybka akcja usunięta.", OperationMessageKind.Success);
        }
        catch (Exception ex) { SetResult("Nie udało się usunąć szybkiej akcji: " + ex.Message); }
        finally { Busy = false; _contextQuickAction = null; }
    }

    public void CancelQuickActionDialogs()
    {
        QuickActionMenuVisible = QuickActionDeleting = false;
        _contextQuickAction = null;
    }

    public void PrepareRestore(byte[] data, string fileName)
    {
        if (!Unlocked || Busy || data.Length == 0) return;
        SetResult("");
        ClearRestoreData();
        _restoreData = data;
        RestoreFileName = fileName;
        RestoreMasterPassword = "";
        RestoreConfirming = true;
    }

    public void CancelRestore()
    {
        RestoreConfirming = false;
        RestoreMasterPassword = "";
        ClearRestoreData();
    }

    public async Task ConfirmRestoreAsync()
    {
        if (Busy || _restoreData is null || string.IsNullOrEmpty(RestoreMasterPassword)) return;
        Busy = true;
        var password = RestoreMasterPassword;
        try
        {
            using var source = new MemoryStream(_restoreData, false);
            await Task.Run(() => _vault.RestoreBackup(source, password));
            RestoreConfirming = false;
            RestoreMasterPassword = "";
            ClearRestoreData();
            try
            {
                Refresh();
                SetResult("Backup przywrócono. Aktualna baza została wcześniej zachowana w kopii bezpieczeństwa.", OperationMessageKind.Success);
            }
            catch (Exception ex)
            {
                SetResult("Backup przywrócono, ale nie udało się odświeżyć widoku: " + ex.Message, OperationMessageKind.Warning);
            }
        }
        catch (Exception ex) { SetResult("Nie udało się przywrócić backupu; bieżąca baza pozostała bez zmian: " + ex.Message); }
        finally
        {
            RestoreMasterPassword = "";
            Busy = false;
            OnPropertyChanged(nameof(CanRestore));
        }
    }

    private void ClearForm()
    {
        NewTitle = NewUsername = NewPassword = "";
        ShowPassword = false;
        GeneratorSettingsOpen = false;
        Editing = false;
        _editingEntry = null;
        FormGeneratorSettings = null;
        _generatorSettingsConfirmed = false;
        _generatedReplacement = false;
        _initialSchemeIds = Array.Empty<Guid>();
    }

    private PasswordGeneratorSettings CreateGeneratorSettings() => new()
    {
        IncludeLowercase = GeneratorIncludeLowercase,
        IncludeUppercase = GeneratorIncludeUppercase,
        IncludeDigits = GeneratorIncludeDigits,
        IncludeSpecial = GeneratorIncludeSpecial,
        CustomCharacters = GeneratorCustomCharacters,
        Length = (int)Math.Round(GeneratorLength)
    };

    private void RefreshGeneratorSettingsState()
    {
        OnPropertyChanged(nameof(GeneratorSettingsError));
        OnPropertyChanged(nameof(CanGenerateConfiguredPassword));
    }

    private bool Refresh()
    {
        var all = _vault.Entries();
        var filtered = all.Where(e => e.Title.Contains(Search, StringComparison.CurrentCultureIgnoreCase)
            || e.Username.Contains(Search, StringComparison.CurrentCultureIgnoreCase));
        RefreshInputSchemes();
        Entries.Clear();
        foreach (var entry in filtered) Entries.Add(new EntryViewModel(this, entry));
        CountText = $"{Entries.Count} / {all.Count}";
        RefreshQuickActions();
        RefreshSavedContents();
        return all.Any(entry => entry.GeneratorSettingsInvalid);
    }

    private void ShowInvalidGeneratorSettingsWarning()
    {
        const string warning = "Nie udało się odczytać ustawień generatora dla części wpisów. Zastosowano ustawienia domyślne.";
        SetResult(string.IsNullOrEmpty(Result) ? warning : Result + " " + warning, OperationMessageKind.Warning);
    }

    private void RefreshInputSchemes()
    {
        InputSchemes.Clear();
        foreach (var scheme in _vault.InputSchemes())
            InputSchemes.Add(scheme);
    }

    private void PrepareSchemeSelections(IReadOnlyList<Guid>? ids)
    {
        InputSchemeSelections.Clear();
        var selectedIds = (ids ?? _vault.DefaultEntrySchemeIds()).ToArray();
        _initialSchemeIds = selectedIds;
        foreach (var scheme in InputSchemes)
            InputSchemeSelections.Add(new InputSchemeSelectionViewModel(this, scheme,
                selectedIds.Contains(scheme.Id)));
        OnPropertyChanged(nameof(SchemeSelectionCountText));
    }
    public string SchemeSelectionCountText =>
        $"{InputSchemeSelections.Count(selection => selection.Selected)} / {InputSchemeRules.MaximumSchemesPerEntry}";
    public void NotifySchemeSelectionCountChanged() => OnPropertyChanged(nameof(SchemeSelectionCountText));

    private void RefreshSavedContents()
    {
        var contents = _vault.SavedTextContents();
        SavedContents.Clear();
        foreach (var content in contents) SavedContents.Add(content);
        OnPropertyChanged(nameof(HasSavedContents));
        OnPropertyChanged(nameof(SavedContentsEmpty));
    }

    private async Task PersistSavedTextContentAsync(string name, string content, bool overwrite)
    {
        Busy = true;
        try
        {
            await Task.Run(() => _vault.SaveTextContent(name, content, overwrite));
            RefreshSavedContents();
            SavedContentName = "";
            SavedContentMessage = "Treść zapisana.";
        }
        catch (Exception ex) { SavedContentMessage = "Nie udało się zapisać treści: " + ex.Message; }
        finally { Busy = false; }
    }

    private void RefreshQuickActions()
    {
        QuickActions.Clear();
        foreach (var action in _vault.QuickActions().OrderBy(a => a.Order))
            QuickActions.Add(new QuickActionViewModel(this, action));
        OnPropertyChanged(nameof(CanAddQuickAction));
        OnPropertyChanged(nameof(QuickActionCount));
    }

    private QuickActionStepViewModel FromStep(QuickActionStep step)
    {
        var result = new QuickActionStepViewModel(this)
        {
            Key = step.Key,
            StepType = step.Type switch
            {
                QuickActionStepType.Key => "KEY",
                QuickActionStepType.Shortcut => "SHORTCUT",
                QuickActionStepType.Delay => "DELAY",
                _ => "TEXT"
            },
            DelayMs = step.DelayMs == 0 ? 1000 : Math.Clamp(step.DelayMs, 100, 5000),
            Text = step.Text
        };
        if (step.Modifiers is not null)
        {
            result.Ctrl = step.Modifiers.Contains("CTRL");
            result.Alt = step.Modifiers.Contains("ALT");
            result.Shift = step.Modifiers.Contains("SHIFT");
            result.Win = step.Modifiers.Contains("WIN");
        }
        return result;
    }

    private void UpdateQuickActionStepNumbers()
    {
        for (var index = 0; index < QuickActionSteps.Count; index++)
            QuickActionSteps[index].Index = index;
        OnPropertyChanged(nameof(CanAddQuickActionStep));
        OnPropertyChanged(nameof(CanSaveQuickAction));
    }

    private void ClearRestoreData()
    {
        if (_restoreData is not null) Array.Clear(_restoreData);
        _restoreData = null;
        RestoreFileName = "";
    }
}

public enum TypingMode { LoginAndPassword, Password, PreviousPassword }

public sealed class InputSchemeSelectionViewModel : ObservableObject
{
    private readonly MainViewModel _owner;
    public InputScheme Scheme { get; }
    private bool _selected;
    public bool Selected
    {
        get => _selected;
        set
        {
            var selectedCount = _owner.InputSchemeSelections.Count(item => item.Selected);
            if (value && selectedCount >= InputSchemeRules.MaximumSchemesPerEntry)
                return;
            if (SetProperty(ref _selected, value))
                _owner.NotifySchemeSelectionCountChanged();
        }
    }
    public string Description => InputSchemeRules.Describe(Scheme.Operations);
    public InputSchemeSelectionViewModel(MainViewModel owner, InputScheme scheme, bool selected)
    {
        _owner = owner;
        Scheme = scheme;
        _selected = selected;
    }
}

public sealed partial class InputSchemeButtonViewModel : ObservableObject
{
    private readonly MainViewModel _owner;
    private readonly VaultEntry _entry;
    public InputScheme Scheme { get; }
    public bool CanExecute => _owner.CanType && !Scheme.Operations.Any(operation =>
        operation.Type == InputSchemeOperationType.OldPassword && !_entry.HasPreviousPassword);
    public double ButtonSize => _owner.InputSchemeButtonSize;
    public double IconSize => Math.Round(ButtonSize * 0.48, 1);
    public InputSchemeButtonViewModel(MainViewModel owner, VaultEntry entry, InputScheme scheme)
    {
        _owner = owner;
        _entry = entry;
        Scheme = scheme;
    }
    public void Refresh()
    {
        OnPropertyChanged(nameof(CanExecute));
    }
    [RelayCommand]
    private void Execute() => _owner.PrepareScheme(_entry, Scheme);
}

public partial class EntryViewModel : ObservableObject
{
    private readonly MainViewModel _owner;
    private VaultEntry _entry;
    internal VaultEntry Entry => _entry;
    public bool CanReorderSchemes => _owner.Unlocked && !_owner.Busy && !_owner.Adding &&
        !_owner.Confirming && !_owner.Deleting && Schemes.Count > 1;
    public Task ReorderSchemesAsync(int from, int to) => _owner.ReorderEntrySchemesAsync(this, from, to);
    internal void SetSchemeOrder(VaultEntry entry, int from, int to)
    {
        _entry = entry;
        Schemes.Move(from, to);
    }
    internal void RestoreSchemeOrder(VaultEntry entry)
    {
        _entry = entry;
        RefreshSchemes();
    }
    public string Title => _entry.Title;
    public string Username => _entry.Username;
    public string Initial => Title.Length == 0 ? "?" : Title[..1].ToUpperInvariant();
    public IBrush MarkerForeground { get; }
    public IBrush MarkerBackground { get; }
    public bool CanType => _owner.CanType;
    public bool HasPreviousPassword => _entry.HasPreviousPassword;
    public bool HasNoPreviousPassword => !HasPreviousPassword;
    [ObservableProperty] public partial bool Expanded { get; set; }
    public ObservableCollection<InputSchemeButtonViewModel> Schemes { get; } = new();

    public EntryViewModel(MainViewModel owner, VaultEntry entry)
    {
        _owner = owner;
        _entry = entry;
        var colors = EntryColorPalette.ForEntry(entry.Title, entry.Username);
        MarkerForeground = colors.Foreground;
        MarkerBackground = colors.Background;
        RefreshSchemes();
    }
    private void RefreshSchemes()
    {
        Schemes.Clear();
        if (_entry.InputSchemeIds is null) return;
        foreach (var scheme in InputSchemeRules.Resolve(_entry.InputSchemeIds, _owner.InputSchemes))
            Schemes.Add(new InputSchemeButtonViewModel(_owner, _entry, scheme));
    }
    public void RefreshCanType() => OnPropertyChanged(nameof(CanType));

    [RelayCommand] private void Toggle() => Expanded = !Expanded;
    [RelayCommand] private void TypeBoth() => _owner.PrepareTyping(_entry, TypingMode.LoginAndPassword);
    [RelayCommand] private void TypePassword() => _owner.PrepareTyping(_entry, TypingMode.Password);
    [RelayCommand] private void TypePreviousPassword() => _owner.PrepareTyping(_entry, TypingMode.PreviousPassword);
    [RelayCommand] private void Edit() => _owner.BeginEdit(_entry);
    [RelayCommand] private void Delete() => _owner.PrepareDelete(_entry);
    [RelayCommand] private void OpenAction() => _owner.OpenSchemeAction(_entry);
}
