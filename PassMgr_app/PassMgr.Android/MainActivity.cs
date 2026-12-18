using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Android;
using Android.App;
using Android.Content;
using Android.Content.PM;
using Android.OS;
using Android.Views;
using Avalonia.Android;
using PassMgr.Ble;

namespace PassMgr.Android;

[Activity(Label = "PassMgr", Theme = "@style/MyTheme.NoActionBar", Icon = "@drawable/app_icon",
    MainLauncher = true, WindowSoftInputMode = SoftInput.AdjustResize,
    ConfigurationChanges = ConfigChanges.Orientation | ConfigChanges.ScreenSize | ConfigChanges.UiMode)]
public class MainActivity : AvaloniaMainActivity
{
    private BleService? _ble;
    private BiometricUnlock? _biometric;
    private bool _permissionRequestPending;
    private bool _permissionRequestAttempted;
    private bool _resumed;
    private readonly BackgroundBleTimeout _backgroundTimeout = new();
    private CancellationTokenSource? _disconnectTimer;
    private ScreenOffReceiver? _screenOffReceiver;
    private const int PermissionRequest = 100;

    protected override void OnCreate(Bundle? savedInstanceState)
    {
        _ble = new BleService(this);
        _biometric = new BiometricUnlock(this);
        App.BleService = _ble;
        App.BiometricUnlock = _biometric;
        App.DisconnectBleForVaultLock = DisconnectImmediately;
        App.PinnedSchemeDragHaptic = SchemeDragHaptic;
        base.OnCreate(savedInstanceState);
        BackRequested += (_, args) =>
        {
            if (App.CloseTextDrawer?.Invoke() == true) args.Handled = true;
        };
        _screenOffReceiver = new ScreenOffReceiver(this);
        var filter = new IntentFilter(Intent.ActionScreenOff);
        if (OperatingSystem.IsAndroidVersionAtLeast(33))
            RegisterReceiver(_screenOffReceiver, filter, ReceiverFlags.NotExported);
        else
            RegisterReceiver(_screenOffReceiver, filter);
        Window?.SetSoftInputMode(SoftInput.AdjustResize);
    }

    protected override void OnResume()
    {
        base.OnResume();
        _resumed = true;
        var expired = _backgroundTimeout.IsExpired(SystemClock.ElapsedRealtime());
        CancelDisconnectTimer();
        if (expired || IsDeviceLocked()) _ble?.Stop();
        if (IsDeviceLocked()) return;
        StartWithPermissions();
    }

    private void StartWithPermissions()
    {
        var permissions = OperatingSystem.IsAndroidVersionAtLeast(31)
            ? new[] { Manifest.Permission.BluetoothScan, Manifest.Permission.BluetoothConnect }
            : new[] { Manifest.Permission.AccessFineLocation };
        var missing = permissions.Where(p => CheckSelfPermission(p) != Permission.Granted).ToArray();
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
        _ble?.Start();
        _biometric?.SetReady(true);
    }

    public override void OnRequestPermissionsResult(int requestCode, string[] permissions, Permission[] grantResults)
    {
        base.OnRequestPermissionsResult(requestCode, permissions, grantResults);
        if (requestCode != PermissionRequest) return;
        _permissionRequestPending = false;
        if (grantResults.Length > 0 && grantResults.All(x => x == Permission.Granted) && _resumed && !IsDeviceLocked())
            _ble?.Start();
        else if (grantResults.Length == 0 || grantResults.Any(x => x != Permission.Granted))
            _ble?.SetStatus("Brak uprawnień Bluetooth. Włącz je w ustawieniach aplikacji.");
        if (_resumed) _biometric?.SetReady(true);
    }

    protected override void OnPause()
    {
        App.CancelPinnedSchemeDrag();
        _resumed = false;
        _biometric?.SetReady(false);
        App.StopTextTransfer?.Invoke();
        _ble?.Suspend();
        if (IsDeviceLocked()) DisconnectImmediately();
        else StartDisconnectTimer();
        base.OnPause();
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
                if (_backgroundTimeout.IsExpired(SystemClock.ElapsedRealtime())) DisconnectImmediately();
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

    private void DisconnectImmediately()
    {
        CancelDisconnectTimer();
        _ble?.Stop();
    }

    private sealed class ScreenOffReceiver(MainActivity activity) : BroadcastReceiver
    {
        public override void OnReceive(Context? context, Intent? intent)
        {
            if (intent?.Action == Intent.ActionScreenOff) activity.DisconnectImmediately();
        }
    }

    protected override void OnDestroy()
    {
        App.CancelPinnedSchemeDrag();
        if (App.PinnedSchemeDragHaptic == SchemeDragHaptic) App.PinnedSchemeDragHaptic = null;
        DisconnectImmediately();
        if (_screenOffReceiver is not null) UnregisterReceiver(_screenOffReceiver);
        _biometric?.Cancel();
        if (App.DisconnectBleForVaultLock == DisconnectImmediately) App.DisconnectBleForVaultLock = null;
        if (App.BleService == _ble) App.BleService = null;
        if (App.BiometricUnlock == _biometric) App.BiometricUnlock = null;
        base.OnDestroy();
    }

    private void SchemeDragHaptic() =>
        Window?.DecorView?.PerformHapticFeedback(FeedbackConstants.LongPress);
}
