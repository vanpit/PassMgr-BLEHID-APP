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
using Avalonia.Styling;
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

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task DeviceSelectionModeUsesSameTextColorAsAdjacentSettings(bool light) => _session.Dispatch(() =>
    {
        using var vault = new VaultStore(System.IO.Path.Combine(System.IO.Path.GetTempPath(), Guid.NewGuid() + ".kdbx"));
        var vm = new MainViewModel(vault, null, null) { Unlocked = true, DeviceManagerOpen = true };
        var view = new MainView { DataContext = vm };
        var window = new Window
        {
            Width = 440, Height = 750, Content = view,
            RequestedThemeVariant = light ? ThemeVariant.Light : ThemeVariant.Dark
        };
        try
        {
            window.Show();
            window.UpdateLayout();
            var texts = view.GetVisualDescendants().OfType<TextBlock>().ToArray();
            var mode = texts.Single(text => text.Text == "Automatyczny wybór dongla");
            var adjacent = texts.Single(text => text.Text == "Opóźnienie wpisywania");
            Assert.Equal(((ISolidColorBrush)adjacent.Foreground!).Color, ((ISolidColorBrush)mode.Foreground!).Color);
            vm.AutomaticSelection = false;
            Assert.Equal("Ręczny wybór", mode.Text);
            Assert.Equal(((ISolidColorBrush)adjacent.Foreground!).Color, ((ISolidColorBrush)mode.Foreground!).Color);
            return true;
        }
        finally { window.Close(); }
    }, CancellationToken.None);

    [Theory]
    [InlineData(320)]
    [InlineData(360)]
    public Task DiagnosticsButtonFitsNarrowScreenAndKeepsFooterStable(double width) => _session.Dispatch(async () =>
    {
        using var vault = new VaultStore(System.IO.Path.Combine(System.IO.Path.GetTempPath(), Guid.NewGuid() + ".kdbx"));
        var ble = new DeviceVersionBle();
        ble.SetConnection("A", new DongleProtocolVersions("1.0", "1.4"));
        var vm = new MainViewModel(vault, ble, null) { Unlocked = true };
        var view = new MainView { DataContext = vm };
        var window = new Window { Width = width, Height = 750, Content = view };
        try
        {
            window.Show();
            await vm.OpenHidDeviceSettingsAsync(ble.Devices.Single(device => device.Active));
            window.UpdateLayout();
            var button = view.FindControl<Button>("OpenDiagnosticsButton")!;
            var group = Assert.IsType<StackPanel>(button.Content);
            var icon = Assert.IsType<Canvas>(group.Children[0]);
            var label = Assert.IsType<TextBlock>(group.Children[1]);
            Assert.Equal(24, icon.Bounds.Width);
            Assert.Equal(24, icon.Bounds.Height);
            Assert.InRange(Math.Abs(icon.Bounds.Center.Y - label.Bounds.Center.Y), 0, 1);
            Assert.InRange(label.Bounds.X - icon.Bounds.Right, 7.9, 8.1);
            Assert.InRange(Math.Abs(group.Bounds.Center.X - button.Bounds.Width / 2), 0, 1);
            var position = button.TranslatePoint(new Point(), window)!.Value;
            Assert.InRange(position.X, 0, width);
            Assert.InRange(position.X + button.Bounds.Width, 0, width);
            var save = view.GetVisualDescendants().OfType<Button>().Single(item => Equals(item.Content, "Zapisz"));
            var before = save.TranslatePoint(new Point(), window)!.Value;
            await vm.OpenDiagnosticsAsync();
            window.UpdateLayout();
            vm.CloseDiagnostics();
            window.UpdateLayout();
            Assert.Equal(before, save.TranslatePoint(new Point(), window)!.Value);
            return true;
        }
        finally { window.Close(); }
    }, CancellationToken.None);

    [Theory]
    [InlineData(320, false)]
    [InlineData(320, true)]
    [InlineData(360, false)]
    [InlineData(360, true)]
    public Task ApplicationVersionFitsHeader(double width, bool light) => _session.Dispatch(() =>
    {
        using var vault = new VaultStore(System.IO.Path.Combine(System.IO.Path.GetTempPath(), Guid.NewGuid() + ".kdbx"));
        var vm = new MainViewModel(vault, null, null) { Unlocked = true };
        var view = new MainView { DataContext = vm };
        var window = new Window
        {
            Width = width, Height = 750, Content = view,
            RequestedThemeVariant = light ? ThemeVariant.Light : ThemeVariant.Dark
        };
        try
        {
            window.Show();
            window.UpdateLayout();
            var texts = view.GetVisualDescendants().OfType<TextBlock>().ToArray();
            var title = texts.Single(text => text.Text == "PassMgr");
            var version = texts.Single(text => text.Text == vm.ApplicationVersion);
            var header = Assert.IsType<StackPanel>(title.Parent);
            Assert.Equal(11, version.FontSize);
            Assert.NotEqual(((ISolidColorBrush)title.Foreground!).Color, ((ISolidColorBrush)version.Foreground!).Color);
            Assert.InRange(version.Bounds.X - title.Bounds.Right, 0, 5);
            Assert.InRange(title.Bounds.Bottom - version.Bounds.Bottom, 0, 5);
            var firstButton = view.GetVisualDescendants().OfType<Button>()
                .Single(button => AutomationProperties.GetName(button) == "Eksport bazy");
            var versionPosition = version.TranslatePoint(new Point(version.Bounds.Width, 0), window)!.Value;
            var buttonPosition = firstButton.TranslatePoint(new Point(), window)!.Value;
            Assert.InRange(versionPosition.X, 0, buttonPosition.X);
            var headerHeight = header.Bounds.Height;
            var titleBounds = title.Bounds;
            version.IsVisible = false;
            window.UpdateLayout();
            Assert.Equal(headerHeight, header.Bounds.Height);
            Assert.Equal(titleBounds, title.Bounds);
            var lastButton = view.GetVisualDescendants().OfType<Button>()
                .Single(button => AutomationProperties.GetName(button) == "Zablokuj aplikację");
            var position = lastButton.TranslatePoint(new Point(), window)!.Value;
            Assert.InRange(position.X + lastButton.Bounds.Width, 0, width);
            return true;
        }
        finally { window.Close(); }
    }, CancellationToken.None);

    [Fact]
    public Task DeviceManagerScrollsByTouchWithoutShowingOrReservingSpaceForAScrollbar() => _session.Dispatch(() =>
    {
        using var vault = new VaultStore(System.IO.Path.Combine(System.IO.Path.GetTempPath(), Guid.NewGuid() + ".kdbx"));
        var vm = new MainViewModel(vault, new DeviceVersionBle(), null) { DeviceManagerOpen = true };
        var view = new MainView { DataContext = vm };
        var window = new Window { Width = 320, Height = 300, Content = view };
        try
        {
            window.Show();
            window.UpdateLayout();
            var title = view.GetVisualDescendants().OfType<TextBlock>().Single(text => text.Text == "Urządzenia HID");
            var scroller = title.GetVisualAncestors().OfType<ScrollViewer>().First();
            Assert.True(scroller.Extent.Height > scroller.Viewport.Height);
            Assert.Equal(ScrollBarVisibility.Hidden, scroller.VerticalScrollBarVisibility);
            Assert.True(scroller.IsScrollInertiaEnabled);
            Assert.Equal(scroller.Bounds.Width, scroller.Viewport.Width, 2);

            var start = scroller.TranslatePoint(new Point(scroller.Bounds.Width / 2, 220), window)!.Value;
            using var touch = window.TouchBegin(start);
            var end = start - new Vector(0, 100);
            window.TouchMove(touch, start - new Vector(0, 30));
            window.TouchMove(touch, end);
            window.TouchEnd(touch, end);
            Assert.True(scroller.Offset.Y > 0);
            return true;
        }
        finally { window.Close(); }
    }, CancellationToken.None);

    [Fact]
    public Task DeviceManagerShowsFourVersionSlotsOnNarrowWindow() => _session.Dispatch(() =>
    {
        using var vault = new VaultStore(System.IO.Path.Combine(System.IO.Path.GetTempPath(), Guid.NewGuid() + ".kdbx"));
        var ble = new DeviceVersionBle();
        var vm = new MainViewModel(vault, ble, null) { DeviceManagerOpen = true };
        var view = new MainView { DataContext = vm };
        var window = new Window { Width = 320, Height = 750, Content = view };
        try
        {
            window.Show();
            void ShowState(string? id, DongleProtocolVersions? versions)
            {
                ble.SetConnection(id, versions);
                Dispatcher.UIThread.RunJobs();
                window.UpdateLayout();
            }
            TextBlock[] VersionLabels() => view.GetVisualDescendants().OfType<TextBlock>()
                .Where(text => text.Text?.StartsWith("FW ", StringComparison.Ordinal) == true)
                .ToArray();

            ShowState(null, null);
            Assert.All(VersionLabels(), text => Assert.Equal("FW — · Proto — · Ext — · CDC —", text.Text));
            ShowState("A", new DongleProtocolVersions("1.0", "1.03", "0.2.0", "1.7"));
            var label = Assert.Single(VersionLabels(), text => text.Text == "FW 0.2.0 · Proto 1.0 · Ext 1.03 · CDC 1.7");
            var point = label.TranslatePoint(new Point(), window)!.Value;
            Assert.InRange(point.X, 0, window.Bounds.Width);
            Assert.InRange(point.X + label.Bounds.Width, 0, window.Bounds.Width);
            ShowState("B", new DongleProtocolVersions("1.2", null));
            Assert.Contains(VersionLabels(), text => text.Text == "FW — · Proto 1.2 · Ext — · CDC —");
            return true;
        }
        finally { window.Close(); }
    }, CancellationToken.None);

    [Fact]
    public Task TextDelaySliderRestoresPreferenceAcrossDongleChanges() => _session.Dispatch(() =>
    {
        using var vault = new VaultStore(System.IO.Path.Combine(System.IO.Path.GetTempPath(), Guid.NewGuid() + ".kdbx"));
        var settings = new MemoryAutoPasteSettings();
        var ble = new IntervalBle();
        var vm = new MainViewModel(vault, ble, null, autoPasteSettings: settings)
        {
            Unlocked = true, TextDrawerOpen = true
        };
        var view = new MainView { DataContext = vm };
        var window = new Window { Width = 360, Height = 750, Content = view };
        try
        {
            window.Show();
            window.UpdateLayout();
            var slider = view.GetVisualDescendants().OfType<Slider>()
                .Single(item => AutomationProperties.GetName(item) == "Opóźnienie między klawiszami");
            Assert.Equal(5, slider.Minimum);
            slider.Value = 5;
            Assert.Equal(5, settings.TextDelay);

            ble.Switch(new KeyIntervalCapabilities(10, 50, 500));
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(10, slider.Minimum);
            Assert.Equal(10, slider.Value);
            Assert.Equal(5, settings.TextDelay);
            var restarted = new MainViewModel(vault, ble, null, autoPasteSettings: settings);
            Assert.Equal(10, restarted.TextDelay);
            Assert.Equal(5, settings.TextDelay);

            ble.Switch(new KeyIntervalCapabilities(5, 50, 500));
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(5, slider.Minimum);
            Assert.Equal(5, slider.Value);
            Assert.Equal(5, restarted.TextDelay);
            Assert.Equal(5, settings.TextDelay);
            ble.Switch(new KeyIntervalCapabilities(10, 50, 500));
            Dispatcher.UIThread.RunJobs();
            slider.Value = 15;
            Assert.Equal(15, settings.TextDelay);
            ble.Switch(new KeyIntervalCapabilities(5, 50, 500));
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(15, slider.Value);
            return true;
        }
        finally { window.Close(); }
    }, CancellationToken.None);

    [Theory]
    [InlineData(320, false)]
    [InlineData(320, true)]
    [InlineData(360, false)]
    [InlineData(360, true)]
    public Task DrawerHeaderKeepsButtonsCenteredAndVisible(double width, bool light) => _session.Dispatch(() =>
    {
        using var vault = new VaultStore(System.IO.Path.Combine(System.IO.Path.GetTempPath(), Guid.NewGuid() + ".kdbx"));
        var vm = new MainViewModel(vault, new ReceiveBle(), null) { Unlocked = true, TextDrawerOpen = true };
        var view = new MainView { DataContext = vm };
        var window = new Window
        {
            Width = width, Height = 750, FontSize = 28, Content = view,
            RequestedThemeVariant = light ? ThemeVariant.Light : ThemeVariant.Dark
        };
        try
        {
            window.Show();
            window.UpdateLayout();
            using (window.CaptureRenderedFrame()) { }
            var inbox = view.FindControl<Button>("ReceiveInboxButton")!;
            var enter = view.FindControl<ToggleButton>("AppendEnterButton")!;
            var braces = window.GetVisualDescendants().OfType<ToggleButton>()
                .Single(button => AutomationProperties.GetName(button) == "Interpretuj sekwencje klawiszowe");
            var help = window.GetVisualDescendants().OfType<Button>()
                .Single(button => AutomationProperties.GetName(button) == "Pomoc sekwencji klawiszowych");
            var buttons = new Control[] { inbox, enter, braces, help };
            var header = Assert.IsType<Grid>(inbox.Parent);
            foreach (var button in buttons)
            {
                Assert.Equal(new Size(48, 48), button.Bounds.Size);
                var position = button.TranslatePoint(new Point(), header)!.Value;
                Assert.InRange(position.X, 0, header.Bounds.Width - button.Bounds.Width);
            }
            for (var i = 1; i < buttons.Length; i++)
                Assert.Equal(2, buttons[i].Bounds.X - buttons[i - 1].Bounds.Right, 2);
            var icon = Assert.IsType<Viewbox>(enter.Content);
            Assert.Equal(new Size(24, 24), icon.Bounds.Size);
            var iconPosition = icon.TranslatePoint(new Point(), enter)!.Value;
            Assert.InRange(Math.Abs(iconPosition.X + 12 - enter.Bounds.Width / 2), 0, 1);
            Assert.InRange(Math.Abs(iconPosition.Y + 12 - enter.Bounds.Height / 2), 0, 1);
            Assert.Equal(Assert.IsAssignableFrom<ILinearGradientBrush>(braces.Background).GradientStops[2].Color, Color.Parse(light ? "#36D6BD" : "#8F9DFF"));
            Assert.Equal(Color.Parse(light ? "#E6EEF7" : "#1C284D"), Assert.IsAssignableFrom<ILinearGradientBrush>(enter.Background).GradientStops[2].Color);
            vm.AppendEnterOnSend = true;
            window.UpdateLayout();
            Assert.Equal(Assert.IsAssignableFrom<ILinearGradientBrush>(braces.Background).GradientStops[2].Color, Assert.IsAssignableFrom<ILinearGradientBrush>(enter.Background).GradientStops[2].Color);
            vm.Busy = true;
            Assert.False(enter.IsEnabled);
            return true;
        }
        finally { window.Close(); }
    }, CancellationToken.None);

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
            Assert.Equal(Color.Parse("#B3C0D7"), ((ISolidColorBrush)icon.Stroke!).Color);

            await vm.ToggleReceiveAsync();
            window.UpdateLayout();
            Assert.True(vm.ReceiveIndicatorActive);
            Assert.False(vm.ReceiveIndicatorActiveWithData);
            Assert.Contains("Odbiór włączony, bufor pusty", AutomationProperties.GetName(inbox));
            Assert.Contains("active", icon.Classes);
            Assert.Equal(Color.Parse("#82D1F6"), ((ISolidColorBrush)icon.Stroke!).Color);
            Assert.Contains("receive-stop", toggle.Classes);
            Assert.Equal("Wyłącz odbiór", vm.ReceiveToggleText);
            Assert.Equal(toggleSize, toggle.Bounds.Size);
            var presenter = toggle.GetVisualDescendants().OfType<ContentPresenter>().First(p => p.Name == "PART_ContentPresenter");
            Assert.Equal(Color.Parse("#FB7185"), Assert.IsAssignableFrom<ILinearGradientBrush>(presenter.Background).GradientStops[2].Color);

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
            Assert.Equal(Color.Parse("#8F9DFF"), ((ISolidColorBrush)icon.Stroke!).Color);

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
        var vm = new MainViewModel(vault, ble, null)
            { Unlocked = true, TextDrawerOpen = true, DrawerText = "typing" };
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
            ble.TextSendCompletion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var sending = vm.SendDrawerTextAsync();
            await ble.TextSendStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.True(vm.TextSending);
            window.UpdateLayout();
            using (window.CaptureRenderedFrame()) { }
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
            Assert.False(vm.ReceivedDataOpen);
            Assert.False(vm.ReceiveActive);
            ble.TextSendCompletion.TrySetResult();
            await sending;
            Assert.False(vm.TextSending);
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

    [Fact]
    public Task ClipboardButtonTapAndHoldToggleAutoPasteWithoutDoubleAction() => _session.Dispatch(async () =>
    {
        using var vault = new VaultStore(System.IO.Path.Combine(System.IO.Path.GetTempPath(), Guid.NewGuid() + ".kdbx"));
        var ble = new ReceiveBle();
        var settings = new MemoryAutoPasteSettings();
        var vm = new MainViewModel(vault, ble, null, autoPasteSettings: settings)
        {
            Unlocked = true,
            DrawerText = "initial"
        };
        var previousFallback = App.ClipboardTextFallback;
        var previousClipboardCheck = App.ClipboardTextIsOwn;
        var clipboardReads = 0;
        App.ClipboardTextFallback = () => $"clipboard-{++clipboardReads}";
        App.ClipboardTextIsOwn = _ => false;
        var view = new MainView { DataContext = vm };
        var window = new Window { Width = 360, Height = 750, Content = view };
        try
        {
            window.Show();
            await Task.Delay(300);
            await window.Clipboard!.ClearAsync();
            window.UpdateLayout();
            using (window.CaptureRenderedFrame()) { }

            var drawerHandle = window.GetVisualDescendants().OfType<Button>()
                .Single(button => AutomationProperties.GetName(button) == "Otwórz lub zamknij szufladę tekstową");
            var paste = view.FindControl<Button>("PasteDrawerTextButton")!;
            var icon = paste.GetVisualDescendants().OfType<Path>().Single();
            var initialSize = paste.Bounds.Size;
            var iconPosition = icon.TranslatePoint(new Point(0, 0), paste)!.Value;
            Assert.Contains("auto-paste-active", paste.Classes);
            var enabledIconColor = ((ISolidColorBrush)icon.Stroke!).Color;

            async Task Tap(Control control)
            {
                window.UpdateLayout();
                var location = control.TranslatePoint(new Rect(control.Bounds.Size).Center, window)!.Value;
                using (var touch = window.TouchBegin(location)) window.TouchEnd(touch, location);
                await Task.Delay(250);
            }

            async Task Hold(Control control)
            {
                window.UpdateLayout();
                var location = control.TranslatePoint(new Rect(control.Bounds.Size).Center, window)!.Value;
                using (var touch = window.TouchBegin(location))
                {
                    await Task.Delay(600);
                    window.TouchEnd(touch, location);
                }
                await Task.Delay(100);
            }

            await Tap(drawerHandle);
            Assert.Equal(1, clipboardReads);
            Assert.Equal("clipboard-1", vm.DrawerText);

            vm.DrawerText = "preserved while disabled";
            await Hold(paste);
            Assert.False(vm.AutoPasteOnDrawerOpen);
            Assert.False(settings.AutoPasteOnDrawerOpen);
            Assert.DoesNotContain("auto-paste-active", paste.Classes);
            var disabledIconColor = ((ISolidColorBrush)icon.Stroke!).Color;
            Assert.NotEqual(enabledIconColor, disabledIconColor);
            Assert.Equal(1, clipboardReads);
            Assert.Equal(initialSize, paste.Bounds.Size);
            var disabledIconPosition = icon.TranslatePoint(new Point(0, 0), paste)!.Value;
            Assert.Equal(iconPosition, disabledIconPosition);

            await Tap(drawerHandle);
            await Tap(drawerHandle);
            Assert.Equal(1, clipboardReads);
            Assert.Equal("preserved while disabled", vm.DrawerText);
            await Tap(paste);
            Assert.Equal(2, clipboardReads);
            Assert.Equal("clipboard-2", vm.DrawerText);

            await Hold(paste);
            Assert.True(vm.AutoPasteOnDrawerOpen);
            Assert.True(settings.AutoPasteOnDrawerOpen);
            Assert.Contains("auto-paste-active", paste.Classes);
            Assert.Equal(2, clipboardReads);

            ble.TextSendCompletion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var send = vm.SendDrawerTextAsync();
            await ble.TextSendStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.False(paste.IsEnabled);
            await Tap(paste);
            await Hold(paste);
            Assert.True(vm.AutoPasteOnDrawerOpen);
            Assert.Equal(2, clipboardReads);
            ble.TextSendCompletion.TrySetResult();
            await send;

            await Tap(drawerHandle);
            await Tap(drawerHandle);
            Assert.Equal(3, clipboardReads);
            Assert.Equal("clipboard-3", vm.DrawerText);
            return true;
        }
        finally
        {
            App.ClipboardTextFallback = previousFallback;
            App.ClipboardTextIsOwn = previousClipboardCheck;
            window.Close();
        }
    }, CancellationToken.None);

    private sealed class DeviceVersionBle : IBleService
    {
        private string? _id;
        private DongleProtocolVersions? _versions;
        private int _rssi = -50;
        public event Action<string, bool>? StateChanged;
        public event Action? DevicesChanged;
        public string Status => "Gotowy";
        public bool IsConnected => _id is not null;
        public string ActiveDeviceId => _id ?? "";
        public IReadOnlyList<HidDeviceStatus> Devices => new[] { "A", "B" }
            .Select(id => new HidDeviceStatus(id, id, _rssi, true, id == _id)
            {
                ProtocolVersions = id == _id ? _versions : null,
                Authenticated = id == _id
            }).ToArray();
        public Task<DeviceSettingsSnapshot> ReadDeviceSettingsAsync(string deviceId, CancellationToken cancellationToken = default) =>
            Task.FromResult(new DeviceSettingsSnapshot(0x303A, 0x1001, true, false, true, false));
        public Task<IReadOnlyList<BondedBleDevice>> ReadBondedDevicesAsync(string deviceId, CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<BondedBleDevice>>(Array.Empty<BondedBleDevice>());
        public Task<string> ReadCdcDiagnosticsSectionAsync(string deviceId, int section, CancellationToken cancellationToken) =>
            Task.FromResult($"{{\"v\":1,\"ok\":true,\"code\":\"cdcDiagnostics\",\"section\":{section},\"sections\":8}}");
        public void SetConnection(string? id, DongleProtocolVersions? versions)
        {
            _id = id;
            _versions = versions;
            StateChanged?.Invoke(Status, IsConnected);
            DevicesChanged?.Invoke();
        }
        public void UpdateRssi(int rssi)
        {
            _rssi = rssi;
            DevicesChanged?.Invoke();
        }
        public Task SelectDeviceAsync(string deviceId)
        {
            SetConnection(deviceId, null);
            return Task.CompletedTask;
        }
        public string? QuickActionCompatibilityError(IReadOnlyList<QuickActionStep> steps) => null;
        public Task CancelTypingAsync() => Task.CompletedTask;
        public Task<string> TypeAsync(string username, string password, bool passwordOnly = false) => Task.FromResult("");
        public Task<string> TypeQuickActionAsync(IReadOnlyList<QuickActionStep> steps) => Task.FromResult("");
    }

    private sealed class MemoryStore : IReceivedDataStore
    {
        public string Text { get; set; } = "";
        public string Load() => Text;
        public void Save(string text) => Text = text;
        public void Clear() => Text = "";
    }

    private sealed class MemoryAutoPasteSettings : IAutoPasteSettings
    {
        public bool AutoPasteOnDrawerOpen { get; private set; } = true;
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

    private sealed class IntervalBle : IBleService
    {
        public event Action<string, bool>? StateChanged;
        public string Status => "Gotowy";
        public bool IsConnected => true;
        public KeyIntervalCapabilities KeyIntervalCapabilities { get; private set; } = new(5, 50, 500);
        public void Switch(KeyIntervalCapabilities capabilities)
        {
            KeyIntervalCapabilities = capabilities;
            StateChanged?.Invoke(Status, true);
        }
        public Task<string> TypeAsync(string username, string password, bool passwordOnly = false) => Task.FromResult("");
        public string? QuickActionCompatibilityError(IReadOnlyList<QuickActionStep> steps) => null;
        public Task<string> TypeQuickActionAsync(IReadOnlyList<QuickActionStep> steps) => Task.FromResult("");
        public Task CancelTypingAsync() => Task.CompletedTask;
    }

    private sealed class ReceiveBle : IBleService
    {
        public readonly byte[] Bytes = Encoding.UTF8.GetBytes("dane");
        public TaskCompletionSource TextSendStarted { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource? TextSendCompletion { get; set; }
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
        public Task SendTextAsync(ParsedTextTransfer text, int intervalMs, string expectedDeviceId,
            IProgress<int> progress, CancellationToken cancellationToken)
        {
            TextSendStarted.TrySetResult();
            return TextSendCompletion?.Task.WaitAsync(cancellationToken) ?? Task.CompletedTask;
        }
    }
}
