using PassMgr.Ble;
using PassMgr.Vault;
using PassMgr.ViewModels;

namespace PassMgr.Tests;

public class TextDrawerTests
{
    [Fact]
    public void HtmlConversionPreservesWhitespaceUnicodeAndDecodedCode()
    {
        const string html = "<p>  Zażółć 😀 &amp; 世界</p><pre>\tif (a &lt; b) {\r\n    run();\n}\n</pre><p>https://example.com/?a=1&amp;b=2<br>  następny</p>";
        Assert.Equal("  Zażółć 😀 & 世界\n\n\tif (a < b) {\r\n    run();\n}\nhttps://example.com/?a=1&b=2\n  następny\n\n",
            SharedHtmlText.Convert(html));
    }

    [Fact]
    public void SharedTextWaitsForReadyUnlockedAndIdleAndIsConsumedOnceWithoutDongle()
    {
        using var vault = new VaultStore(Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".kdbx"));
        var shares = new PendingShareService();
        var vm = new MainViewModel(vault, null, null, pendingShares: shares);
        const string text = "  Zażółć 😀\r\n\tif (x < 2) {}\nhttps://example.com/?a=1&b=2\n";
        shares.Enqueue(text);
        vm.ProcessPendingShare();
        shares.SetReady(true);
        vm.ProcessPendingShare();
        Assert.False(vm.TextDrawerOpen);
        Assert.Equal("", vm.DrawerText);
        vm.Unlocked = true;
        vm.Busy = true;
        vm.ProcessPendingShare();
        Assert.True(shares.HasPending);
        vm.Busy = false;
        vm.ProcessPendingShare();
        Assert.Equal(text, vm.DrawerText);
        Assert.True(vm.TextDrawerOpen);
        Assert.False(shares.HasPending);
        vm.DrawerText = "edited";
        vm.ProcessPendingShare();
        Assert.Equal("edited", vm.DrawerText);
        vm.Unlocked = false;
        Assert.Equal("", vm.DrawerText);
    }

    [Fact]
    public void ConsecutiveSharesConfirmReplacementOrKeepCurrentText()
    {
        using var vault = new VaultStore(Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".kdbx"));
        var shares = new PendingShareService();
        shares.SetReady(true);
        var vm = new MainViewModel(vault, null, null, pendingShares: shares) { Unlocked = true, TextDrawerOpen = true };
        shares.Enqueue("first");
        vm.ProcessPendingShare();
        Assert.Equal("first", vm.DrawerText);
        shares.Enqueue("second");
        shares.Enqueue("third");
        vm.ProcessPendingShare();
        Assert.True(vm.ShareOverwriteConfirming);
        vm.CancelSharedText();
        Assert.Equal("first", vm.DrawerText);
        vm.ProcessPendingShare();
        Assert.True(vm.ShareOverwriteConfirming);
        vm.ConfirmSharedText();
        Assert.Equal("third", vm.DrawerText);
        Assert.False(shares.HasPending);
        shares.Enqueue("third");
        vm.ProcessPendingShare();
        Assert.False(vm.ShareOverwriteConfirming);
        Assert.False(shares.HasPending);
    }

    [Fact]
    public async Task EarlierClipboardReadCannotReplaceSharedTextEvenWhenTextIsUnchanged()
    {
        using var vault = new VaultStore(Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".kdbx"));
        var shares = new PendingShareService();
        shares.SetReady(true);
        var vm = new MainViewModel(vault, null, null, pendingShares: shares)
        {
            Unlocked = true, TextDrawerOpen = true, DrawerText = "same"
        };
        var pending = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var paste = vm.PasteDrawerTextAsync(() => pending.Task, () => "fallback");
        shares.Enqueue("same");
        vm.ProcessPendingShare();
        pending.SetResult("clipboard");
        await paste;
        Assert.Equal("same", vm.DrawerText);
    }

    [Fact]
    public void CancelPendingSharesWhileLockedDoesNotApplyAfterUnlock()
    {
        using var vault = new VaultStore(Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".kdbx"));
        var shares = new PendingShareService();
        shares.SetReady(true);
        var vm = new MainViewModel(vault, null, null, pendingShares: shares);
        shares.Enqueue("discard");
        vm.CancelPendingShares();
        vm.Unlocked = true;
        vm.ProcessPendingShare();
        Assert.False(vm.TextDrawerOpen);
        Assert.Equal("", vm.DrawerText);
    }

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
    public async Task ReceiveToggleIsBlockedUntilTextSendingFinishes()
    {
        using var vault = new VaultStore(Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".kdbx"));
        var ble = new FakeBle { Completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously) };
        var vm = new MainViewModel(vault, ble, null)
        {
            TextDrawerOpen = true,
            DrawerText = "typing",
            Unlocked = true
        };

        await vm.ToggleReceiveAsync();
        Assert.True(vm.ReceiveActive);
        var send = vm.SendDrawerTextAsync();
        await ble.Started.Task.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.True(vm.TextSending);
        Assert.False(vm.CanToggleReceive);
        await vm.ToggleReceiveAsync();
        Assert.True(vm.ReceiveActive);
        Assert.Equal(0, ble.DisableCount);

        ble.Completion!.TrySetResult();
        await send;
        Assert.False(vm.TextSending);
        Assert.True(vm.CanToggleReceive);
        await vm.ToggleReceiveAsync();
        Assert.False(vm.ReceiveActive);
        Assert.Equal(1, ble.DisableCount);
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

    [Theory]
    [InlineData("one line", true, true)]
    [InlineData("one\nsecond", true, true)]
    [InlineData("line\n", true, false)]
    [InlineData("line\r\n", false, false)]
    [InlineData("line\r", true, false)]
    [InlineData("{{@SRT:ENTER}}", true, false)]
    [InlineData("{{@SRT:SHIFT+ENTER}}", true, false)]
    [InlineData("{{@SRT:ENTER}}{{@SRT:DELAY:5}}", true, false)]
    [InlineData("{{@SRT:ENTER}}", false, true)]
    [InlineData("{{@SRT:TAB}}", true, true)]
    public async Task AppendEnterUsesPreparedSequenceWithoutChangingDrawer(string text, bool interpret, bool appended)
    {
        using var vault = new VaultStore(Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".kdbx"));
        var ble = new FakeBle();
        var vm = new MainViewModel(vault, ble, null)
        {
            DrawerText = text, InterpretTextShortcuts = interpret, AppendEnterOnSend = true
        };
        await vm.SendDrawerTextAsync();
        Assert.NotNull(ble.Sent);
        Assert.Equal(appended, ble.Sent.Items.Last().IsAppendedEnter);
        Assert.Equal(text, vm.DrawerText);
        Assert.Equal("Wysyłanie zakończone.", vm.TextTransferMessage);
    }

    [Fact]
    public async Task AppendEnterPreferencePersistsAndCannotChangeDuringSend()
    {
        using var vault = new VaultStore(Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".kdbx"));
        var settings = new MemoryAutoPasteSettings();
        var ble = new FakeBle { Completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously) };
        var vm = new MainViewModel(vault, ble, null, autoPasteSettings: settings) { DrawerText = "text" };
        Assert.False(vm.AppendEnterOnSend);
        vm.AppendEnterOnSend = true;
        Assert.True(settings.AppendEnterOnSend);
        Assert.True(new MainViewModel(vault, null, null, autoPasteSettings: settings).AppendEnterOnSend);

        var send = vm.SendDrawerTextAsync();
        await ble.Started.Task.WaitAsync(TimeSpan.FromSeconds(5));
        vm.AppendEnterOnSend = false;
        Assert.True(vm.AppendEnterOnSend);
        Assert.True(settings.AppendEnterOnSend);
        Assert.NotEqual("Wysyłanie zakończone.", vm.TextTransferMessage);
        vm.StopDrawerText();
        await send;
        Assert.Contains("zatrzymano", vm.TextTransferMessage);
        vm.AppendEnterOnSend = false;
        Assert.False(new MainViewModel(vault, null, null, autoPasteSettings: settings).AppendEnterOnSend);
    }

    [Fact]
    public void DelayPersistsAcrossContentChangesAndRestart()
    {
        using var vault = new VaultStore(Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".kdbx"));
        var settings = new MemoryAutoPasteSettings();
        var shares = new PendingShareService();
        shares.SetReady(true);
        var vm = new MainViewModel(vault, new FakeBle(), null, pendingShares: shares, autoPasteSettings: settings)
        {
            Unlocked = true, TextDrawerOpen = true
        };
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
        Assert.Equal(25, vm.TextDelay);
        vm.TextDelay = 45;
        vm.ClearDrawerText();
        Assert.Equal(45, vm.TextDelay);
        shares.Enqueue("shared");
        vm.ProcessPendingShare();
        Assert.Equal(45, vm.TextDelay);
        vm.SavedContentsOpen = true;
        vm.LoadSavedTextContent(new SavedTextContent("saved", "content"));
        Assert.Equal(45, vm.TextDelay);
        Assert.Equal(45, new MainViewModel(vault, new FakeBle(), null, autoPasteSettings: settings).TextDelay);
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
    public async Task AutoPastePreferencePersistsAndOnlyCancelsAutomaticReads()
    {
        using var vault = new VaultStore(Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".kdbx"));
        var settings = new MemoryAutoPasteSettings();
        var vm = new MainViewModel(vault, new FakeBle(), null, autoPasteSettings: settings)
        {
            Unlocked = true,
            TextDrawerOpen = true,
            DrawerText = "preserved"
        };
        Assert.True(vm.AutoPasteOnDrawerOpen);

        var automaticRead = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var automaticPaste = vm.PasteDrawerTextAsync(() => automaticRead.Task, null, automatic: true);
        vm.ToggleAutoPasteOnDrawerOpen();
        Assert.False(vm.AutoPasteOnDrawerOpen);
        Assert.False(settings.AutoPasteOnDrawerOpen);
        Assert.Equal("Automatyczne wklejanie wyłączone", vm.Result);
        automaticRead.SetResult("automatic clipboard");
        await automaticPaste;
        Assert.Equal("preserved", vm.DrawerText);

        var manualRead = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var manualPaste = vm.PasteDrawerTextAsync(() => manualRead.Task, null);
        manualRead.SetResult("manual clipboard");
        await manualPaste;
        Assert.Equal("manual clipboard", vm.DrawerText);

        var restartedWhileDisabled = new MainViewModel(vault, new FakeBle(), null, autoPasteSettings: settings);
        Assert.False(restartedWhileDisabled.AutoPasteOnDrawerOpen);
        vm.ToggleAutoPasteOnDrawerOpen();
        Assert.True(vm.AutoPasteOnDrawerOpen);
        Assert.True(settings.AutoPasteOnDrawerOpen);
        var restarted = new MainViewModel(vault, new FakeBle(), null, autoPasteSettings: settings);
        Assert.True(restarted.AutoPasteOnDrawerOpen);
    }

    [Fact]
    public void SharedTextStillImportsWhenAutomaticClipboardPasteIsDisabled()
    {
        using var vault = new VaultStore(Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".kdbx"));
        var shares = new PendingShareService();
        shares.SetReady(true);
        var settings = new MemoryAutoPasteSettings { AutoPasteOnDrawerOpen = false };
        var vm = new MainViewModel(vault, null, null, pendingShares: shares, autoPasteSettings: settings)
        {
            Unlocked = true
        };

        shares.Enqueue("shared through Android ACTION_SEND");
        vm.ProcessPendingShare();

        Assert.False(vm.AutoPasteOnDrawerOpen);
        Assert.True(vm.TextDrawerOpen);
        Assert.Equal("shared through Android ACTION_SEND", vm.DrawerText);
    }

    [Fact]
    public async Task AutomaticPasteStillRejectsClipboardTextMarkedAsReceivedData()
    {
        using var vault = new VaultStore(Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".kdbx"));
        var previousCheck = App.ClipboardTextIsOwn;
        try
        {
            const string receivedText = "received-buffer-content";
            App.ClipboardTextIsOwn = text => text == receivedText;
            var vm = new MainViewModel(vault, new FakeBle(), null)
            {
                TextDrawerOpen = true,
                DrawerText = "keep"
            };

            await vm.PasteDrawerTextAsync(() => Task.FromResult<string?>(receivedText), null, automatic: true);

            Assert.Equal("keep", vm.DrawerText);
        }
        finally
        {
            App.ClipboardTextIsOwn = previousCheck;
        }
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
    public async Task FiveMillisecondsIsSentWhenSupported()
    {
        using var vault = new VaultStore(Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".kdbx"));
        var ble = new FakeBle { KeyIntervalCapabilities = new(5, 50, 500) };
        var vm = new MainViewModel(vault, ble, null) { DrawerText = "text", TextDelay = 5 };
        Assert.False(vm.TextDelayUnsupported);
        await vm.SendDrawerTextAsync();
        Assert.Equal(new[] { 5 }, ble.Intervals);
        vm.TextDelay = 10;
        await vm.SendDrawerTextAsync();
        Assert.Equal(new[] { 5, 10 }, ble.Intervals);
    }

    [Fact]
    public async Task MaxIsRestoredOnlyForACapableDongle()
    {
        using var vault = new VaultStore(Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".kdbx"));
        var settings = new MemoryAutoPasteSettings();
        var ble = new FakeBle { KeyIntervalCapabilities = new(5, 50, 500) { SupportsMaxSpeed = true } };
        var vm = new MainViewModel(vault, ble, null, autoPasteSettings: settings)
        {
            DrawerText = "text", TextDelay = 0
        };
        Assert.Equal("0 ms", vm.TextDelayLabel);
        await vm.SendDrawerTextAsync();
        Assert.Equal(new[] { 0 }, ble.Intervals);

        var legacy = new MainViewModel(vault, new FakeBle(), null, autoPasteSettings: settings);
        Assert.Equal(10, legacy.TextDelayMinimum);
        Assert.Equal(10, legacy.TextDelay);
        Assert.Equal(0, settings.TextDelay);
        Assert.Equal(0, new MainViewModel(vault, ble, null, autoPasteSettings: settings).TextDelay);
    }

    private sealed class FakeBle : IBleService
    {
        public ParsedTextTransfer? Sent { get; private set; }
        public List<int> Intervals { get; } = new();
        public TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource? Completion { get; init; }
        public int DisableCount { get; private set; }
        public event Action<string, bool>? StateChanged { add { } remove { } }
        public string Status => "Gotowy";
        public bool IsConnected => true;
        public KeyIntervalCapabilities KeyIntervalCapabilities { get; set; } = KeyIntervalCapabilities.Legacy;
        public bool SupportsUsbRx => true;
        public Task<string> TypeAsync(string username, string password, bool passwordOnly = false) => Task.FromResult("OK");
        public string? QuickActionCompatibilityError(IReadOnlyList<QuickActionStep> steps) => null;
        public Task<string> TypeQuickActionAsync(IReadOnlyList<QuickActionStep> steps) => Task.FromResult("OK");
        public Task CancelTypingAsync() => Task.CompletedTask;
        public Task<string> EnableUsbRxAsync(CancellationToken cancellationToken) => Task.FromResult("rx_enabled");
        public Task<string> DisableUsbRxAsync(CancellationToken cancellationToken)
        {
            DisableCount++;
            return Task.FromResult("rx_disabled");
        }
        public Task SendTextAsync(ParsedTextTransfer text, int intervalMs, string expectedDeviceId,
            IProgress<int> progress, CancellationToken cancellationToken)
        {
            Sent = text;
            Intervals.Add(intervalMs);
            Started.TrySetResult();
            return Completion?.Task.WaitAsync(cancellationToken) ?? Task.CompletedTask;
        }

    }

    private sealed class MemoryAutoPasteSettings : IAutoPasteSettings
    {
        public bool AutoPasteOnDrawerOpen { get; set; } = true;
        public void SetAutoPasteOnDrawerOpen(bool enabled) => AutoPasteOnDrawerOpen = enabled;
        public bool AppendEnterOnSend { get; private set; }
        public void SetAppendEnterOnSend(bool enabled) => AppendEnterOnSend = enabled;
        public int TextDelay { get; private set; } = 10;
        public void SetTextDelay(int milliseconds) => TextDelay = milliseconds;
        public string LmStudioServerAddress { get; private set; } = "";
        public void SetLmStudioServerAddress(string address) => LmStudioServerAddress = address;
        public bool HideAiShellTechnicalMessages { get; private set; } = true;
        public void SetHideAiShellTechnicalMessages(bool enabled) => HideAiShellTechnicalMessages = enabled;
        public bool AutoApproveAiShellCommands { get; private set; } = true;
        public void SetAutoApproveAiShellCommands(bool enabled) => AutoApproveAiShellCommands = enabled;
        public bool ClearAiShellConsole { get; private set; } = true;
        public void SetClearAiShellConsole(bool enabled) => ClearAiShellConsole = enabled;
        public bool KeepAiShellScreenOn { get; private set; } = true;
        public void SetKeepAiShellScreenOn(bool enabled) => KeepAiShellScreenOn = enabled;
        public int AiShellResultTimeoutSeconds { get; private set; } = 120;
        public void SetAiShellResultTimeoutSeconds(int seconds) => AiShellResultTimeoutSeconds = seconds;
    }
}
