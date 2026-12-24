using System.Net;
using System.Net.Sockets;
using System.Reflection;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Avalonia.Headless;
using PassMgr.AiShell;
using PassMgr.Ble;
using PassMgr.Vault;
using PassMgr.ViewModels;

namespace PassMgr.Tests;

[Collection("Pinned scheme gestures")]
public sealed class AiShellFlowTests : IDisposable
{
    private readonly HeadlessUnitTestSession _session = HeadlessUnitTestSession.StartNew(typeof(GestureTestApp));

    public void Dispose() => _session.Dispose();

    [Fact]
    public async Task ContextMetadataUsesLoadedInstanceAndBearerAuthentication()
    {
        await using var server = new FakeLmStudio
        {
            MetadataResponse = """
                {"models":[{"key":"test-model","max_context_length":999999,"loaded_instances":[
                  {"id":"instance-a","config":{"context_length":4096}},
                  {"id":"instance-b","config":{"context_length":8192}}]}]}
                """
        };
        using var client = new LmStudioClient();
        Assert.Equal(8192, await client.GetContextLengthAsync(server.Address + "/proxy/v1", "secret", "instance-b", CancellationToken.None));
        Assert.Null(await client.GetContextLengthAsync(server.Address, "secret", "test-model", CancellationToken.None));
        Assert.Contains(server.MetadataRequests, header => header.StartsWith("GET /proxy/api/v1/models ", StringComparison.Ordinal) &&
            header.Contains("Authorization: Bearer secret", StringComparison.OrdinalIgnoreCase));
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public async Task MissingOrInvalidUsageDoesNotBreakChat(bool missing, bool invalid)
    {
        await using var server = new FakeLmStudio { OmitUsage = missing, InvalidUsage = invalid };
        using var client = new LmStudioClient();
        var result = await client.ChatAsync(server.Address, null, "test-model",
            new[] { new ChatMessage("user", "test") }, TimeSpan.FromSeconds(10), CancellationToken.None);
        Assert.Null(result.Usage);
        Assert.Equal(AiShellAction.Execute, AiShellContract.Parse(result.Content).Action);
    }

    [Theory]
    [InlineData(6999, "DodgerBlue")]
    [InlineData(7000, "DarkOrange")]
    [InlineData(8999, "DarkOrange")]
    [InlineData(9000, "Red")]
    public Task ContextColorUsesExactThresholds(int used, string color) => _session.Dispatch(() =>
    {
        using var vault = new VaultStore(Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".kdbx"));
        using var client = new LmStudioClient();
        using var session = new AiShellSession(client);
        var vm = new MainViewModel(vault, null, null);
        typeof(AiShellSession).GetProperty(nameof(AiShellSession.LastUsage))!.SetValue(session, new TokenUsage(used, 0, used));
        typeof(MainViewModel).GetField("_aiShellSession", BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(vm, session);
        typeof(MainViewModel).GetField("_aiContextLength", BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(vm, 10000);
        typeof(MainViewModel).GetMethod("UpdateAiShellContext", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(vm, null);
        var expected = Avalonia.Media.Color.Parse(color);
        Assert.Equal(expected, Assert.IsAssignableFrom<Avalonia.Media.ISolidColorBrush>(vm.AiShellContextBrush).Color);
        return true;
    }, CancellationToken.None);

    [Fact]
    public Task LedModeFollowsThePinnedShellAcrossReconnectAndIgnoresLedFailure() => _session.Dispatch(async () =>
    {
        using var vault = new VaultStore(Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".kdbx"));
        var ble = new FakeAiBle { FailLed = true };
        var vm = new MainViewModel(vault, ble, null) { Unlocked = true };
        await vm.OpenAiShellAsync();
        Assert.True(vm.AiShellOpen);
        Assert.Equal("legacy", ble.PinnedDevice);
        Assert.Equal([("legacy", true)], ble.LedChanges);

        ble.Disconnect();
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        while (vm.Connected) await Task.Delay(10, deadline.Token);
        ble.Reconnect();
        while (ble.LedChanges.Count < 2) await Task.Delay(10, deadline.Token);
        Assert.Equal(0, ble.UnpinCount);
        await vm.CloseAiShellAsync();
        Assert.Equal([("legacy", true), ("legacy", true), ("legacy", false)], ble.LedChanges);
        Assert.False(vm.AiShellOpen);
        return true;
    }, CancellationToken.None);

    [Fact]
    public Task KeepScreenOnRequestFollowsShellOpenCloseAndVaultLock() => _session.Dispatch(async () =>
    {
        using var vault = new VaultStore(Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".kdbx"));
        var vm = new MainViewModel(vault, new FakeAiBle(), null) { Unlocked = true };
        var requests = new List<bool>();
        vm.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName == nameof(MainViewModel.ShouldKeepAiShellScreenOn))
                requests.Add(vm.ShouldKeepAiShellScreenOn);
        };
        Assert.True(vm.KeepAiShellScreenOn);
        Assert.False(vm.ShouldKeepAiShellScreenOn);

        await vm.OpenAiShellAsync();
        await vm.CloseAiShellAsync();
        Assert.Equal([true, false], requests);

        await vm.OpenAiShellAsync();
        vm.Unlocked = false;
        Assert.False(vm.AiShellOpen);
        Assert.False(vm.ShouldKeepAiShellScreenOn);
        Assert.Equal([true, false, true, false, false], requests);
        return true;
    }, CancellationToken.None);

    [Fact]
    public Task InvalidMetadataDoesNotBlockConversation() => _session.Dispatch(async () =>
    {
        await using var server = new FakeLmStudio { MetadataResponse = "invalid json" };
        using var vault = new VaultStore(Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".kdbx"));
        var ble = new FakeAiBle();
        var vm = new MainViewModel(vault, ble, null) { Unlocked = true, AiShellServerAddress = server.Address };
        await vm.OpenAiShellAsync();
        await vm.ConnectAiShellAsync();
        Assert.True(vm.AiShellConnected);
        await InitializeAsync(vm, ble);
        vm.AiShellPrompt = "test";
        await vm.SendAiShellPromptAsync().WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal(2, server.ChatRequests.Count);
        Assert.Contains("nieznana", vm.AiShellContextText);
        Assert.Contains("900", vm.AiShellContextText);
        await vm.CloseAiShellAsync();
        return true;
    }, CancellationToken.None);

    [Fact]
    public Task ContextTracksLatestResponseAndResetsForModelAndSession() => _session.Dispatch(async () =>
    {
        await using var server = new FakeLmStudio { ContextAfterFirstChat = true, BlockSecondResponse = true };
        using var vault = new VaultStore(Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".kdbx"));
        var ble = new FakeAiBle();
        var vm = new MainViewModel(vault, ble, null) { Unlocked = true, AiShellServerAddress = server.Address };
        await vm.OpenAiShellAsync();
        await vm.ConnectAiShellAsync();
        Assert.Contains("nieznana", vm.AiShellContextText);
        await InitializeAsync(vm, ble);
        ble.BlockCommit = true;
        vm.AiShellPrompt = "test";
        var send = vm.SendAiShellPromptAsync();
        await ble.CommitStarted.Task.WaitAsync(TimeSpan.FromSeconds(10));
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        while (vm.AiShellContextPercent != 70) await Task.Delay(20, deadline.Token);
        Assert.Contains("700 / 1 000", vm.AiShellContextText);
        Assert.Equal(Avalonia.Media.Brushes.DarkOrange, vm.AiShellContextBrush);

        ble.CommitGate.TrySetResult();
        await server.SecondChatReceived.Task.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Contains("(poprz.)", vm.AiShellContextText);
        server.SecondResponseGate.TrySetResult();
        await send.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal(90, vm.AiShellContextPercent);
        Assert.Contains("900 / 1 000", vm.AiShellContextText);
        Assert.Equal(Avalonia.Media.Brushes.Red, vm.AiShellContextBrush);

        vm.AiShellSelectedModel = "other-model";
        Assert.Contains("nieznana", vm.AiShellContextText);
        Assert.Equal(0, vm.AiShellContextPercent);
        await vm.CloseAiShellAsync();
        await vm.OpenAiShellAsync();
        Assert.Contains("nieznana", vm.AiShellContextText);
        Assert.Equal(0, vm.AiShellContextPercent);
        await vm.CloseAiShellAsync();
        return true;
    }, CancellationToken.None);

    [Fact]
    public Task ApiKeyIsSavedLoadedAndExplicitlyCleared() => _session.Dispatch(async () =>
    {
        await using var server = new FakeLmStudio();
        using var vault = new VaultStore(Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".kdbx"));
        var store = new FakeApiKeyStore();
        var vm = new MainViewModel(vault, new FakeAiBle(), null, apiKeyStore: store)
            { Unlocked = true, AiShellServerAddress = server.Address };
        await vm.OpenAiShellAsync();
        vm.AiShellApiKey = "test secret";
        await vm.ConnectAiShellAsync();
        Assert.Equal("test secret", store.Value);
        await vm.CloseAiShellAsync();
        Assert.Equal("test secret", store.Value);
        await vm.OpenAiShellAsync();
        Assert.Equal("test secret", vm.AiShellApiKey);
        vm.AiShellApiKey = "";
        await vm.ConnectAiShellAsync();
        Assert.Equal("", store.Value);
        Assert.Equal(1, store.Clears);
        await vm.CloseAiShellAsync();
        await vm.OpenAiShellAsync();
        Assert.Equal("", vm.AiShellApiKey);
        await vm.CloseAiShellAsync();
        return true;
    }, CancellationToken.None);

    [Fact]
    public Task ApiKeyStoreFailureDoesNotLeakSecretsOrConnect() => _session.Dispatch(async () =>
    {
        await using var server = new FakeLmStudio();
        using var vault = new VaultStore(Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".kdbx"));
        var store = new FakeApiKeyStore { Fail = true };
        var vm = new MainViewModel(vault, new FakeAiBle(), null, apiKeyStore: store)
            { Unlocked = true, AiShellServerAddress = server.Address };
        await vm.OpenAiShellAsync();
        Assert.Contains("Nie udało się odczytać", vm.AiShellStatus);
        vm.AiShellApiKey = "test secret";
        await vm.ConnectAiShellAsync();
        Assert.False(vm.AiShellConnected);
        Assert.DoesNotContain(vm.AiShellMessages, message => message.Text.Contains("test secret"));
        Assert.Empty(server.ChatRequests);
        await vm.CloseAiShellAsync();
        return true;
    }, CancellationToken.None);

    private sealed class FakeApiKeyStore : IApiKeyStore
    {
        public string Value { get; private set; } = "";
        public int Clears { get; private set; }
        public bool Fail { get; set; }
        public string Load() => Fail ? throw new InvalidOperationException("test secret") : Value;
        public void Save(string value)
        {
            if (Fail) throw new InvalidOperationException(value);
            Value = value;
        }
        public void Clear()
        {
            if (Fail) throw new InvalidOperationException("test secret");
            Value = "";
            Clears++;
        }
    }

    [Theory]
    [InlineData(false, 0, 25)]
    [InlineData(true, 0, 25)]
    [InlineData(false, 1, 25)]
    [InlineData(true, 1, 25)]
    [InlineData(false, 0, 0)]
    [InlineData(false, 1, 0)]
    public Task SendsOneEnterAndContinuesOnlyAfterCommit(bool drawerEnter, int shellIndex, int intervalMs) => _session.Dispatch(async () =>
    {
        await using var server = new FakeLmStudio { BlockSecondResponse = true };
        using var vault = new VaultStore(Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".kdbx"));
        var ble = new FakeAiBle { IntervalCapabilities = new(5, 50, 500) { SupportsMaxSpeed = true } };
        var vm = new MainViewModel(vault, ble, null)
        {
            Unlocked = true, AiShellServerAddress = server.Address, TextDelay = intervalMs,
            AppendEnterOnSend = drawerEnter, AiShellKindIndex = shellIndex
        };
        await vm.OpenAiShellAsync();
        await vm.ConnectAiShellAsync();
        await InitializeAsync(vm, ble);
        ble.BlockCommit = true;
        vm.AiShellPrompt = "test";
        var send = vm.SendAiShellPromptAsync();
        Assert.True(vm.AiShellWaitingForLlm);
        await ble.CommitStarted.Task.WaitAsync(TimeSpan.FromSeconds(10));

        Assert.False(vm.AiShellWaitingForLlm);
        Assert.Single(server.ChatRequests);
        var session = (AiShellSession)typeof(MainViewModel)
            .GetField("_aiShellSession", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(vm)!;
        Assert.Equal(AiShellSession.State.WaitingForEot, session.CurrentState);
        Assert.Equal(2, ble.Transfers.Count);
        Assert.All(ble.Intervals, interval => Assert.Equal(intervalMs, interval));
        var enter = Assert.Single(ble.Transfers[1].Items);
        Assert.Equal(QuickActionStepType.Key, enter.Step.Type);
        Assert.Equal("ENTER", enter.Step.Key);
        Assert.DoesNotContain(ble.Transfers[0].Items, item =>
            item.Step.Type is QuickActionStepType.Key or QuickActionStepType.Shortcut);

        ble.CommitGate.TrySetResult();
        await server.SecondChatReceived.Task.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal(AiShellSession.State.WaitingForLlm, session.CurrentState);
        Assert.True(vm.AiShellWaitingForLlm);
        Assert.Equal(2, server.ChatRequests.Count);
        using var request = JsonDocument.Parse(server.ChatRequests[1]);
        var messages = request.RootElement.GetProperty("messages").EnumerateArray()
            .Select(message => message.GetProperty("content").GetString()).ToArray();
        Assert.Contains("Wynik wykonania polecenia przez terminal:\nwynik testowy\n", messages);
        Assert.Contains(vm.AiShellMessages, item => item.Text.EndsWith("Odebrano prawidłowy EOT.", StringComparison.Ordinal));
        Assert.Contains(vm.AiShellMessages, item => item.Text.EndsWith("Przekazywanie wyniku do LLM.", StringComparison.Ordinal));
        Assert.Contains(vm.AiShellMessages, item => item.Kind == "command" &&
            item.Text == "Write-Output 'test'");
        Assert.Contains(vm.AiShellMessages, item => item.Kind == "technical" &&
            item.Text.Contains("[ble-data-read]", StringComparison.Ordinal) &&
            Regex.IsMatch(item.Text, @"^\[\d{2}:\d{2}:\d{2}\.\d{3}\]"));
        Assert.Contains(vm.AiShellMessages, item => item.Kind == "technical" &&
            item.Text.Contains("[ai-shell-buffer]", StringComparison.Ordinal));
        server.SecondResponseGate.TrySetResult();
        await send.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal(AiShellSession.State.Ready, session.CurrentState);
        Assert.False(vm.AiShellWaitingForLlm);
        await vm.CloseAiShellAsync();
        return true;
    }, CancellationToken.None);

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task LlmIndicatorClearsOnErrorOrCancellation(bool cancel) => _session.Dispatch(async () =>
    {
        await using var server = new FakeLmStudio { BlockSecondResponse = true, InvalidSecondResponse = true };
        using var vault = new VaultStore(Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".kdbx"));
        var ble = new FakeAiBle();
        var vm = new MainViewModel(vault, ble, null) { Unlocked = true, AiShellServerAddress = server.Address };
        await vm.OpenAiShellAsync();
        await vm.ConnectAiShellAsync();
        await InitializeAsync(vm, ble);
        vm.AiShellPrompt = "test";
        var send = vm.SendAiShellPromptAsync();
        await server.SecondChatReceived.Task.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.True(vm.AiShellWaitingForLlm);

        if (cancel)
        {
            server.DropSecondResponse = true;
            vm.StopAiShell();
            Assert.False(vm.AiShellWaitingForLlm);
        }
        server.SecondResponseGate.TrySetResult();
        await send.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.False(vm.AiShellWaitingForLlm);
        if (!cancel)
            Assert.Contains(vm.AiShellMessages, item => item.Kind == "error");
        else
        {
            Assert.True(vm.AiShellEnvironmentReady);
            Assert.True(vm.CanSendAiShellPrompt);
            vm.AiShellPrompt = "Kontynuuj po STOP";
            await vm.SendAiShellPromptAsync().WaitAsync(TimeSpan.FromSeconds(10));
            Assert.Equal(3, server.ChatRequests.Count);
            Assert.Equal(2, ble.Transfers.Count);
            Assert.Contains("Wynik wykonania polecenia przez terminal", server.ChatRequests[2]);
            Assert.Contains("Kontynuuj po STOP", server.ChatRequests[2]);
        }
        await vm.CloseAiShellAsync();
        return true;
    }, CancellationToken.None);

    [Theory]
    [InlineData(0, false, false)]
    [InlineData(1, false, false)]
    [InlineData(0, true, false)]
    [InlineData(1, true, false)]
    [InlineData(0, true, true)]
    [InlineData(1, true, true)]
    public Task OversizedResultIsReportedAndOnlyModifiedCommandCanRun(int shellIndex, bool modified, bool retryLater) => _session.Dispatch(async () =>
    {
        await using var server = new FakeLmStudio
            { ExecuteSecondRequest = true, ExecuteThirdRequest = retryLater,
                SecondCommand = modified ? "Write-Output 'mniej'" : "Write-Output 'test'" };
        using var vault = new VaultStore(Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".kdbx"));
        var ble = new FakeAiBle();
        var vm = new MainViewModel(vault, ble, null)
            { Unlocked = true, AiShellServerAddress = server.Address, AiShellKindIndex = shellIndex };
        await vm.OpenAiShellAsync();
        await vm.ConnectAiShellAsync();
        await InitializeAsync(vm, ble);
        ble.OversizedResult = true;
        vm.AiShellPrompt = "test";
        await vm.SendAiShellPromptAsync().WaitAsync(TimeSpan.FromSeconds(10));

        Assert.Equal(modified ? 4 : 2, ble.Transfers.Count);
        Assert.Equal(modified ? 3 : 2, server.ChatRequests.Count);
        Assert.True(vm.AiShellEnvironmentReady);
        Assert.Contains(vm.AiShellMessages, item => item.Kind == "error" &&
            item.Text.Contains("40000 bajtów UTF-8", StringComparison.Ordinal) &&
            item.Text.Contains("40041 bajtów z narzutem", StringComparison.Ordinal) &&
            item.Text.Contains("32768", StringComparison.Ordinal));
        if (!modified || retryLater)
            Assert.Contains(vm.AiShellMessages, item => item.Text.Contains("Nie ponowiono automatycznie", StringComparison.Ordinal));
        using var request = JsonDocument.Parse(server.ChatRequests[1]);
        var messages = request.RootElement.GetProperty("messages").EnumerateArray()
            .Select(message => message.GetProperty("content").GetString()).ToArray();
        Assert.Contains(messages, message => message!.Contains("Wynik nie został dostarczony w całości", StringComparison.Ordinal));
        Assert.Contains(messages, message => message!.Contains("32768 bajtów UTF-8", StringComparison.Ordinal) &&
            message.Contains("narzutem protokołu aplikacji", StringComparison.Ordinal));
        await vm.CloseAiShellAsync();
        return true;
    }, CancellationToken.None);

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task DoesNotSendEnterAfterFailureOrCancellation(bool cancel) => _session.Dispatch(async () =>
    {
        await using var server = new FakeLmStudio();
        using var vault = new VaultStore(Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".kdbx"));
        var ble = new FakeAiBle();
        var vm = new MainViewModel(vault, ble, null) { Unlocked = true, AiShellServerAddress = server.Address };
        await vm.OpenAiShellAsync();
        await vm.ConnectAiShellAsync();
        await InitializeAsync(vm, ble);
        ble.OnFirstSend = cancel ? vm.StopAiShell : () => throw new InvalidOperationException("Przerwana transmisja");
        vm.AiShellPrompt = "test";
        await vm.SendAiShellPromptAsync().WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Single(ble.Transfers);
        Assert.Single(server.ChatRequests);
        if (cancel)
        {
            Assert.Contains(vm.AiShellMessages, item => item.Kind == "technical" &&
                item.Text.Contains("[cancellation]", StringComparison.Ordinal) &&
                Regex.IsMatch(item.Text, @"^\[\d{2}:\d{2}:\d{2}\.\d{3}\]"));
            Assert.False(vm.AiShellEnvironmentReady);
            Assert.False(vm.CanSendAiShellPrompt);
            Assert.True(vm.CanInitializeAiShellEnvironment);
        }
        await vm.CloseAiShellAsync();
        return true;
    }, CancellationToken.None);

    [Fact]
    public Task DoesNotInitializeWhenReceiverIsDisabled() => _session.Dispatch(async () =>
    {
        await using var server = new FakeLmStudio();
        using var vault = new VaultStore(Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".kdbx"));
        var ble = new FakeAiBle();
        var vm = new MainViewModel(vault, ble, null) { Unlocked = true, AiShellServerAddress = server.Address };
        await vm.OpenAiShellAsync();
        await vm.ConnectAiShellAsync();
        ble.Enabled = false;
        await vm.InitializeAiShellEnvironmentAsync().WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Empty(ble.Transfers);
        Assert.Contains("Kanał zwrotny dongla nie jest aktywny", vm.AiShellStatus);
        Assert.Contains(vm.AiShellMessages, item => item.Kind == "technical" &&
            item.Text.Contains("[rx-disabled]", StringComparison.Ordinal) &&
            Regex.IsMatch(item.Text, @"^\[\d{2}:\d{2}:\d{2}\.\d{3}\]"));
        await vm.CloseAiShellAsync();
        return true;
    }, CancellationToken.None);

    [Fact]
    public Task FirmwareInterruptedIsDistinctFromTimeoutAndKeepsRxOwnerDiagnostic() => _session.Dispatch(async () =>
    {
        await using var server = new FakeLmStudio();
        using var vault = new VaultStore(Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".kdbx"));
        var ble = new FakeAiBle { RxErrorOnReply = "interrupted" };
        var vm = new MainViewModel(vault, ble, null) { Unlocked = true, AiShellServerAddress = server.Address };
        await vm.OpenAiShellAsync();
        await vm.ConnectAiShellAsync();
        await vm.InitializeAiShellEnvironmentAsync().WaitAsync(TimeSpan.FromSeconds(10));
        Assert.False(vm.AiShellEnvironmentReady);
        Assert.True(ble.Enabled);
        Assert.Contains(vm.AiShellMessages, item => item.Kind == "technical" &&
            item.Text.Contains("[firmware-interruption]", StringComparison.Ordinal) &&
            item.Text.Contains("code=interrupted", StringComparison.Ordinal) &&
            Regex.IsMatch(item.Text, @"^\[\d{2}:\d{2}:\d{2}\.\d{3}\]"));
        Assert.DoesNotContain(vm.AiShellMessages, item => item.Kind == "technical" &&
            item.Text.Contains("[receive-timeout]", StringComparison.Ordinal));
        Assert.Contains(vm.AiShellMessages, item => item.Kind == "technical" &&
            item.Text.Contains("[rx-owner]", StringComparison.Ordinal));
        await vm.CloseAiShellAsync();
        return true;
    }, CancellationToken.None);

    [Fact]
    public Task ReceiveEventWithoutAiShellWaiterIsLoggedAsOwnerMismatch() => _session.Dispatch(async () =>
    {
        await using var server = new FakeLmStudio();
        using var vault = new VaultStore(Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".kdbx"));
        var ble = new FakeAiBle();
        var vm = new MainViewModel(vault, ble, null) { Unlocked = true, AiShellServerAddress = server.Address };
        await vm.OpenAiShellAsync();
        await vm.ConnectAiShellAsync();
        ble.Emit(new RxEvent("rxReady", 7, 0, 0, null));
        await Task.Delay(50);
        Assert.Contains(vm.AiShellMessages, item => item.Kind == "technical" &&
            item.Text.Contains("[rx-owner-mismatch]", StringComparison.Ordinal) &&
            item.Text.Contains("rxReady", StringComparison.Ordinal));
        await vm.CloseAiShellAsync();
        return true;
    }, CancellationToken.None);

    [Fact]
    public Task BleDisconnectIsLoggedSeparatelyFromFirmwareRxError() => _session.Dispatch(async () =>
    {
        await using var server = new FakeLmStudio();
        using var vault = new VaultStore(Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".kdbx"));
        var ble = new FakeAiBle();
        var vm = new MainViewModel(vault, ble, null) { Unlocked = true, AiShellServerAddress = server.Address };
        await vm.OpenAiShellAsync();
        await vm.ConnectAiShellAsync();
        ble.Disconnect();
        await Task.Delay(50);
        Assert.Contains(vm.AiShellMessages, item => item.Kind == "technical" &&
            item.Text.Contains("[ble-connection-loss]", StringComparison.Ordinal) &&
            Regex.IsMatch(item.Text, @"^\[\d{2}:\d{2}:\d{2}\.\d{3}\]"));
        Assert.DoesNotContain(vm.AiShellMessages, item => item.Kind == "technical" &&
            item.Text.Contains("[firmware-interruption]", StringComparison.Ordinal));
        await vm.CloseAiShellAsync();
        return true;
    }, CancellationToken.None);

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public Task InvalidFrameDoesNotResumeTheAgent(bool corruptCrc) => _session.Dispatch(async () =>
    {
        await using var server = new FakeLmStudio();
        using var vault = new VaultStore(Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".kdbx"));
        var ble = new FakeAiBle();
        var vm = new MainViewModel(vault, ble, null) { Unlocked = true, AiShellServerAddress = server.Address };
        await vm.OpenAiShellAsync();
        await vm.ConnectAiShellAsync();
        await InitializeAsync(vm, ble);
        ble.CorruptCrc = corruptCrc;
        ble.FailCommit = !corruptCrc;
        vm.AiShellPrompt = "test";
        await vm.SendAiShellPromptAsync().WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Single(server.ChatRequests);
        Assert.DoesNotContain(vm.AiShellMessages, item =>
            item.Text.EndsWith("Odebrano prawidłowy EOT.", StringComparison.Ordinal));
        Assert.Contains(vm.AiShellMessages, item => item.Kind == "error");
        Assert.Contains(vm.AiShellMessages, item => item.Kind == "technical" &&
            item.Text.Contains("[ble-data-delivery-failure]", StringComparison.Ordinal));
        if (!corruptCrc)
            Assert.Contains(vm.AiShellMessages, item => item.Kind == "technical" &&
                item.Text.Contains("[ble-data-read]", StringComparison.Ordinal));
        await vm.CloseAiShellAsync();
        return true;
    }, CancellationToken.None);

    [Fact]
    public Task DoesNotSendAtUnsupportedDongleInterval() => _session.Dispatch(async () =>
    {
        await using var server = new FakeLmStudio();
        using var vault = new VaultStore(Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".kdbx"));
        var ble = new FakeAiBle { IntervalCapabilities = new(60, 65, 80) };
        var vm = new MainViewModel(vault, ble, null) { Unlocked = true, AiShellServerAddress = server.Address };
        await vm.OpenAiShellAsync();
        await vm.ConnectAiShellAsync();
        await vm.InitializeAiShellEnvironmentAsync().WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Empty(ble.Transfers);
        Assert.Contains(vm.AiShellMessages, item => item.Kind == "error");
        await vm.CloseAiShellAsync();
        return true;
    }, CancellationToken.None);

    [Fact]
    public Task MissingEotDoesNotResumeOrRetryAndShowsReceivedBytes() => _session.Dispatch(async () =>
    {
        await using var server = new FakeLmStudio();
        using var vault = new VaultStore(Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".kdbx"));
        var ble = new FakeAiBle();
        var vm = new MainViewModel(vault, ble, null) { Unlocked = true, AiShellServerAddress = server.Address };
        await vm.OpenAiShellAsync();
        await vm.ConnectAiShellAsync();
        await InitializeAsync(vm, ble);
        ble.IncludeEot = false;
        vm.AiShellPrompt = "test";
        var send = vm.SendAiShellPromptAsync();
        await ble.CommitStarted.Task.WaitAsync(TimeSpan.FromSeconds(10));
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        while (!vm.AiShellStatus.Contains("Odebrano 14 bajtów", StringComparison.Ordinal))
            await Task.Delay(25, deadline.Token);
        Assert.Single(server.ChatRequests);
        Assert.Equal(2, ble.Transfers.Count);
        Assert.DoesNotContain(vm.AiShellMessages, item =>
            item.Text.EndsWith("Odebrano prawidłowy EOT.", StringComparison.Ordinal));
        vm.EmergencyStopAiShell();
        await send.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Single(server.ChatRequests);
        await vm.CloseAiShellAsync();
        return true;
    }, CancellationToken.None);

    [Theory]
    [InlineData(0, "nie odebrano żadnych danych")]
    [InlineData(7, "odebrano 7 bajtów bez prawidłowego EOT")]
    public Task TimeoutDescribesReceivedBytes(int received, string expected) => _session.Dispatch(async () =>
    {
        using var vault = new VaultStore(Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".kdbx"));
        var ble = new FakeAiBle { Enabled = true, PartialBytes = received };
        var vm = new MainViewModel(vault, ble, null);
        var method = typeof(MainViewModel).GetMethod("WaitForAiShellResultAsync", BindingFlags.Instance | BindingFlags.NonPublic)!;
        var completion = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        var waiting = (Task<string>)method.Invoke(vm, new object[] { completion, CancellationToken.None, TimeSpan.FromMilliseconds(100) })!;
        var error = await Assert.ThrowsAsync<TimeoutException>(() => waiting);
        Assert.Contains(expected, error.Message);
        Assert.Contains(vm.AiShellMessages, item => item.Kind == "technical" &&
            item.Text.Contains("[receive-timeout]", StringComparison.Ordinal) &&
            Regex.IsMatch(item.Text, @"^\[\d{2}:\d{2}:\d{2}\.\d{3}\]"));
        return true;
    }, CancellationToken.None);

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    public Task InitializationTimeoutRequiresManualRetry(int shell) => _session.Dispatch(async () =>
    {
        await using var server = new FakeLmStudio();
        using var vault = new VaultStore(Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".kdbx"));
        var ble = new FakeAiBle { SuppressResponse = true };
        var vm = new MainViewModel(vault, ble, null)
            { Unlocked = true, AiShellServerAddress = server.Address, AiShellKindIndex = shell };
        await vm.OpenAiShellAsync();
        await vm.ConnectAiShellAsync();
        vm.AiShellPrompt = "test";
        await vm.SendAiShellPromptAsync();
        Assert.Empty(server.ChatRequests);
        Assert.False(vm.CanSendAiShellPrompt);
        await vm.InitializeAiShellEnvironmentAsync(TimeSpan.FromMilliseconds(100));
        Assert.False(vm.AiShellEnvironmentReady);
        Assert.Contains("Błąd inicjalizacji", vm.AiShellEnvironmentStatus);
        Assert.Equal(2, ble.Transfers.Count);
        Assert.Empty(server.ChatRequests);
        Assert.True(vm.AiShellAwaitingLateResult);
        ble.DeliverResponse();
        using var lateDeadline = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        while (vm.AiShellAwaitingLateResult) await Task.Delay(25, lateDeadline.Token);
        Assert.Contains(vm.AiShellMessages, item => item.Kind == "result" && item.Text.Contains("spóźniony"));
        ble.SuppressResponse = false;
        ble.ResetTransfers();
        await InitializeAsync(vm, ble);
        Assert.True(vm.CanSendAiShellPrompt);
        await vm.CloseAiShellAsync();
        Assert.False(vm.AiShellEnvironmentReady);
        return true;
    }, CancellationToken.None);

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    public Task InitializationRejectsWrongAcknowledgementAndCanBeStopped(int shell) => _session.Dispatch(async () =>
    {
        await using var server = new FakeLmStudio();
        using var vault = new VaultStore(Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".kdbx"));
        var ble = new FakeAiBle { WrongReady = true };
        var vm = new MainViewModel(vault, ble, null)
            { Unlocked = true, AiShellServerAddress = server.Address, AiShellKindIndex = shell };
        await vm.OpenAiShellAsync();
        await vm.ConnectAiShellAsync();
        await vm.InitializeAiShellEnvironmentAsync().WaitAsync(TimeSpan.FromSeconds(10));
        Assert.False(vm.AiShellEnvironmentReady);
        Assert.Contains("Nieprawidłowe potwierdzenie", vm.AiShellStatus);
        ble.WrongReady = false;
        ble.ResetTransfers();
        ble.OnFirstSend = vm.StopAiShell;
        await vm.InitializeAiShellEnvironmentAsync().WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Single(ble.Transfers);
        Assert.False(vm.AiShellEnvironmentReady);
        Assert.Empty(server.ChatRequests);
        await vm.CloseAiShellAsync();
        return true;
    }, CancellationToken.None);

    [Fact]
    public Task ChangingShellOrOpeningNewSessionForgetsInitialization() => _session.Dispatch(async () =>
    {
        await using var server = new FakeLmStudio();
        using var vault = new VaultStore(Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".kdbx"));
        var ble = new FakeAiBle();
        var vm = new MainViewModel(vault, ble, null) { Unlocked = true, AiShellServerAddress = server.Address };
        await vm.OpenAiShellAsync();
        await vm.ConnectAiShellAsync();
        await InitializeAsync(vm, ble);
        vm.AiShellKindIndex = 1;
        Assert.False(vm.AiShellEnvironmentReady);
        await InitializeAsync(vm, ble);
        await vm.CloseAiShellAsync();
        await vm.OpenAiShellAsync();
        await vm.ConnectAiShellAsync();
        Assert.False(vm.AiShellEnvironmentReady);
        Assert.False(vm.CanSendAiShellPrompt);
        await vm.CloseAiShellAsync();
        return true;
    }, CancellationToken.None);

    [Fact]
    public Task ChangingDongleWhileWaitingForLlmDoesNotSendAnotherCommand() => _session.Dispatch(async () =>
    {
        await using var server = new FakeLmStudio { BlockSecondResponse = true, ExecuteSecondRequest = true };
        using var vault = new VaultStore(Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".kdbx"));
        var ble = new FakeAiBle();
        var vm = new MainViewModel(vault, ble, null) { Unlocked = true, AiShellServerAddress = server.Address };
        await vm.OpenAiShellAsync();
        await vm.ConnectAiShellAsync();
        await InitializeAsync(vm, ble);
        vm.AiShellPrompt = "test";
        var send = vm.SendAiShellPromptAsync();
        await server.SecondChatReceived.Task.WaitAsync(TimeSpan.FromSeconds(10));
        ble.ActiveDevice = "different-dongle";
        server.SecondResponseGate.TrySetResult();
        await send.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal(2, ble.Transfers.Count);
        Assert.False(vm.AiShellEnvironmentReady);
        Assert.Contains("Zmieniono dongiel", vm.AiShellStatus);
        await vm.CloseAiShellAsync();
        return true;
    }, CancellationToken.None);

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    public Task RestartedTerminalTimesOutWithoutRetryAndNeedsReinitialization(int shell) => _session.Dispatch(async () =>
    {
        await using var server = new FakeLmStudio();
        using var vault = new VaultStore(Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".kdbx"));
        var ble = new FakeAiBle();
        var vm = new MainViewModel(vault, ble, null)
            { Unlocked = true, AiShellServerAddress = server.Address, AiShellKindIndex = shell };
        await vm.OpenAiShellAsync();
        await vm.ConnectAiShellAsync();
        await InitializeAsync(vm, ble);
        typeof(MainViewModel).GetField("_aiShellResultTimeout", BindingFlags.Instance | BindingFlags.NonPublic)!
            .SetValue(vm, TimeSpan.FromMilliseconds(100));
        ble.SuppressResponse = true;
        vm.AiShellPrompt = "test";
        var send = vm.SendAiShellPromptAsync();
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        while (!vm.AiShellTimeoutDecisionVisible) await Task.Delay(25, deadline.Token);
        vm.EndAiShellWaiting();
        await send.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.False(vm.AiShellEnvironmentReady);
        Assert.True(vm.AiShellAwaitingLateResult);
        Assert.Contains(vm.AiShellMessages, item => item.Kind == "technical" &&
            item.Text.Contains("[receive-timeout]", StringComparison.Ordinal));
        Assert.Equal(2, ble.Transfers.Count);
        Assert.Single(server.ChatRequests);
        ble.DeliverResponse();
        while (vm.AiShellAwaitingLateResult) await Task.Delay(25, deadline.Token);
        ble.SuppressResponse = false;
        ble.ResetTransfers();
        await InitializeAsync(vm, ble);
        Assert.True(vm.CanSendAiShellPrompt);
        await vm.CloseAiShellAsync();
        return true;
    }, CancellationToken.None);

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    public Task ReusesFunctionForMultipleCommands(int shell) => _session.Dispatch(async () =>
    {
        await using var server = new FakeLmStudio { ExecuteThirdRequest = true };
        using var vault = new VaultStore(Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".kdbx"));
        var ble = new FakeAiBle();
        var vm = new MainViewModel(vault, ble, null)
            { Unlocked = true, AiShellServerAddress = server.Address, AiShellKindIndex = shell, ClearAiShellConsole = false };
        await vm.OpenAiShellAsync();
        await vm.ConnectAiShellAsync();
        await vm.InitializeAiShellEnvironmentAsync().WaitAsync(TimeSpan.FromSeconds(10));
        Assert.True(vm.AiShellEnvironmentReady, vm.AiShellStatus);
        var initialization = string.Concat(ble.Transfers[0].Items.Select(item => item.Step.Text));
        Assert.EndsWith(shell == 0 ? "'0'}" : "'0';fi", initialization);
        ble.ResetTransfers();
        vm.AiShellPrompt = "pierwsze";
        await vm.SendAiShellPromptAsync().WaitAsync(TimeSpan.FromSeconds(10));
        vm.ClearAiShellConsole = true;
        vm.AiShellPrompt = "drugie";
        await vm.SendAiShellPromptAsync().WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal(4, ble.Transfers.Count);
        var first = string.Concat(ble.Transfers[0].Items.Select(item => item.Step.Text));
        var second = string.Concat(ble.Transfers[2].Items.Select(item => item.Step.Text));
        Assert.Equal(first[..10], second[..10]);
        Assert.EndsWith("'0'", first);
        Assert.EndsWith("'1'", second);
        Assert.StartsWith("pm", first);
        Assert.DoesNotContain("Get-PnpDevice", first);
        Assert.DoesNotContain("python3", second);
        Assert.Equal(4, server.ChatRequests.Count);
        await vm.CloseAiShellAsync();
        return true;
    }, CancellationToken.None);

    private static async Task InitializeAsync(MainViewModel vm, FakeAiBle ble)
    {
        await vm.InitializeAiShellEnvironmentAsync().WaitAsync(TimeSpan.FromSeconds(10));
        Assert.True(vm.AiShellEnvironmentReady, vm.AiShellStatus);
        ble.ResetTransfers();
    }

    [Fact]
    public Task ContinuingWaitDoesNotExecuteAgain() => _session.Dispatch(async () =>
    {
        await using var server = new FakeLmStudio();
        using var vault = new VaultStore(Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".kdbx"));
        var ble = new FakeAiBle();
        var vm = new MainViewModel(vault, ble, null) { Unlocked = true, AiShellServerAddress = server.Address };
        await vm.OpenAiShellAsync();
        await vm.ConnectAiShellAsync();
        await InitializeAsync(vm, ble);
        typeof(MainViewModel).GetField("_aiShellResultTimeout", BindingFlags.Instance | BindingFlags.NonPublic)!
            .SetValue(vm, TimeSpan.FromMilliseconds(100));
        ble.SuppressResponse = true;
        vm.AiShellPrompt = "test";
        var send = vm.SendAiShellPromptAsync();
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        while (!vm.AiShellTimeoutDecisionVisible) await Task.Delay(10, deadline.Token);
        vm.ContinueAiShellWaiting();
        ble.DeliverResponse();
        await send.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(2, ble.Transfers.Count);
        Assert.Equal(2, server.ChatRequests.Count);
        Assert.False(ble.Pending);
        await vm.CloseAiShellAsync();
        return true;
    }, CancellationToken.None);

    [Fact]
    public Task TimeoutDuringReadCommitsOnlyAsLateResult() => _session.Dispatch(async () =>
    {
        await using var server = new FakeLmStudio();
        using var vault = new VaultStore(Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".kdbx"));
        var ble = new FakeAiBle();
        var vm = new MainViewModel(vault, ble, null) { Unlocked = true, AiShellServerAddress = server.Address };
        await vm.OpenAiShellAsync();
        await vm.ConnectAiShellAsync();
        await InitializeAsync(vm, ble);
        typeof(MainViewModel).GetField("_aiShellResultTimeout", BindingFlags.Instance | BindingFlags.NonPublic)!
            .SetValue(vm, TimeSpan.FromMilliseconds(100));
        ble.BlockRead = true;
        vm.AiShellPrompt = "test";
        var send = vm.SendAiShellPromptAsync();
        await ble.ReadStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        while (!vm.AiShellTimeoutDecisionVisible) await Task.Delay(10, deadline.Token);
        vm.EndAiShellWaiting();
        Assert.True(vm.AiShellAwaitingLateResult);
        Assert.False(vm.CanInitializeAiShellEnvironment);
        ble.ReadGate.TrySetResult();
        await send.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.False(ble.Pending);
        Assert.False(vm.AiShellAwaitingLateResult);
        Assert.Single(server.ChatRequests);
        Assert.Contains(vm.AiShellMessages, item => item.Kind == "result" && item.Text.Contains("spóźniony"));
        await vm.CloseAiShellAsync();
        return true;
    }, CancellationToken.None);

    [Fact]
    public Task InterruptedHttpIsRetriedWithoutRepeatingCommand() => _session.Dispatch(async () =>
    {
        await using var server = new FakeLmStudio { TruncateSecondResponse = true };
        using var vault = new VaultStore(Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".kdbx"));
        var ble = new FakeAiBle();
        var vm = new MainViewModel(vault, ble, null) { Unlocked = true, AiShellServerAddress = server.Address };
        await vm.OpenAiShellAsync();
        await vm.ConnectAiShellAsync();
        await InitializeAsync(vm, ble);
        vm.AiShellPrompt = "test";
        await vm.SendAiShellPromptAsync().WaitAsync(TimeSpan.FromSeconds(5));
        Assert.False(vm.AiShellRetryAvailable);
        var session = (AiShellSession)typeof(MainViewModel)
            .GetField("_aiShellSession", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(vm)!;
        Assert.Equal(900, session.LastUsage!.TotalTokens);
        Assert.False(vm.AiShellWaitingForLlm);
        Assert.Equal(2, ble.Transfers.Count);
        Assert.Equal(3, server.ChatRequests.Count);
        Assert.Equal(server.ChatRequests[1], server.ChatRequests[2]);
        Assert.Contains(vm.AiShellMessages, item => item.Kind == "technical" && item.Text.Contains("próba 1/3 za 1 s"));
        await vm.CloseAiShellAsync();
        return true;
    }, CancellationToken.None);

    [Fact]
    public Task ExhaustedHttpRetriesAllowManualRetryWithoutRepeatingCommand() => _session.Dispatch(async () =>
    {
        await using var server = new FakeLmStudio { TruncateFromSecondCount = 4 };
        using var vault = new VaultStore(Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".kdbx"));
        var ble = new FakeAiBle();
        var vm = new MainViewModel(vault, ble, null) { Unlocked = true, AiShellServerAddress = server.Address };
        await vm.OpenAiShellAsync();
        await vm.ConnectAiShellAsync();
        await InitializeAsync(vm, ble);
        vm.AiShellPrompt = "test";
        await vm.SendAiShellPromptAsync().WaitAsync(TimeSpan.FromSeconds(20));
        Assert.True(vm.AiShellRetryAvailable);
        Assert.True(vm.AiShellEnvironmentReady);
        Assert.Equal(5, server.ChatRequests.Count);
        Assert.All(server.ChatRequests.Skip(2), request => Assert.Equal(server.ChatRequests[1], request));
        Assert.Equal(3, vm.AiShellMessages.Count(item => item.Kind == "technical" && item.Text.Contains("[http-retry]")));
        await vm.RetryAiShellAsync().WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal(server.ChatRequests[1], server.ChatRequests[5]);
        Assert.Equal(2, ble.Transfers.Count);
        Assert.Single(vm.AiShellMessages, item => item.Kind == "command");
        Assert.Single(vm.AiShellMessages, item => item.Kind == "user");
        Assert.False(vm.AiShellRetryAvailable);
        await vm.CloseAiShellAsync();
        return true;
    }, CancellationToken.None);

    [Fact]
    public Task StopDuringHttpRetryCancelsDelayAndPreservesSession() => _session.Dispatch(async () =>
    {
        await using var server = new FakeLmStudio { TruncateFromSecondCount = 4 };
        using var vault = new VaultStore(Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".kdbx"));
        var ble = new FakeAiBle();
        var vm = new MainViewModel(vault, ble, null) { Unlocked = true, AiShellServerAddress = server.Address };
        await vm.OpenAiShellAsync();
        await vm.ConnectAiShellAsync();
        await InitializeAsync(vm, ble);
        vm.AiShellPrompt = "test";
        var send = vm.SendAiShellPromptAsync();
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        while (!vm.AiShellMessages.Any(item => item.Text.Contains("[http-retry]")))
            await Task.Delay(10, deadline.Token);
        Assert.True(vm.AiShellStopVisible);
        vm.StopAiShell();
        await send.WaitAsync(TimeSpan.FromMilliseconds(800));
        Assert.Equal(2, server.ChatRequests.Count);
        Assert.Equal(2, ble.Transfers.Count);
        Assert.True(vm.AiShellEnvironmentReady);
        Assert.True(vm.CanSendAiShellPrompt);
        Assert.Contains(vm.AiShellMessages, item => item.Text == "Praca modelu zatrzymana przez użytkownika");
        server.TruncateFromSecondCount = 0;
        vm.AiShellPrompt = "Kontynuuj";
        await vm.SendAiShellPromptAsync().WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal(3, server.ChatRequests.Count);
        Assert.Equal(2, ble.Transfers.Count);
        Assert.Contains("Wynik wykonania polecenia przez terminal", server.ChatRequests[2]);
        await vm.CloseAiShellAsync();
        return true;
    }, CancellationToken.None);

    [Fact]
    public async Task IncompleteModelResponseIsNotAccepted()
    {
        await using var server = new FakeLmStudio { IncompleteFirstResponse = true };
        using var client = new LmStudioClient();
        using var session = new AiShellSession(client);
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            session.RequestAsync(server.Address, null, "test-model", AiShellKind.PowerShell, "test", CancellationToken.None));
        Assert.Contains("niekompletna", error.Message);
        Assert.Single(session.History);
        Assert.Null(session.LastUsage);
    }

    [Theory]
    [InlineData(401, "unauthorized")]
    [InlineData(400, "context length exceeded")]
    [InlineData(422, "invalid configuration")]
    public async Task ApiErrorsAreNotRetried(int status, string message)
    {
        await using var server = new FakeLmStudio { ChatStatus = status, ChatError = message };
        using var client = new LmStudioClient();
        using var session = new AiShellSession(client);
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            session.RequestAsync(server.Address, null, "test-model", AiShellKind.PowerShell, "test", CancellationToken.None));
        Assert.Single(server.ChatRequests);
        Assert.Single(session.History);
    }

    [Theory]
    [InlineData(0, "ready")]
    [InlineData(1, "ready")]
    [InlineData(0, "no-response")]
    [InlineData(1, "disconnect")]
    [InlineData(0, "emergency")]
    [InlineData(1, "natural")]
    public Task StopIsContextualAndRequiresCurrentPromptFrame(int shell, string scenario) => _session.Dispatch(async () =>
    {
        await using var server = new FakeLmStudio
            { ExecuteSecondRequest = true, BlockSecondResponse = scenario == "ready" };
        using var vault = new VaultStore(Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".kdbx"));
        var ble = new FakeAiBle();
        var vm = new MainViewModel(vault, ble, null)
            { Unlocked = true, AiShellServerAddress = server.Address, AiShellKindIndex = shell };
        await vm.OpenAiShellAsync();
        await vm.ConnectAiShellAsync();
        await InitializeAsync(vm, ble);
        ble.SuppressResponse = true;
        vm.AiShellPrompt = "test";
        var send = vm.SendAiShellPromptAsync();
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        while (!vm.AiShellCommandStatusVisible) await Task.Delay(10, deadline.Token);
        Assert.Equal("00:00", vm.AiShellCommandStatus);
        var frame = ble.CreateResponse("__PASSMGR_INTERRUPTED_AT_PROMPT__");
        var rows = vm.AiShellRows.Count;
        if (scenario == "ready")
        {
            while (vm.AiShellCommandStatus == "00:00") await Task.Delay(20, deadline.Token);
            Assert.Equal(rows, vm.AiShellRows.Count);
        }
        var stop = (Action)typeof(MainViewModel).GetMethod("CaptureAiShellShortStop",
            BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(vm, null)!;
        if (scenario == "natural")
        {
            ble.SuppressResponse = false;
            ble.DeliverResponse();
            await send.WaitAsync(deadline.Token);
            stop();
            Assert.Equal(0, ble.InterruptCount);
            Assert.DoesNotContain(vm.AiShellMessages, item => item.Text.Contains("user_cancelled"));
        }
        else
        {
            if (scenario == "ready")
                ble.OnInterrupt = () =>
                {
                    if (ble.InterruptCount == 1)
                        ble.DeliverFrame("__PASSMGR_INTERRUPTED_AT_PROMPT____PASSMGR_EOT_abcdef__\n");
                    if (ble.InterruptCount == 2)
                    {
                        ble.SuppressResponse = false;
                        ble.DeliverFrame(frame);
                    }
                };
            if (scenario == "disconnect") ble.OnInterrupt = ble.Disconnect;
            stop();
            Assert.Equal("Przerywanie polecenia…", vm.AiShellCommandStatus);
            while (ble.InterruptCount == 0) await Task.Delay(10, deadline.Token);
            if (scenario == "emergency") vm.EmergencyStopAiShell();
            if (scenario == "ready")
            {
                await server.SecondChatReceived.Task.WaitAsync(deadline.Token);
                ble.DeliverFrame(frame);
                server.SecondResponseGate.TrySetResult();
            }
            await send.WaitAsync(deadline.Token);
            if (scenario == "emergency")
            {
                ble.DeliverFrame(frame);
                await Task.Delay(1250, deadline.Token);
                Assert.Single(server.ChatRequests);
                Assert.Equal(2, ble.InterruptCount); // One short-stop attempt, one emergency attempt.
                Assert.False(vm.CanSendAiShellPrompt);
            }
            else
            {
                var ready = scenario == "ready";
                var cancellation = Assert.Single(vm.AiShellMessages, x => x.Kind == "result" &&
                    x.Text.Contains("user_cancelled"));
                using var result = JsonDocument.Parse(cancellation.Text);
                Assert.Equal(ready, result.RootElement.GetProperty("shell_ready").GetBoolean());
                if (ready) Assert.True(result.RootElement.GetProperty("elapsed_ms").GetInt64() >= 900);
                Assert.Equal(ready ? 3 : 2, server.ChatRequests.Count);
                Assert.Equal(ready ? 4 : 2, ble.Transfers.Count);
                Assert.Equal(scenario == "no-response" ? 5 : ready ? 2 : 1, ble.InterruptCount);
                Assert.Equal(ready, vm.AiShellEnvironmentReady);
                Assert.Equal(scenario != "disconnect", vm.CanSendAiShellPrompt);
                if (scenario == "no-response")
                {
                    Assert.Empty(ble.ConsoleClears);
                    vm.AiShellPrompt = "Kontynuuj rozmowę bez wykonywania poleceń";
                    await vm.SendAiShellPromptAsync().WaitAsync(deadline.Token);
                    Assert.Equal(3, server.ChatRequests.Count);
                    Assert.Equal(2, ble.Transfers.Count);
                }
            }
        }
        Assert.True(vm.AiShellOpen);
        Assert.False(vm.AiShellCommandStatusVisible);
        Assert.Equal(ble.ActiveDeviceId, ble.PinnedDevice);
        await vm.CloseAiShellAsync();
        return true;
    }, CancellationToken.None);

    [Theory]
    [InlineData(0, true, "Clear-Host")]
    [InlineData(1, true, "clear 2>/dev/null||:")]
    [InlineData(1, false, "clear 2>/dev/null||:")]
    public Task CanSendAgainAfterRepeatedInterruptsAndModelWait(int shell, bool clearConsole, string expectedClear) =>
        _session.Dispatch(async () =>
        {
            await using var server = new FakeLmStudio
            {
                ActionForRequest = count => count switch
                {
                    1 or 3 or 4 => "execute",
                    2 or 5 => "wait",
                    _ => "finish"
                }
            };
            using var vault = new VaultStore(Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".kdbx"));
            var ble = new FakeAiBle();
            var vm = new MainViewModel(vault, ble, null)
            {
                Unlocked = true, AiShellServerAddress = server.Address, AiShellKindIndex = shell,
                ClearAiShellConsole = clearConsole
            };
            await vm.OpenAiShellAsync();
            await vm.ConnectAiShellAsync();
            await InitializeAsync(vm, ble);
            using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(15));
            ble.SuppressResponse = true;
            for (var turn = 0; turn < 2; turn++)
            {
                vm.AiShellPrompt = "Wiadomość " + turn;
                var send = vm.SendAiShellPromptAsync();
                var expectedTransfers = turn == 0 ? 2 : 4;
                while (ble.Transfers.Count < expectedTransfers || !vm.AiShellCommandStatusVisible)
                    await Task.Delay(10, deadline.Token);
                var ack = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                ble.InterruptAck = ack.Task;
                ble.OnInterrupt = () =>
                {
                    if (turn == 1) ble.SuppressResponse = false;
                    ble.DeliverFrame(ble.CreateResponse("__PASSMGR_INTERRUPTED_AT_PROMPT__"));
                };
                vm.StopAiShell();
                while (ble.Pending || ble.InterruptCount <= turn)
                    await Task.Delay(10, deadline.Token);
                Assert.Equal(clearConsole ? turn : 0, ble.ConsoleClears.Count);
                Assert.False(vm.CanSendAiShellPrompt);
                ack.SetResult();
                await send.WaitAsync(deadline.Token);
                Assert.True(vm.AiShellEnvironmentReady);
                Assert.True(vm.CanSendAiShellPrompt);
                Assert.False(vm.AiShellAgentRunning);
                Assert.Equal("Oczekiwanie na decyzję użytkownika.", vm.AiShellStatus);
            }
            Assert.Equal(5, server.ChatRequests.Count);
            Assert.Equal(6, ble.Transfers.Count); // The model's second post-stop response executes a command.
            Assert.Equal(clearConsole ? 2 : 0, ble.ConsoleClears.Count);
            Assert.All(ble.ConsoleClears, clear => Assert.Equal(expectedClear, clear));
            vm.AiShellPrompt = "Jeszcze jedna wiadomość";
            await vm.SendAiShellPromptAsync().WaitAsync(deadline.Token);
            Assert.Equal(6, server.ChatRequests.Count);
            Assert.Equal(2, vm.AiShellMessages.Count(item => item.Kind == "result" && item.Text.Contains("user_cancelled")));
            await vm.CloseAiShellAsync();
            return true;
        }, CancellationToken.None);

    [Theory]
    [InlineData("connecting")]
    [InlineData("llm")]
    [InlineData("hid")]
    [InlineData("waiting")]
    [InlineData("initialization")]
    public Task EmergencyStopCancelsActiveStageWithoutResuming(string stage) => _session.Dispatch(async () =>
    {
        await using var server = new FakeLmStudio { BlockModelList = stage == "connecting" };
        using var vault = new VaultStore(Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".kdbx"));
        var ble = new FakeAiBle();
        var vm = new MainViewModel(vault, ble, null) { Unlocked = true, AiShellServerAddress = server.Address };
        await vm.OpenAiShellAsync();
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var active = vm.ConnectAiShellAsync();
        string? lateFrame = null;
        switch (stage)
        {
            case "connecting":
                await server.ModelListRequested.Task.WaitAsync(deadline.Token);
                break;
            case "initialization":
                await active;
                ble.SuppressResponse = true;
                active = vm.InitializeAiShellEnvironmentAsync();
                while (ble.Transfers.Count != 2) await Task.Delay(10, deadline.Token);
                lateFrame = ble.CreateResponse();
                break;
            default:
                await active;
                await InitializeAsync(vm, ble);
                ble.SuppressResponse = stage == "waiting";
                server.BlockSecondResponse = stage == "llm";
                if (stage == "hid") ble.OnFirstSend = vm.EmergencyStopAiShell;
                vm.AiShellPrompt = "test";
                active = vm.SendAiShellPromptAsync();
                if (stage == "llm") await server.SecondChatReceived.Task.WaitAsync(deadline.Token);
                if (stage == "waiting")
                {
                    while (!vm.AiShellCommandStatusVisible) await Task.Delay(10, deadline.Token);
                    lateFrame = ble.CreateResponse();
                }
                break;
        }
        if (stage != "hid") vm.EmergencyStopAiShell();
        await active.WaitAsync(deadline.Token);
        var transfers = ble.Transfers.Count;
        var requests = server.ChatRequests.Count;
        if (lateFrame is not null) ble.DeliverFrame(lateFrame);
        server.ModelListGate.TrySetResult();
        server.SecondResponseGate.TrySetResult();
        await Task.Delay(150, deadline.Token);
        Assert.Equal(transfers, ble.Transfers.Count);
        Assert.Equal(requests, server.ChatRequests.Count);
        Assert.Equal(stage is "waiting" or "initialization" ? 1 : 0, ble.InterruptCount);
        Assert.Equal(stage == "llm", vm.CanSendAiShellPrompt);
        Assert.True(vm.AiShellOpen);
        Assert.False(vm.AiShellStopVisible);
        Assert.False(vm.AiShellAgentRunning);
        Assert.False(vm.AiShellBusy);
        await vm.CloseAiShellAsync();
        return true;
    }, CancellationToken.None);

    [Theory]
    [InlineData(167, "02:47")]
    [InlineData(3599, "59:59")]
    [InlineData(3600, "01:00:00")]
    [InlineData(90061, "25:01:01")]
    public void FormatsElapsedTimeWithoutWrappingAtOneDay(int seconds, string expected) =>
        Assert.Equal(expected, typeof(MainViewModel).GetMethod("FormatAiShellElapsed",
            BindingFlags.Static | BindingFlags.NonPublic)!.Invoke(null, [TimeSpan.FromSeconds(seconds)]));

    [Theory]
    [InlineData("result")]
    [InlineData("frame")]
    [InlineData("timeout")]
    [InlineData("late")]
    public Task CloseCancelsReceiverAndRejectsDataFromPreviousExecution(string state) => _session.Dispatch(async () =>
    {
        await using var server = new FakeLmStudio { ExecuteSecondRequest = true };
        using var vault = new VaultStore(Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".kdbx"));
        var ble = new FakeAiBle();
        var vm = new MainViewModel(vault, ble, null) { Unlocked = true, AiShellServerAddress = server.Address };
        await vm.OpenAiShellAsync();
        await vm.ConnectAiShellAsync();
        await InitializeAsync(vm, ble);
        var timeout = typeof(MainViewModel).GetField("_aiShellResultTimeout", BindingFlags.Instance | BindingFlags.NonPublic)!;
        if (state is "timeout" or "late") timeout.SetValue(vm, TimeSpan.FromMilliseconds(100));

        ble.SuppressResponse = true;
        vm.AiShellPrompt = "poprzednia sesja";
        var first = vm.SendAiShellPromptAsync();
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(8));
        while (ble.Transfers.Count < 2) await Task.Delay(10, deadline.Token);
        var previousFrame = ble.CreateResponse("wynik ze starej sesji");
        if (state == "frame")
        {
            ble.BlockRead = true;
            ble.DeliverFrame(previousFrame);
            await ble.ReadStarted.Task.WaitAsync(deadline.Token);
        }
        if (state is "timeout" or "late")
        {
            while (!vm.AiShellTimeoutDecisionVisible) await Task.Delay(10, deadline.Token);
            if (state == "late")
            {
                vm.EndAiShellWaiting();
                await first.WaitAsync(deadline.Token);
                Assert.True(vm.AiShellAwaitingLateResult);
            }
        }

        ble.BlockDisable = true;
        await vm.CloseAiShellAsync().WaitAsync(TimeSpan.FromMilliseconds(400));
        Assert.False(vm.AiShellOpen);
        Assert.False(vm.AiShellAwaitingLateResult);
        Assert.False(vm.AiShellTimeoutDecisionVisible);
        ble.DisableGate.TrySetResult();
        await first.WaitAsync(deadline.Token);
        await vm.OpenAiShellAsync().WaitAsync(deadline.Token);
        Assert.True(vm.AiShellOpen);
        await vm.ConnectAiShellAsync().WaitAsync(deadline.Token);
        ble.SuppressResponse = false;
        ble.BlockRead = false;
        ble.ResetTransfers();
        ble.DeliverFrame(previousFrame);
        await InitializeAsync(vm, ble);
        timeout.SetValue(vm, TimeSpan.FromSeconds(5));

        ble.SuppressResponse = true;
        vm.AiShellPrompt = "nowa sesja";
        var next = vm.SendAiShellPromptAsync();
        while (ble.Transfers.Count < 2) await Task.Delay(10, deadline.Token);
        ble.DeliverFrame(previousFrame);
        while (ble.Pending) await Task.Delay(10, deadline.Token);
        ble.DeliverFrame("nieoznaczony fragment poprzedniego wyniku");
        while (ble.Pending) await Task.Delay(10, deadline.Token);
        ble.DeliverResponse();
        await next.WaitAsync(deadline.Token);
        Assert.Equal("wynik testowy\n", Assert.Single(vm.AiShellMessages, m => m.Kind == "result").Text);
        Assert.Equal(3, server.ChatRequests.Count);
        await vm.CloseAiShellAsync();
        return true;
    }, CancellationToken.None);

    [Fact]
    public Task CloseCancelsPendingHttpReplyAndPermitsNewSession() => _session.Dispatch(async () =>
    {
        await using var server = new FakeLmStudio { BlockSecondResponse = true };
        using var vault = new VaultStore(Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".kdbx"));
        var ble = new FakeAiBle();
        var vm = new MainViewModel(vault, ble, null) { Unlocked = true, AiShellServerAddress = server.Address };
        await vm.OpenAiShellAsync();
        await vm.ConnectAiShellAsync();
        await InitializeAsync(vm, ble);
        vm.AiShellPrompt = "test";
        var send = vm.SendAiShellPromptAsync();
        await server.SecondChatReceived.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.True(vm.AiShellWaitingForLlm);
        await vm.CloseAiShellAsync().WaitAsync(TimeSpan.FromMilliseconds(400));
        await send.WaitAsync(TimeSpan.FromSeconds(2)); // Server still hasn't replied.
        Assert.False(vm.AiShellOpen);
        Assert.False(vm.AiShellWaitingForLlm);
        await vm.OpenAiShellAsync();
        server.SecondResponseGate.TrySetResult();
        await vm.ConnectAiShellAsync().WaitAsync(TimeSpan.FromSeconds(5));
        Assert.True(vm.AiShellConnected);
        Assert.DoesNotContain(vm.AiShellMessages, message => message.Kind is "model" or "result");
        await vm.CloseAiShellAsync();
        return true;
    }, CancellationToken.None);

    [Fact]
    public Task CloseCancelsModelListRequestWithoutEnablingReceiver() => _session.Dispatch(async () =>
    {
        await using var server = new FakeLmStudio { BlockModelList = true };
        using var vault = new VaultStore(Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".kdbx"));
        var ble = new FakeAiBle();
        var vm = new MainViewModel(vault, ble, null) { Unlocked = true, AiShellServerAddress = server.Address };
        await vm.OpenAiShellAsync();
        var connect = vm.ConnectAiShellAsync();
        await server.ModelListRequested.Task.WaitAsync(TimeSpan.FromSeconds(5));
        await vm.CloseAiShellAsync().WaitAsync(TimeSpan.FromMilliseconds(400));
        await connect.WaitAsync(TimeSpan.FromSeconds(2));
        Assert.False(vm.AiShellOpen);
        Assert.False(ble.Enabled);
        Assert.Empty(vm.AiShellModels);
        server.ModelListGate.TrySetResult();
        await vm.OpenAiShellAsync();
        await vm.ConnectAiShellAsync().WaitAsync(TimeSpan.FromSeconds(5));
        Assert.True(vm.AiShellConnected);
        await vm.CloseAiShellAsync();
        return true;
    }, CancellationToken.None);

    [Fact]
    public Task DisconnectWhileWaitingPreventsAnotherInitialization() => _session.Dispatch(async () =>
    {
        await using var server = new FakeLmStudio();
        using var vault = new VaultStore(Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".kdbx"));
        var ble = new FakeAiBle();
        var vm = new MainViewModel(vault, ble, null) { Unlocked = true, AiShellServerAddress = server.Address };
        await vm.OpenAiShellAsync();
        await vm.ConnectAiShellAsync();
        await InitializeAsync(vm, ble);
        ble.SuppressResponse = true;
        vm.AiShellPrompt = "test";
        var send = vm.SendAiShellPromptAsync();
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        while (ble.Transfers.Count < 2) await Task.Delay(10, deadline.Token);
        ble.Disconnect();
        await send.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.False(vm.AiShellEnvironmentReady);
        Assert.False(vm.CanInitializeAiShellEnvironment);
        Assert.False(vm.CanSendAiShellPrompt);
        await vm.CloseAiShellAsync();
        return true;
    }, CancellationToken.None);

    [Fact]
    public Task ManualDongleSelectionIsBlockedDuringSessionAndAllowedAfterClose() => _session.Dispatch(async () =>
    {
        using var vault = new VaultStore(Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".kdbx"));
        var ble = new FakeAiBle();
        var vm = new MainViewModel(vault, ble, null) { Unlocked = true };
        var other = new HidDeviceStatus("other", "Other dongle", -50, Available: true, Active: false);

        await vm.OpenAiShellAsync();
        await vm.SelectHidDeviceAsync(other);
        Assert.Equal("legacy", ble.ActiveDevice);
        Assert.Equal("legacy", ble.PinnedDevice);

        await vm.CloseAiShellAsync();
        await vm.SelectHidDeviceAsync(other);
        Assert.Null(ble.PinnedDevice);
        Assert.Equal("other", ble.ActiveDevice);
        return true;
    }, CancellationToken.None);

    [Fact]
    public Task IdleSessionPinsTheDongleUntilVaultLocksEvenWhenCleanupFails() => _session.Dispatch(async () =>
    {
        using var vault = new VaultStore(Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".kdbx"));
        var ble = new FakeAiBle { FailDisable = true };
        var vm = new MainViewModel(vault, ble, null) { Unlocked = true };

        await vm.OpenAiShellAsync();
        Assert.Equal("legacy", ble.PinnedDevice);
        Assert.True(vm.AiShellOpen);

        vm.Unlocked = false;
        Assert.False(vm.AiShellOpen);
        Assert.Null(ble.PinnedDevice);
        Assert.Equal(1, ble.UnpinCount);
        return true;
    }, CancellationToken.None);

    [Fact]
    public Task DisconnectWhileWaitingForModelKeepsPinAndDoesNotResumeExecution() => _session.Dispatch(async () =>
    {
        await using var server = new FakeLmStudio { BlockSecondResponse = true, ExecuteSecondRequest = true };
        using var vault = new VaultStore(Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".kdbx"));
        var ble = new FakeAiBle();
        var vm = new MainViewModel(vault, ble, null) { Unlocked = true, AiShellServerAddress = server.Address };
        await vm.OpenAiShellAsync();
        await vm.ConnectAiShellAsync();
        await InitializeAsync(vm, ble);
        vm.AiShellPrompt = "test";
        var send = vm.SendAiShellPromptAsync();
        await server.SecondChatReceived.Task.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal("legacy", ble.PinnedDevice);

        ble.Disconnect();
        await send.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.True(vm.AiShellOpen);
        Assert.Equal("legacy", ble.PinnedDevice);
        ble.Reconnect();
        server.SecondResponseGate.TrySetResult();
        Assert.Equal(2, ble.Transfers.Count);
        Assert.False(vm.AiShellRetryAvailable);

        await vm.CloseAiShellAsync();
        Assert.Null(ble.PinnedDevice);
        Assert.Equal(1, ble.UnpinCount);
        return true;
    }, CancellationToken.None);

    [Fact]
    public Task DeniedCommandIsReportedAndNextCommandRequiresItsOwnApproval() => _session.Dispatch(async () =>
    {
        await using var server = new FakeLmStudio
        {
            ExecuteSecondRequest = true, SecondCommand = "Write-Output 'alternative'", BlockSecondResponse = true
        };
        using var vault = new VaultStore(Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".kdbx"));
        var ble = new FakeAiBle();
        var vm = new MainViewModel(vault, ble, null)
            { Unlocked = true, AiShellServerAddress = server.Address, AutoApproveAiShellCommands = false };
        await vm.OpenAiShellAsync();
        await vm.ConnectAiShellAsync();
        await InitializeAsync(vm, ble);
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        vm.AiShellPrompt = "test";
        var send = vm.SendAiShellPromptAsync();
        await WaitForApprovalAsync(vm, deadline.Token);
        var session = (AiShellSession)typeof(MainViewModel)
            .GetField("_aiShellSession", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(vm)!;
        Assert.Equal(AiShellSession.State.AwaitingCommandApproval, session.CurrentState);
        Assert.Equal("Akceptuj", vm.AiShellSendButtonText);
        Assert.True(vm.CanUseAiShellSendButton);
        Assert.True(vm.AiShellStopVisible);
        Assert.False(vm.AiShellCommandStatusVisible);
        Assert.Equal("Write-Output 'test'", Assert.Single(vm.AiShellMessages, item => item.Kind == "command").Text);
        Assert.Empty(ble.Transfers);

        vm.StopAiShell();
        await server.SecondChatReceived.Task.WaitAsync(deadline.Token);
        Assert.Equal(AiShellSession.State.WaitingForLlm, session.CurrentState);
        Assert.Equal("Wyślij", vm.AiShellSendButtonText);
        Assert.False(vm.CanUseAiShellSendButton);
        Assert.True(vm.AiShellOpen);
        Assert.True(Assert.Single(vm.AiShellMessages, item => item.Kind == "command").DeniedByUser);
        using var request = JsonDocument.Parse(server.ChatRequests[1]);
        Assert.Contains(request.RootElement.GetProperty("messages").EnumerateArray(), message =>
            message.GetProperty("role").GetString() == "user" &&
            message.GetProperty("content").GetString() == "Command execution denied by the user. The command was not executed.");
        Assert.Empty(ble.Transfers);
        Assert.Equal(0, ble.InterruptCount);

        ble.BlockCommit = true;
        server.SecondResponseGate.TrySetResult();
        await WaitForApprovalAsync(vm, deadline.Token);
        Assert.Empty(ble.Transfers);
        await vm.SendAiShellPromptAsync();
        await vm.SendAiShellPromptAsync();
        await ble.CommitStarted.Task.WaitAsync(deadline.Token);
        Assert.Equal("Wyślij", vm.AiShellSendButtonText);
        Assert.Equal(AiShellSession.State.WaitingForEot, session.CurrentState);
        Assert.True(vm.AiShellCommandStatusVisible);
        Assert.True(vm.AiShellStopVisible);
        Assert.Equal(2, ble.Transfers.Count);

        ble.CommitGate.TrySetResult();
        await send.WaitAsync(deadline.Token);
        Assert.Equal(AiShellSession.State.Ready, session.CurrentState);
        Assert.True(vm.CanSendAiShellPrompt);
        Assert.False(vm.AiShellStopVisible);
        Assert.Equal(2, ble.Transfers.Count);
        Assert.Equal(3, server.ChatRequests.Count);
        await vm.CloseAiShellAsync();
        return true;
    }, CancellationToken.None);

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public Task PendingApprovalCannotSurviveCloseOrDisconnect(bool close) => _session.Dispatch(async () =>
    {
        await using var server = new FakeLmStudio();
        using var vault = new VaultStore(Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".kdbx"));
        var ble = new FakeAiBle();
        var vm = new MainViewModel(vault, ble, null)
            { Unlocked = true, AiShellServerAddress = server.Address, AutoApproveAiShellCommands = false };
        await vm.OpenAiShellAsync();
        await vm.ConnectAiShellAsync();
        await InitializeAsync(vm, ble);
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        vm.AiShellPrompt = "test";
        var send = vm.SendAiShellPromptAsync();
        await WaitForApprovalAsync(vm, deadline.Token);

        if (close)
            await vm.CloseAiShellAsync();
        else
            ble.Disconnect();

        await send.WaitAsync(deadline.Token);
        Assert.Empty(ble.Transfers);
        Assert.Equal(!close, vm.AiShellOpen);
        Assert.False(vm.AiShellAwaitingCommandApproval);
        Assert.False(vm.AiShellStopVisible);
        Assert.Equal("Wyślij", vm.AiShellSendButtonText);
        if (close)
            await vm.OpenAiShellAsync();
        else
            ble.Reconnect();
        await vm.ConnectAiShellAsync();
        await InitializeAsync(vm, ble);
        await vm.SendAiShellPromptAsync();
        Assert.True(vm.CanSendAiShellPrompt);
        Assert.Empty(ble.Transfers);
        Assert.Equal(0, ble.InterruptCount);
        Assert.Single(server.ChatRequests);
        await vm.CloseAiShellAsync();
        return true;
    }, CancellationToken.None);

    private static async Task WaitForApprovalAsync(MainViewModel vm, CancellationToken cancellationToken)
    {
        while (!vm.AiShellAwaitingCommandApproval)
            await Task.Delay(10, cancellationToken);
    }


    private sealed class FakeAiBle : IBleService
    {
        private byte[]? _body;
        private uint _frameId = 6;
        public event Action<string, bool>? StateChanged;
        public event Action<RxEvent>? RxEventReceived;
        public string Status => "Gotowy";
        public bool Connected { get; set; } = true;
        public bool IsConnected => Connected;
        public string ActiveDeviceId => ActiveDevice;
        public string ActiveDevice { get; set; } = "legacy";
        public bool SupportsUsbRx => true;
        public KeyIntervalCapabilities KeyIntervalCapabilities => IntervalCapabilities;
        public KeyIntervalCapabilities IntervalCapabilities { get; set; } = new(10, 25, 40);
        public bool Enabled { get; set; }
        public int PartialBytes { get; set; }
        public bool BlockCommit { get; set; }
        public bool BlockRead { get; set; }
        public bool BlockDisable { get; set; }
        public bool FailDisable { get; set; }
        public bool FailLed { get; init; }
        public List<(string, bool)> LedChanges { get; } = new();
        public Task SetAiShellLedAsync(string deviceId, bool active, CancellationToken cancellationToken)
        {
            LedChanges.Add((deviceId, active));
            return FailLed ? Task.FromException(new InvalidOperationException("LED unavailable")) : Task.CompletedTask;
        }
        public string? PinnedDevice { get; private set; }
        public int UnpinCount { get; private set; }
        public bool TryPinActiveDevice(string deviceId)
        {
            if (!Connected || PinnedDevice is not null || deviceId != ActiveDevice) return false;
            PinnedDevice = deviceId;
            return true;
        }
        public void UnpinActiveDevice()
        {
            PinnedDevice = null;
            UnpinCount++;
        }
        public TaskCompletionSource DisableGate { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource ReadStarted { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource ReadGate { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public bool IncludeEot { get; set; } = true;
        public bool CorruptCrc { get; set; }
        public bool FailCommit { get; set; }
        public bool SuppressResponse { get; set; }
        public bool WrongReady { get; set; }
        public bool OversizedResult { get; set; }
        public string? RxErrorOnReply { get; set; }
        public bool Pending { get; private set; }
        public Action? OnFirstSend { get; set; }
        public Action? OnInterrupt { get; set; }
        public Task InterruptAck { get; set; } = Task.CompletedTask;
        public List<string> ConsoleClears { get; } = new();
        public int InterruptCount { get; private set; }
        public List<ParsedTextTransfer> Transfers { get; } = new();
        public List<int> Intervals { get; } = new();
        public TaskCompletionSource CommitStarted { get; private set; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource CommitGate { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public void ResetTransfers()
        {
            Transfers.Clear();
            Intervals.Clear();
            CommitStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        }
        public void Emit(RxEvent receiveEvent) => RxEventReceived?.Invoke(receiveEvent);
        public void Disconnect()
        {
            Connected = false;
            StateChanged?.Invoke("BLE disconnected", false);
        }
        public Task SelectDeviceAsync(string deviceId)
        {
            ActiveDevice = deviceId;
            return Task.CompletedTask;
        }
        public void Reconnect()
        {
            Connected = true;
            StateChanged?.Invoke("BLE connected", true);
        }
        public Task<string> TypeAsync(string username, string password, bool passwordOnly = false) => Task.FromResult("");
        public string? QuickActionCompatibilityError(IReadOnlyList<QuickActionStep> steps) => null;
        public Task<string> TypeQuickActionAsync(IReadOnlyList<QuickActionStep> steps) => Task.FromResult("");
        public Task CancelTypingAsync() => Task.CompletedTask;
        public Task<string> EnableUsbRxAsync(CancellationToken token) { Enabled = true; return Task.FromResult("rx_enabled"); }
        public async Task<string> DisableUsbRxAsync(CancellationToken token)
        {
            if (BlockDisable) await DisableGate.Task.WaitAsync(token);
            if (FailDisable) throw new InvalidOperationException("Receiver teardown failed.");
            Enabled = false;
            Pending = false;
            return "rx_disabled";
        }
        public Task<string> CancelUsbRxAsync(CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            Pending = false;
            PartialBytes = 0;
            return Task.FromResult("rx_cancelled");
        }
        public Task<RxStatus> ReadUsbRxStatusAsync(CancellationToken token) =>
            Task.FromResult(new RxStatus(Enabled, PartialBytes > 0, Pending, Pending ? _frameId : null,
                PartialBytes > 0 ? PartialBytes : null, Pending ? _body!.Length : null,
                Pending ? FrameCrc() : null));

        public Task SendTextAsync(ParsedTextTransfer text, int intervalMs, string expectedDeviceId,
            IProgress<int> progress, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (text.Items is [{ Step: { Type: QuickActionStepType.Shortcut, Key: "C" } step }])
            {
                Assert.Equal(new[] { "CTRL" }, step.Modifiers);
                InterruptCount++;
                OnInterrupt?.Invoke();
                return InterruptAck.WaitAsync(cancellationToken);
            }
            var line = string.Concat(text.Items.Select(item => item.Step.Text));
            if (line is "Clear-Host" or "clear 2>/dev/null||:")
            {
                Assert.Equal("ENTER", text.Items[^1].Step.Key);
                ConsoleClears.Add(line);
                return Task.CompletedTask;
            }
            Transfers.Add(text);
            Intervals.Add(intervalMs);
            if (Transfers.Count % 2 == 1)
            {
                OnFirstSend?.Invoke();
                return Task.CompletedTask;
            }
            if (RxErrorOnReply is not null)
            {
                RxEventReceived?.Invoke(new RxEvent("rxError", null, null, null, RxErrorOnReply));
                return Task.CompletedTask;
            }
            if (SuppressResponse) return Task.CompletedTask;
            DeliverResponse();
            return Task.CompletedTask;
        }

        public void DeliverResponse() => DeliverFrame(CreateResponse());

        public string CreateResponse(string? body = null)
        {
            var wrapper = string.Concat(Transfers[^2].Items.Select(item => item.Step.Text));
            var ids = Regex.Matches(wrapper, @"'([0-9a-fA-F]{24})'");
            if (ids.Count == 0) throw new InvalidOperationException("Brak identyfikatora EOT.");
            var id = ids[^1].Groups[1].Value;
            var marker = "__PASSMGR_EOT_" + id + "__";
            var isInitialization = wrapper.StartsWith("if", StringComparison.Ordinal);
            var result = isInitialization
                ? (WrongReady ? "WRONG_READY" : "PASSMGR_READY_" + id) +
                  (wrapper.StartsWith("if builtin type ", StringComparison.Ordinal) ? "\n[exit code: 0]\n" : "\r\n")
                : OversizedResult ? "__PASSMGR_SIZE_" + id + "__:40000:" +
                  (40000 + Encoding.UTF8.GetByteCount(marker + "\n")) : "wynik testowy\n";
            if (!isInitialization) OversizedResult = false;
            return (body ?? result) + (IncludeEot ? marker + "\n" : "");
        }

        public void DeliverFrame(string frame)
        {
            _body = Encoding.UTF8.GetBytes(frame);
            Pending = true;
            RxEventReceived?.Invoke(new RxEvent("rxReady", ++_frameId, _body.Length, FrameCrc(), null));
        }

        private uint FrameCrc() => ReceiveBuffer.Crc32(_body!) ^ (CorruptCrc ? 1u : 0u);

        public async Task<RxReadChunk> ReadUsbRxChunkAsync(uint id, int offset, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            if (BlockRead)
            {
                ReadStarted.TrySetResult();
                await ReadGate.Task.WaitAsync(token);
            }
            return new RxReadChunk(id, offset, _body!, _body!.Length, true);
        }

        public async Task<string> CommitUsbRxAsync(uint id, int total, uint crc, CancellationToken token)
        {
            CommitStarted.TrySetResult();
            if (BlockCommit) await CommitGate.Task.WaitAsync(token);
            if (FailCommit) throw new InvalidOperationException("Błąd zatwierdzania ramki");
            Pending = false;
            return "rx_committed";
        }
    }

    private sealed class FakeLmStudio : IAsyncDisposable
    {
        private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
        private readonly CancellationTokenSource _stop = new();
        private readonly Task _server;
        public List<string> ChatRequests { get; } = new();
        public List<string> MetadataRequests { get; } = new();
        public string? MetadataResponse { get; set; }
        public bool ContextAfterFirstChat { get; set; }
        public bool OmitUsage { get; set; }
        public bool InvalidUsage { get; set; }
        public bool BlockSecondResponse { get; set; }
        public bool BlockModelList { get; set; }
        public TaskCompletionSource ModelListRequested { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource ModelListGate { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public bool DropSecondResponse { get; set; }
        public bool TruncateSecondResponse { get; set; }
        public int TruncateFromSecondCount { get; set; }
        public bool IncompleteFirstResponse { get; set; }
        public bool InvalidSecondResponse { get; set; }
        public Func<int, string>? ActionForRequest { get; set; }
        public bool ExecuteSecondRequest { get; set; }
        public string SecondCommand { get; set; } = "Write-Output 'test'";
        public bool ExecuteThirdRequest { get; set; }
        public int ChatStatus { get; set; }
        public string ChatError { get; set; } = "";
        public TaskCompletionSource SecondChatReceived { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource SecondResponseGate { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public string Address { get; }

        public FakeLmStudio()
        {
            _listener.Start();
            Address = $"http://127.0.0.1:{((IPEndPoint)_listener.LocalEndpoint).Port}";
            _server = RunAsync();
        }

        private async Task RunAsync()
        {
            while (!_stop.IsCancellationRequested)
            {
                TcpClient client;
                try { client = await _listener.AcceptTcpClientAsync(_stop.Token); }
                catch (OperationCanceledException) when (_stop.IsCancellationRequested) { break; }
                try
                {
                    using var connection = client;
                    using var stream = client.GetStream();
                    var header = new List<byte>();
                    var one = new byte[1];
                    while (true)
                    {
                        if (await stream.ReadAsync(one, _stop.Token) == 0) throw new EndOfStreamException();
                        header.Add(one[0]);
                        var n = header.Count;
                        if (n >= 4 && header[n - 4] == 13 && header[n - 3] == 10 &&
                            header[n - 2] == 13 && header[n - 1] == 10) break;
                    }
                    var headerText = Encoding.ASCII.GetString(header.ToArray());
                    var length = Regex.Match(headerText, @"(?im)^Content-Length:\s*(\d+)\s*$");
                    var body = new byte[length.Success ? int.Parse(length.Groups[1].Value) : 0];
                    await stream.ReadExactlyAsync(body, _stop.Token);
                    string response;
                    if (headerText.StartsWith("GET ", StringComparison.Ordinal) &&
                        headerText.Contains("/api/v1/models ", StringComparison.Ordinal))
                    {
                        MetadataRequests.Add(headerText);
                        response = MetadataResponse ?? (ContextAfterFirstChat && ChatRequests.Count > 0
                            ? """{"models":[{"key":"test-model","loaded_instances":[{"id":"test-model","config":{"context_length":1000}}]}]}"""
                            : """{"models":[{"key":"test-model","max_context_length":999999,"loaded_instances":[]}]}""");
                    }
                    else if (headerText.StartsWith("GET ", StringComparison.Ordinal))
                    {
                        ModelListRequested.TrySetResult();
                        if (BlockModelList) await ModelListGate.Task.WaitAsync(_stop.Token);
                        response = """{"data":[{"id":"test-model"}]}""";
                    }
                    else
                    {
                        ChatRequests.Add(Encoding.UTF8.GetString(body));
                        if (ChatStatus != 0)
                        {
                            var error = Encoding.UTF8.GetBytes(ChatError);
                            var errorHeader = Encoding.ASCII.GetBytes($"HTTP/1.1 {ChatStatus} Error\r\nContent-Length: {error.Length}\r\nConnection: close\r\n\r\n");
                            await stream.WriteAsync(errorHeader, _stop.Token);
                            await stream.WriteAsync(error, _stop.Token);
                            continue;
                        }
                        if (ChatRequests.Count == 2)
                        {
                            SecondChatReceived.TrySetResult();
                            if (BlockSecondResponse) await SecondResponseGate.Task.WaitAsync(_stop.Token);
                            if (DropSecondResponse) continue;
                        }
                        var result = ChatRequests.Count == 1 || (ExecuteSecondRequest && ChatRequests.Count == 2) ||
                                     (ExecuteThirdRequest && ChatRequests.Count == 3)
                            ? JsonSerializer.Serialize(new { message = "Wykonuję", action = "execute",
                                command = ChatRequests.Count == 2 ? SecondCommand : "Write-Output 'test'" })
                            : """{"message":"Gotowe","action":"finish","command":null}""";
                        if (ActionForRequest?.Invoke(ChatRequests.Count) is { } action)
                            result = JsonSerializer.Serialize(new { message = "Decyzja", action,
                                command = action == "execute" ? "echo test" : null });
                        if (InvalidSecondResponse && ChatRequests.Count == 2)
                            result = "invalid";
                        var total = ChatRequests.Count == 1 ? 700 : 900;
                        response = JsonSerializer.Serialize(new { choices = new[] { new { message = new { content = result },
                                finish_reason = IncompleteFirstResponse && ChatRequests.Count == 1 ? "length" : "stop" } },
                            usage = OmitUsage ? null : InvalidUsage
                                ? (object)new { prompt_tokens = "invalid", completion_tokens = 100, total_tokens = total }
                                : new { prompt_tokens = total - 100, completion_tokens = 100, total_tokens = total } });
                    }
                    var content = Encoding.UTF8.GetBytes(response);
                    if (((TruncateSecondResponse && ChatRequests.Count == 2) ||
                         (ChatRequests.Count >= 2 && ChatRequests.Count < 2 + TruncateFromSecondCount)) &&
                        headerText.StartsWith("POST ", StringComparison.Ordinal))
                    {
                        var truncatedHeader = Encoding.ASCII.GetBytes($"HTTP/1.1 200 OK\r\nContent-Length: {content.Length + 100}\r\nConnection: close\r\n\r\n");
                        await stream.WriteAsync(truncatedHeader, _stop.Token);
                        await stream.WriteAsync(content.AsMemory(0, content.Length / 2), _stop.Token);
                        continue;
                    }
                    var prefix = Encoding.ASCII.GetBytes($"HTTP/1.1 200 OK\r\nContent-Length: {content.Length}\r\nConnection: close\r\n\r\n");
                    await stream.WriteAsync(prefix, _stop.Token);
                    await stream.WriteAsync(content, _stop.Token);
                }
                catch (IOException) { }
            }
        }

        public async ValueTask DisposeAsync()
        {
            _stop.Cancel();
            _listener.Stop();
            try { await _server; }
            catch (OperationCanceledException) when (_stop.IsCancellationRequested) { }
            _stop.Dispose();
        }
    }
}
