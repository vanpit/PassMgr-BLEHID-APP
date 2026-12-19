using System;
using Android.Content;

namespace PassMgr.Android;

internal sealed class AutoPasteSettings : PassMgr.IAutoPasteSettings
{
    private const string PreferencesName = "passmgr_app";
    private const string SettingName = "auto_paste_on_drawer_open";
    private readonly ISharedPreferences _preferences;

    public AutoPasteSettings(Context context)
    {
        _preferences = context.GetSharedPreferences(PreferencesName, FileCreationMode.Private)
            ?? throw new InvalidOperationException("Ustawienia aplikacji są niedostępne.");
    }

    public bool AutoPasteOnDrawerOpen => _preferences.GetBoolean(SettingName, true);

    public void SetAutoPasteOnDrawerOpen(bool enabled)
    {
        var editor = _preferences.Edit()
            ?? throw new InvalidOperationException("Nie można zapisać ustawienia automatycznego wklejania.");
        editor.PutBoolean(SettingName, enabled);
        if (!editor.Commit())
            throw new InvalidOperationException("Nie można zapisać ustawienia automatycznego wklejania.");
    }
}
