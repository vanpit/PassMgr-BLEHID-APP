using PassMgr.Ble;
using PassMgr.Vault;
using PassMgr.ViewModels;

namespace PassMgr.Tests;

public class QuickActionEditorTests
{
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
        public event Action<string, bool>? StateChanged { add { } remove { } }
        public string Status => "Gotowy";
        public bool IsConnected => true;
        public Task<string> TypeAsync(string username, string password, bool passwordOnly = false) => Task.FromResult("OK");
        public string? QuickActionCompatibilityError(IReadOnlyList<QuickActionStep> steps) => null;
        public Task<string> TypeQuickActionAsync(IReadOnlyList<QuickActionStep> steps) => Task.FromResult("OK");
        public Task CancelTypingAsync() => Task.CompletedTask;
    }
}
