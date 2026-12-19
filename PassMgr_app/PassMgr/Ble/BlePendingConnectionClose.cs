using System;

namespace PassMgr.Ble;

public sealed class BlePendingConnectionClose(Action disconnect, Action close)
{
    private bool _closed;

    public void Start() => disconnect();

    public void OnConnected()
    {
        if (!_closed) disconnect();
    }

    public void OnDisconnected() => Close();

    public void OnTimeout() => Close();

    private void Close()
    {
        if (_closed) return;
        _closed = true;
        close();
    }
}
