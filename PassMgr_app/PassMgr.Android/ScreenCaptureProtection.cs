using System;
using Android.Content;
using Android.Views;

namespace PassMgr.Android;

internal sealed class ScreenCaptureProtection : IScreenCaptureProtection
{
    private readonly ISharedPreferences _preferences;
    private Window? _window;

    public ScreenCaptureProtection(Context context)
    {
        _preferences = context.GetSharedPreferences("passmgr_app", FileCreationMode.Private)
            ?? throw new InvalidOperationException("Ustawienia aplikacji są niedostępne.");
    }

    public bool IsEnabled => _preferences.GetBoolean("block_screen_capture", true);

    public void SetEnabled(bool enabled)
    {
        var editor = _preferences.Edit() ?? throw new InvalidOperationException("Nie można zapisać ustawień aplikacji.");
        editor.PutBoolean("block_screen_capture", enabled);
        if (!editor.Commit()) throw new InvalidOperationException("Nie można zapisać ustawień aplikacji.");
        Apply();
    }

    public void AttachWindow(Window window)
    {
        _window = window;
        Apply();
    }

    public void DetachWindow(Window? window)
    {
        if (ReferenceEquals(_window, window)) _window = null;
    }

    public void Apply()
    {
        if (IsEnabled) _window?.AddFlags(WindowManagerFlags.Secure);
        else _window?.ClearFlags(WindowManagerFlags.Secure);
    }
}
