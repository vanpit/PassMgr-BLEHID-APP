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
    private const string HideAiShellTechnicalMessagesSettingName = "hide_ai_shell_technical_messages";
    private const string AutoApproveAiShellCommandsSettingName = "auto_approve_ai_shell_commands";
    private const string ClearAiShellConsoleSettingName = "clear_ai_shell_console";
    private const string KeepAiShellScreenOnSettingName = "keep_ai_shell_screen_on";
    private const string AiShellResultTimeoutSettingName = "ai_shell_result_timeout_seconds";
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
            return value is >= 0 and <= 50 && value % 5 == 0 ? value : 10;
        }
    }

    public string LmStudioServerAddress =>
        _preferences.GetString(LmStudioServerAddressSettingName, "") ?? "";
    public bool HideAiShellTechnicalMessages =>
        _preferences.GetBoolean(HideAiShellTechnicalMessagesSettingName, true);
    public bool AutoApproveAiShellCommands =>
        _preferences.GetBoolean(AutoApproveAiShellCommandsSettingName, true);
    public bool ClearAiShellConsole =>
        _preferences.GetBoolean(ClearAiShellConsoleSettingName, true);
    public bool KeepAiShellScreenOn =>
        _preferences.GetBoolean(KeepAiShellScreenOnSettingName, true);
    public int AiShellResultTimeoutSeconds
    {
        get
        {
            var value = _preferences.GetInt(AiShellResultTimeoutSettingName, 120);
            return value is >= 30 and <= 600 && value % 30 == 0 ? value : 120;
        }
    }

    public void SetAiShellResultTimeoutSeconds(int seconds)
    {
        if (seconds is < 30 or > 600 || seconds % 30 != 0)
            throw new ArgumentOutOfRangeException(nameof(seconds));
        var editor = _preferences.Edit()
            ?? throw new InvalidOperationException("Nie można zapisać czasu oczekiwania na wynik.");
        editor.PutInt(AiShellResultTimeoutSettingName, seconds);
        if (!editor.Commit())
            throw new InvalidOperationException("Nie można zapisać czasu oczekiwania na wynik.");
    }

    public void SetLmStudioServerAddress(string address)
    {
        var editor = _preferences.Edit()
            ?? throw new InvalidOperationException("Nie można zapisać adresu LM Studio.");
        editor.PutString(LmStudioServerAddressSettingName, address.Trim());
        if (!editor.Commit())
            throw new InvalidOperationException("Nie można zapisać adresu LM Studio.");
    }

    public void SetHideAiShellTechnicalMessages(bool enabled)
    {
        var editor = _preferences.Edit()
            ?? throw new InvalidOperationException("Nie można zapisać ustawienia komunikatów TECHNICAL.");
        editor.PutBoolean(HideAiShellTechnicalMessagesSettingName, enabled);
        if (!editor.Commit())
            throw new InvalidOperationException("Nie można zapisać ustawienia komunikatów TECHNICAL.");
    }

    public void SetAutoApproveAiShellCommands(bool enabled)
    {
        const string error = "Nie można zapisać ustawienia automatycznego zatwierdzania poleceń.";
        using var editor = _preferences.Edit() ?? throw new InvalidOperationException(error);
        editor.PutBoolean(AutoApproveAiShellCommandsSettingName, enabled);
        if (!editor.Commit())
            throw new InvalidOperationException(error);
    }

    public void SetClearAiShellConsole(bool enabled)
    {
        var editor = _preferences.Edit()
            ?? throw new InvalidOperationException("Nie można zapisać ustawienia czyszczenia konsoli.");
        editor.PutBoolean(ClearAiShellConsoleSettingName, enabled);
        if (!editor.Commit())
            throw new InvalidOperationException("Nie można zapisać ustawienia czyszczenia konsoli.");
    }

    public void SetKeepAiShellScreenOn(bool enabled)
    {
        const string error = "Nie można zapisać ustawienia pozostawiania włączonego ekranu.";
        using var editor = _preferences.Edit() ?? throw new InvalidOperationException(error);
        editor.PutBoolean(KeepAiShellScreenOnSettingName, enabled);
        if (!editor.Commit())
            throw new InvalidOperationException(error);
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
