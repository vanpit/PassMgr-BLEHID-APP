using System;
using System.Linq;
using Android;
using Android.App;
using Android.Content.PM;
using Android.OS;
using Android.Views;
using Avalonia.Android;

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
    private const int PermissionRequest = 100;

    protected override void OnCreate(Bundle? savedInstanceState)
    {
        _ble = new BleService(this);
        _biometric = new BiometricUnlock(this);
        App.BleService = _ble;
        App.BiometricUnlock = _biometric;
        base.OnCreate(savedInstanceState);
        Window?.SetSoftInputMode(SoftInput.AdjustResize);
    }

    protected override void OnResume()
    {
        base.OnResume();
        _resumed = true;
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
        if (grantResults.Length > 0 && grantResults.All(x => x == Permission.Granted))
            _ble?.Start();
        else
            _ble?.SetStatus("Brak uprawnień Bluetooth. Włącz je w ustawieniach aplikacji.");
        if (_resumed) _biometric?.SetReady(true);
    }

    protected override void OnPause()
    {
        _resumed = false;
        _biometric?.SetReady(false);
        _ble?.Stop();
        base.OnPause();
    }

    public override void OnBackPressed()
    {
        if (App.CloseTextDrawer?.Invoke() == true) return;
        base.OnBackPressed();
    }

    protected override void OnDestroy()
    {
        _ble?.Stop();
        _biometric?.Cancel();
        if (App.BleService == _ble) App.BleService = null;
        if (App.BiometricUnlock == _biometric) App.BiometricUnlock = null;
        base.OnDestroy();
    }
}
