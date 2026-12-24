using System;
using System.Diagnostics;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using PassMgr.AiShell;
using PassMgr.Vault;
using PassMgr.ViewModels;
using PassMgr.Views;
using Xunit;

namespace PassMgr.Tests;

public class AiShellTests
{
    [Theory]
    [InlineData(AiShellKind.PowerShell)]
    [InlineData(AiShellKind.Bash)]
    public void WrapperRejectsUnsafeExecutionId(AiShellKind shell)
    {
        Assert.Throws<ArgumentException>(() => ShellCommandWrapper.CreateInitialization(shell, "pm1234abcd", "abc';exit"));
        Assert.Throws<ArgumentException>(() => ShellCommandWrapper.CreateInvocation("pm1234abcd", "echo test", "abc\n"));
    }

    [Fact]
    public void ContractAcceptsExecuteWaitAndFinish()
    {
        var execute = AiShellContract.Parse("""{"message":"Lista","action":"execute","command":"Get-ChildItem"}""");
        Assert.Equal(AiShellAction.Execute, execute.Action);
        Assert.Equal("Get-ChildItem", execute.Command);

        var wait = AiShellContract.Parse("""{"message":"Wymagana decyzja","action":"wait","command":null}""");
        Assert.Equal(AiShellAction.Wait, wait.Action);

        var finish = AiShellContract.Parse("""{"message":"Gotowe","action":"finish","command":null}""");
        Assert.Equal(AiShellAction.Finish, finish.Action);
    }

    [Collection("Pinned scheme gestures")]
    public sealed class AiShellLayoutTests : IDisposable
    {
        private readonly HeadlessUnitTestSession _session = HeadlessUnitTestSession.StartNew(typeof(GestureTestApp));

        public void Dispose() => _session.Dispose();

        private static ItemsControl GetConversation(MainView view) =>
            view.FindControl<ItemsControl>("AiShellConversation")!;

        [Fact]
        public Task LongConversationRealizesOnlyNearbyMessagesAndKeepsLargeResultsIntact() => _session.Dispatch(async () =>
        {
            using var vault = new VaultStore(Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".kdbx"));
            var vm = new MainViewModel(vault, null, null) { AiShellConfigurationExpanded = false };
            typeof(MainViewModel).GetProperty(nameof(MainViewModel.AiShellOpen))!.SetValue(vm, true);
            var view = new MainView { DataContext = vm };
            var window = new Window { Width = 360, Height = 750, Content = view };
            try
            {
                window.Show();
                for (var i = 0; i < 400; i++)
                    vm.AiShellMessages.Add(new AiShellMessage("result", new string('x', 30 + i % 8 * 35)));
                var large = new string('w', 25_000);
                vm.AiShellMessages.Add(new AiShellMessage("result", large));
                await Task.Delay(150);
                Avalonia.Threading.Dispatcher.UIThread.RunJobs();
                window.UpdateLayout();
                var items = GetConversation(view);
                Assert.InRange(items.GetRealizedContainers().Count(), 1, 50);
                Assert.Equal(403, items.ItemCount);
                var result = items.GetVisualDescendants().OfType<TextBlock>().Single(block => block.Text == large);
                Assert.True(result.Bounds.Height > window.Bounds.Height);
                var scroll = items.GetVisualDescendants().OfType<ScrollViewer>().First();
                Assert.InRange(scroll.ScrollBarMaximum.Y - scroll.Offset.Y, 0, 8);
                var offset = scroll.Offset;
                var listChanges = 0;
                vm.AiShellRows.CollectionChanged += (_, _) => listChanges++;
                vm.AiShellMessages.Add(new AiShellMessage("technical", "ukryta diagnostyka"));
                Avalonia.Threading.Dispatcher.UIThread.RunJobs();
                Assert.Equal(0, listChanges);
                Assert.Equal(offset, scroll.Offset);
                return true;
            }
            finally { window.Close(); }
        }, CancellationToken.None);

        [Fact]
        public Task ContextIndicatorKeepsConversationAndPromptInPlace() => _session.Dispatch(() =>
        {
            using var vault = new VaultStore(System.IO.Path.Combine(System.IO.Path.GetTempPath(), Guid.NewGuid() + ".kdbx"));
            var vm = new MainViewModel(vault, null, null) { AiShellConfigurationExpanded = false };
            typeof(MainViewModel).GetProperty(nameof(MainViewModel.AiShellOpen))!.SetValue(vm, true);
            var view = new MainView { DataContext = vm };
            var window = new Window { Width = 320, Height = 750, Content = view };
            try
            {
                window.Show();
                window.UpdateLayout();
                var scroll = GetConversation(view).GetVisualDescendants().OfType<ScrollViewer>().First();
                var prompt = view.GetVisualDescendants().OfType<TextBox>()
                    .Single(t => t.PlaceholderText == "Wpisz polecenie lub zadanie dla agenta");
                var label = view.GetVisualDescendants().OfType<TextBlock>()
                    .Single(t => t.Text == vm.AiShellContextText);
                var indicator = Assert.IsType<Grid>(label.GetVisualParent());
                var bar = indicator.GetVisualDescendants().OfType<ProgressBar>().Single();
                var container = Assert.IsType<Grid>(indicator.GetVisualParent());
                Assert.Equal(28, container.RowDefinitions[0].ActualHeight);
                Assert.Equal(20, indicator.Bounds.Height);
                Assert.Equal(4, bar.Bounds.Height);
                Assert.Equal(indicator.Bounds.Width, bar.Bounds.Width);
                Assert.Equal(11, label.FontSize);
                typeof(MainViewModel).GetProperty(nameof(MainViewModel.AiShellContextText))!
                    .SetValue(vm, "Kontekst (poprz.): ~18 452 / 65 536 tokenów (28,2%)");
                window.UpdateLayout();
                label.Measure(new Size(double.PositiveInfinity, 16));
                Assert.True(label.DesiredSize.Width <= indicator.Bounds.Width);
                window.UpdateLayout();
                var promptPosition = prompt.TranslatePoint(new Point(), window);
                var conversationBounds = scroll.Bounds;
                typeof(MainViewModel).GetProperty(nameof(MainViewModel.AiShellWaitingForLlm))!.SetValue(vm, true);
                window.UpdateLayout();
                Assert.Equal(promptPosition, prompt.TranslatePoint(new Point(), window));
                Assert.Equal(conversationBounds, scroll.Bounds);
                Assert.True(view.GetVisualDescendants().OfType<TextBlock>()
                    .Single(t => t.Text == "Model pracuje…").IsVisible);
                return true;
            }
            finally { window.Close(); }
        }, CancellationToken.None);

        [Fact]
        public Task ConversationFollowsNewMessagesUnlessUserScrolledUp() => _session.Dispatch(async () =>
        {
            using var vault = new VaultStore(System.IO.Path.Combine(System.IO.Path.GetTempPath(), Guid.NewGuid() + ".kdbx"));
            var vm = new MainViewModel(vault, null, null) { AiShellConfigurationExpanded = false };
            typeof(MainViewModel).GetProperty(nameof(MainViewModel.AiShellOpen))!.SetValue(vm, true);
            var view = new MainView { DataContext = vm };
            var window = new Window { Width = 360, Height = 750, Content = view };
            try
            {
                window.Show();
                await Task.Delay(50);
                for (var i = 0; i < 20; i++)
                {
                    vm.AiShellMessages.Add(new AiShellMessage("result", new string('x', 120)));
                    vm.AiShellMessages.Add(new AiShellMessage("technical", "diagnostic"));
                }
                await Task.Delay(100);
                Avalonia.Threading.Dispatcher.UIThread.RunJobs();
                window.UpdateLayout();
                var scroll = GetConversation(view).GetVisualDescendants().OfType<ScrollViewer>().First();
                Assert.True(scroll.Extent.Height > scroll.Viewport.Height);
                Assert.InRange(scroll.ScrollBarMaximum.Y - scroll.Offset.Y, 0, 8);
                scroll.Offset = new Vector(0, 0);
                await Task.Delay(50);
                vm.AiShellMessages.Add(new AiShellMessage("result", new string('y', 300)));
                await Task.Delay(100);
                Avalonia.Threading.Dispatcher.UIThread.RunJobs();
                window.UpdateLayout();
                Assert.InRange(scroll.Offset.Y, 0, 1);
                vm.HideAiShellTechnicalMessages = false;
                await Task.Delay(100);
                Avalonia.Threading.Dispatcher.UIThread.RunJobs();
                window.UpdateLayout();
                Assert.InRange(scroll.Offset.Y, 0, 1);
                vm.HideAiShellTechnicalMessages = true;
                await Task.Delay(100);
                Avalonia.Threading.Dispatcher.UIThread.RunJobs();
                window.UpdateLayout();
                Assert.InRange(scroll.Offset.Y, 0, 1);
                scroll.ScrollToEnd();
                await Task.Delay(50);
                vm.AiShellMessages.Add(new AiShellMessage("model", new string('z', 300)));
                await Task.Delay(100);
                Avalonia.Threading.Dispatcher.UIThread.RunJobs();
                window.UpdateLayout();
                Assert.InRange(scroll.Extent.Height - scroll.Viewport.Height - scroll.Offset.Y, 0, 8);
                vm.HideAiShellTechnicalMessages = false;
                await Task.Delay(100);
                Avalonia.Threading.Dispatcher.UIThread.RunJobs();
                window.UpdateLayout();
                Assert.InRange(scroll.Extent.Height - scroll.Viewport.Height - scroll.Offset.Y, 0, 8);
                vm.HideAiShellTechnicalMessages = true;
                await Task.Delay(100);
                Avalonia.Threading.Dispatcher.UIThread.RunJobs();
                window.UpdateLayout();
                Assert.InRange(scroll.Extent.Height - scroll.Viewport.Height - scroll.Offset.Y, 0, 8);
                return true;
            }
            finally { window.Close(); }
        }, CancellationToken.None);

        [Fact]
        public Task CopyButtonsCopyCompleteModelResultAndCommandText() => _session.Dispatch(async () =>
        {
            using var vault = new VaultStore(System.IO.Path.Combine(System.IO.Path.GetTempPath(), Guid.NewGuid() + ".kdbx"));
            var vm = new MainViewModel(vault, null, null) { AiShellConfigurationExpanded = false };
            typeof(MainViewModel).GetProperty(nameof(MainViewModel.AiShellOpen))!.SetValue(vm, true);
            var text = "Zażółć\n  wcięcie\n" + new string('x', 9000);
            vm.AiShellMessages.Add(new AiShellMessage("model", text));
            vm.AiShellMessages.Add(new AiShellMessage("result", text + "\nkoniec"));
            vm.AiShellMessages.Add(new AiShellMessage("technical", "technical"));
            vm.AiShellMessages.Add(new AiShellMessage("command", "Write-Output 'Zażółć'\nGet-ChildItem"));
            var view = new MainView { DataContext = vm };
            var window = new Window { Width = 360, Height = 750, Content = view };
            try
            {
                window.Show();
                window.UpdateLayout();
                var items = GetConversation(view);
                foreach (var expected in vm.VisibleAiShellMessages.Where(message => message.CanCopy))
                {
                    items.ScrollIntoView(expected);
                    window.UpdateLayout();
                    var button = items.GetVisualDescendants().OfType<Button>()
                        .Single(b => AutomationProperties.GetName(b) == "Kopiuj wiadomość" &&
                                     ReferenceEquals(b.DataContext, expected));
                    button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    await Task.Delay(30);
                    Assert.Equal(expected.Text, await window.Clipboard!.TryGetTextAsync());
                    Assert.Equal("Skopiowano", view.FindControl<TextBlock>("AiShellCopyFeedback")!.Text);
                }
                return true;
            }
            finally { window.Close(); }
        }, CancellationToken.None);

        [Fact]
        public Task MessageLabelsAreDistinctAndBodyTextKeepsItsColor() => _session.Dispatch(() =>
        {
            using var vault = new VaultStore(System.IO.Path.Combine(System.IO.Path.GetTempPath(), Guid.NewGuid() + ".kdbx"));
            var vm = new MainViewModel(vault, null, null);
            vm.HideAiShellTechnicalMessages = false;
            typeof(MainViewModel).GetProperty(nameof(MainViewModel.AiShellOpen))!.SetValue(vm, true);
            var colors = new System.Collections.Generic.Dictionary<string, (string Label, string Body)>
            {
                ["user"] = ("#82D1F6", "#F1F4FC"), ["model"] = ("#CCBFFF", "#F1F4FC"),
                ["technical"] = ("#B3C0D7", "#F1F4FC"), ["status"] = ("#B3C0D7", "#F1F4FC"),
                ["command"] = ("#FFF7ED", "#FFFFFF"), ["result"] = ("#86DEC9", "#F1F4FC"),
                ["error"] = ("#FB7185", "#F1F4FC")
            };
            foreach (var kind in colors.Keys) vm.AiShellMessages.Add(new AiShellMessage(kind, "body-" + kind));
            var view = new MainView { DataContext = vm };
            var window = new Window { Width = 360, Height = 750, Content = view };
            try
            {
                window.Show();
                window.UpdateLayout();
                var items = GetConversation(view);
                foreach (var (kind, color) in colors)
                {
                    var message = vm.VisibleAiShellMessages.Single(item => item.Kind == kind);
                    items.ScrollIntoView(message);
                    window.UpdateLayout();
                    var frame = items.GetVisualDescendants().OfType<Border>()
                        .Single(border => border.Classes.Contains("ai-message") && ReferenceEquals(border.DataContext, message));
                    var blocks = frame.GetVisualDescendants().OfType<TextBlock>().ToArray();
                    var label = Assert.Single(blocks, block => block.Text == kind.ToUpperInvariant());
                    Assert.Equal(12, label.FontSize);
                    Assert.Equal(Avalonia.Media.Color.Parse(color.Label),
                        Assert.IsAssignableFrom<Avalonia.Media.ISolidColorBrush>(label.Foreground).Color);
                    var body = Assert.Single(blocks, block => block.Text == "body-" + kind);
                    Assert.Equal(Avalonia.Media.Color.Parse(color.Body),
                        Assert.IsAssignableFrom<Avalonia.Media.ISolidColorBrush>(body.Foreground).Color);
                }
                return true;
            }
            finally { window.Close(); }
        }, CancellationToken.None);

        [Theory]
        [InlineData(560, true)]
        [InlineData(700, false)]
        public Task ConnectStaysVisibleWhenAdditionalSettingsScroll(int height, bool fieldsNeedScroll) => _session.Dispatch(() =>
        {
            using var vault = new VaultStore(System.IO.Path.Combine(System.IO.Path.GetTempPath(), Guid.NewGuid() + ".kdbx"));
            var vm = new MainViewModel(vault, null, null);
            typeof(MainViewModel).GetProperty(nameof(MainViewModel.AiShellOpen))!.SetValue(vm, true);
            var view = new MainView { DataContext = vm };
            var window = new Window { Width = 360, Height = height, Content = view };
            try
            {
                window.Show();
                window.UpdateLayout();
                var fields = view.FindControl<ScrollViewer>("AiShellConnectionFields")!;
                var connect = Assert.Single(view.GetVisualDescendants().OfType<Button>(),
                    button => Equals(button.Content, "Połącz"));
                var conversation = view.FindControl<ItemsControl>("AiShellConversation")!;
                var settings = Assert.Single(conversation.GetVisualDescendants().OfType<ScrollViewer>());
                var connectOrigin = connect.TranslatePoint(default, window)!.Value;
                Assert.Equal(fieldsNeedScroll, fields.ScrollBarMaximum.Y > 0);
                Assert.InRange(connectOrigin.Y + connect.Bounds.Height, 1, height);
                Assert.True(connectOrigin.Y + connect.Bounds.Height <= settings.TranslatePoint(default, window)!.Value.Y);
                Assert.True(settings.ScrollBarMaximum.Y > 0);

                settings.ScrollToEnd();
                window.UpdateLayout();
                Assert.True(settings.Offset.Y > 0);
                Assert.Equal(connectOrigin, connect.TranslatePoint(default, window)!.Value);

                vm.AiShellConfigurationExpanded = false;
                window.UpdateLayout();
                Assert.False(fields.IsEffectivelyVisible);
                Assert.False(connect.IsEffectivelyVisible);
                vm.AiShellConfigurationExpanded = true;
                window.UpdateLayout();
                Assert.True(fields.IsEffectivelyVisible);
                return true;
            }
            finally { window.Close(); }
        }, CancellationToken.None);

        [Fact]
        public Task KeepScreenOnCheckboxDefaultsToOnAndPersistsChanges() => _session.Dispatch(() =>
        {
            var settings = new MemoryAiShellSettings();
            using var vault = new VaultStore(Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".kdbx"));
            var vm = new MainViewModel(vault, null, null, autoPasteSettings: settings) { Unlocked = true };
            typeof(MainViewModel).GetProperty(nameof(MainViewModel.AiShellOpen))!.SetValue(vm, true);
            var view = new MainView { DataContext = vm };
            var window = new Window { Width = 360, Height = 750, Content = view };
            try
            {
                window.Show();
                window.UpdateLayout();
                var checkbox = view.GetVisualDescendants().OfType<CheckBox>()
                    .Single(control => Equals(control.Content, "Pozostaw ekran włączony"));
                Assert.True(checkbox.IsChecked);
                Assert.True(vm.ShouldKeepAiShellScreenOn);

                checkbox.IsChecked = false;
                Assert.False(vm.ShouldKeepAiShellScreenOn);
                Assert.False(new MainViewModel(vault, null, null, autoPasteSettings: settings).KeepAiShellScreenOn);

                checkbox.IsChecked = true;
                Assert.True(vm.ShouldKeepAiShellScreenOn);
                Assert.True(new MainViewModel(vault, null, null, autoPasteSettings: settings).KeepAiShellScreenOn);
                return true;
            }
            finally { window.Close(); }
        }, CancellationToken.None);

        [Fact]
        public Task TechnicalMessageVisibilityIsPresentationOnlyAndPersistent() => _session.Dispatch(() =>
        {
            var settings = new MemoryAiShellSettings();
            using var vault = new VaultStore(System.IO.Path.Combine(System.IO.Path.GetTempPath(), Guid.NewGuid() + ".kdbx"));
            var vm = new MainViewModel(vault, null, null, autoPasteSettings: settings);
            Assert.True(vm.HideAiShellTechnicalMessages);
            typeof(MainViewModel).GetProperty(nameof(MainViewModel.AiShellOpen))!.SetValue(vm, true);

            var messages = new[]
            {
                new AiShellMessage("user", "user"), new AiShellMessage("model", "model"),
                new AiShellMessage("command", "command"), new AiShellMessage("result", "result"),
                new AiShellMessage("error", "error"), new AiShellMessage("technical", "technical")
            };
            foreach (var message in messages) vm.AiShellMessages.Add(message);
            Assert.Equal(6, vm.AiShellMessages.Count);
            Assert.Equal(messages.Where(message => message.Kind != "technical"), vm.VisibleAiShellMessages);

            var view = new MainView { DataContext = vm };
            var window = new Window { Width = 360, Height = 750, Content = view };
            try
            {
                window.Show();
                window.UpdateLayout();
                var checkbox = view.GetVisualDescendants().OfType<CheckBox>()
                    .Single(control => Equals(control.Content, "Ukryj komunikaty TECHNICAL"));
                var clearCheckbox = view.GetVisualDescendants().OfType<CheckBox>()
                    .Single(control => Equals(control.Content, "Czyszczenie okna konsoli"));
                var approvalCheckbox = view.GetVisualDescendants().OfType<CheckBox>()
                    .Single(control => Equals(control.Content, "Automatyczne zatwierdzanie poleceń"));
                Assert.True(approvalCheckbox.IsChecked);
                Assert.True(approvalCheckbox.IsEffectivelyEnabled);
                approvalCheckbox.IsChecked = false;
                Assert.False(vm.AutoApproveAiShellCommands);
                Assert.False(settings.AutoApproveAiShellCommands);
                Assert.True(clearCheckbox.IsChecked);
                Assert.True(clearCheckbox.IsEffectivelyEnabled);
                clearCheckbox.IsChecked = false;
                Assert.False(vm.ClearAiShellConsole);
                Assert.False(settings.ClearAiShellConsole);
                Assert.True(checkbox.IsChecked);
                checkbox.IsChecked = false;
                window.UpdateLayout();

                Assert.False(vm.HideAiShellTechnicalMessages);
                Assert.False(settings.HideAiShellTechnicalMessages);
                Assert.Equal(6, vm.AiShellMessages.Count);
                Assert.Equal(messages, vm.VisibleAiShellMessages);
                using var secondVault = new VaultStore(System.IO.Path.Combine(
                    System.IO.Path.GetTempPath(), Guid.NewGuid() + ".kdbx"));
                var secondVm = new MainViewModel(secondVault, null, null, autoPasteSettings: settings);
                Assert.False(secondVm.HideAiShellTechnicalMessages);
                Assert.False(secondVm.ClearAiShellConsole);
                Assert.False(secondVm.AutoApproveAiShellCommands);

                checkbox.IsChecked = true;
                Assert.True(vm.HideAiShellTechnicalMessages);
                Assert.True(settings.HideAiShellTechnicalMessages);
                Assert.Equal(6, vm.AiShellMessages.Count);
                Assert.Equal(messages.Where(message => message.Kind != "technical"), vm.VisibleAiShellMessages);
                return true;
            }
            finally { window.Close(); }
        }, CancellationToken.None);

        [Fact]
        public Task HiddenTechnicalMessagesLeaveNoContainersOrSpacing() => _session.Dispatch(() =>
        {
            using var vault = new VaultStore(System.IO.Path.Combine(System.IO.Path.GetTempPath(), Guid.NewGuid() + ".kdbx"));
            var vm = new MainViewModel(vault, null, null) { AiShellConfigurationExpanded = false };
            typeof(MainViewModel).GetProperty(nameof(MainViewModel.AiShellOpen))!.SetValue(vm, true);
            vm.AiShellMessages.Add(new AiShellMessage("technical", "before"));
            vm.AiShellMessages.Add(new AiShellMessage("user", "first"));
            for (var i = 0; i < 10; i++)
                vm.AiShellMessages.Add(new AiShellMessage("technical", "between"));
            vm.AiShellMessages.Add(new AiShellMessage("model", "second"));
            vm.AiShellMessages.Add(new AiShellMessage("result", "third"));
            vm.AiShellMessages.Add(new AiShellMessage("technical", "after"));
            var history = vm.AiShellMessages.ToArray();
            var view = new MainView { DataContext = vm };
            var window = new Window { Width = 360, Height = 750, Content = view };
            try
            {
                window.Show();
                window.UpdateLayout();
                var items = GetConversation(view);

                void AssertCompactFrames()
                {
                    window.UpdateLayout();
                    Assert.Equal(5, items.ItemCount);
                    var frames = items.GetVisualDescendants().OfType<Border>()
                        .Where(border => border.Classes.Contains("ai-message")).ToArray();
                    Assert.Equal(3, frames.Length);
                    for (var i = 1; i < frames.Length; i++)
                    {
                        var previous = frames[i - 1].TranslatePoint(new Point(0, frames[i - 1].Bounds.Height), items)!.Value;
                        var current = frames[i].TranslatePoint(new Point(), items)!.Value;
                        Assert.Equal(8, current.Y - previous.Y, 2);
                    }
                }

                AssertCompactFrames();
                var height = items.Bounds.Height;
                vm.AiShellMessages.Add(new AiShellMessage("technical", "new hidden diagnostic"));
                AssertCompactFrames();
                Assert.Equal(height, items.Bounds.Height);
                vm.HideAiShellTechnicalMessages = false;
                window.UpdateLayout();
                Assert.Equal(vm.AiShellMessages, vm.VisibleAiShellMessages);
                Assert.Equal(vm.AiShellMessages.Count + 2, items.ItemCount);
                vm.HideAiShellTechnicalMessages = true;
                AssertCompactFrames();
                Assert.Equal(height, items.Bounds.Height);
                Assert.Equal(history, vm.AiShellMessages.Take(history.Length));
                vm.AiShellMessages.Clear();
                window.UpdateLayout();
                Assert.Empty(vm.VisibleAiShellMessages);
                Assert.Equal(2, items.ItemCount);
                return true;
            }
            finally { window.Close(); }
        }, CancellationToken.None);

        [Fact]
        public Task PromptAcceptsTouchAndTextWhileDisconnected() => _session.Dispatch(() =>
        {
            using var vault = new VaultStore(System.IO.Path.Combine(System.IO.Path.GetTempPath(), Guid.NewGuid() + ".kdbx"));
            var vm = new MainViewModel(vault, null, null);
            typeof(MainViewModel).GetProperty(nameof(MainViewModel.AiShellOpen))!.SetValue(vm, true);
            var view = new MainView { DataContext = vm };
            var window = new Window { Width = 360, Height = 750, Content = view };
            try
            {
                window.Show();
                window.UpdateLayout();
                var prompt = view.GetVisualDescendants().OfType<TextBox>()
                    .Single(t => t.PlaceholderText == "Wpisz polecenie lub zadanie dla agenta");
                var toggle = view.GetVisualDescendants().OfType<Button>()
                    .Single(b => AutomationProperties.GetName(b) == "Rozwiń lub zwiń konfigurację");
                foreach (var expanded in new[] { true, false })
                {
                    vm.AiShellConfigurationExpanded = expanded;
                    window.UpdateLayout();
                    var arrow = toggle.GetVisualDescendants().OfType<Avalonia.Controls.Shapes.Path>()
                        .Single(p => p.IsVisible);
                    var center = arrow.TranslatePoint(arrow.Data!.Bounds.Center, toggle)!.Value;
                    Assert.InRange(Math.Abs(center.X - toggle.Bounds.Width / 2), 0, 0.5);
                    Assert.InRange(Math.Abs(center.Y - toggle.Bounds.Height / 2), 0, 0.5);
                }
                Assert.True(prompt.IsEffectivelyEnabled);
                Assert.False(prompt.IsReadOnly);
                var point = prompt.TranslatePoint(new Point(prompt.Bounds.Width / 2, prompt.Bounds.Height / 2), window)!.Value;
                using (var touch = window.TouchBegin(point)) window.TouchEnd(touch, point);
                Assert.True(prompt.IsKeyboardFocusWithin);
                window.KeyTextInput("przygotowane zadanie");
                Assert.Equal("przygotowane zadanie", prompt.Text);
                Assert.Equal(prompt.Text, vm.AiShellPrompt);
                var send = view.GetVisualDescendants().OfType<Button>().Single(b => Equals(b.Content, "Wyślij"));
                Assert.False(send.IsEnabled);
                return true;
            }
            finally { window.Close(); }
        }, CancellationToken.None);

        [Fact]
        public Task PromptPasteUsesAndroidClipboardTextAndPreservesEditing() => _session.Dispatch(async () =>
        {
            using var vault = new VaultStore(Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".kdbx"));
            const string opening = "start ";
            const string closing = " end";
            var vm = new MainViewModel(vault, null, null) { AiShellPrompt = opening + "replace" + closing };
            typeof(MainViewModel).GetProperty(nameof(MainViewModel.AiShellOpen))!.SetValue(vm, true);
            var view = new MainView { DataContext = vm };
            var window = new Window { Width = 360, Height = 750, Content = view };
            var previousReader = App.ClipboardTextFallback;
            try
            {
                window.Show();
                window.UpdateLayout();
                var prompt = view.GetVisualDescendants().OfType<TextBox>()
                    .Single(t => t.PlaceholderText == "Wpisz polecenie lub zadanie dla agenta");
                Assert.True(prompt.Focus());
                prompt.SelectionStart = opening.Length;
                prompt.SelectionEnd = opening.Length + "replace".Length;
                var multiline = string.Concat(Enumerable.Repeat("  Zażółć 😀\n\n", 800));
                App.ClipboardTextFallback = () => multiline;
                prompt.Paste();
                var expected = opening + multiline + closing;
                Assert.Equal(expected, prompt.Text);
                Assert.Equal(expected, vm.AiShellPrompt);
                Assert.Equal(opening.Length + multiline.Length, prompt.CaretIndex);
                Assert.Equal(prompt.CaretIndex, prompt.SelectionStart);
                Assert.Equal(prompt.CaretIndex, prompt.SelectionEnd);

                prompt.SelectAll();
                Assert.Equal(expected, prompt.SelectedText);
                prompt.Copy();
                Assert.Equal(expected, await window.Clipboard!.TryGetTextAsync());
                Assert.Equal(expected, vm.AiShellPrompt);
                prompt.Cut();
                Assert.Equal(expected, await window.Clipboard!.TryGetTextAsync());
                Assert.Equal(string.Empty, vm.AiShellPrompt);

                App.ClipboardTextFallback = () => null;
                prompt.Paste();
                Assert.Equal(expected, vm.AiShellPrompt);
                prompt.SelectAll();
                window.KeyTextInput("tekst z klawiatury\ndruga linia");
                Assert.Equal("tekst z klawiatury\ndruga linia", vm.AiShellPrompt);
                return true;
            }
            finally
            {
                App.ClipboardTextFallback = previousReader;
                window.Close();
            }
        }, CancellationToken.None);

        [Theory]
        [InlineData(320)]
        [InlineData(360)]
        public Task NarrowScreenKeepsModelAndAgentControlsWithinWindow(double width) => _session.Dispatch(() =>
        {
            using var vault = new VaultStore(System.IO.Path.Combine(System.IO.Path.GetTempPath(), Guid.NewGuid() + ".kdbx"));
            var vm = new MainViewModel(vault, null, null) { Unlocked = true, TextDrawerOpen = true };
            var view = new MainView { DataContext = vm };
            var window = new Window { Width = width, Height = 750, Content = view };
            try
            {
                window.Show();
                window.UpdateLayout();
                var drawerTitle = view.GetVisualDescendants().OfType<TextBlock>().Single(t => t.Text == "TEKST");
                var titleWidth = drawerTitle.Bounds.Width;
                drawerTitle.TextTrimming = Avalonia.Media.TextTrimming.None;
                drawerTitle.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
                Assert.True(drawerTitle.DesiredSize.Width <= titleWidth);

                typeof(MainViewModel).GetProperty(nameof(MainViewModel.AiShellOpen))!.SetValue(vm, true);
                window.UpdateLayout();
                var initialize = view.GetVisualDescendants().OfType<Button>()
                    .Single(b => Equals(b.Content, "Inicjalizuj środowisko"));
                // Window margins, shell padding and connection-card padding all apply.
                Assert.Equal(width - 2 * (8 + 12 + 8), initialize.Bounds.Width, 1);
                Assert.Equal(48, initialize.Bounds.Height);
                Assert.Contains("accent", initialize.Classes);
                typeof(MainViewModel).GetProperty(nameof(MainViewModel.AiShellEnvironmentReady))!.SetValue(vm, true);
                window.UpdateLayout();
                var reinitialize = view.GetVisualDescendants().OfType<Button>()
                    .Single(b => Equals(b.Content, "Inicjalizuj ponownie"));
                Assert.True(reinitialize.IsVisible);
                Assert.False(initialize.IsVisible);
                Assert.Contains("subtle", reinitialize.Classes);
                typeof(MainViewModel).GetProperty(nameof(MainViewModel.AiShellAgentRunning))!.SetValue(vm, true);
                Assert.False(reinitialize.IsEnabled);
                typeof(MainViewModel).GetProperty(nameof(MainViewModel.AiShellAgentRunning))!.SetValue(vm, false);
                var model = view.GetVisualDescendants().OfType<ComboBox>()
                    .Single(c => AutomationProperties.GetName(c) == "Model LM Studio");
                Assert.False(model.IsEnabled);
                Assert.Equal("Wybierz model", model.PlaceholderText);

                var longModel = new string('M', 180);
                vm.AiShellModels.Add(longModel);
                typeof(MainViewModel).GetProperty(nameof(MainViewModel.AiShellConnected))!.SetValue(vm, true);
                vm.AiShellSelectedModel = longModel;
                Assert.False(vm.AiShellConfigurationExpanded);
                vm.AiShellConfigurationExpanded = true;
                window.UpdateLayout();
                Assert.InRange(model.Bounds.Width, width - 64, width - 40);
                model.IsDropDownOpen = true;
                window.UpdateLayout();
                var popup = model.GetVisualDescendants().OfType<Popup>().Single();
                Assert.Equal(model.Bounds.Width, popup.Width, 1);
                model.IsDropDownOpen = false;
                typeof(MainViewModel).GetProperty(nameof(MainViewModel.AiShellAgentRunning))!.SetValue(vm, true);
                window.UpdateLayout();
                Assert.False(model.IsEnabled);
                typeof(MainViewModel).GetProperty(nameof(MainViewModel.AiShellAgentRunning))!.SetValue(vm, false);

                var prompt = view.GetVisualDescendants().OfType<TextBox>()
                    .Single(t => t.PlaceholderText == "Wpisz polecenie lub zadanie dla agenta");
                var send = view.GetVisualDescendants().OfType<Button>().Single(b => Equals(b.Content, "Wyślij"));
                var close = view.GetVisualDescendants().OfType<Button>()
                    .Single(b => AutomationProperties.GetName(b) == "Zamknij AI Shell");
                foreach (var expanded in new[] { true, false })
                {
                    vm.AiShellConfigurationExpanded = expanded;
                    window.UpdateLayout();
                    Assert.Equal(expanded, model.IsEffectivelyVisible);
                    var closePosition = close.TranslatePoint(new Point(), window)!.Value;
                    var promptPosition = prompt.TranslatePoint(new Point(), window)!.Value;
                    var sendPosition = send.TranslatePoint(new Point(), window)!.Value;
                    Assert.InRange(closePosition.Y, 20, 32);
                    Assert.Equal(20, width - closePosition.X - close.Bounds.Width, 1);
                    Assert.Equal(20, promptPosition.X, 1);
                    Assert.Equal(promptPosition.X, sendPosition.X, 1);
                    Assert.Equal(prompt.Bounds.Width, send.Bounds.Width, 1);
                    Assert.Equal(8, sendPosition.Y - promptPosition.Y - prompt.Bounds.Height, 1);
                    Assert.Equal(20, window.Bounds.Height - sendPosition.Y - send.Bounds.Height, 1);
                }

                var initialHeight = prompt.Bounds.Height;
                vm.AiShellPrompt = string.Join('\n', Enumerable.Repeat("linia", 12));
                window.UpdateLayout();
                Assert.InRange(prompt.Bounds.Height, initialHeight + 1, 132);
                typeof(MainViewModel).GetProperty(nameof(MainViewModel.AiShellStopVisible))!.SetValue(vm, true);
                window.UpdateLayout();
                var stop = view.GetVisualDescendants().OfType<Button>().Single(b => Equals(b.Content, "ZATRZYMAJ"));
                var position = stop.TranslatePoint(new Point(), window)!.Value;
                Assert.InRange(position.Y + stop.Bounds.Height, 0, window.Bounds.Height);
                var promptPositionWithStop = prompt.TranslatePoint(new Point(), window);
                var stopSize = stop.Bounds.Size;
                typeof(MainViewModel).GetProperty(nameof(MainViewModel.AiShellCommandStatus))!.SetValue(vm, "01:03:54");
                typeof(MainViewModel).GetProperty(nameof(MainViewModel.AiShellCommandStatusVisible))!.SetValue(vm, true);
                window.UpdateLayout();
                var counter = view.GetVisualDescendants().OfType<TextBlock>().Single(t => t.Text == "01:03:54");
                Assert.True(counter.IsEffectivelyVisible);
                Assert.Equal(14, counter.FontSize);
                Assert.Equal(promptPositionWithStop, prompt.TranslatePoint(new Point(), window));
                Assert.Equal(position, stop.TranslatePoint(new Point(), window));
                Assert.Equal(stopSize, stop.Bounds.Size);
                var counterCenter = counter.TranslatePoint(counter.Bounds.Center - counter.Bounds.Position, window)!.Value;
                Assert.Equal(width / 2, counterCenter.X, 1);
                Assert.InRange(counterCenter.Y, promptPositionWithStop!.Value.Y - 18.5, promptPositionWithStop.Value.Y - 17.5);
                return true;
            }
            finally { window.Close(); }
        }, CancellationToken.None);
        [Theory]
        [InlineData("short")]
        [InlineData("hold")]
        [InlineData("move-away")]
        public Task StopButtonArbitratesShortHoldAndCancelledGestures(string gesture) => _session.Dispatch(async () =>
        {
            using var vault = new VaultStore(Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".kdbx"));
            var vm = new MainViewModel(vault, null, null) { Unlocked = true };
            var window = new Window { Width = 360, Height = 750, Content = new MainView { DataContext = vm } };
            try
            {
                typeof(MainViewModel).GetProperty(nameof(MainViewModel.AiShellOpen))!.SetValue(vm, true);
                typeof(MainViewModel).GetProperty(nameof(MainViewModel.AiShellStopVisible))!.SetValue(vm, true);
                window.Show();
                window.UpdateLayout();
                var stop = window.GetVisualDescendants().OfType<Button>().Single(b => Equals(b.Content, "ZATRZYMAJ"));
                var origin = stop.TranslatePoint(new Point(stop.Bounds.Width / 2, stop.Bounds.Height / 2), window)!.Value;
                window.MouseDown(origin, MouseButton.Left);
                Assert.True(vm.AiShellStopVisible);
                if (gesture == "move-away")
                    window.MouseMove(new Point(1, 1));
                if (gesture != "short")
                    await Task.Delay(850);
                window.MouseUp(origin, MouseButton.Left);
                var statuses = vm.AiShellMessages.Where(x => x.Kind == "status").ToArray();
                if (gesture == "move-away")
                {
                    Assert.Empty(statuses);
                    Assert.True(vm.AiShellStopVisible);
                }
                else
                {
                    Assert.Single(statuses);
                    Assert.Equal(gesture == "hold" ? "Sesja wykonawcza została przerwana."
                        : "Praca modelu zatrzymana przez użytkownika", statuses[0].Text);
                }
                return true;
            }
            finally { window.Close(); }
        }, CancellationToken.None);

    }

    [Fact]
    public void ResultTimeoutIsValidatedAndPersisted()
    {
        var settings = new MemoryAiShellSettings();
        using var vault = new VaultStore(Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".kdbx"));
        var vm = new MainViewModel(vault, null, null, autoPasteSettings: settings);
        Assert.Equal(120, vm.AiShellResultTimeoutSeconds);
        Assert.Equal(Enumerable.Range(1, 20).Select(i => i * 30), vm.AiShellResultTimeoutOptions);
        vm.AiShellResultTimeoutSeconds = 600;
        vm.AiShellResultTimeoutSeconds = 31;
        Assert.Equal(600, vm.AiShellResultTimeoutSeconds);
        using var secondVault = new VaultStore(Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".kdbx"));
        var second = new MainViewModel(secondVault, null, null, autoPasteSettings: settings);
        Assert.Equal(600, second.AiShellResultTimeoutSeconds);
    }

    private sealed class MemoryAiShellSettings : PassMgr.IAutoPasteSettings
    {
        public bool AutoPasteOnDrawerOpen => true;
        public void SetAutoPasteOnDrawerOpen(bool enabled) { }
        public bool AppendEnterOnSend => false;
        public void SetAppendEnterOnSend(bool enabled) { }
        public int TextDelay => 10;
        public void SetTextDelay(int milliseconds) { }
        public string LmStudioServerAddress => "";
        public void SetLmStudioServerAddress(string address) { }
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

    [Fact]
    public void ContractRejectsIncompleteExecute()
    {
        Assert.Throws<InvalidOperationException>(() =>
            AiShellContract.Parse("""{"message":"X","action":"execute","command":null}"""));
    }

    [Fact]
    public void EotParserHandlesFragmentedMarker()
    {
        var executionId = "abc123";
        var parser = new EotParser(executionId);
        Assert.False(parser.TryAppend("wynik przed znacz", 256 * 1024, out _));
        Assert.False(parser.TryAppend("nikiem __PASSMGR_EO", 256 * 1024, out _));
        Assert.True(parser.TryAppend("T_" + executionId + "__", 256 * 1024, out var result));
        Assert.Contains("wynik przed znacznikiem ", result, StringComparison.Ordinal);
    }

    [Fact]
    public void OversizeControlMessageRequiresMatchingExecutionAndValidByteCounts()
    {
        Assert.True(ShellCommandWrapper.TryParseOversizedResult(
            "__PASSMGR_SIZE_abc123__:40000:40023", "abc123", out var result, out var payload));
        Assert.Equal(40000, result);
        Assert.Equal(40023, payload);
        Assert.False(ShellCommandWrapper.TryParseOversizedResult(
            "__PASSMGR_SIZE_other__:40000:40023", "abc123", out _, out _));
        Assert.False(ShellCommandWrapper.TryParseOversizedResult(
            "__PASSMGR_SIZE_abc123__:40000:40024", "abc123", out _, out _));
        Assert.False(ShellCommandWrapper.TryParseOversizedResult(
            "__PASSMGR_SIZE_abc123__:1:24", "abc123", out _, out _));
    }

    [Fact]
    public async Task PowerShellInitializationHasValidSyntax()
    {
        var wrapper = ShellCommandWrapper.CreateInitialization(AiShellKind.PowerShell, "pm1234abcd", "abc123");
        Assert.All(wrapper, character => Assert.InRange((int)character, 32, 126));
        Assert.DoesNotContain("$matches=", wrapper, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("PASSMGR-PONG 1.4", wrapper);
        Assert.Contains("finally{if($p){$p.Dispose()}}", wrapper);
        if (!OperatingSystem.IsWindows()) return;

        var script = "$generated=[Text.Encoding]::UTF8.GetString([Convert]::FromBase64String('" +
                     Convert.ToBase64String(Encoding.UTF8.GetBytes(wrapper)) + "'));" +
                     "$tokens=$null;$errors=$null;[void][System.Management.Automation.Language.Parser]::ParseInput($generated,[ref]$tokens,[ref]$errors);" +
                     "if($errors.Count -ne 0){[Console]::Error.Write($errors -join ';');exit 1}";
        var start = new ProcessStartInfo("powershell.exe")
        {
            UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true
        };
        start.ArgumentList.Add("-NoProfile");
        start.ArgumentList.Add("-NonInteractive");
        start.ArgumentList.Add("-EncodedCommand");
        start.ArgumentList.Add(Convert.ToBase64String(Encoding.Unicode.GetBytes(script)));
        using var process = Process.Start(start)!;
        var outputTask = process.StandardOutput.ReadToEndAsync();
        var errorsTask = process.StandardError.ReadToEndAsync();
        await process.WaitForExitAsync();
        var output = await outputTask;
        var errors = await errorsTask;
        Assert.True(process.ExitCode == 0, errors);
        Assert.Empty(output);
    }

    [Fact]
    public async Task PowerShellWrapperSendsFrameAndDisposesPort()
    {
        if (!OperatingSystem.IsWindows()) return;
        var wrapper = ShellCommandWrapper.CreateInitialization(AiShellKind.PowerShell, "pm1234abcd", "abc123");
        var invocation = ShellCommandWrapper.CreateInvocation("pm1234abcd", "Write-Output 'Zażółć'", "def456");
        var noClearInvocation = ShellCommandWrapper.CreateInvocation("pm1234abcd", "Write-Output 'Zażółć'", "def456", false);
        var streamsInvocation = ShellCommandWrapper.CreateInvocation("pm1234abcd",
            "& { $VerbosePreference='Continue'; $DebugPreference='Continue'; $InformationPreference='Continue'; " +
            "Write-Output 'OUTPUT'; Write-Error 'ERROR'; Write-Warning 'WARNING'; " +
            "Write-Verbose 'VERBOSE'; Write-Debug 'DEBUG'; " +
            "Write-Information 'INFORMATION'; Write-Host 'HOST' }",
            "fed789");
        var manualScript = await File.ReadAllTextAsync(Path.GetFullPath(Path.Combine(
            AppContext.BaseDirectory, "../../../../scripts/send_usb_rx.ps1")));
        var script = """
Add-Type -TypeDefinition @'
using System;
using System.IO;
using System.Collections.Generic;
using System.Text;
public class FakePassMgrStream : MemoryStream {
    public bool Flushed;
    public override void Flush() { Flushed=true; base.Flush(); }
}
public class FakePassMgrPort : IDisposable {
    public static FakePassMgrPort Last;
    public static List<FakePassMgrPort> Ports = new List<FakePassMgrPort>();
    public static bool FailFrameWrite;
    public static string Reply = "ack";
    public List<byte> Sent = new List<byte>();
    public int Baud, Bits, ReadTimeout, WriteTimeout, WriteCount, ReadCount;
    public bool DtrEnable, RtsEnable, Opened, Disposed;
    public object Handshake, Parity, StopBits;
    public FakePassMgrStream BaseStream = new FakePassMgrStream();
    public bool DisposedAfterFlush, DtrAtDispose, ReadAfterFrame;
    public FakePassMgrPort(string name, int baud, object parity, int bits, object stop) { Last=this; Ports.Add(this); Baud=baud; Bits=bits; Parity=parity; StopBits=stop; }
    public void Open() { Opened=true; }
    public void DiscardInBuffer() { }
    public string ReadLine() {
        ReadCount++;
        if (ReadCount==1) return "PASSMGR-PONG 1.4";
        ReadAfterFrame = WriteCount==2 && DtrEnable && !Disposed;
        if (Reply=="timeout") throw new TimeoutException();
        if (Reply=="nak") return "PASSMGR-RX-NAK 1 RX_BUSY";
        if (Reply=="mismatch") return "PASSMGR-RX-ACK 1 99999";
        if (ReadCount==2) return "diagnostic";
        var text=Encoding.ASCII.GetString(Sent.ToArray());
        var start=text.IndexOf("PASSMGR-RX 1 ",StringComparison.Ordinal)+13;
        var end=text.IndexOf('\n',start);
        return "PASSMGR-RX-ACK 1 "+text.Substring(start,end-start);
    }
    public void Write(byte[] data, int offset, int count) { WriteCount++; if(FailFrameWrite && Encoding.ASCII.GetString(data,offset,count).StartsWith("PASSMGR-RX ",StringComparison.Ordinal)) throw new IOException("test write failure"); for(int i=offset;i<offset+count;i++) Sent.Add(data[i]); }
    public void Dispose() { DisposedAfterFlush=BaseStream.Flushed; DtrAtDispose=DtrEnable; DtrEnable=false; Disposed=true; }
}
'@
$global:deviceCount=1
$global:clearCount=0
function Clear-Host {
    if (-not [FakePassMgrPort]::Last.Disposed) { $global:clearCount += 100 }
    $global:clearCount++
    throw 'Simulated Clear-Host failure'
}
function Get-PnpDevice { for($i=0;$i -lt $global:deviceCount;$i++) { [pscustomobject]@{ Class='Ports'; InstanceId='USB\VID_303A&PID_1001&MI_01\123'; FriendlyName='PassMgr (COM17)' } } }
function Get-PnpDeviceProperty { param($InstanceId,$KeyName,$ErrorAction) [pscustomobject]@{ Data=@('USB\VID_303A&PID_1001&MI_01\123') } }
$wrapper=[Text.Encoding]::UTF8.GetString([Convert]::FromBase64String('__WRAPPER__'))
$wrapper=$wrapper.Replace('[IO.Ports.SerialPort]::new','[FakePassMgrPort]::new').Replace('Start-Sleep -Milliseconds 500','Start-Sleep -Milliseconds 0').Replace('-lt 5000','-lt 20')
& ([ScriptBlock]::Create($wrapper))
if($global:clearCount -ne 1) { throw 'No clear after initialization' }
& ([ScriptBlock]::Create($wrapper))
$invoke=[Text.Encoding]::UTF8.GetString([Convert]::FromBase64String('__INVOCATION__'))
& ([ScriptBlock]::Create($invoke))
if($global:clearCount -ne 2) { throw 'No clear after command' }
$noClearInvoke=[Text.Encoding]::UTF8.GetString([Convert]::FromBase64String('__NO_CLEAR_INVOCATION__'))
& ([ScriptBlock]::Create($noClearInvoke))
if($global:clearCount -ne 2) { throw 'Cleared with setting off' }
if([FakePassMgrPort]::Ports.Count -ne 3) { throw 'Nieprawidlowa liczba wywolan' }
foreach($p in [FakePassMgrPort]::Ports) {
    if(-not $p.Opened -or -not $p.Disposed -or -not $p.DisposedAfterFlush -or -not $p.DtrAtDispose -or -not $p.ReadAfterFrame -or $p.ReadCount -ne 3 -or $p.WriteCount -ne 2 -or $p.Baud -ne 115200 -or $p.Bits -ne 8 -or "$($p.Parity)" -ne 'None' -or "$($p.StopBits)" -ne 'One' -or "$($p.Handshake)" -ne 'None' -or $p.ReadTimeout -ne 150 -or $p.WriteTimeout -ne 1000 -or $p.DtrEnable -or $p.RtsEnable) { throw 'Nieprawidlowa konfiguracja portu lub kolejnosc zamkniecia' }
    [Console]::WriteLine('FRAME:'+[Convert]::ToBase64String($p.Sent.ToArray()))
}
Remove-Item Function:pm1234abcd
if(Get-Command pm1234abcd -ErrorAction SilentlyContinue) { throw 'Funkcja nie zostala usunieta' }
try { & ([ScriptBlock]::Create($invoke)); throw 'Brak bledu nieistniejacej funkcji' }
catch [System.Management.Automation.CommandNotFoundException] { }
& ([ScriptBlock]::Create($wrapper))
if([FakePassMgrPort]::Ports.Count -ne 4) { throw 'Ponowna inicjalizacja nie powiodla sie' }
Remove-Item Function:pm1234abcd
$global:deviceCount=0
& ([ScriptBlock]::Create($wrapper))
Remove-Item Function:pm1234abcd
$global:deviceCount=2
& ([ScriptBlock]::Create($wrapper))
if([FakePassMgrPort]::Ports.Count -ne 4) { throw 'Otwarto port mimo nieprawidlowej liczby urzadzen' }
Remove-Item Function:pm1234abcd
$global:deviceCount=1
[FakePassMgrPort]::FailFrameWrite=$true
& ([ScriptBlock]::Create($wrapper))
if(-not [FakePassMgrPort]::Last.Disposed) { throw 'Port nie zostal zwolniony po bledzie' }
Remove-Item Function:pm1234abcd
[FakePassMgrPort]::FailFrameWrite=$false
foreach($reply in @('nak','mismatch','timeout')) {
    [FakePassMgrPort]::Reply=$reply
    & ([ScriptBlock]::Create($wrapper))
    if(-not [FakePassMgrPort]::Last.Disposed -or -not [FakePassMgrPort]::Last.ReadAfterFrame -or [FakePassMgrPort]::Last.WriteCount -ne 2) { throw 'Nieprawidlowa obsluga odpowiedzi CDC' }
    Remove-Item Function:pm1234abcd
}
if($global:clearCount -ne 3) { throw 'Cleared after transport error' }
[FakePassMgrPort]::Reply='ack'
& ([ScriptBlock]::Create($wrapper))
foreach($spec in @(@('x',32743),@('x',32744),@('ż',20000))) {
    $character=$spec[0]; $count=[int]$spec[1]
    $command="Write-Output ('$character' * $count)"
    $output=(& ([ScriptBlock]::Create($command)) *>&1 | Out-String -Width 4096)
    $eot="__PASSMGR_EOT_def456__`n"
    $size=[Text.Encoding]::UTF8.GetByteCount($output)
    $total=$size+[Text.Encoding]::UTF8.GetByteCount($eot)
    $encoded=[Convert]::ToBase64String([Text.Encoding]::UTF8.GetBytes($command))
    pm1234abcd $encoded 'def456'
    $bytes=[FakePassMgrPort]::Last.Sent.ToArray()
    $pingEnd=[Array]::IndexOf($bytes,[byte]10)
    $headerEnd=[Array]::IndexOf($bytes,[byte]10,$pingEnd+1)
    $actual=[Text.Encoding]::UTF8.GetString($bytes,$headerEnd+1,$bytes.Length-$headerEnd-1)
    $expected=if($total -gt 32768) { "__PASSMGR_SIZE_def456__:${size}:${total}$eot" } else { $output+$eot }
    if($actual -cne $expected) { throw "Nieprawidlowa ramka rozmiaru: $size / $total" }
    if($character -eq 'x' -and $total -ne (32768 + ($count - 32743))) { throw "Bledna granica testu: $total" }
}
$streams=[Text.Encoding]::UTF8.GetString([Convert]::FromBase64String('__STREAMS_INVOCATION__'))
& ([ScriptBlock]::Create($streams))
if($global:clearCount -ne 5) { throw 'No clear after delivered command error' }
$streamBytes=[FakePassMgrPort]::Last.Sent.ToArray()
$streamPingEnd=[Array]::IndexOf($streamBytes,[byte]10)
$streamHeaderEnd=[Array]::IndexOf($streamBytes,[byte]10,$streamPingEnd+1)
$streamResult=[Text.Encoding]::UTF8.GetString($streamBytes,$streamHeaderEnd+1,$streamBytes.Length-$streamHeaderEnd-1)
foreach($name in @('OUTPUT','ERROR','WARNING','VERBOSE','DEBUG','INFORMATION','HOST')) {
    if(-not $streamResult.Contains($name)) { throw "Brak strumienia $name w bloku RESULT: $streamResult" }
}
if(-not $streamResult.EndsWith("__PASSMGR_EOT_fed789__`n")) { throw 'Brak znacznika EOT po strumieniach' }
Remove-Item Function:pm1234abcd
$manual=[Text.Encoding]::UTF8.GetString([Convert]::FromBase64String('__MANUAL__'))
$manual=$manual -replace '(?m)^\. "\$PSScriptRoot[^\r\n]*', ''
$manual=$manual.Replace('-lt 5000','-lt 20')
function Open-PassMgrCdc {
    $p=[FakePassMgrPort]::new('COM17',115200,'None',8,'One')
    $p.DtrEnable=$true
    $p.Open()
    $p.WriteCount=1
    $p.ReadCount=1
    [pscustomobject]@{Port=$p}
}
foreach($reply in @('ack','nak','mismatch','timeout')) {
    [FakePassMgrPort]::Reply=$reply
    try { & ([ScriptBlock]::Create($manual)) }
    catch { Write-Host ('MANUAL: '+$_.Exception.Message) }
    if(-not [FakePassMgrPort]::Last.Disposed -or -not [FakePassMgrPort]::Last.ReadAfterFrame -or [FakePassMgrPort]::Last.WriteCount -ne 2) { throw 'Nieprawidlowa transmisja reczna' }
}
""".Replace("__WRAPPER__", Convert.ToBase64String(Encoding.UTF8.GetBytes(wrapper)))
   .Replace("__INVOCATION__", Convert.ToBase64String(Encoding.UTF8.GetBytes(invocation)))
   .Replace("__NO_CLEAR_INVOCATION__", Convert.ToBase64String(Encoding.UTF8.GetBytes(noClearInvocation)))
   .Replace("__STREAMS_INVOCATION__", Convert.ToBase64String(Encoding.UTF8.GetBytes(streamsInvocation)))
   .Replace("__MANUAL__", Convert.ToBase64String(Encoding.UTF8.GetBytes(manualScript)));
        var start = new ProcessStartInfo("powershell.exe")
        {
            UseShellExecute = false, RedirectStandardInput = true, StandardInputEncoding = Encoding.UTF8,
            RedirectStandardOutput = true, RedirectStandardError = true
        };
        start.ArgumentList.Add("-NoProfile");
        start.ArgumentList.Add("-NonInteractive");
        start.ArgumentList.Add("-Command");
        start.ArgumentList.Add("[Console]::InputEncoding=[Text.Encoding]::UTF8; & ([ScriptBlock]::Create([Console]::In.ReadToEnd()))");
        using var process = Process.Start(start)!;
        await process.StandardInput.WriteAsync(script);
        process.StandardInput.Close();
        var outputTask = process.StandardOutput.ReadToEndAsync();
        var errorsTask = process.StandardError.ReadToEndAsync();
        await process.WaitForExitAsync();
        var output = await outputTask;
        var errors = await errorsTask;
        Assert.True(process.ExitCode == 0, errors);
        Assert.DoesNotContain("Simulated Clear-Host failure", output + errors);
        Assert.Contains("PASSMGR: name in use", output + errors);
        Assert.Contains("CDC device count: 0", output + errors);
        Assert.Contains("CDC device count: 2", output + errors);
        Assert.Contains("test write failure", output + errors);
        Assert.Contains("CDC NAK: RX_BUSY", output + errors);
        Assert.Contains("transmission outcome unknown; check receiver before retrying: CDC invalid ACK", output + errors);
        Assert.Contains("transmission outcome unknown; check receiver before retrying: CDC ACK timeout", output + errors);
        Assert.Contains("ACK: dongle accepted the frame", output + errors);
        Assert.Contains("MANUAL: CDC NAK: RX_BUSY", output + errors);
        Assert.Contains("MANUAL: CDC transmission outcome unknown; check the receiver before retrying: CDC invalid ACK", output + errors);
        Assert.Contains("MANUAL: CDC transmission outcome unknown; check the receiver before retrying: CDC ACK timeout", output + errors);
        var frames = output.Split('\n').Where(line => line.StartsWith("FRAME:", StringComparison.Ordinal)).ToArray();
        Assert.Equal(3, frames.Length);
        for (var i = 0; i < frames.Length; i++)
        {
            var bytes = Convert.FromBase64String(frames[i]["FRAME:".Length..].Trim());
            var ping = Encoding.ASCII.GetBytes("PASSMGR-PING\n");
            Assert.Equal(ping, bytes[..ping.Length]);
            var endOfHeader = Array.IndexOf(bytes, (byte)'\n', ping.Length);
            Assert.True(endOfHeader > ping.Length);
            var body = bytes[(endOfHeader + 1)..];
            Assert.Equal($"PASSMGR-RX 1 {body.Length}\n", Encoding.ASCII.GetString(bytes[ping.Length..(endOfHeader + 1)]));
            Assert.Equal(i == 0 ? "PASSMGR_READY_abc123\r\n__PASSMGR_EOT_abc123__\n" :
                "Zażółć\r\n__PASSMGR_EOT_def456__\n", Encoding.UTF8.GetString(body));
        }
    }

    [Fact]
    public void LmStudioBaseUriHandlesV1AndRootAddress()
    {
        Assert.Equal("/v1/", LmStudioClient.NormalizeBaseUri("http://localhost:1234").AbsolutePath);
        Assert.Equal("/v1/", LmStudioClient.NormalizeBaseUri("http://localhost:1234/v1").AbsolutePath);
    }

    [Theory]
    [InlineData("http://192.168.1.100:1234", "http://192.168.1.100:1234/v1/models")]
    [InlineData("https://example.test:1234/v1/", "https://example.test:1234/v1/models")]
    [InlineData("http://localhost:1234/proxy", "http://localhost:1234/proxy/v1/models")]
    public void ModelEndpointPreservesBasePath(string address, string expected)
    {
        Assert.Equal(expected, new Uri(LmStudioClient.NormalizeBaseUri(address), "models").AbsoluteUri);
    }

    [Theory]
    [InlineData("http://user:password@localhost:1234")]
    [InlineData("http://localhost:1234/?key=secret")]
    [InlineData("http://localhost:1234/#secret")]
    public void ServerAddressRejectsCredentialsAndParameters(string address)
    {
        Assert.Throws<ArgumentException>(() => LmStudioClient.NormalizeBaseUri(address));
    }

    [Fact]
    public void ConnectionDiagnosticsShowInnerErrorsAndRedactApiKey()
    {
        const string key = "test+secret";
        var exception = new HttpRequestException("Connection failure: " + key,
            new InvalidOperationException("Inner: " + Uri.EscapeDataString(key)), HttpStatusCode.Unauthorized);
        var details = LmStudioClient.FormatConnectionError("http://localhost:1234", key, exception);
        Assert.Contains("http://localhost:1234/v1/models", details);
        Assert.Contains("401", details);
        Assert.Contains("Connection failure", details);
        Assert.Contains("InvalidOperationException", details);
        Assert.Contains("Inner:", details);
        Assert.DoesNotContain(key, details, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(Uri.EscapeDataString(key), details, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task ModelsRequestUsesExpectedEndpointAndReportsHttpStatus()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        try
        {
            var port = ((IPEndPoint)listener.LocalEndpoint).Port;
            using var client = new LmStudioClient();
            var request = client.GetModelsAsync($"http://127.0.0.1:{port}/v1", null, CancellationToken.None);
            using var server = await listener.AcceptTcpClientAsync().WaitAsync(TimeSpan.FromSeconds(5));
            using var stream = server.GetStream();
            var buffer = new byte[4096];
            var count = await stream.ReadAsync(buffer).AsTask().WaitAsync(TimeSpan.FromSeconds(5));
            Assert.StartsWith("GET /v1/models HTTP/", Encoding.ASCII.GetString(buffer, 0, count));
            await stream.WriteAsync(Encoding.ASCII.GetBytes("HTTP/1.1 401 Unauthorized\r\nContent-Length: 0\r\nConnection: close\r\n\r\n"));
            var error = await Assert.ThrowsAsync<HttpRequestException>(() => request);
            Assert.Equal(HttpStatusCode.Unauthorized, error.StatusCode);
            Assert.Contains("Kod HTTP: 401", LmStudioClient.FormatConnectionError($"http://127.0.0.1:{port}", null, error));
        }
        finally { listener.Stop(); }
    }

    [Fact]
    public async Task ModelsRequestReturnsModelsFromSuccessfulResponse()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        try
        {
            var port = ((IPEndPoint)listener.LocalEndpoint).Port;
            using var client = new LmStudioClient();
            var request = client.GetModelsAsync($"http://127.0.0.1:{port}", null, CancellationToken.None);
            using var server = await listener.AcceptTcpClientAsync().WaitAsync(TimeSpan.FromSeconds(5));
            using var stream = server.GetStream();
            var buffer = new byte[4096];
            await stream.ReadAsync(buffer).AsTask().WaitAsync(TimeSpan.FromSeconds(5));
            const string body = """{"data":[{"id":"model-1"}]}""";
            var response = $"HTTP/1.1 200 OK\r\nContent-Length: {Encoding.UTF8.GetByteCount(body)}\r\nConnection: close\r\n\r\n{body}";
            await stream.WriteAsync(Encoding.UTF8.GetBytes(response));
            Assert.Equal(new[] { "model-1" }, await request);
        }
        finally { listener.Stop(); }
    }

    [Theory]
    [InlineData("not-json")]
    [InlineData("""{"data":[]}""")]
    public async Task InvalidModelsResponsePreservesHttpStatus(string body)
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        try
        {
            var port = ((IPEndPoint)listener.LocalEndpoint).Port;
            using var client = new LmStudioClient();
            var request = client.GetModelsAsync($"http://127.0.0.1:{port}", null, CancellationToken.None);
            using var server = await listener.AcceptTcpClientAsync().WaitAsync(TimeSpan.FromSeconds(5));
            using var stream = server.GetStream();
            var buffer = new byte[4096];
            await stream.ReadAsync(buffer).AsTask().WaitAsync(TimeSpan.FromSeconds(5));
            var response = $"HTTP/1.1 200 OK\r\nContent-Length: {Encoding.UTF8.GetByteCount(body)}\r\nConnection: close\r\n\r\n{body}";
            await stream.WriteAsync(Encoding.UTF8.GetBytes(response));
            var error = await Assert.ThrowsAsync<LmStudioResponseException>(() => request);
            var details = LmStudioClient.FormatConnectionError($"http://127.0.0.1:{port}", null, error);
            Assert.Contains("Kod HTTP: 200", details);
        }
        finally { listener.Stop(); }
    }

    [Fact]
    public async Task CallerCancellationIsNotReportedAsTimeout()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        try
        {
            var port = ((IPEndPoint)listener.LocalEndpoint).Port;
            using var client = new LmStudioClient();
            using var cancellation = new CancellationTokenSource();
            var request = client.GetModelsAsync($"http://127.0.0.1:{port}", null, cancellation.Token);
            using var server = await listener.AcceptTcpClientAsync().WaitAsync(TimeSpan.FromSeconds(5));
            cancellation.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => request);
        }
        finally { listener.Stop(); }
    }

    [Fact]
    public async Task ModelsRequestTimesOutWhenServerDoesNotRespond()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        try
        {
            var port = ((IPEndPoint)listener.LocalEndpoint).Port;
            using var client = new LmStudioClient();
            var request = client.GetModelsAsync($"http://127.0.0.1:{port}", null, CancellationToken.None);
            using var server = await listener.AcceptTcpClientAsync().WaitAsync(TimeSpan.FromSeconds(5));
            var error = await Assert.ThrowsAsync<TimeoutException>(() => request.WaitAsync(TimeSpan.FromSeconds(40)));
            Assert.Contains("30 sekund", error.Message);
            Assert.NotNull(error.InnerException);
        }
        finally { listener.Stop(); }
    }
}
