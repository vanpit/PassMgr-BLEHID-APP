using System.Text;
using PassMgr.Ble;

namespace PassMgr.Tests;

public class ReceiveBufferTests
{
    [Fact]
    public void AppendsUnicodeAndSeparatesMessages()
    {
        var buffer = new ReceiveBuffer();
        Assert.True(buffer.TryAppend("Zażółć"));
        Assert.True(buffer.TryAppend("世界"));
        Assert.Equal("Zażółć\n\n世界", buffer.Text);
        Assert.Equal(Encoding.UTF8.GetByteCount(buffer.Text), buffer.ByteLength);
    }

    [Fact]
    public void PreservesExistingBufferWhenLimitIsExceeded()
    {
        var buffer = new ReceiveBuffer();
        Assert.True(buffer.TryAppend(new string('a', ReceiveBuffer.MaximumBufferBytes)));
        Assert.False(buffer.TryAppend("b"));
        Assert.True(buffer.Overflow);
        Assert.Equal(ReceiveBuffer.MaximumBufferBytes, buffer.ByteLength);
    }

    [Fact]
    public void Crc32MatchesIsoHdlcVector()
    {
        var bytes = Encoding.ASCII.GetBytes("123456789");
        Assert.Equal(0xcbf43926u, ReceiveBuffer.Crc32(bytes));
    }

    [Fact]
    public void ClearResetsTextAndOverflow()
    {
        var buffer = new ReceiveBuffer("old");
        Assert.True(buffer.Overflow == false);
        buffer.Clear();
        Assert.Empty(buffer.Text);
        Assert.False(buffer.Overflow);
    }
}
