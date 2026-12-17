using PassMgr.Ble;
using PassMgr.Vault;
using PassMgr.ViewModels;

namespace PassMgr.Tests;

public class QuickActionEditorTests
{
    [Theory]
    [MemberData(nameof(ProtocolTests.ExecutionSequences), MemberType = typeof(ProtocolTests))]
    public async Task RunsEntireSavedSequenceWithoutCredentialSelection(QuickActionStep[] steps)
    {
        using var vault = new VaultStore(Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".kdbx"));
        var ble = new FakeBle();
        var vm = new MainViewModel(vault, ble, null) { Unlocked = true };
        var action = new QuickAction(Guid.NewGuid(), "Run", 0, steps);
        await vm.RunQuickActionAsync(new QuickActionViewModel(vm, action));
        Assert.Same(action.Steps, ble.SentSteps);
        Assert.Equal("Szybka akcja zakończona.", vm.Result);
        Assert.Equal(OperationMessageKind.Success, vm.ResultKind);
        Assert.False(vm.Confirming);
        Assert.False(vm.Busy);
        Assert.False(vm.QuickActionExecuting);
    }

    [Fact]
    public async Task FailuresRemainVisibleAndDoNotSendPartialSequences()
    {
        using var vault = new VaultStore(Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".kdbx"));
        var ble = new FakeBle();
        var vm = new MainViewModel(vault, ble, null) { Unlocked = true };
        var action = new QuickActionViewModel(vm, new QuickAction(Guid.NewGuid(), "Run", 0,
            new[] { new QuickActionStep(QuickActionStepType.Key, "A") }));
        vm.Connected = false;
        await vm.RunQuickActionAsync(action);
        Assert.Contains("Połącz", vm.Result);
        Assert.Equal(OperationMessageKind.Warning, vm.ResultKind);
        Assert.Null(ble.SentSteps);
        vm.Connected = true;
        ble.CompatibilityError = "unsupported_key";
        await vm.RunQuickActionAsync(action);
        Assert.Contains("unsupported_key", vm.Result);
        Assert.Equal(OperationMessageKind.Error, vm.ResultKind);
        Assert.Null(ble.SentSteps);
        ble.CompatibilityError = null;
        ble.Failure = new InvalidOperationException("keyboard_write_failed");
        await vm.RunQuickActionAsync(action);
        Assert.Contains("keyboard_write_failed", vm.Result);
        Assert.Equal(OperationMessageKind.Error, vm.ResultKind);
        Assert.False(vm.Busy);
        Assert.False(vm.QuickActionExecuting);
    }

    [Fact]
    public async Task RepeatedPressDoesNotQueueAnotherExecution()
    {
        using var vault = new VaultStore(Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".kdbx"));
        var completion = new TaskCompletionSource<string>();
        var ble = new FakeBle { Completion = completion.Task };
        var vm = new MainViewModel(vault, ble, null) { Unlocked = true };
        var action = new QuickActionViewModel(vm, new QuickAction(Guid.NewGuid(), "Run", 0,
            new[] { new QuickActionStep(QuickActionStepType.Key, "A") }));
        var first = vm.RunQuickActionAsync(action);
        Assert.True(vm.QuickActionExecuting);
        await vm.RunQuickActionAsync(action);
        Assert.Equal(1, ble.ExecutionCount);
        Assert.Contains("Trwa inna operacja", vm.Result);
        completion.SetResult("Szybka akcja zakończona.");
        await first;
        Assert.Equal(1, ble.ExecutionCount);
        Assert.Equal("Szybka akcja zakończona.", vm.Result);
    }

    [Theory]
    [InlineData("Szybka akcja anulowana.", OperationMessageKind.Warning)]
    [InlineData("Dongiel odrzucił lub przerwał szybką akcję: unsupported_key.", OperationMessageKind.Error)]
    public async Task DongleOutcomesHaveAppropriateMessageSeverity(string result, OperationMessageKind kind)
    {
        using var vault = new VaultStore(Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".kdbx"));
        var ble = new FakeBle { Completion = Task.FromResult(result) };
        var vm = new MainViewModel(vault, ble, null) { Unlocked = true };
        await vm.RunQuickActionAsync(new QuickActionViewModel(vm, new QuickAction(Guid.NewGuid(), "Run", 0,
            new[] { new QuickActionStep(QuickActionStepType.Key, "A") })));
        Assert.Equal(result, vm.Result);
        Assert.Equal(kind, vm.ResultKind);
    }

    [Fact]
    public async Task SuccessExpiresAfterThreeSecondsButAnOlderTimerCannotClearItsReplacement()
    {
        using var vault = new VaultStore(Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".kdbx"));
        var vm = new MainViewModel(vault, new FakeBle(), null);
        vm.SetResult("Wpis zapisany.", OperationMessageKind.Success);
        await Task.Delay(1000);
        vm.SetResult("Wpis zapisany.", OperationMessageKind.Success);
        await Task.Delay(2200);
        Assert.Equal("Wpis zapisany.", vm.Result);
        await Task.Delay(1100);
        Assert.Empty(vm.Result);
    }

    [Fact]
    public async Task ErrorReplacesSuccessAndPersistsUntilTheNextOperation()
    {
        using var vault = new VaultStore(Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".kdbx"));
        var vm = new MainViewModel(vault, new FakeBle(), null) { Unlocked = true };
        vm.SetResult("Wpis zapisany.", OperationMessageKind.Success);
        vm.SetResult("Błąd dongla.");
        await Task.Delay(3200);
        Assert.Equal("Błąd dongla.", vm.Result);
        Assert.True(vm.ResultIsError);
        vm.BeginAddQuickAction();
        Assert.Empty(vm.Result);
        vm.SetResult("Nowa informacja.", OperationMessageKind.Information);
        Assert.Equal("Nowa informacja.", vm.Result);
        Assert.Equal(OperationMessageKind.Information, vm.ResultKind);
    }

    [Fact]
    public async Task EditorReordersPersistsEditsAndDeletesActionsWithStepLimit()
    {
        var directory = Path.Combine(Path.GetTempPath(), "passmgr-editor-" + Guid.NewGuid());
        Directory.CreateDirectory(directory);
        try
        {
            using var vault = new VaultStore(Path.Combine(directory, "vault.kdbx"));
            vault.Create("test master password");
            vault.Lock();
            var vm = new MainViewModel(vault, new FakeBle(), null)
            {
                MasterPassword = "test master password"
            };
            await vm.UnlockCommand.ExecuteAsync(null);

            vm.BeginAddQuickAction();
            vm.QuickActionLabel = "Editor test";
            for (var i = 0; i < QuickActionRules.MaximumSteps; i++) vm.AddQuickActionStep();
            Assert.Equal(QuickActionRules.MaximumSteps, vm.QuickActionSteps.Count);
            Assert.False(vm.CanAddQuickActionStep);
            vm.AddQuickActionStep();
            Assert.Equal(QuickActionRules.MaximumSteps, vm.QuickActionSteps.Count);
            vm.QuickActionSteps[0].Key = "A";
            vm.QuickActionSteps[1].Key = "B";
            vm.QuickActionSteps[2].Key = "C";
            vm.MoveQuickActionStep(vm.QuickActionSteps[2], vm.QuickActionSteps[0]);
            Assert.Equal(new[] { "C", "A", "B" }, vm.QuickActionSteps.Take(3).Select(s => s.Key));
            await vm.SaveQuickActionCommand.ExecuteAsync(null);
            Assert.Equal(new[] { "C", "A", "B" }, vault.QuickActions().Single().Steps.Take(3).Select(s => s.Key));

            vm.OpenQuickActionMenu(vm.QuickActions[0]);
            vm.BeginEditQuickAction();
            vm.QuickActionLabel = "Updated";
            await vm.SaveQuickActionCommand.ExecuteAsync(null);
            Assert.Equal("Updated", Assert.Single(vault.QuickActions()).Label);

            vm.OpenQuickActionMenu(vm.QuickActions[0]);
            vm.PrepareQuickActionDelete();
            await vm.ConfirmQuickActionDeleteAsync();
            Assert.Empty(vault.QuickActions());
        }
        finally { Directory.Delete(directory, true); }
    }

    private sealed class FakeBle : IBleService
    {
        public string? CompatibilityError { get; set; }
        public Exception? Failure { get; set; }
        public Task<string>? Completion { get; set; }
        public IReadOnlyList<QuickActionStep>? SentSteps { get; private set; }
        public int ExecutionCount { get; private set; }
        public event Action<string, bool>? StateChanged { add { } remove { } }
        public string Status => "Gotowy";
        public bool IsConnected => true;
        public Task<string> TypeAsync(string username, string password, bool passwordOnly = false) => Task.FromResult("OK");
        public string? QuickActionCompatibilityError(IReadOnlyList<QuickActionStep> steps) => CompatibilityError;
        public Task<string> TypeQuickActionAsync(IReadOnlyList<QuickActionStep> steps)
        {
            ExecutionCount++;
            SentSteps = steps;
            return Failure is not null ? Task.FromException<string>(Failure) : Completion ?? Task.FromResult("Szybka akcja zakończona.");
        }
        public Task CancelTypingAsync() => Task.CompletedTask;
    }
}
