namespace PassMgr;

public interface IScreenCaptureProtection
{
    bool IsEnabled { get; }
    void SetEnabled(bool enabled);
}
