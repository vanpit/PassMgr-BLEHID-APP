using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.VisualTree;
using PassMgr.Ble;
using PassMgr.Vault;
using PassMgr.ViewModels;
using PassMgr.Views;

namespace PassMgr.Tests;

public sealed class HeadlessGestureApp : App
{
    public override void Initialize()
    {
        base.Initialize();
        RequestedThemeVariant = Avalonia.Styling.ThemeVariant.Dark;
    }

#if DEBUG
    protected override bool EnableDeveloperTools => false;
#endif
}

public static class GestureTestApp
{
    public static AppBuilder BuildAvaloniaApp() =>
        AppBuilder.Configure<HeadlessGestureApp>().UseSkia().UseHeadless(new AvaloniaHeadlessPlatformOptions
        {
            UseHeadlessDrawing = false
        });
}

[CollectionDefinition("Pinned scheme gestures", DisableParallelization = true)]
public sealed class PinnedSchemeGestureCollection;

[Collection("Pinned scheme gestures")]
public class PinnedSchemeGestureTests : IDisposable
{
    private readonly HeadlessUnitTestSession _session = HeadlessUnitTestSession.StartNew(typeof(GestureTestApp));

    public void Dispose() => _session.Dispose();

    [Fact]
    public Task SharedTextIsOpenedAfterUnlockWithoutReadingClipboard() => _session.Dispatch(async () =>
    {
        using var vault = new VaultStore(System.IO.Path.Combine(System.IO.Path.GetTempPath(), Guid.NewGuid() + ".kdbx"));
        var shares = App.PendingShares;
        var vm = new MainViewModel(vault, null, null, pendingShares: shares);
        var oldFallback = App.ClipboardTextFallback;
        var window = new Window { Width = 440, Height = 1000, Content = new MainView { DataContext = vm } };
        try
        {
            var clipboardReads = 0;
            App.ClipboardTextFallback = () => { clipboardReads++; return "clipboard"; };
            window.Show();
            shares.SetReady(true);
            shares.Enqueue("Zażółć\n\ttext");
            await Task.Delay(50);
            Assert.False(vm.TextDrawerOpen);
            Assert.Equal("", vm.DrawerText);
            vm.Unlocked = true;
            await Task.Delay(50);
            Assert.True(vm.TextDrawerOpen);
            Assert.Equal("Zażółć\n\ttext", vm.DrawerText);
            Assert.Equal(0, clipboardReads);
            Assert.False(shares.HasPending);
            return true;
        }
        finally
        {
            window.Close();
            shares.Clear();
            shares.SetReady(false);
            App.ClipboardTextFallback = oldFallback;
        }
    }, CancellationToken.None);

    [Fact]
    public Task DrawerOpeningAndPasteButtonBothUseClipboardFallback() => _session.Dispatch(async () =>
    {
        using var fixture = await Fixture.CreateAsync(true);
        var oldFallback = App.ClipboardTextFallback;
        try
        {
            await fixture.Window.Clipboard!.ClearAsync();
            var calls = 0;
            App.ClipboardTextFallback = () => ++calls == 1 ? "pierwszy\ntekst" : "drugi 😀";
            var buttons = fixture.Window.GetVisualDescendants().OfType<Button>().ToArray();
            var toggle = buttons.Single(b => Avalonia.Automation.AutomationProperties.GetName(b) == "Otwórz lub zamknij szufladę tekstową");
            var paste = buttons.Single(b => b.Name == "PasteDrawerTextButton");

            toggle.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.True(fixture.Vm.TextDrawerOpen);
            Assert.Equal("pierwszy\ntekst", fixture.Vm.DrawerText);
            paste.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.Equal("drugi 😀", fixture.Vm.DrawerText);
            Assert.Equal(2, calls);
        }
        finally
        {
            App.ClipboardTextFallback = oldFallback;
        }
        return true;
    }, CancellationToken.None);

    [Fact]
    public Task SchemeActionOverlayClosesOnDownwardHeaderGesture() => _session.Dispatch(async () =>
    {
        using var fixture = await Fixture.CreateAsync(true);
        fixture.Item.OpenActionCommand.Execute(null);
        Assert.True(fixture.Vm.SchemeActionOverlayOpen);
        fixture.Window.UpdateLayout();
        using (fixture.Window.CaptureRenderedFrame()) { }
        var header = fixture.Window.GetVisualDescendants().OfType<Border>()
            .Single(border => border.Name == "SchemeActionDismissHandle");
        var start = header.TranslatePoint(new Rect(header.Bounds.Size).Center, fixture.Window)!.Value;
        var end = start + new Vector(0, 120);
        using var pointer = fixture.Window.TouchBegin(start);
        fixture.Window.TouchMove(pointer, end);
        fixture.Window.TouchEnd(pointer, end);
        Assert.False(fixture.Vm.SchemeActionOverlayOpen);
        return true;
    }, CancellationToken.None);

    [Fact]
    public Task SchemeActionOverlayClosesOnSystemBackRequest() => _session.Dispatch(async () =>
    {
        using var fixture = await Fixture.CreateAsync(true);
        fixture.Item.OpenActionCommand.Execute(null);
        Assert.True(App.CloseTextDrawer?.Invoke());
        Assert.False(fixture.Vm.SchemeActionOverlayOpen);
        return true;
    }, CancellationToken.None);

    [Theory]
    [InlineData(0, 40)]
    [InlineData(120, 120)]
    public Task SchemeActionOverlayIgnoresNonDismissalGestures(double x, double y) => _session.Dispatch(async () =>
    {
        using var fixture = await Fixture.CreateAsync(true);
        fixture.Item.OpenActionCommand.Execute(null);
        fixture.Window.UpdateLayout();
        using (fixture.Window.CaptureRenderedFrame()) { }
        var header = fixture.Window.GetVisualDescendants().OfType<Border>()
            .Single(border => border.Name == "SchemeActionDismissHandle");
        var start = header.TranslatePoint(new Rect(header.Bounds.Size).Center, fixture.Window)!.Value;
        var end = start + new Vector(x, y);
        using var pointer = fixture.Window.TouchBegin(start);
        fixture.Window.TouchMove(pointer, end);
        fixture.Window.TouchEnd(pointer, end);
        Assert.True(fixture.Vm.SchemeActionOverlayOpen);
        return true;
    }, CancellationToken.None);

    [Fact]
    public Task QuickActionCancelUsesDrawerStopColors() => _session.Dispatch(async () =>
    {
        using var fixture = await Fixture.CreateAsync(true);
        fixture.Vm.Busy = true;
        fixture.Vm.QuickActionExecuting = true;
        var buttons = fixture.Window.GetVisualDescendants().OfType<Button>().ToArray();
        var cancel = buttons.Single(b => Equals(b.Content, "Anuluj szybką akcję"));
        var stop = buttons.Single(b => Avalonia.Automation.AutomationProperties.GetName(b) == "Zatrzymaj wysyłanie");
        stop.IsVisible = true;
        fixture.Window.UpdateLayout();
        using (fixture.Window.CaptureRenderedFrame()) { }
        Assert.True(cancel.IsEffectivelyVisible);
        Assert.Equal(61.5, cancel.Bounds.Height);
        var text = cancel.GetVisualDescendants().OfType<TextBlock>().Single();
        var center = text.TranslatePoint(new Point(text.Bounds.Width / 2, text.Bounds.Height / 2), cancel)!.Value;
        Assert.InRange(center.X - cancel.Bounds.Width / 2, -1, 1);
        Assert.InRange(center.Y - cancel.Bounds.Height / 2, -1, 1);
        var cancelPresenter = cancel.GetVisualDescendants().OfType<ContentPresenter>().Single(p => p.Name == "PART_ContentPresenter");
        var stopPresenter = stop.GetVisualDescendants().OfType<ContentPresenter>().Single(p => p.Name == "PART_ContentPresenter");
        var stopIcon = stop.GetVisualDescendants().OfType<Border>().Single();
        Assert.IsAssignableFrom<ILinearGradientBrush>(stopPresenter.Background);
        Assert.Same(stopPresenter.Background, cancelPresenter.Background);
        Assert.Equal(stopPresenter.BorderBrush?.ToString(), cancelPresenter.BorderBrush?.ToString());
        var glyphSurface = Assert.IsAssignableFrom<ILinearGradientBrush>(stopIcon.Background);
        Assert.Equal(glyphSurface.GradientStops[2].Color,
            Assert.IsAssignableFrom<ISolidColorBrush>(cancelPresenter.Foreground).Color);
        return true;
    }, CancellationToken.None);

    [Fact]
    public Task UnlockButtonsAreFiftyPercentTallerAndLabelsAreCentered() => _session.Dispatch(async () =>
    {
        using var fixture = await Fixture.CreateAsync(true);
        fixture.Vm.LockCommand.Execute(null);
        var buttons = fixture.Window.GetVisualDescendants().OfType<Button>().Where(b =>
            Equals(b.Content, "Odblokuj") || Equals(b.Content, "Odblokuj odciskiem / biometrią")).ToArray();
        foreach (var button in buttons) button.IsVisible = true;
        fixture.Window.UpdateLayout();
        using (fixture.Window.CaptureRenderedFrame()) { }
        Assert.Equal(2, buttons.Length);
        foreach (var button in buttons)
        {
            Assert.Equal(61.5, button.Bounds.Height);
            var text = button.GetVisualDescendants().OfType<TextBlock>().Single();
            var center = text.TranslatePoint(new Point(text.Bounds.Width / 2, text.Bounds.Height / 2), button)!.Value;
            Assert.InRange(center.X - button.Bounds.Width / 2, -1, 1);
            Assert.InRange(center.Y - button.Bounds.Height / 2, -1, 1);
        }
        return true;
    }, CancellationToken.None);

    [Fact]
    public Task MasterPasswordFieldsMatchSearchHeightAndCenterTheirContent() => _session.Dispatch(async () =>
    {
        using var fixture = await Fixture.CreateAsync(true);
        var search = fixture.Window.GetVisualDescendants().OfType<TextBox>()
            .Single(t => t.PlaceholderText == "Szukaj loginu...");
        var searchHeight = search.Bounds.Height;
        fixture.Vm.LockCommand.Execute(null);
        fixture.Vm.Creating = true;
        fixture.Window.UpdateLayout();
        using (fixture.Window.CaptureRenderedFrame()) { }
        var fields = fixture.Window.GetVisualDescendants().OfType<TextBox>()
            .Where(t => t.PlaceholderText is "Hasło główne" or "Powtórz hasło główne").ToArray();
        Assert.Equal(2, fields.Length);
        foreach (var field in fields)
        {
            Assert.True(field.IsEffectivelyVisible);
            Assert.Equal(searchHeight, field.Bounds.Height);
            var placeholder = field.GetVisualDescendants().OfType<TextBlock>().Single(t => t.Name == "PART_Placeholder");
            var presenter = field.GetVisualDescendants().OfType<TextPresenter>().Single();
            Assert.True(placeholder.IsEffectivelyVisible);
            var placeholderCenter = placeholder.TranslatePoint(new Point(0, placeholder.Bounds.Height / 2), field)!.Value.Y;
            Assert.InRange(placeholderCenter - field.Bounds.Height / 2, -1, 1);
            field.Text = "sample";
            fixture.Window.UpdateLayout();
            using (fixture.Window.CaptureRenderedFrame()) { }
            var textCenter = presenter.TranslatePoint(new Point(0, presenter.Bounds.Height / 2), field)!.Value.Y;
            Assert.InRange(textCenter - field.Bounds.Height / 2, -1, 1);
        }
        return true;
    }, CancellationToken.None);

    [Theory]
    [InlineData(320)]
    [InlineData(440)]
    public Task ScreenCaptureToggleInDeviceManagerAppliesImmediately(int width) => _session.Dispatch(async () =>
    {
        var protection = new FakeScreenCaptureProtection();
        using var fixture = await Fixture.CreateAsync(true, screenCaptureProtection: protection);
        fixture.Window.Width = width;
        fixture.Vm.OpenDeviceManagerCommand.Execute(null);
        fixture.Window.UpdateLayout();
        using (fixture.Window.CaptureRenderedFrame()) { }
        var toggle = fixture.Window.GetVisualDescendants().OfType<ToggleSwitch>()
            .Single(t => Avalonia.Automation.AutomationProperties.GetName(t) == "Blokuj zrzuty ekranu");
        var automatic = fixture.Window.GetVisualDescendants().OfType<ToggleSwitch>()
            .Single(t => Avalonia.Automation.AutomationProperties.GetName(t) == "Automatyczny wybór dongla");
        Assert.Contains(fixture.Window.GetVisualDescendants().OfType<TextBlock>(),
            t => t.IsEffectivelyVisible && t.Text == "Automatyczny wybór dongla");
        var toggleBorder = toggle.GetVisualDescendants().OfType<Border>().Single(b => b.Name == "OuterBorder");
        var automaticBorder = automatic.GetVisualDescendants().OfType<Border>().Single(b => b.Name == "OuterBorder");
        var toggleRight = toggleBorder.TranslatePoint(new Point(toggleBorder.Bounds.Width, 0), fixture.Window)!.Value.X;
        var automaticRight = automaticBorder.TranslatePoint(new Point(automaticBorder.Bounds.Width, 0), fixture.Window)!.Value.X;
        var row = toggle.GetVisualAncestors().OfType<Grid>().First();
        var rowRight = row.TranslatePoint(new Point(row.Bounds.Width, 0), fixture.Window)!.Value.X;
        Assert.InRange(toggleRight - automaticRight, -1, 1);
        Assert.InRange(rowRight - toggleRight, 0, 16);
        Assert.True(toggle.TranslatePoint(new Point(), fixture.Window)!.Value.Y <
                    automatic.TranslatePoint(new Point(), fixture.Window)!.Value.Y);
        Assert.True(toggle.IsEffectivelyVisible);
        Assert.True(toggle.IsChecked);
        var point = toggle.TranslatePoint(new Point(20, toggle.Bounds.Height / 2), fixture.Window)!.Value;
        var hit = fixture.Window.InputHitTest(point) as Visual;
        Assert.True(hit?.GetSelfAndVisualAncestors().Contains(toggle) == true,
            $"Toggle {toggle.Bounds}, point {point}, hit " +
            string.Join(" > ", hit?.GetSelfAndVisualAncestors().OfType<Control>()
                .Select(c => $"{c.GetType().Name}#{c.Name}({c.Bounds})") ?? Array.Empty<string>()));
        using (var touch = fixture.Window.TouchBegin(point))
            fixture.Window.TouchEnd(touch, point);
        Assert.False(fixture.Vm.BlockScreenCaptures);
        Assert.False(protection.IsEnabled);
        using (var touch = fixture.Window.TouchBegin(point))
            fixture.Window.TouchEnd(touch, point);
        Assert.True(fixture.Vm.BlockScreenCaptures);
        Assert.True(protection.IsEnabled);
        return true;
    }, CancellationToken.None);

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task GeneratorHintIsCenteredBelowButtonInBothForms(bool editing) => _session.Dispatch(async () =>
    {
        using var fixture = await Fixture.CreateAsync(true);
        fixture.Window.Width = 320;
        var (button, _) = fixture.OpenGeneratorForm(editing);
        var hint = fixture.Window.GetVisualDescendants().OfType<TextBlock>()
            .Single(t => t.Text == "Przytrzymaj, aby dostosować parametry hasła.");
        var ascii = fixture.Window.GetVisualDescendants().OfType<TextBlock>()
            .Single(t => t.Text?.StartsWith("Login i hasło muszą używać") == true);
        var buttonOrigin = button.TranslatePoint(new Point(), fixture.Window)!.Value;
        var hintOrigin = hint.TranslatePoint(new Point(), fixture.Window)!.Value;
        var asciiOrigin = ascii.TranslatePoint(new Point(), fixture.Window)!.Value;
        Assert.True(hint.IsEffectivelyVisible);
        Assert.InRange(hintOrigin.Y - (buttonOrigin.Y + button.Bounds.Height), 4, 6);
        Assert.InRange((hintOrigin.X + hint.Bounds.Width / 2) - (buttonOrigin.X + button.Bounds.Width / 2), -1, 1);
        Assert.True(asciiOrigin.Y - (hintOrigin.Y + hint.Bounds.Height) >= 12);
        Assert.Equal(TextAlignment.Center, hint.TextAlignment);
        Assert.Equal(TextWrapping.Wrap, hint.TextWrapping);
        Assert.Equal(ascii.FontSize, hint.FontSize);
        Assert.Equal(ascii.Foreground?.ToString(), hint.Foreground?.ToString());
        return true;
    }, CancellationToken.None);

    [Theory]
    [InlineData(320)]
    [InlineData(360)]
    [InlineData(440)]
    public Task GeneratorDialogControlsAreCenteredAndCheckboxRowsAreClickable(int width) => _session.Dispatch(async () =>
    {
        using var fixture = await Fixture.CreateAsync(true);
        fixture.Window.Width = width;
        fixture.OpenGeneratorForm(false);
        fixture.Vm.OpenGeneratorSettings();
        fixture.Window.UpdateLayout();
        using (fixture.Window.CaptureRenderedFrame()) { }
        var reset = fixture.Window.GetVisualDescendants().OfType<Button>().Single(b => Equals(b.Content, "Domyślne"));
        var buttons = reset.GetVisualAncestors().OfType<Grid>().First().Children.OfType<Button>().ToArray();
        Assert.Equal(3, buttons.Length);
        var customField = fixture.Window.GetVisualDescendants().OfType<TextBox>()
            .Single(t => t.PlaceholderText == "Wpisz własne znaki");
        var fieldOrigin = customField.TranslatePoint(new Point(), fixture.Window)!.Value.X;
        var firstOrigin = buttons[0].TranslatePoint(new Point(), fixture.Window)!.Value.X;
        var lastRight = buttons[2].TranslatePoint(new Point(buttons[2].Bounds.Width, 0), fixture.Window)!.Value.X;
        Assert.InRange(firstOrigin - fieldOrigin, -1, 1);
        Assert.InRange(lastRight - (fieldOrigin + customField.Bounds.Width), -1, 1);
        foreach (var button in buttons)
        {
            Assert.InRange(button.Bounds.Width - buttons[0].Bounds.Width, -1, 1);
            Assert.Equal(buttons[0].Bounds.Height, button.Bounds.Height);
            Assert.True(button.Bounds.Height >= 48);
            Assert.Equal(buttons[0].CornerRadius, button.CornerRadius);
            var text = button.GetVisualDescendants().OfType<TextBlock>().Single();
            Assert.True(text.TextLayout.Width <= text.Bounds.Width + 0.1);
            var center = text.TranslatePoint(new Point(text.Bounds.Width / 2, text.Bounds.Height / 2), button)!.Value;
            Assert.InRange(center.X - button.Bounds.Width / 2, -1, 1);
            Assert.InRange(center.Y - button.Bounds.Height / 2, -1, 1);
        }
        Assert.InRange(buttons[1].Bounds.X - buttons[0].Bounds.Right, 7, 9);
        Assert.InRange(buttons[2].Bounds.X - buttons[1].Bounds.Right, 7, 9);

        var checkboxes = fixture.Window.GetVisualDescendants().OfType<CheckBox>()
            .Where(c => c.Classes.Contains("generator-option")).ToArray();
        Assert.Equal(4, checkboxes.Length);
        foreach (var checkbox in checkboxes)
        {
            var square = checkbox.GetVisualDescendants().OfType<Border>().Single(c => c.Name == "NormalRectangle");
            var text = checkbox.GetVisualDescendants().OfType<TextBlock>().Single();
            var squareCenter = square.TranslatePoint(new Point(0, square.Bounds.Height / 2), checkbox)!.Value.Y;
            var textCenter = text.TranslatePoint(new Point(0, text.Bounds.Height / 2), checkbox)!.Value.Y;
            Assert.InRange(squareCenter - textCenter, -1, 1);
            Assert.True(checkbox.Bounds.Height >= 48);

            var point = checkbox.TranslatePoint(new Point(checkbox.Bounds.Width - 2, 2), fixture.Window)!.Value;
            var hit = fixture.Window.InputHitTest(point) as Visual;
            Assert.Contains(checkbox, hit!.GetSelfAndVisualAncestors());
            var wasChecked = checkbox.IsChecked;
            using (var touch = fixture.Window.TouchBegin(point))
                fixture.Window.TouchEnd(touch, point);
            Assert.NotEqual(wasChecked, checkbox.IsChecked);
        }
        return true;
    }, CancellationToken.None);

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task GeneratorButtonHandlesShortAndLongTouchesInEntryForms(bool editing) => _session.Dispatch(async () =>
    {
        using var fixture = await Fixture.CreateAsync(true);
        var (button, point) = fixture.OpenGeneratorForm(editing);

        Assert.True(button.Focus());
        fixture.Window.KeyPress(Key.Space, RawInputModifiers.None, PhysicalKey.Space, null);
        var keyboardPressedStyle = GeneratorButtonStyle(button);
        fixture.Window.KeyRelease(Key.Space, RawInputModifiers.None, PhysicalKey.Space, null);
        Assert.NotEqual(keyboardPressedStyle, GeneratorButtonStyle(button));
        fixture.Vm.NewPassword = "before-short-touch";
        var changes = 0;
        fixture.Vm.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(MainViewModel.NewPassword)) changes++;
        };
        using (var touch = fixture.Window.TouchBegin(point))
        {
            Assert.Contains("generator-pressed", button.Classes);
            Assert.Equal(keyboardPressedStyle, GeneratorButtonStyle(button));
            fixture.Window.TouchEnd(touch, point);
        }
        Assert.DoesNotContain("generator-pressed", button.Classes);
        Assert.Equal(20, fixture.Vm.NewPassword.Length);
        Assert.Equal(1, changes);
        Assert.False(fixture.Vm.GeneratorSettingsOpen);

        fixture.Vm.NewPassword = "before-long-touch";
        changes = 0;
        using (var touch = fixture.Window.TouchBegin(point))
        {
            Assert.Equal(keyboardPressedStyle, GeneratorButtonStyle(button));
            await Task.Delay(200);
            Assert.Contains("generator-pressed", button.Classes);
            Assert.Equal(keyboardPressedStyle, GeneratorButtonStyle(button));
            await Task.Delay(550);
            Assert.True(fixture.Vm.GeneratorSettingsOpen);
            Assert.DoesNotContain("generator-pressed", button.Classes);
            Assert.Equal("before-long-touch", fixture.Vm.NewPassword);
            Assert.Equal(0, changes);
            fixture.Window.TouchEnd(touch, point);
        }
        Assert.True(fixture.Vm.GeneratorSettingsOpen);
        Assert.Equal("before-long-touch", fixture.Vm.NewPassword);
        fixture.Vm.CancelGeneratorSettingsCommand.Execute(null);
        fixture.Window.UpdateLayout();
        using (fixture.Window.CaptureRenderedFrame()) { }

        Assert.True(button.IsEffectivelyEnabled);
        using (var touch = fixture.Window.TouchBegin(point))
            fixture.Window.TouchEnd(touch, point);
        Assert.Equal(20, fixture.Vm.NewPassword.Length);
        Assert.Equal(1, changes);
        Assert.False(fixture.Vm.GeneratorSettingsOpen);

        fixture.Vm.OpenGeneratorSettings();
        fixture.Vm.GeneratorLength = 32;
        fixture.Vm.ConfirmGeneratorSettingsCommand.Execute(null);
        Assert.Equal("Generuj hasło — 32 znaki", button.Content);
        Assert.Equal(32, fixture.Vm.NewPassword.Length);
        using (var touch = fixture.Window.TouchBegin(point))
            fixture.Window.TouchEnd(touch, point);
        Assert.Equal(32, fixture.Vm.NewPassword.Length);
        return true;
    }, CancellationToken.None);

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task GeneratorButtonCancelsTouchWhenPointerLeavesOrCaptureIsLost(bool editing) => _session.Dispatch(async () =>
    {
        using var fixture = await Fixture.CreateAsync(true);
        var (button, point) = fixture.OpenGeneratorForm(editing);
        fixture.Vm.NewPassword = "unchanged-password";
        using (var touch = fixture.Window.TouchBegin(point))
        {
            Assert.Contains("generator-pressed", button.Classes);
            var outside = point + new Vector(0, button.Bounds.Height + 20);
            fixture.Window.TouchMove(touch, outside);
            Assert.DoesNotContain("generator-pressed", button.Classes);
            fixture.Window.TouchMove(touch, point);
            Assert.DoesNotContain("generator-pressed", button.Classes);
            await Task.Delay(750);
            fixture.Window.TouchEnd(touch, point);
        }
        Assert.Equal("unchanged-password", fixture.Vm.NewPassword);
        Assert.False(fixture.Vm.GeneratorSettingsOpen);

        IPointer? pointer = null;
        EventHandler<PointerPressedEventArgs> capturePointer = (_, e) => pointer = e.Pointer;
        fixture.Window.AddHandler(InputElement.PointerPressedEvent, capturePointer, RoutingStrategies.Tunnel, true);
        using (var touch = fixture.Window.TouchBegin(point))
        {
            Assert.Contains("generator-pressed", button.Classes);
            Assert.Same(button, pointer!.Captured);
            pointer.Capture(fixture.Window);
            Assert.DoesNotContain("generator-pressed", button.Classes);
            await Task.Delay(750);
            fixture.Window.TouchEnd(touch, point);
        }
        fixture.Window.RemoveHandler(InputElement.PointerPressedEvent, capturePointer);
        Assert.Equal("unchanged-password", fixture.Vm.NewPassword);
        Assert.False(fixture.Vm.GeneratorSettingsOpen);

        using (fixture.Window.TouchBegin(point))
            Assert.Contains("generator-pressed", button.Classes);
        Assert.DoesNotContain("generator-pressed", button.Classes);
        await Task.Delay(750);
        Assert.Equal("unchanged-password", fixture.Vm.NewPassword);
        Assert.False(fixture.Vm.GeneratorSettingsOpen);

        using (var touch = fixture.Window.TouchBegin(point))
            fixture.Window.TouchEnd(touch, point);
        Assert.Equal(20, fixture.Vm.NewPassword.Length);
        return true;
    }, CancellationToken.None);

    private static (string? Background, string? Border, string? Foreground) GeneratorButtonStyle(Button button)
    {
        var presenter = button.GetVisualDescendants().OfType<ContentPresenter>().Single(p => p.Name == "PART_ContentPresenter");
        return (presenter.Background?.ToString(), presenter.BorderBrush?.ToString(), presenter.Foreground?.ToString());
    }

    [Fact]
    public Task GeneratorButtonSupportsKeyboardActivation() => _session.Dispatch(async () =>
    {
        using var fixture = await Fixture.CreateAsync(true);
        var (button, _) = fixture.OpenGeneratorForm(false);
        fixture.Vm.NewPassword = "before-keyboard";
        Assert.True(button.Focus());
        fixture.Window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
        fixture.Window.KeyRelease(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
        Assert.Equal(20, fixture.Vm.NewPassword.Length);
        Assert.False(fixture.Vm.GeneratorSettingsOpen);
        return true;
    }, CancellationToken.None);

    [Fact]
    public Task ShortTapStillConfirmsButHoldingDoesNotClickOrSend() => _session.Dispatch(async () =>
    {
        using var fixture = await Fixture.CreateAsync(true);
        var point = fixture.PointAt(0);
        using (var touch = fixture.Window.TouchBegin(point))
            fixture.Window.TouchEnd(touch, point);
        Assert.True(fixture.Vm.Confirming);
        Assert.Equal(0, fixture.Ble.Calls);
        fixture.Vm.CancelConfirmationCommand.Execute(null);
        fixture.Window.UpdateLayout();
        using (fixture.Window.CaptureRenderedFrame()) { }

        using (var touch = fixture.Window.TouchBegin(point))
        {
            await Task.Delay(600);
            Assert.Equal(1, fixture.Panel.Children[0].ZIndex);
            fixture.Window.TouchEnd(touch, point);
        }
        Assert.False(fixture.Vm.Confirming);
        Assert.Equal(0, fixture.Ble.Calls);
        Assert.Equal(fixture.OriginalBytes, File.ReadAllBytes(fixture.Path));
        Assert.All(fixture.Panel.Children, c => Assert.Null(c.RenderTransform));
        return true;
    }, CancellationToken.None);

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task DisabledOldPasswordCanBeDraggedWithNoWritesDuringMovement(bool connected) => _session.Dispatch(async () =>
    {
        using var fixture = await Fixture.CreateAsync(connected);
        Assert.False(fixture.Item.Schemes[2].CanExecute);
        var point = fixture.PointAt(2);
        var destination = fixture.PointAt(0);
        var original = fixture.Item.Schemes.Select(s => s.Scheme.Id).ToArray();
        using var touch = fixture.Window.TouchBegin(point);
        await Task.Delay(600);
        var dragged = fixture.Panel.Children[2];
        Assert.Equal(1, dragged.ZIndex);
        var transform = Assert.IsType<TransformGroup>(dragged.RenderTransform);
        Assert.Equal(1.1, Assert.IsType<ScaleTransform>(transform.Children[0]).ScaleX);
        Assert.Contains(dragged.GetVisualDescendants().OfType<Border>(),
            b => b.Classes.Contains("scheme-drag-outline") && b.Classes.Contains("dragging"));
        var scroll = fixture.Panel.GetVisualAncestors().OfType<ScrollViewer>().First();
        var offset = scroll.Offset;
        fixture.Window.TouchMove(touch, destination + new Vector(0, -30));
        Assert.Equal(offset, scroll.Offset);
        Assert.Equal(fixture.OriginalBytes, File.ReadAllBytes(fixture.Path));
        Assert.Equal(original, Assert.Single(fixture.Vault.Entries()).InputSchemeIds);
        Assert.Equal(original, fixture.Item.Schemes.Select(s => s.Scheme.Id));
        fixture.Window.TouchEnd(touch, destination);
        await fixture.WaitForSaveAsync();
        Assert.Equal(new[] { original[2], original[0], original[1] },
            Assert.Single(fixture.Vault.Entries()).InputSchemeIds);
        Assert.False(fixture.Vm.Confirming);
        Assert.Equal(0, fixture.Ble.Calls);
        Assert.All(fixture.Panel.Children, c => Assert.Null(c.RenderTransform));
        Assert.All(fixture.Item.Schemes.Where(s => !connected || s.Scheme.Id == InputSchemeRules.OldPasswordId),
            s => Assert.False(s.CanExecute));
        return true;
    }, CancellationToken.None);

    [Theory]
    [InlineData("background")]
    [InlineData("contact-canceled")]
    [InlineData("capture-lost")]
    public Task InterruptedDragRestoresOrderWithoutSavingOrClicking(string interruption) => _session.Dispatch(async () =>
    {
        using var fixture = await Fixture.CreateAsync(true);
        IPointer? pointer = null;
        fixture.Window.AddHandler(InputElement.PointerPressedEvent, (_, e) => pointer = e.Pointer,
            RoutingStrategies.Tunnel, true);
        var point = fixture.PointAt(0);
        using var touch = fixture.Window.TouchBegin(point);
        await Task.Delay(600);
        fixture.Window.TouchMove(touch, fixture.PointAt(2));
        Assert.Equal(1, fixture.Panel.Children[0].ZIndex);
        switch (interruption)
        {
            case "background": App.CancelPinnedSchemeDrag(); break;
            case "contact-canceled": touch.Dispose(); break;
            case "capture-lost": pointer!.Capture(fixture.Window); break;
        }
        Assert.All(fixture.Panel.Children, c =>
        {
            Assert.Null(c.RenderTransform);
            Assert.Equal(0, c.ZIndex);
        });
        Assert.Equal(fixture.OriginalBytes, File.ReadAllBytes(fixture.Path));
        Assert.Equal(InputSchemeRules.CreateDefaults().Take(3).Select(s => s.Id),
            fixture.Item.Schemes.Select(s => s.Scheme.Id));
        Assert.False(fixture.Vm.Confirming);
        Assert.Equal(0, fixture.Ble.Calls);
        return true;
    }, CancellationToken.None);

    [Fact]
    public Task MovementBeforeHoldAllowsScrollingAndCancelsReorder() => _session.Dispatch(async () =>
    {
        using var fixture = await Fixture.CreateAsync(true);
        var scroll = fixture.Panel.GetVisualAncestors().OfType<ScrollViewer>().First();
        Assert.IsType<StackPanel>(scroll.Content).MinHeight = 1600;
        fixture.Window.UpdateLayout();
        using (fixture.Window.CaptureRenderedFrame()) { }
        var point = fixture.PointAt(0);
        using var touch = fixture.Window.TouchBegin(point);
        fixture.Window.TouchMove(touch, point + new Vector(0, -20));
        fixture.Window.TouchMove(touch, point + new Vector(0, -80));
        Assert.True(scroll.Offset.Y > 0);
        await Task.Delay(600);
        fixture.Window.TouchEnd(touch, point + new Vector(0, -80));
        Assert.All(fixture.Panel.Children, c => Assert.Equal(0, c.ZIndex));
        Assert.Equal(fixture.OriginalBytes, File.ReadAllBytes(fixture.Path));
        Assert.False(fixture.Vm.Confirming);
        Assert.Equal(0, fixture.Ble.Calls);
        return true;
    }, CancellationToken.None);

    [Fact]
    public Task CanceledTouchBeforeHoldCannotStartDraggingLater() => _session.Dispatch(async () =>
    {
        using var fixture = await Fixture.CreateAsync(true);
        using (fixture.Window.TouchBegin(fixture.PointAt(0))) { }
        await Task.Delay(600);
        Assert.All(fixture.Panel.Children, c =>
        {
            Assert.Null(c.RenderTransform);
            Assert.Equal(0, c.ZIndex);
        });
        Assert.Equal(fixture.OriginalBytes, File.ReadAllBytes(fixture.Path));
        Assert.False(fixture.Vm.Confirming);
        return true;
    }, CancellationToken.None);

    [Fact]
    public Task DragStaysInItsEntryAndClampsToItsHorizontalBounds() => _session.Dispatch(async () =>
    {
        using var fixture = await Fixture.CreateAsync(false, secondEntry: true);
        var first = fixture.Item.Schemes.Select(s => s.Scheme.Id).ToArray();
        var second = fixture.Vm.Entries[1].Schemes.Select(s => s.Scheme.Id).ToArray();
        var secondPanel = fixture.Window.GetVisualDescendants().OfType<PinnedSchemePanel>()
            .Single(p => p.DataContext == fixture.Vm.Entries[1]);
        var target = secondPanel.TranslatePoint(new Point(secondPanel.Bounds.Width + 200, 20), fixture.Window)!.Value;
        using var touch = fixture.Window.TouchBegin(fixture.PointAt(0));
        await Task.Delay(600);
        fixture.Window.TouchMove(touch, target);
        var dragged = fixture.Panel.Children[0];
        var translation = Assert.IsType<TransformGroup>(dragged.RenderTransform).Children.OfType<TranslateTransform>().Single();
        Assert.Equal(0, translation.Y);
        Assert.Equal(fixture.Panel.Children[2].Bounds.X - dragged.Bounds.X, translation.X);
        fixture.Window.TouchEnd(touch, target);
        await fixture.WaitForSaveAsync();
        Assert.Equal(new[] { first[1], first[2], first[0] }, fixture.Item.Schemes.Select(s => s.Scheme.Id));
        Assert.Equal(second, fixture.Vm.Entries[1].Schemes.Select(s => s.Scheme.Id));
        Assert.Equal(second, fixture.Vault.Entries().Single(e => e.Title == "Other").InputSchemeIds);
        Assert.False(fixture.Vm.Confirming);
        return true;
    }, CancellationToken.None);

    private sealed class Fixture : IDisposable
    {
        private readonly string _directory = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "passmgr-gesture-" + Guid.NewGuid());
        public string Path => System.IO.Path.Combine(_directory, "vault.kdbx");
        public VaultStore Vault { get; }
        public MainViewModel Vm { get; }
        public FakeBle Ble { get; } = new();
        public Window Window { get; } = new() { Width = 440, Height = 1000 };
        public EntryViewModel Item => Vm.Entries[0];
        public PinnedSchemePanel Panel => Window.GetVisualDescendants().OfType<PinnedSchemePanel>()
            .Single(p => p.DataContext == Item);
        public byte[] OriginalBytes { get; private set; } = Array.Empty<byte>();

        private Fixture(bool secondEntry, IScreenCaptureProtection? screenCaptureProtection)
        {
            Directory.CreateDirectory(_directory);
            Vault = new VaultStore(Path);
            Vault.Create("test master password");
            Vault.Add("Example", "alice", "secret");
            if (secondEntry) Vault.Add("Other", "bob", "other secret");
            Vault.Lock();
            Vm = new MainViewModel(Vault, Ble, null, screenCaptureProtection: screenCaptureProtection) { MasterPassword = "test master password" };
        }

        public static async Task<Fixture> CreateAsync(bool connected, bool secondEntry = false,
            IScreenCaptureProtection? screenCaptureProtection = null)
        {
            var fixture = new Fixture(secondEntry, screenCaptureProtection);
            await fixture.Vm.UnlockCommand.ExecuteAsync(null);
            fixture.Vm.Connected = connected;
            foreach (var item in fixture.Vm.Entries) item.Expanded = true;
            fixture.Window.Content = new MainView { DataContext = fixture.Vm };
            fixture.Window.Show();
            fixture.Window.UpdateLayout();
            using (var frame = fixture.Window.CaptureRenderedFrame()) Assert.NotNull(frame);
            // The existing text drawer animates out of the hit-test area on startup (220 ms).
            await Task.Delay(250);
            using (fixture.Window.CaptureRenderedFrame()) { }
            fixture.OriginalBytes = File.ReadAllBytes(fixture.Path);
            return fixture;
        }

        public Point PointAt(int index)
        {
            var point = Panel.Children[index].TranslatePoint(new Rect(Panel.Children[index].Bounds.Size).Center, Window)!.Value;
            var hit = Window.InputHitTest(point) as Visual;
            Assert.True(hit?.GetSelfAndVisualAncestors().Contains(Panel) == true,
                $"Point {point}, panel {Panel.Bounds}, hit " +
                string.Join(" > ", hit?.GetSelfAndVisualAncestors().OfType<Control>()
                    .Select(c => $"{c.GetType().Name}#{c.Name}({c.Bounds},{c.DataContext?.GetType().Name})") ?? Array.Empty<string>()));
            return point;
        }

        public (Button Button, Point Point) OpenGeneratorForm(bool editing)
        {
            if (editing) Item.EditCommand.Execute(null);
            else Vm.BeginAddCommand.Execute(null);
            Window.UpdateLayout();
            using (Window.CaptureRenderedFrame()) { }
            var button = Window.GetVisualDescendants().OfType<Button>()
                .Single(control => Equals(control.Content, Vm.GenerateButtonText));
            Assert.True(button.IsEffectivelyEnabled);
            Assert.True(button.IsEffectivelyVisible);
            var point = button.TranslatePoint(new Rect(button.Bounds.Size).Center, Window)!.Value;
            var hit = Window.InputHitTest(point) as Visual;
            Assert.True(hit?.GetSelfAndVisualAncestors().Contains(button) == true);
            return (button, point);
        }

        public async Task WaitForSaveAsync()
        {
            for (var i = 0; i < 100 && Vm.Busy; i++) await Task.Delay(20);
            Assert.False(Vm.Busy);
            Assert.Contains("Kolejność schematów zapisana", Vm.Result);
        }

        public void Dispose()
        {
            Window.Close();
            Vault.Dispose();
            Directory.Delete(_directory, true);
        }
    }

    private sealed class FakeBle : IBleService
    {
        public event Action<string, bool>? StateChanged { add { } remove { } }
        public string Status => "Gotowy";
        public bool IsConnected => true;
        public string ActiveDeviceId => "AABBCCDDEEFF";
        public int Calls { get; private set; }
        public string? QuickActionCompatibilityError(IReadOnlyList<QuickActionStep> steps) => null;
        public Task CancelTypingAsync() => Task.CompletedTask;
        public Task<string> TypeAsync(string username, string password, bool passwordOnly = false)
        {
            Calls++;
            return Task.FromResult("OK");
        }
        public Task<string> TypeQuickActionAsync(IReadOnlyList<QuickActionStep> steps)
        {
            Calls++;
            return Task.FromResult("OK");
        }
    }
}
