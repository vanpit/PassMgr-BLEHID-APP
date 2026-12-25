using System;
using System.ComponentModel;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Android;
using Android.App;
using Android.Content;
using Android.Content.PM;
using Android.OS;
using Android.Views;
using AndroidX.Core.View;
using Avalonia.Android;
using Avalonia.Controls;
using PassMgr.Ble;
using PassMgr.ViewModels;
using PassMgr.Views;

namespace PassMgr.Android;

[Activity(Label = "PassMgr", Theme = "@style/MyTheme.NoActionBar", Icon = "@drawable/app_icon",
    MainLauncher = true, WindowSoftInputMode = SoftInput.AdjustResize,
    LaunchMode = LaunchMode.SingleTask, Exported = true,
    ConfigurationChanges = ConfigChanges.Orientation | ConfigChanges.ScreenSize | ConfigChanges.UiMode)]
[IntentFilter(new[] { Intent.ActionSend }, Categories = new[] { Intent.CategoryDefault },
    DataMimeTypes = new[] { "text/plain", "text/html" })]
public class MainActivity : AvaloniaMainActivity
{
    private BleService? _ble;
    private BiometricUnlock? _biometric;
    private ScreenCaptureProtection? _screenCaptureProtection;
    private MainViewModel? _viewModel;
    private bool _permissionRequestPending;
    private bool _permissionRequestAttempted;
    private bool _resumed;
    private bool _destroyed;
    private BleResumeCoordinator? _bleCoordinator;
    private readonly BackgroundBleTimeout _backgroundTimeout = new();
    private CancellationTokenSource? _disconnectTimer;
    private ScreenOffReceiver? _screenOffReceiver;
    private MainView? _mainView;
    private TopLevel? _mainTopLevel;
    private bool _rainSystemBarsApplied;
    private bool _originalLightStatusBar;
    private bool _originalLightNavigationBar;
    private bool _originalStatusBarContrast;
    private bool _originalNavigationBarContrast;
    private Avalonia.Media.Color? _originalSystemBarColor;
    private global::Android.Graphics.Color _originalStatusBarColor;
    private global::Android.Graphics.Color _originalNavigationBarColor;
    private global::Android.Graphics.Color _originalNavigationBarDividerColor;
    private const int PermissionRequest = 100;

    protected override void OnCreate(Bundle? savedInstanceState)
    {
        App.DelayDiagnosticLog = message => global::Android.Util.Log.Info("PASSMGR_DELAY", message);
        ReceiveShare(Intent, savedInstanceState is null);
        _screenCaptureProtection = App.ScreenCaptureProtection as ScreenCaptureProtection
            ?? new ScreenCaptureProtection(ApplicationContext ?? throw new InvalidOperationException("Kontekst aplikacji jest niedostępny."));
        _screenCaptureProtection.AttachWindow(Window ?? throw new InvalidOperationException("Okno aplikacji jest niedostępne."));
        App.ScreenCaptureProtection = _screenCaptureProtection;
        App.AutoPasteSettings = new AutoPasteSettings(
            ApplicationContext ?? throw new InvalidOperationException("Kontekst aplikacji jest niedostępny."));
        _ble = new BleService(this);
        _bleCoordinator = new BleResumeCoordinator(
            reason => _ble?.Start(reason), reason => _ble?.Stop(reason));
        _biometric = new BiometricUnlock(this);
        App.BleService = _ble;
        App.BiometricUnlock = _biometric;
        App.ReceivedDataStore = new ReceivedDataStore(this);
        App.LmStudioApiKeyStore = new LmStudioApiKeyStore(
            ApplicationContext ?? throw new InvalidOperationException("Kontekst aplikacji jest niedostępny."));
        App.ShareReceivedText = text =>
        {
            var intent = new Intent(Intent.ActionSend);
            intent.PutExtra(Intent.ExtraText, text);
            intent.SetType("text/plain");
            StartActivity(Intent.CreateChooser(intent, "Udostępnij"));
            return true;
        };
        App.ClipboardTextFallback = ReadClipboardText;
        App.ClipboardTextIsOwn = text => AndroidClipboard.IsOwnText(this, text);
        App.ClipboardRegisterOwnText = text => AndroidClipboard.RegisterOwnText(this, text);
        App.BleVaultStateChanged = OnVaultStateChanged;
        App.PinnedSchemeDragHaptic = SchemeDragHaptic;
        App.ActivityMainViewModelCreated = ObserveMainViewModel;
        base.OnCreate(savedInstanceState);
        BackRequested += (_, args) =>
        {
            if (!App.IsVaultUnlocked && App.PendingShares.HasPending)
                App.PendingShares.Clear();
            args.Handled = App.TryHandleBack?.Invoke() == true;
        };
        _screenOffReceiver = new ScreenOffReceiver(this);
        var filter = new IntentFilter(Intent.ActionScreenOff);
        filter.AddAction(Intent.ActionUserPresent);
        if (OperatingSystem.IsAndroidVersionAtLeast(33))
            RegisterReceiver(_screenOffReceiver, filter, ReceiverFlags.NotExported);
        else
            RegisterReceiver(_screenOffReceiver, filter);
        Window?.SetSoftInputMode(SoftInput.AdjustResize);
        if (Content is MainView view)
        {
            _mainView = view;
            _mainTopLevel = TopLevel.GetTopLevel(view);
            view.MatrixRainEnabledChanged += OnMatrixRainEnabledChanged;
            UpdateRainSystemBars();
        }
    }

    private void OnMatrixRainEnabledChanged(object? sender, EventArgs e) => UpdateRainSystemBars();

    private void UpdateRainSystemBars()
    {
        if (Window is not { } window || window.DecorView is not { } decor || _mainView is not { } view)
            return;

        var enabled = view.IsMatrixRainEnabled;
        if (!enabled && !_rainSystemBarsApplied) return;

        if (WindowCompat.GetInsetsController(window, decor) is not { } controller) return;

        // Android 15+ already lays out edge-to-edge. The contrast APIs still control
        // system scrims, including the background of three-button navigation.
#pragma warning disable CA1422
        if (!_rainSystemBarsApplied)
        {
            _originalSystemBarColor = _mainTopLevel?.InsetsManager?.SystemBarColor;
            _originalLightStatusBar = controller.AppearanceLightStatusBars;
            _originalLightNavigationBar = controller.AppearanceLightNavigationBars;
            if (OperatingSystem.IsAndroidVersionAtLeast(29))
            {
                _originalStatusBarContrast = window.StatusBarContrastEnforced;
                _originalNavigationBarContrast = window.NavigationBarContrastEnforced;
            }
            if (!OperatingSystem.IsAndroidVersionAtLeast(35))
                _originalStatusBarColor = new global::Android.Graphics.Color(window.StatusBarColor);
            if (!OperatingSystem.IsAndroidVersionAtLeast(36))
                _originalNavigationBarColor = new global::Android.Graphics.Color(window.NavigationBarColor);
            if (OperatingSystem.IsAndroidVersionAtLeast(28) && !OperatingSystem.IsAndroidVersionAtLeast(35))
                _originalNavigationBarDividerColor = new global::Android.Graphics.Color(window.NavigationBarDividerColor);
        }

        var changed = enabled != _rainSystemBarsApplied;
        _rainSystemBarsApplied = enabled;
        var transparent = global::Android.Graphics.Color.Transparent;
        // Avalonia reapplies its system-bar state when the surface becomes visible.
        if (changed && OperatingSystem.IsAndroidVersionAtLeast(35) &&
            _mainTopLevel?.InsetsManager is { } systemInsets)
            systemInsets.SystemBarColor = enabled ? Avalonia.Media.Colors.Transparent : _originalSystemBarColor;

        if (!OperatingSystem.IsAndroidVersionAtLeast(35))
        {
            // Let Avalonia keep the safe-area and input-pane coordinates in sync.
            if (changed && _mainTopLevel?.InsetsManager is { } insets)
                insets.DisplayEdgeToEdgePreference = enabled;

            if (enabled)
            {
                window.ClearFlags(WindowManagerFlags.TranslucentStatus | WindowManagerFlags.TranslucentNavigation);
                window.AddFlags(WindowManagerFlags.DrawsSystemBarBackgrounds);
            }
            if (enabled && OperatingSystem.IsAndroidVersionAtLeast(30) && window.Attributes is { } attributes &&
                attributes.LayoutInDisplayCutoutMode != LayoutInDisplayCutoutMode.Always)
            {
                attributes.LayoutInDisplayCutoutMode = LayoutInDisplayCutoutMode.Always;
                window.Attributes = attributes;
            }
            window.SetStatusBarColor(enabled ? transparent : _originalStatusBarColor);
            if (OperatingSystem.IsAndroidVersionAtLeast(28))
                window.NavigationBarDividerColor = enabled ? transparent : _originalNavigationBarDividerColor;
            if (changed) decor.RequestApplyInsets();
        }

        controller.AppearanceLightStatusBars = !enabled && _originalLightStatusBar;
        controller.AppearanceLightNavigationBars = !enabled && _originalLightNavigationBar;
        if (OperatingSystem.IsAndroidVersionAtLeast(29))
        {
            window.StatusBarContrastEnforced = !enabled && _originalStatusBarContrast;
            window.NavigationBarContrastEnforced = !enabled && _originalNavigationBarContrast;
        }
        if (!OperatingSystem.IsAndroidVersionAtLeast(36))
            window.SetNavigationBarColor(enabled ? transparent : _originalNavigationBarColor);
#pragma warning restore CA1422
    }

    protected override void OnNewIntent(Intent? intent)
    {
        base.OnNewIntent(intent);
        ReceiveShare(intent);
    }

    private static void ReceiveShare(Intent? intent, bool deliver = true)
    {
        var text = deliver ? SharedTextNormalizer.Read(intent) : null;
        if (intent?.Action == Intent.ActionSend)
        {
            intent.ReplaceExtras((Bundle?)null);
            intent.ClipData = null;
            intent.SetData(null);
            intent.SetAction(null);
        }
        if (text is not null) App.PendingShares.Enqueue(text);
    }

    protected override void OnResume()
    {
        base.OnResume();
        UpdateRainSystemBars();
        _screenCaptureProtection?.Apply();
        _resumed = true;
        ApplyAiShellScreenSetting();
        var expired = _backgroundTimeout.IsExpired(SystemClock.ElapsedRealtime());
        CancelDisconnectTimer();
        if (expired) _ble?.Stop("resume: background deadline expired");
        ReconcileBle("activity resumed");
        App.PendingShares.SetReady(true);
    }

    public override void OnWindowFocusChanged(bool hasFocus)
    {
        base.OnWindowFocusChanged(hasFocus);
        if (hasFocus)
        {
            UpdateRainSystemBars();
            ReconcileBle("window focus gained");
        }
    }

    private void ReconcileBle(string reason)
    {
        if (_destroyed || _bleCoordinator is null) return;
        var permissions = OperatingSystem.IsAndroidVersionAtLeast(31)
            ? new[] { Manifest.Permission.BluetoothScan, Manifest.Permission.BluetoothConnect }
            : new[] { Manifest.Permission.AccessFineLocation };
        var missing = permissions.Where(p => CheckSelfPermission(p) != Permission.Granted).ToArray();
        var locked = IsDeviceLocked();
        var result = _bleCoordinator.Reconcile(_resumed, locked, App.IsVaultUnlocked,
            missing.Length == 0, reason);
        if (result != BleResumeResult.Started)
            global::Android.Util.Log.Info("PassMgr.BLE", $"Resume skipped; reason={reason}; condition={result}.");
        if (!_resumed || locked)
        {
            _biometric?.SetReady(false);
            return;
        }
        if (missing.Length != 0)
        {
            _ble?.SetStatus("Wymagana jest zgoda na dostęp do Bluetooth. W razie odmowy zmień uprawnienia w ustawieniach aplikacji.");
            if (!_permissionRequestPending && !_permissionRequestAttempted)
            {
                _permissionRequestPending = true;
                _permissionRequestAttempted = true;
                RequestPermissions(missing, PermissionRequest);
            }
            if (!_permissionRequestPending) _biometric?.SetReady(true);
            return;
        }
        _biometric?.SetReady(true);
    }

    public override void OnRequestPermissionsResult(int requestCode, string[] permissions, Permission[] grantResults)
    {
        base.OnRequestPermissionsResult(requestCode, permissions, grantResults);
        if (requestCode != PermissionRequest) return;
        _permissionRequestPending = false;
        ReconcileBle("permissions result");
        if ((grantResults.Length == 0 || grantResults.Any(x => x != Permission.Granted)) && _resumed)
            _ble?.SetStatus("Brak uprawnień Bluetooth. Włącz je w ustawieniach aplikacji.");
    }

    protected override void OnPause()
    {
        App.PendingShares.SetReady(false);
        App.CancelPinnedSchemeDrag();
        _resumed = false;
        ApplyAiShellScreenSetting();
        _biometric?.SetReady(false);
        App.StopTextTransfer?.Invoke();
        if (IsDeviceLocked()) DisconnectImmediately("pause: device locked");
        else if (_ble?.HasPinnedDevice != true)
        {
            _ble?.Suspend("activity paused");
            StartDisconnectTimer();
        }
        base.OnPause();
    }

    private void ObserveMainViewModel(MainViewModel viewModel)
    {
        if (_viewModel is not null) _viewModel.PropertyChanged -= OnMainViewModelPropertyChanged;
        _viewModel = viewModel;
        _viewModel.PropertyChanged += OnMainViewModelPropertyChanged;
        ApplyAiShellScreenSetting();
    }

    private void OnMainViewModelPropertyChanged(object? sender, PropertyChangedEventArgs args)
    {
        if (args.PropertyName == nameof(MainViewModel.ShouldKeepAiShellScreenOn))
            RunOnUiThread(ApplyAiShellScreenSetting);
    }

    private void ApplyAiShellScreenSetting()
    {
        if (_destroyed) return;
        if (_resumed && _viewModel?.ShouldKeepAiShellScreenOn == true)
            Window?.AddFlags(WindowManagerFlags.KeepScreenOn);
        else
            Window?.ClearFlags(WindowManagerFlags.KeepScreenOn);
    }

    private bool IsDeviceLocked() =>
        ((KeyguardManager?)GetSystemService(KeyguardService))?.IsKeyguardLocked == true ||
        ((PowerManager?)GetSystemService(PowerService))?.IsInteractive == false;

    private void StartDisconnectTimer()
    {
        CancelDisconnectTimer();
        _backgroundTimeout.Start(SystemClock.ElapsedRealtime());
        var timer = _disconnectTimer = new CancellationTokenSource();
        _ = DisconnectAfterDelayAsync(timer);
    }

    private async Task DisconnectAfterDelayAsync(CancellationTokenSource timer)
    {
        try
        {
            await Task.Delay(TimeSpan.FromMilliseconds(BackgroundBleTimeout.TimeoutMilliseconds), timer.Token);
            RunOnUiThread(() =>
            {
                if (!ReferenceEquals(_disconnectTimer, timer) || _resumed) return;
                if (_backgroundTimeout.IsExpired(SystemClock.ElapsedRealtime()))
                    DisconnectImmediately("background deadline expired");
            });
        }
        catch (System.OperationCanceledException) when (timer.IsCancellationRequested) { }
    }

    private void CancelDisconnectTimer()
    {
        var timer = _disconnectTimer;
        _disconnectTimer = null;
        _backgroundTimeout.Cancel();
        if (timer is not null)
        {
            timer.Cancel();
            timer.Dispose();
        }
    }

    private void DisconnectImmediately(string reason)
    {
        CancelDisconnectTimer();
        if (_ble?.HasPinnedDevice == true) App.CloseAiShell?.Invoke();
        _ble?.Stop(reason);
    }

    private void OnVaultStateChanged(bool _) => RunOnUiThread(() =>
    {
        if (_destroyed) return;
        if (!App.IsVaultUnlocked) DisconnectImmediately("vault locked");
        else ReconcileBle("vault unlocked");
    });

    private sealed class ScreenOffReceiver(MainActivity activity) : BroadcastReceiver
    {
        public override void OnReceive(Context? context, Intent? intent)
        {
            if (intent?.Action == Intent.ActionScreenOff)
            {
                if (!activity._resumed || activity.IsDeviceLocked()) activity.DisconnectImmediately("screen off");
                else activity.ReconcileBle("stale screen-off broadcast");
            }
            else if (intent?.Action == Intent.ActionUserPresent)
                activity.ReconcileBle("device unlocked");
        }
    }

    protected override void OnDestroy()
    {
        _destroyed = true;
        if (_mainView is not null) _mainView.MatrixRainEnabledChanged -= OnMatrixRainEnabledChanged;
        if (App.ActivityMainViewModelCreated == ObserveMainViewModel) App.ActivityMainViewModelCreated = null;
        if (_viewModel is not null) _viewModel.PropertyChanged -= OnMainViewModelPropertyChanged;
        _viewModel = null;
        Window?.ClearFlags(WindowManagerFlags.KeepScreenOn);
        _screenCaptureProtection?.DetachWindow(Window);
        App.CancelPinnedSchemeDrag();
        if (App.PinnedSchemeDragHaptic == SchemeDragHaptic) App.PinnedSchemeDragHaptic = null;
        DisconnectImmediately("activity destroyed");
        if (_screenOffReceiver is not null) UnregisterReceiver(_screenOffReceiver);
        _biometric?.Cancel();
        if (App.BleVaultStateChanged == OnVaultStateChanged) App.BleVaultStateChanged = null;
        if (App.BleService == _ble) App.BleService = null;
        if (App.BiometricUnlock == _biometric) App.BiometricUnlock = null;
        if (App.ClipboardTextFallback == ReadClipboardText) App.ClipboardTextFallback = null;
        base.OnDestroy();
    }

    private string? ReadClipboardText() => AndroidClipboard.ReadText(this);

    private void SchemeDragHaptic() =>
        Window?.DecorView?.PerformHapticFeedback(FeedbackConstants.LongPress);
}
