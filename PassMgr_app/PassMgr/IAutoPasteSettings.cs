namespace PassMgr;

public interface IAutoPasteSettings
{
    bool AutoPasteOnDrawerOpen { get; }
    void SetAutoPasteOnDrawerOpen(bool enabled);
    bool AppendEnterOnSend { get; }
    void SetAppendEnterOnSend(bool enabled);
    int TextDelay { get; }
    void SetTextDelay(int milliseconds);
    string LmStudioServerAddress { get; }
    void SetLmStudioServerAddress(string address);
    bool HideAiShellTechnicalMessages { get; }
    void SetHideAiShellTechnicalMessages(bool enabled);
    bool AutoApproveAiShellCommands { get; }
    void SetAutoApproveAiShellCommands(bool enabled);
    bool ClearAiShellConsole { get; }
    void SetClearAiShellConsole(bool enabled);
    bool KeepAiShellScreenOn { get; }
    void SetKeepAiShellScreenOn(bool enabled);
    int AiShellResultTimeoutSeconds { get; }
    void SetAiShellResultTimeoutSeconds(int seconds);
}
