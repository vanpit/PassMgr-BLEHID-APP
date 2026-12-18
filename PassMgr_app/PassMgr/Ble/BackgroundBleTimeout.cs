namespace PassMgr.Ble;

public sealed class BackgroundBleTimeout
{
    public const long TimeoutMilliseconds = 120_000;
    private long? _startedAt;

    public void Start(long elapsedRealtimeMilliseconds) => _startedAt = elapsedRealtimeMilliseconds;
    public void Cancel() => _startedAt = null;
    public bool IsExpired(long elapsedRealtimeMilliseconds) =>
        _startedAt is long startedAt && elapsedRealtimeMilliseconds - startedAt >= TimeoutMilliseconds;
}
