using System;
using Android.Content;

namespace PassMgr.Android;

internal sealed class AutoPasteSettings : PassMgr.IAutoPasteSettings
{
    private const string PreferencesName = "passmgr_app";
    private const string SettingName = "auto_paste_on_drawer_open";
    private const string AppendEnterSettingName = "append_enter_on_send";
    private const string TextDelaySettingName = "text_delay_ms";
    private const string LmStudioServerAddressSettingName = "lmstudio_server_address";
    private readonly ISharedPreferences _preferences;

    public AutoPasteSettings(Context context)
    {
        _preferences = context.GetSharedPreferences(PreferencesName, FileCreationMode.Private)
            ?? throw new InvalidOperationException("Ustawienia aplikacji są niedostępne.");
    }

    public bool AutoPasteOnDrawerOpen => _preferences.GetBoolean(SettingName, true);
    public bool AppendEnterOnSend => _preferences.GetBoolean(AppendEnterSettingName, false);
    public int TextDelay
    {
        get
        {
            var value = _preferences.GetInt(TextDelaySettingName, 10);
            return value is >= 5 and <= 50 && value % 5 == 0 ? value : 10;
        }
    }

    public string LmStudioServerAddress =>
        _preferences.GetString(LmStudioServerAddressSettingName, "") ?? "";

    public void SetLmStudioServerAddress(string address)
    {
        var editor = _preferences.Edit()
            ?? throw new InvalidOperationException("Nie można zapisać adresu LM Studio.");
        editor.PutString(LmStudioServerAddressSettingName, address.Trim());
        if (!editor.Commit())
            throw new InvalidOperationException("Nie można zapisać adresu LM Studio.");
    }

    public void SetAutoPasteOnDrawerOpen(bool enabled)
    {
        var editor = _preferences.Edit()
            ?? throw new InvalidOperationException("Nie można zapisać ustawienia automatycznego wklejania.");
        editor.PutBoolean(SettingName, enabled);
        if (!editor.Commit())
            throw new InvalidOperationException("Nie można zapisać ustawienia automatycznego wklejania.");
    }

    public void SetAppendEnterOnSend(bool enabled)
    {
        var editor = _preferences.Edit()
            ?? throw new InvalidOperationException("Nie można zapisać ustawienia automatycznego ENTER.");
        editor.PutBoolean(AppendEnterSettingName, enabled);
        if (!editor.Commit())
            throw new InvalidOperationException("Nie można zapisać ustawienia automatycznego ENTER.");
    }

    public void SetTextDelay(int milliseconds)
    {
        var editor = _preferences.Edit()
            ?? throw new InvalidOperationException("Nie można zapisać opóźnienia wysyłania tekstu.");
        editor.PutInt(TextDelaySettingName, milliseconds);
        if (!editor.Commit())
            throw new InvalidOperationException("Nie można zapisać opóźnienia wysyłania tekstu.");
    }
}
