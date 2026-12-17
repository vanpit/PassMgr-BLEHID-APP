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

    [Fact]
    public void SerializesProtocol12ActionOrderAndIndependentText()
    {
        var steps = new[]
        {
            new QuickActionStep(QuickActionStepType.Shortcut, "ESC", new[] { "CTRL", "SHIFT" }),
            new QuickActionStep(QuickActionStepType.Delay, DelayMs: 500),
            new QuickActionStep(QuickActionStepType.Text, Text: "one two"),
            new QuickActionStep(QuickActionStepType.Text, Text: "three!"),
            new QuickActionStep(QuickActionStepType.Key, "ENTER")
        };
        using var json = JsonDocument.Parse(Protocol.QuickActionCommand(42, steps));
        var root = json.RootElement;
        var sequence = root.GetProperty("sequence");
        Assert.Equal(5, sequence.GetArrayLength());
        Assert.Equal(new[] { "CTRL", "SHIFT" },
            sequence[0].GetProperty("shortcut").GetProperty("modifiers").EnumerateArray()
                .Select(x => x.GetString()).ToArray());
        Assert.Equal(500, sequence[1].GetProperty("delay").GetInt32());
        Assert.Equal("one two", sequence[2].GetProperty("text").GetString());
        Assert.Equal("three!", sequence[3].GetProperty("text").GetString());
        Assert.Equal("ENTER", sequence[4].GetProperty("key").GetString());
        Assert.False(root.TryGetProperty("customtext", out _));
    }

    [Fact]
    public void Protocol11UsesSingleCustomTextAndRejects12OnlySteps()
    {
        var command = Protocol.QuickActionCommand(8, new[]
        {
            new QuickActionStep(QuickActionStepType.Text, Text: "hello"),
            new QuickActionStep(QuickActionStepType.Delay, DelayMs: 1)
        }, protocolExtensionMinor: 1);
        using var json = JsonDocument.Parse(command);
        Assert.Equal("hello", json.RootElement.GetProperty("customtext").GetString());
        Assert.Equal("customtext", json.RootElement.GetProperty("sequence")[0].GetProperty("field").GetString());
        Assert.Throws<ArgumentException>(() => Protocol.QuickActionCommand(8, new[]
        {
            new QuickActionStep(QuickActionStepType.Text, Text: "one"),
            new QuickActionStep(QuickActionStepType.Text, Text: "two")
        }, protocolExtensionMinor: 1));
        Assert.Throws<ArgumentException>(() => Protocol.QuickActionCommand(8, new[]
        {
            new QuickActionStep(QuickActionStepType.Shortcut, "ESC", new[] { "CTRL" })
        }, protocolExtensionMinor: 1));
    }

    [Fact]
    public void EnforcesActionCountTextBytesAndEscapedChunkWriteSize()
    {
        Assert.Throws<ArgumentException>(() => Protocol.QuickActionCommand(1,
            Enumerable.Repeat(new QuickActionStep(QuickActionStepType.Key, "A"), 33).ToArray()));
        Assert.Throws<ArgumentException>(() => Protocol.QuickActionCommand(1,
            Enumerable.Range(0, 32).Select(_ => new QuickActionStep(QuickActionStepType.Text, Text: new string('x', 256))).ToArray()));
        Assert.Throws<ArgumentException>(() => Protocol.QuickActionCommand(1,
            new[] { new QuickActionStep(QuickActionStepType.Text, Text: new string('x', 257)) }));

        const string serialized = "{\"v\":1,\"id\":1,\"op\":\"type\",\"text\":\"\\\\\\\\\\\\\\\"\"}";
        var offset = 0;
        while (offset < serialized.Length)
        {
            var count = Protocol.MaximumChunkLength(42, offset, serialized, 100);
            Assert.InRange(Protocol.TransferEnvelope(42, "typeChunk", offset: offset,
                data: serialized.Substring(offset, count)).Length, 1, 100);
            offset += count;
        }
        Assert.Equal(serialized.Length, offset);
    }
}
