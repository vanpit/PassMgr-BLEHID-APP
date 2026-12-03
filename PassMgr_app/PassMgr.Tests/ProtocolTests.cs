using System.Text.Json;
using PassMgr.Ble;

namespace PassMgr.Tests;

public class ProtocolTests
{
    [Fact]
    public void PasswordOnlyContainsNoUsernameOrKeys()
    {
        using var json = JsonDocument.Parse(Protocol.TypeCommand(7, "nieużywany ż", "pass!", 517, true));
        var root = json.RootElement;
        Assert.False(root.TryGetProperty("username", out _));
        Assert.Equal("pass!", root.GetProperty("password").GetString());
        var sequence = root.GetProperty("sequence");
        Assert.Equal(1, sequence.GetArrayLength());
        Assert.Equal("password", sequence[0].GetProperty("field").GetString());
        Assert.Throws<ArgumentException>(() => Protocol.TypeCommand(7, "", new string('a', 257), 517, true));
    }

    [Fact]
    public void SerializesExactSequenceAndEscapedValues()
    {
        var bytes = Protocol.TypeCommand(42, "a\"b", "p\\q", 517);
        using var json = JsonDocument.Parse(bytes);
        var root = json.RootElement;
        Assert.Equal(1, root.GetProperty("v").GetInt32());
        Assert.Equal(42u, root.GetProperty("id").GetUInt32());
        Assert.Equal("type", root.GetProperty("op").GetString());
        Assert.Equal("a\"b", root.GetProperty("username").GetString());
        Assert.Equal("p\\q", root.GetProperty("password").GetString());
        var sequence = root.GetProperty("sequence");
        Assert.Equal(4, sequence.GetArrayLength());
        Assert.Equal("username", sequence[0].GetProperty("field").GetString());
        Assert.Equal("TAB", sequence[1].GetProperty("key").GetString());
        Assert.Equal("password", sequence[2].GetProperty("field").GetString());
        Assert.Equal("ENTER", sequence[3].GetProperty("key").GetString());
    }

    [Theory]
    [InlineData("ż", "ok")]
    [InlineData("ok", "line\nbreak")]
    [InlineData("ok", "\u007f")]
    public void RejectsUnsupportedCharacters(string username, string password) =>
        Assert.Throws<ArgumentException>(() => Protocol.TypeCommand(1, username, password, 517));

    [Fact]
    public void EnforcesFieldAndWireLimits()
    {
        Assert.Throws<ArgumentException>(() => Protocol.TypeCommand(1, new string('a', 97), "", 517));
        Assert.Throws<ArgumentException>(() => Protocol.TypeCommand(1, "", new string('a', 257), 517));
        var valid = Protocol.TypeCommand(1, "alice", "secret", 517);
        Assert.Equal(valid.Length, Protocol.TypeCommand(1, "alice", "secret", valid.Length + 3).Length);
        Assert.Throws<ArgumentException>(() => Protocol.TypeCommand(1, "alice", "secret", valid.Length + 2));
        var emptyLength = Protocol.TypeCommand(1, "", "", 517).Length;
        var passwordLength = 480 - emptyLength - 96;
        Assert.InRange(passwordLength, 0, 255);
        Assert.Equal(480, Protocol.TypeCommand(1, new string('u', 96), new string('p', passwordLength), 517).Length);
        Assert.Throws<ArgumentException>(() => Protocol.TypeCommand(1, new string('u', 96), new string('p', passwordLength + 1), 517));
        Assert.Throws<ArgumentException>(() => Protocol.TypeCommand(1, new string('"', 96), new string('"', 256), 517));
        Assert.Throws<ArgumentOutOfRangeException>(() => Protocol.TypeCommand(0, "a", "b", 517));
    }
}
