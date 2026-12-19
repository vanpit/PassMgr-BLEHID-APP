using System.Text;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using PassMgr.Ble;
using PassMgr.Vault;
using PassMgr.ViewModels;
using PassMgr.Views;
using Path = Avalonia.Controls.Shapes.Path;

namespace PassMgr.Tests;

[Collection("Pinned scheme gestures")]
public sealed class ReceivePresentationTests : IDisposable
{
    private readonly HeadlessUnitTestSession _session = HeadlessUnitTestSession.StartNew(typeof(GestureTestApp));

    public void Dispose() => _session.Dispose();

    [Fact]
    public Task IndicatorFollowsReceiverBufferAndError() => _session.Dispatch(async () =>
    {
        using var vault = new VaultStore(System.IO.Path.Combine(System.IO.Path.GetTempPath(), Guid.NewGuid() + ".kdbx"));
        var ble = new ReceiveBle();
        var store = new MemoryStore { Text = "wcześniejsze dane" };
        var vm = new MainViewModel(vault, ble, null, receivedDataStore: store) { Unlocked = true };
        var view = new MainView { DataContext = vm };
        var window = new Window { Width = 360, Height = 750, Content = view };
        try
        {
            window.Show();
            vm.TextDrawerOpen = true;
            vm.ReceivedDataOpen = true;
            window.UpdateLayout();
            var inbox = view.FindControl<Button>("ReceiveInboxButton")!;
            var icon = view.FindControl<Path>("ReceiveInboxIcon")!;
            var toggle = view.FindControl<Button>("ReceiveToggleButton")!;
            var toggleSize = toggle.Bounds.Size;
            Assert.Contains("Odbiór wyłączony, bufor zawiera dane", AutomationProperties.GetName(inbox));
            Assert.True(vm.ReceiveIndicatorHasData);
            Assert.Equal(Color.Parse("#A9BCD0"), ((ISolidColorBrush)icon.Stroke!).Color);

            await vm.ToggleReceiveAsync();
            window.UpdateLayout();
            Assert.True(vm.ReceiveIndicatorActive);
            Assert.False(vm.ReceiveIndicatorActiveWithData);
            Assert.Contains("Odbiór włączony, bufor pusty", AutomationProperties.GetName(inbox));
            Assert.Contains("active", icon.Classes);
            Assert.Equal(Color.Parse("#60A5FA"), ((ISolidColorBrush)icon.Stroke!).Color);
            Assert.Contains("receive-stop", toggle.Classes);
            Assert.Equal("Wyłącz odbiór", vm.ReceiveToggleText);
            Assert.Equal(toggleSize, toggle.Bounds.Size);
            var presenter = toggle.GetVisualDescendants().OfType<ContentPresenter>().First(p => p.Name == "PART_ContentPresenter");
            Assert.Equal(Color.Parse("#FB7185"), ((ISolidColorBrush)presenter.Background!).Color);

            ble.Emit(new RxEvent("rxReceiving", 1, 4, null, null));
            Dispatcher.UIThread.RunJobs();
            await Task.Delay(30);
            Assert.True(vm.ReceiveIndicatorReceiving, $"active={vm.ReceiveActive}, receiving={vm.ReceiveReceiving}, error={vm.ReceiveError}");
            Assert.Contains("Trwa odbieranie", AutomationProperties.GetName(inbox));

            ble.Emit(new RxEvent("rxReady", 1, ble.Bytes.Length, ReceiveBuffer.Crc32(ble.Bytes), null));
            Dispatcher.UIThread.RunJobs();
            await Task.Delay(50);
            Assert.True(vm.ReceiveIndicatorActiveWithData);
            Assert.Contains("bufor zawiera dane", AutomationProperties.GetName(inbox));
            Assert.Contains("has-data", icon.Classes);
            Assert.Equal(Color.Parse("#36D6BD"), ((ISolidColorBrush)icon.Stroke!).Color);

            ble.Emit(new RxEvent("rxError", null, null, null, "timeout"));
            Dispatcher.UIThread.RunJobs();
            await Task.Delay(30);
            Assert.True(vm.ReceiveIndicatorError);
            Assert.Contains("Błąd odbioru", AutomationProperties.GetName(inbox));
            Assert.Contains("error", icon.Classes);
            Assert.Equal(Color.Parse("#FB7185"), ((ISolidColorBrush)icon.Stroke!).Color);

            await vm.ToggleReceiveAsync();
            vm.ClearReceivedData();
            Assert.False(vm.ReceiveIndicatorError);
            Assert.False(vm.ReceiveIndicatorActive);
            Assert.False(vm.ReceiveIndicatorHasData);
            Assert.Contains("Odbiór wyłączony, bufor pusty", AutomationProperties.GetName(inbox));
            Assert.Contains("accent", toggle.Classes);
            Assert.Equal("Włącz odbiór", vm.ReceiveToggleText);
            window.UpdateLayout();
            Assert.Equal(toggleSize, toggle.Bounds.Size);
            return true;
        }
        finally { window.Close(); }
    }, CancellationToken.None);

    [Theory]
    [InlineData(320, 16)]
    [InlineData(320, 28)]
    [InlineData(360, 32)]
    public Task ActionButtonsRemainEqualCenteredAndIconOnly(double width, double fontSize) => _session.Dispatch(() =>
    {
        using var vault = new VaultStore(System.IO.Path.Combine(System.IO.Path.GetTempPath(), Guid.NewGuid() + ".kdbx"));
        var vm = new MainViewModel(vault, new ReceiveBle(), null, receivedDataStore: new MemoryStore { Text = "tekst" })
            { Unlocked = true, TextDrawerOpen = true, ReceivedDataOpen = true };
        var view = new MainView { DataContext = vm };
        var window = new Window { Width = width, Height = 700, FontSize = fontSize, Content = view };
        try
        {
            window.Show();
            window.UpdateLayout();
            using var frame = window.CaptureRenderedFrame();
            Assert.NotNull(frame);
            var buttons = new[] { "ReceiveCopyButton", "ReceiveShareButton", "ReceiveClearButton" }
                .Select(name => view.FindControl<Button>(name)!).ToArray();
            foreach (var button in buttons)
            {
                Assert.True(button.Bounds.Width >= 48);
                Assert.Equal(48, button.Bounds.Height);
                Assert.IsType<Path>(button.Content);
                Assert.False(string.IsNullOrEmpty(AutomationProperties.GetName(button)));
                Assert.False(string.IsNullOrEmpty(ToolTip.GetTip(button) as string));
                var icon = (Path)button.Content!;
                var position = icon.TranslatePoint(new Point(0, 0), button)!.Value;
                Assert.InRange(Math.Abs(position.X + icon.Bounds.Width / 2 - button.Bounds.Width / 2), 0, 1);
                Assert.InRange(Math.Abs(position.Y + icon.Bounds.Height / 2 - button.Bounds.Height / 2), 0, 1);
            }
            Assert.InRange(Math.Abs(buttons[0].Bounds.Width - buttons[1].Bounds.Width), 0, 1);
            Assert.InRange(Math.Abs(buttons[1].Bounds.Width - buttons[2].Bounds.Width), 0, 1);
            Assert.Equal(buttons[0].Bounds.Y, buttons[1].Bounds.Y);
            Assert.Equal(buttons[1].Bounds.Y, buttons[2].Bounds.Y);
            Assert.Equal(buttons[1].Bounds.X - buttons[0].Bounds.Right,
                buttons[2].Bounds.X - buttons[1].Bounds.Right, 2);

            var inbox = view.FindControl<Button>("ReceiveInboxButton")!;
            var braces = window.GetVisualDescendants().OfType<ToggleButton>()
                .Single(button => AutomationProperties.GetName(button) == "Interpretuj sekwencje klawiszowe");
            Assert.Equal(braces.Bounds.Size, inbox.Bounds.Size);
            var toggle = view.FindControl<Button>("ReceiveToggleButton")!;
            var toggleContent = Assert.IsType<Viewbox>(toggle.Content);
            var togglePosition = toggleContent.TranslatePoint(new Point(0, 0), toggle)!.Value;
            Assert.InRange(Math.Abs(togglePosition.X + toggleContent.Bounds.Width / 2 - toggle.Bounds.Width / 2), 0, 1);
            Assert.InRange(Math.Abs(togglePosition.Y + toggleContent.Bounds.Height / 2 - toggle.Bounds.Height / 2), 0, 1);
            Assert.True(toggleContent.Bounds.Width <= toggle.Bounds.Width);
            toggle.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.True(vm.ReceiveActive);
            window.UpdateLayout();
            togglePosition = toggleContent.TranslatePoint(new Point(0, 0), toggle)!.Value;
            Assert.InRange(Math.Abs(togglePosition.X + toggleContent.Bounds.Width / 2 - toggle.Bounds.Width / 2), 0, 1);
            Assert.InRange(Math.Abs(togglePosition.Y + toggleContent.Bounds.Height / 2 - toggle.Bounds.Height / 2), 0, 1);
            Assert.True(toggleContent.Bounds.Width <= toggle.Bounds.Width);
            return true;
        }
        finally { window.Close(); }
    }, CancellationToken.None);

    [Fact]
    public Task InboxTapOpensPanelAndHoldTogglesWithoutOpeningIt() => _session.Dispatch(async () =>
    {
        using var vault = new VaultStore(System.IO.Path.Combine(System.IO.Path.GetTempPath(), Guid.NewGuid() + ".kdbx"));
        var ble = new ReceiveBle();
        var vm = new MainViewModel(vault, ble, null) { Unlocked = true, TextDrawerOpen = true };
        var view = new MainView { DataContext = vm };
        var window = new Window { Width = 360, Height = 750, Content = view };
        try
        {
            window.Show();
            await Task.Delay(300);
            window.UpdateLayout();
            using (window.CaptureRenderedFrame()) { }
            var inbox = view.FindControl<Button>("ReceiveInboxButton")!;
            var point = inbox.TranslatePoint(new Rect(inbox.Bounds.Size).Center, window)!.Value;
            using (var touch = window.TouchBegin(point)) window.TouchEnd(touch, point);
            Assert.True(vm.ReceivedDataOpen);
            Assert.False(vm.ReceiveActive);
            vm.CloseReceivedData();
            window.UpdateLayout();
            using (window.CaptureRenderedFrame()) { }
            using (var touch = window.TouchBegin(point))
            {
                await Task.Delay(600);
                window.TouchEnd(touch, point);
            }
            Assert.True(vm.ReceiveActive);
            Assert.False(vm.ReceivedDataOpen);
            return true;
        }
        finally { window.Close(); }
    }, CancellationToken.None);

    private sealed class MemoryStore : IReceivedDataStore
    {
        public string Text { get; set; } = "";
        public string Load() => Text;
        public void Save(string text) => Text = text;
        public void Clear() => Text = "";
    }

    private sealed class ReceiveBle : IBleService
    {
        public readonly byte[] Bytes = Encoding.UTF8.GetBytes("dane");
        public event Action<string, bool>? StateChanged { add { } remove { } }
        public event Action<RxEvent>? RxEventReceived;
        public string Status => "Gotowy";
        public bool IsConnected => true;
        public bool SupportsUsbRx => true;
        public void Emit(RxEvent value) => RxEventReceived?.Invoke(value);
        public Task<string> EnableUsbRxAsync(CancellationToken token) => Task.FromResult("rx_enabled");
        public Task<string> DisableUsbRxAsync(CancellationToken token) => Task.FromResult("rx_disabled");
        public Task<RxStatus> ReadUsbRxStatusAsync(CancellationToken token) =>
            Task.FromResult(new RxStatus(true, false, false, null, null, null, null));
        public Task<RxReadChunk> ReadUsbRxChunkAsync(uint id, int offset, CancellationToken token) =>
            Task.FromResult(new RxReadChunk(id, offset, Bytes, Bytes.Length, true));
        public Task<string> CommitUsbRxAsync(uint id, int total, uint crc, CancellationToken token) => Task.FromResult("rx_committed");
        public string? QuickActionCompatibilityError(IReadOnlyList<QuickActionStep> steps) => null;
        public Task CancelTypingAsync() => Task.CompletedTask;
        public Task<string> TypeAsync(string username, string password, bool passwordOnly = false) => Task.FromResult("");
        public Task<string> TypeQuickActionAsync(IReadOnlyList<QuickActionStep> steps) => Task.FromResult("");
    }
}
