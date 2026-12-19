namespace PassMgr;

public interface IAutoPasteSettings
{
    bool AutoPasteOnDrawerOpen { get; }
    void SetAutoPasteOnDrawerOpen(bool enabled);
}
