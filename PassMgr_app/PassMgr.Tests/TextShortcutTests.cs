using System.Text.Json;
using PassMgr.Ble;

namespace PassMgr.Tests;

public class TextShortcutTests
{
    private static TextTransferCapabilities Capabilities(int extension = 2, bool shortcuts = true) =>
        new(extension, 20, 3, 160, QuickActionRules.Keys.ToHashSet(StringComparer.Ordinal),
            QuickActionRules.Modifiers.ToHashSet(StringComparer.Ordinal), shortcuts, 5000);

    [Fact]
    public void ParsesPrefixedCommandsAndPreservesOrdinaryBracesAndBackslashes()
    {
        const string input = @"x {{ENTER}} \{{text}} \{{@srt:ctrl + shift + esc}} {{@SRT:pageup}}";
        var plan = TextShortcutParser.Parse(input, true);
        Assert.Equal(@"x {{ENTER}} \{{text}} \ ", string.Concat(plan.Items
            .Where(i => i.Step.Type == QuickActionStepType.Text).Select(i => i.Step.Text)));
        var actions = plan.Items.Where(i => i.Step.Type != QuickActionStepType.Text).Select(i => i.Step).ToArray();
        Assert.Equal(2, actions.Length);
        Assert.Equal(QuickActionStepType.Shortcut, actions[0].Type);
        Assert.Equal(new[] { "CTRL", "SHIFT" }, actions[0].Modifiers);
        Assert.Equal("ESC", actions[0].Key);
        Assert.Equal("PAGE_UP", actions[1].Key);
        Assert.Equal(input.Length, plan.Items.Sum(i => i.SourceLength));
    }

    [Fact]
    public void DisabledModeTreatsPrefixedCommandsAsLiteralText()
    {
        const string input = @"{{@SRT:CTRL+A}} \{{@SRT:DELAY:1}} {{old}}";
        var plan = TextShortcutParser.Parse(input, false);
        Assert.All(plan.Items, item => Assert.Equal(QuickActionStepType.Text, item.Step.Type));
        Assert.Equal(input, string.Concat(plan.Items.Select(i => i.Step.Text)));
    }

    [Fact]
    public void RecognizesEveryProtocolKeyAndModifier()
    {
        foreach (var key in QuickActionRules.Keys)
        {
            var item = Assert.Single(TextShortcutParser.Parse("{{@SRT:" + key + "}}", true).Items);
            Assert.Equal(key, item.Step.Key);
        }
        foreach (var modifier in QuickActionRules.Modifiers)
        {
            var item = Assert.Single(TextShortcutParser.Parse("{{@SRT:" + modifier + "+A}}", true).Items);
            Assert.Equal(QuickActionStepType.Shortcut, item.Step.Type);
            Assert.Equal(new[] { modifier }, item.Step.Modifiers);
        }
    }

    [Theory]
    [InlineData("{{@SRT:NOPE}}")]
    [InlineData("{{@SRT:CTRL+CTRL+A}}")]
    [InlineData("{{@SRT:CTRL+ALT}}")]
    [InlineData("{{@SRT:DELAY:0}}")]
    [InlineData("{{@SRT:DELAY:5001}}")]
    [InlineData("{{@SRT:DELAY:abc}}")]
    [InlineData("{{@SRT:ENTER")]
    public void InvalidCommandsIdentifyPositionBeforeTransmission(string command)
    {
        var error = Assert.Throws<ArgumentException>(() => TextShortcutParser.Parse("abc" + command, true));
        Assert.Contains("4", error.Message);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(5000)]
    public void DelayAcceptsProtocolBounds(int delay)
    {
        var step = Assert.Single(TextShortcutParser.Parse($"{{{{@SRT:DELAY:{delay}}}}}", true).Items).Step;
        Assert.Equal(QuickActionStepType.Delay, step.Type);
        Assert.Equal(delay, step.DelayMs);
    }

    [Fact]
    public void PreparationPreservesOrderLimitsAndSourceProgress()
    {
        const string input = "123456789012345678901\t{{@SRT:CTRL + C}}\r\n{{@SRT:DELAY:500}}end{{@SRT:TAB}}";
        var plan = TextShortcutParser.Parse(input, true);
        var chunks = TextTransfer.Prepare(plan, Capabilities());
        var actions = chunks.SelectMany(c => c.Steps).ToArray();
        Assert.Equal("123456789012345678901end", string.Concat(actions.Where(s => s.Type == QuickActionStepType.Text).Select(s => s.Text)));
        Assert.Equal(new[] { "TAB", "CTRL+C", "ENTER", "DELAY:500", "TAB" },
            actions.Where(s => s.Type != QuickActionStepType.Text).Select(s => s.Type switch
            {
                QuickActionStepType.Shortcut => string.Join("+", s.Modifiers!) + "+" + s.Key,
                QuickActionStepType.Delay => "DELAY:" + s.DelayMs,
                _ => s.Key
            }));
        Assert.Equal(input.Length, chunks.Sum(c => c.SourceLength));
        Assert.All(chunks, chunk =>
        {
            Assert.InRange(chunk.Steps.Count, 1, 3);
            var payload = Protocol.TextCommand(uint.MaxValue, chunk.Steps, 2);
            Assert.InRange(payload.Length, 1, 160);
            using var json = JsonDocument.Parse(payload);
            Assert.Equal(chunk.Steps.Count, json.RootElement.GetProperty("sequence").GetArrayLength());
        });
        Assert.Contains(chunks, c => c.Steps.Count == 1 && c.Steps[0].Type == QuickActionStepType.Delay);
        var shortcutChunk = Assert.Single(chunks, c => c.Steps.Any(s => s.Type == QuickActionStepType.Shortcut));
        using var shortcutJson = JsonDocument.Parse(Protocol.TextCommand(1, shortcutChunk.Steps, 2));
        var shortcut = shortcutJson.RootElement.GetProperty("sequence").EnumerateArray()
            .Single(s => s.TryGetProperty("shortcut", out _)).GetProperty("shortcut");
        Assert.Equal("C", shortcut.GetProperty("key").GetString());
        Assert.Equal(new[] { "CTRL" }, shortcut.GetProperty("modifiers").EnumerateArray().Select(m => m.GetString()));
        var delayChunk = Assert.Single(chunks, c => c.Steps.Any(s => s.Type == QuickActionStepType.Delay));
        using var delayJson = JsonDocument.Parse(Protocol.TextCommand(1, delayChunk.Steps, 2));
        Assert.Equal(500, delayJson.RootElement.GetProperty("sequence")[0].GetProperty("delay").GetInt32());
    }

    [Fact]
    public void RejectsUnsupportedDeviceCapabilitiesDuringPreflight()
    {
        var shortcut = TextShortcutParser.Parse("hello{{@SRT:CTRL+A}}", true);
        Assert.Throws<ArgumentException>(() => TextTransfer.Prepare(shortcut, Capabilities(shortcuts: false)));
        Assert.Throws<ArgumentException>(() => TextTransfer.Prepare(shortcut, Capabilities(extension: 1)));
        var delay = TextShortcutParser.Parse("hello{{@SRT:DELAY:500}}", true);
        Assert.Throws<ArgumentException>(() => TextTransfer.Prepare(delay, Capabilities(extension: 0)));
        Assert.Throws<ArgumentException>(() => TextTransfer.Prepare(delay, Capabilities() with { MaxDelayMs = 100 }));
        var key = TextShortcutParser.Parse("hello{{@SRT:ESC}}", true);
        Assert.Throws<ArgumentException>(() => TextTransfer.Prepare(key,
            Capabilities() with { Keys = new HashSet<string>(StringComparer.Ordinal) { "ENTER", "TAB" } }));
    }
}
