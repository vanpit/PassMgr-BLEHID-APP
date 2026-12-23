using System.Text.Json;
using PassMgr.Ble;

namespace PassMgr.Tests;

public class ProtocolTests
{
    [Theory]
    [InlineData("""{"v":1,"id":1,"ok":true,"code":"keyIntervalCapabilities","minKeyIntervalMs":5,"defaultKeyIntervalMs":50,"maxKeyIntervalMs":500}""", 5)]
    [InlineData("""{"v":1,"id":1,"ok":false,"code":"unsupported_operation"}""", 10)]
    [InlineData(null, 10)]
    public async Task ReadsIntervalCapabilitiesOnceAndFallsBackForLegacy(string? json, int minimum)
    {
        var calls = 0;
        var result = await Protocol.ReadKeyIntervalCapabilitiesAsync(operation =>
        {
            Assert.Equal("keyIntervalCapabilities", operation);
            calls++;
            return Task.FromResult<string?>(json);
        });
        Assert.Equal(1, calls);
        Assert.Equal(new KeyIntervalCapabilities(minimum, 50, 500), result);
    }

    [Theory]
    [InlineData("true", true)]
    [InlineData("false", false)]
    [InlineData("\"true\"", false)]
    public async Task MaxRequiresAnExplicitBooleanCapability(string advertised, bool expected)
    {
        var result = await Protocol.ReadKeyIntervalCapabilitiesAsync(_ => Task.FromResult<string?>(
            $$"""{"ok":true,"code":"keyIntervalCapabilities","minKeyIntervalMs":5,"defaultKeyIntervalMs":50,"maxKeyIntervalMs":500,"supportsMaxSpeed":{{advertised}}}"""));
        Assert.Equal(expected, result.Supports(0));
        Assert.False(result.Supports(1));
        Assert.True(result.Supports(5));
    }

    [Theory]
    [InlineData("""{"ok":true,"code":"keyIntervalCapabilities","minKeyIntervalMs":"5","defaultKeyIntervalMs":50,"maxKeyIntervalMs":500}""")]
    [InlineData("""{"ok":true,"code":"keyIntervalCapabilities","minKeyIntervalMs":55,"defaultKeyIntervalMs":50,"maxKeyIntervalMs":500}""")]
    [InlineData("""{"ok":false,"code":"busy"}""")]
    public async Task InvalidIntervalCapabilityResponsesAreNotIgnored(string json)
    {
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            Protocol.ReadKeyIntervalCapabilitiesAsync(_ => Task.FromResult<string?>(json)));
    }

    [Fact]
    public async Task IntervalCapabilityProbeDoesNotHideCancellation()
    {
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            Protocol.ReadKeyIntervalCapabilitiesAsync(_ =>
                Task.FromCanceled<string?>(new CancellationToken(true))));
    }

    [Theory]
    [InlineData("""{"protocolVersion":"1.0","protocolExtensionVersion":"1.03"}""", "FW — · Proto 1.0 · Ext 1.03 · CDC —")]
    [InlineData("""{"protocolVersion":"1.0"}""", "FW — · Proto 1.0 · Ext — · CDC —")]
    [InlineData("""{"protocolVersion":"1.4","protocolExtensionVersion":null}""", "FW — · Proto 1.4 · Ext — · CDC —")]
    public void InfoVersionsPreserveDongleStrings(string json, string expected)
    {
        using var info = JsonDocument.Parse(json);
        var versions = DongleProtocolVersions.FromInfo(info.RootElement);
        var active = new HidDeviceStatus("A", "A", -50, true, true) { ProtocolVersions = versions };
        Assert.Equal(expected, active.ProtocolDisplay);
        Assert.Equal(expected, (active with { Active = false }).ProtocolDisplay);
        Assert.Null((active with { ProtocolVersions = null }).ProtocolDisplay);
    }

    [Fact]
    public void DongleVersionsAreIndependentAndPersistPerDevice()
    {
        const string firstId = "001122334455";
        const string secondId = "AABBCCDDEEFF";
        using var info = JsonDocument.Parse("""{"protocolVersion":"1.0","protocolExtensionVersion":"1.4"}""");
        using var pairing = JsonDocument.Parse("""
            {"ok":true,"code":"deviceSettings","group":"pairing","firmwareVersion":"0.2.0","cdcProtocolVersion":"1.7"}
            """);
        using var partial = JsonDocument.Parse("""
            {"protocolVersion":"1.1","firmwareVersion":" ","cdcProtocolVersion":14}
            """);
        var first = new SavedHidDevice(firstId, "A", "A")
            .WithVersions(DongleProtocolVersions.FromInfo(info.RootElement).WithPairingInfo(pairing.RootElement))
            .WithVersions(DongleProtocolVersions.FromInfo(partial.RootElement));
        var second = new SavedHidDevice(secondId, "B", "B").WithVersions(new("1.2", "1.5"));
        var result = DeviceManagerSettings.Parse(new DeviceManagerSettings([first, second], true, null).Serialize());

        Assert.Equal("FW 0.2.0 · Proto 1.1 · Ext 1.4 · CDC 1.7", result.Devices[0].LastKnownVersions.Display);
        Assert.Equal("FW — · Proto 1.2 · Ext 1.5 · CDC —", result.Devices[1].LastKnownVersions.Display);
    }

    public static IEnumerable<object[]> ExecutionSequences()
    {
        var key = new QuickActionStep(QuickActionStepType.Key, "A");
        var shortcut = new QuickActionStep(QuickActionStepType.Shortcut, "ESC", new[] { "CTRL", "SHIFT" });
        var text = new QuickActionStep(QuickActionStepType.Text, Text: " sample \"text\"\\ ");
        var delay = new QuickActionStep(QuickActionStepType.Delay, DelayMs: 1000);
        yield return new object[] { new[] { key } };
        yield return new object[] { new[] { shortcut } };
        yield return new object[] { new[] { text } };
        yield return new object[] { new[] { key, delay, key } };
        yield return new object[] { new[] { key, shortcut, delay, text } };
    }

    [Theory]
    [MemberData(nameof(ExecutionSequences))]
    public void MacroTypeNeedsNoCredentialFields(QuickActionStep[] steps)
    {
        using var json = JsonDocument.Parse(Protocol.QuickActionCommand(42, steps));
        var root = json.RootElement;
        Assert.Equal(1, root.GetProperty("v").GetInt32());
        Assert.Equal(42u, root.GetProperty("id").GetUInt32());
        Assert.Equal("type", root.GetProperty("op").GetString());
        Assert.Equal(new[] { "v", "id", "op", "sequence" }, root.EnumerateObject().Select(p => p.Name));
        var sequence = root.GetProperty("sequence");
        Assert.Equal(steps.Length, sequence.GetArrayLength());
        for (var i = 0; i < steps.Length; i++)
        {
            Assert.Single(sequence[i].EnumerateObject());
            switch (steps[i].Type)
            {
                case QuickActionStepType.Key:
                    Assert.Equal(steps[i].Key, sequence[i].GetProperty("key").GetString());
                    break;
                case QuickActionStepType.Shortcut:
                    Assert.Equal(steps[i].Key, sequence[i].GetProperty("shortcut").GetProperty("key").GetString());
                    Assert.Equal(steps[i].Modifiers, sequence[i].GetProperty("shortcut").GetProperty("modifiers")
                        .EnumerateArray().Select(m => m.GetString()));
                    break;
                case QuickActionStepType.Delay:
                    Assert.Equal(steps[i].DelayMs, sequence[i].GetProperty("delay").GetInt32());
                    break;
                case QuickActionStepType.Text:
                    Assert.Equal(steps[i].Text, sequence[i].GetProperty("text").GetString());
                    break;
            }
        }
    }

    [Fact]
    public async Task Extension12ReadsMacroCapabilitiesEvenWhenNotListedInInfoOperations()
    {
        using var info = JsonDocument.Parse("""
            {"protocolVersion":"1.0","protocolExtensionVersion":"1.2",
             "operations":["info","ping","status","setConfig","type","cancel","capabilities"]}
            """);
        var operations = new List<string>();
        var caps = await Protocol.ReadMacroCapabilitiesAsync(Protocol.ReadExtensionMinor(info.RootElement), op =>
        {
            operations.Add(op);
            return Task.FromResult("""
                {"v":1,"id":3,"ok":true,"code":"macroCapabilities","protocolExtensionVersion":"1.2",
                 "supportedModifiers":["CTRL","ALT","SHIFT","WIN","RALT"],"supportedKeyRanges":["A-Z","0-9","F1-F12"]}
                """);
        });
        Assert.Equal(new[] { "macroCapabilities" }, operations);
        Assert.Equal(48, caps.Keys.Count);
        Assert.Contains("A", caps.Keys);
        Assert.Contains("Z", caps.Keys);
        Assert.Contains("0", caps.Keys);
        Assert.Contains("9", caps.Keys);
        Assert.Contains("F1", caps.Keys);
        Assert.Contains("F12", caps.Keys);
        Assert.Equal(QuickActionRules.Modifiers, caps.Modifiers);
    }

    [Theory]
    [InlineData("""{"protocolVersion":"1.0"}""", 0)]
    [InlineData("""{"protocolVersion":"1.0","protocolExtensionVersion":"1.1"}""", 1)]
    public async Task LegacyDevicesAreNotSentMacroCapabilities(string infoJson, int expected)
    {
        using var info = JsonDocument.Parse(infoJson);
        var minor = Protocol.ReadExtensionMinor(info.RootElement);
        Assert.Equal(expected, minor);
        var caps = await Protocol.ReadMacroCapabilitiesAsync(minor,
            _ => throw new Exception("Legacy dongle must not receive macroCapabilities"));
        Assert.Empty(caps.Keys);
        Assert.Empty(caps.Modifiers);
    }

    [Fact]
    public async Task RejectedMacroCapabilitiesIsNotSilentlyIgnored()
    {
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            Protocol.ReadMacroCapabilitiesAsync(2, _ =>
                Task.FromResult("""{"ok":false,"code":"unsupported_operation"}""")));
        Assert.Contains("unsupported_operation", error.Message);
    }

    [Fact]
    public void FragmentedMacroReassemblesToExactlyOneOriginalTypeCommand()
    {
        var steps = Enumerable.Range(0, 4)
            .Select(_ => new QuickActionStep(QuickActionStepType.Text, Text: new string('"', 256))).ToArray();
        var bytes = Protocol.QuickActionCommand(uint.MaxValue, steps);
        Assert.InRange(bytes.Length, 481, 8192);
        var serialized = System.Text.Encoding.UTF8.GetString(bytes);
        var assembled = new System.Text.StringBuilder();
        while (assembled.Length < bytes.Length)
        {
            var offset = assembled.Length;
            var count = Protocol.MaximumChunkLength(uint.MaxValue, offset, serialized, 480);
            var chunk = Protocol.TransferEnvelope(uint.MaxValue, "typeChunk", offset: offset,
                data: serialized.Substring(offset, count));
            Assert.InRange(chunk.Length, 1, 480);
            using var json = JsonDocument.Parse(chunk);
            Assert.Equal(offset, json.RootElement.GetProperty("offset").GetInt32());
            assembled.Append(json.RootElement.GetProperty("data").GetString());
        }
        Assert.Equal(bytes, System.Text.Encoding.UTF8.GetBytes(assembled.ToString()));
    }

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
