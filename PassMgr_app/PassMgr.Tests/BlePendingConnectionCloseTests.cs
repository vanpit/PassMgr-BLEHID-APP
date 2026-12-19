using PassMgr.Ble;

namespace PassMgr.Tests;

public class BlePendingConnectionCloseTests
{
    [Fact]
    public void LateConnectionIsDisconnectedBeforeClientCloses()
    {
        var actions = new List<string>();
        var pending = new BlePendingConnectionClose(() => actions.Add("disconnect"), () => actions.Add("close"));

        pending.Start();
        pending.OnConnected();
        Assert.Equal(new[] { "disconnect", "disconnect" }, actions);
        pending.OnDisconnected();
        pending.OnTimeout();
        pending.OnConnected();
        Assert.Equal(new[] { "disconnect", "disconnect", "close" }, actions);
    }

    [Fact]
    public void CanceledConnectionWithoutCallbackIsClosedOnTimeout()
    {
        var actions = new List<string>();
        var pending = new BlePendingConnectionClose(() => actions.Add("disconnect"), () => actions.Add("close"));

        pending.Start();
        pending.OnTimeout();
        pending.OnDisconnected();
        Assert.Equal(new[] { "disconnect", "close" }, actions);
    }

    [Fact]
    public void DisconnectCallbackClosesWithoutWaitingForTimeout()
    {
        var actions = new List<string>();
        var pending = new BlePendingConnectionClose(() => actions.Add("disconnect"), () => actions.Add("close"));

        pending.Start();
        pending.OnDisconnected();
        pending.OnTimeout();
        Assert.Equal(new[] { "disconnect", "close" }, actions);
    }
}
