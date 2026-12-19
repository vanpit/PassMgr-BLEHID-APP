using PassMgr.Ble;
using PassMgr.Vault;
using PassMgr.ViewModels;

namespace PassMgr.Tests;

public class TextDrawerTests
{
    [Fact]
    public void BackClosesHelpThenDrawerAndLeavesOtherBackHandlingAvailable()
    {
        using var vault = new VaultStore(Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".kdbx"));
        var vm = new MainViewModel(vault, new FakeBle(), null)
        {
            TextDrawerOpen = true,
            TextShortcutsHelpOpen = true
        };

        Assert.True(vm.CloseTextDrawer());
        Assert.False(vm.TextShortcutsHelpOpen);
        Assert.True(vm.TextDrawerOpen);
        Assert.True(vm.CloseTextDrawer());
        Assert.False(vm.TextDrawerOpen);
        Assert.False(vm.CloseTextDrawer());
    }

    [Fact]
    public async Task ValidActionsSendImmediatelyWithoutGlobalOverlayAndRemainStoppable()
    {
        using var vault = new VaultStore(Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".kdbx"));
        var ble = new FakeBle { Completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously) };
        var vm = new MainViewModel(vault, ble, null)
        {
            TextDrawerOpen = true,
            DrawerText = "text{{@SRT:CTRL+A}}",
            InterpretTextShortcuts = true,
            TextDelay = 35
        };
        var overlayStates = new List<bool>();
        vm.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(vm.OtherBusy)) overlayStates.Add(vm.OtherBusy);
        };
        var task = vm.SendDrawerTextAsync();
        await ble.Started.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.NotNull(ble.Sent);
        Assert.Contains(ble.Sent.Items, item => item.Step.Type == QuickActionStepType.Shortcut && item.Step.Key == "A");
        Assert.True(vm.TextSending);
        Assert.True(vm.Busy);
        Assert.False(vm.OtherBusy);
        Assert.False(vm.CanInteract);
        Assert.False(vm.CanSendText);
        Assert.True(vm.CloseTextDrawer());
        Assert.True(vm.TextDrawerOpen);
        vm.StopDrawerText();
        await task;
        Assert.Contains("zatrzymano", vm.TextTransferMessage);
        Assert.False(vm.Busy);
        Assert.False(vm.TextSending);
        Assert.True(vm.CanInteract);
        Assert.Equal(35, vm.TextDelay);
        Assert.NotEmpty(overlayStates);
        Assert.DoesNotContain(true, overlayStates);
    }

    [Fact]
    public void OtherOperationsStillUseGlobalOverlay()
    {
        using var vault = new VaultStore(Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".kdbx"));
        var vm = new MainViewModel(vault, new FakeBle(), null) { Busy = true };
        Assert.True(vm.OtherBusy);
        vm.Unlocking = true;
        Assert.False(vm.OtherBusy);
    }

    [Fact]
    public async Task InvalidCommandNeverReachesBle()
    {
        using var vault = new VaultStore(Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".kdbx"));
        var ble = new FakeBle();
        var vm = new MainViewModel(vault, ble, null) { TextDrawerOpen = true };
        Assert.True(vm.InterpretTextShortcuts);
        vm.DrawerText = "text{{@SRT:INVALID}}";
        await vm.SendDrawerTextAsync();
        Assert.Null(ble.Sent);
        Assert.Contains("Pozycja", vm.TextTransferMessage);
    }

    [Fact]
    public void OpeningEnablesShortcutsWhileTextChangesKeepManualChoice()
    {
        using var vault = new VaultStore(Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".kdbx"));
        var vm = new MainViewModel(vault, new FakeBle(), null) { TextDrawerOpen = true };
        Assert.True(vm.InterpretTextShortcuts);
        vm.InterpretTextShortcuts = false;
        vm.DrawerText = "{{@SRT:ENTER}}";
        Assert.False(vm.InterpretTextShortcuts);
        vm.DrawerText += " edited";
        Assert.False(vm.InterpretTextShortcuts);
        vm.TextDrawerOpen = false;
        vm.TextDrawerOpen = true;
        Assert.True(vm.InterpretTextShortcuts);
    }

    [Fact]
    public async Task ManuallyDisabledShortcutsAreSentAsLiteralText()
    {
        using var vault = new VaultStore(Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".kdbx"));
        var ble = new FakeBle();
        var vm = new MainViewModel(vault, ble, null) { TextDrawerOpen = true };
        vm.InterpretTextShortcuts = false;
        vm.DrawerText = "{{@SRT:ENTER}}";
        await vm.SendDrawerTextAsync();
        Assert.NotNull(ble.Sent);
        Assert.All(ble.Sent.Items, item => Assert.Equal(QuickActionStepType.Text, item.Step.Type));
        Assert.Equal(vm.DrawerText, string.Concat(ble.Sent.Items.Select(item => item.Step.Text)));
    }

    [Fact]
    public void DelayResetsOnlyForNewClipboardContentOrClear()
    {
        using var vault = new VaultStore(Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".kdbx"));
        var vm = new MainViewModel(vault, new FakeBle(), null) { TextDrawerOpen = true };
        Assert.Equal(10, vm.TextDelay);
        vm.ReplaceDrawerTextFromClipboard("first");
        vm.TextDelay = 25;
        vm.DrawerText += " edited";
        Assert.Equal(25, vm.TextDelay);
        vm.TextDrawerOpen = false;
        vm.TextDrawerOpen = true;
        vm.ReplaceDrawerTextFromClipboard("first edited");
        Assert.Equal(25, vm.TextDelay);
        vm.ReplaceDrawerTextFromClipboard("new clipboard");
        Assert.Equal(10, vm.TextDelay);
        vm.TextDelay = 45;
        vm.ClearDrawerText();
        Assert.Equal(10, vm.TextDelay);
        vm.TextDelay = 20;
        vm.ClearDrawerText();
        Assert.Equal(10, vm.TextDelay);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    public async Task ClipboardFallbackPreservesUnicodeAndLineBreaks(string? standardText)
    {
        using var vault = new VaultStore(Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".kdbx"));
        var vm = new MainViewModel(vault, new FakeBle(), null) { TextDrawerOpen = true, DrawerText = "old" };
        const string text = "Zażółć 😀\r\n第二行\n";

        await vm.PasteDrawerTextAsync(() => Task.FromResult(standardText), () => text);

        Assert.Equal(text, vm.DrawerText);
    }

    [Fact]
    public async Task ClipboardUsesStandardTextWithoutCallingFallback()
    {
        using var vault = new VaultStore(Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".kdbx"));
        var vm = new MainViewModel(vault, new FakeBle(), null) { TextDrawerOpen = true };
        var called = false;
        await vm.PasteDrawerTextAsync(() => Task.FromResult<string?>("standard"), () =>
        {
            called = true;
            return "fallback";
        });
        Assert.Equal("standard", vm.DrawerText);
        Assert.False(called);
    }

    [Theory]
    [InlineData(null, "old")]
    [InlineData("", "")]
    public async Task EmptyFallbackPreservesStandardClipboardBehavior(string? standardText, string expected)
    {
        using var vault = new VaultStore(Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".kdbx"));
        var vm = new MainViewModel(vault, new FakeBle(), null) { TextDrawerOpen = true, DrawerText = "old" };
        await vm.PasteDrawerTextAsync(() => Task.FromResult(standardText), () => null);
        Assert.Equal(expected, vm.DrawerText);
    }

    [Theory]
    [InlineData("edit")]
    [InlineData("close")]
    [InlineData("busy")]
    public async Task ClipboardFallbackDoesNotOverwriteChangesDuringRead(string change)
    {
        using var vault = new VaultStore(Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".kdbx"));
        var vm = new MainViewModel(vault, new FakeBle(), null) { TextDrawerOpen = true, DrawerText = "old" };
        var pending = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var paste = vm.PasteDrawerTextAsync(() => pending.Task, () => "fallback");
        if (change == "edit") vm.DrawerText = "edited";
        if (change == "close") vm.TextDrawerOpen = false;
        if (change == "busy") vm.Busy = true;
        pending.SetResult(null);
        await paste;
        Assert.Equal(change == "edit" ? "edited" : "old", vm.DrawerText);
    }

    [Fact]
    public async Task SelectedDelaySurvivesSendingAndResending()
    {
        using var vault = new VaultStore(Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".kdbx"));
        var ble = new FakeBle();
        var vm = new MainViewModel(vault, ble, null) { DrawerText = "text", TextDelay = 15 };
        await vm.SendDrawerTextAsync();
        await vm.SendDrawerTextAsync();
        Assert.Equal(new[] { 15, 15 }, ble.Intervals);
        Assert.Equal(15, vm.TextDelay);
    }

    [Fact]
    public async Task UnsupportedFiveMillisecondsDoesNotStartSending()
    {
        using var vault = new VaultStore(Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".kdbx"));
        var ble = new FakeBle();
        var vm = new MainViewModel(vault, ble, null) { DrawerText = "text", TextDelay = 5 };
        Assert.True(vm.TextDelayUnsupported);
        await vm.SendDrawerTextAsync();
        Assert.Null(ble.Sent);
        Assert.Contains("10 ms", vm.TextTransferMessage);
        vm.TextDelay = 10;
        Assert.False(vm.TextDelayUnsupported);
        Assert.Empty(vm.TextTransferMessage);
    }

    private sealed class FakeBle : IBleService
    {
        public ParsedTextTransfer? Sent { get; private set; }
        public List<int> Intervals { get; } = new();
        public TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource? Completion { get; init; }
        public event Action<string, bool>? StateChanged { add { } remove { } }
        public string Status => "Gotowy";
        public bool IsConnected => true;
        public Task<string> TypeAsync(string username, string password, bool passwordOnly = false) => Task.FromResult("OK");
        public string? QuickActionCompatibilityError(IReadOnlyList<QuickActionStep> steps) => null;
        public Task<string> TypeQuickActionAsync(IReadOnlyList<QuickActionStep> steps) => Task.FromResult("OK");
        public Task CancelTypingAsync() => Task.CompletedTask;
        public Task SendTextAsync(ParsedTextTransfer text, int intervalMs, string expectedDeviceId,
            IProgress<int> progress, CancellationToken cancellationToken)
        {
            Sent = text;
            Intervals.Add(intervalMs);
            Started.TrySetResult();
            return Completion?.Task.WaitAsync(cancellationToken) ?? Task.CompletedTask;
        }
    }
}
