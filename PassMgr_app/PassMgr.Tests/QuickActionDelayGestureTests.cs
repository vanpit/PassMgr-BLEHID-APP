using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.VisualTree;
using PassMgr.Ble;
using PassMgr.Vault;
using PassMgr.ViewModels;
using PassMgr.Views;

namespace PassMgr.Tests;

[Collection("Pinned scheme gestures")]
public sealed partial class QuickActionDelayGestureTests : IDisposable
{
    private readonly HeadlessUnitTestSession _session = HeadlessUnitTestSession.StartNew(typeof(GestureTestApp));
    public void Dispose() => _session.Dispose();

    [Theory]
    [InlineData(1500)]
    [InlineData(1555)]
    public Task OpeningAndRelayoutKeepSavedDelayUntilSave(int delay) => _session.Dispatch(async () =>
    {
        using var fixture = await Fixture.CreateAsync(delay);
        for (var i = 0; i < 3; i++)
        {
            fixture.OpenByTouch();
            Assert.Equal(delay, fixture.Step.DelayMs);
            fixture.Window.Width = 380 + i * 20;
            fixture.Window.Height = 650 + i * 50;
            fixture.Render();
            Assert.Equal(delay, fixture.Step.DelayMs);
            fixture.Vm.CancelQuickActionEdit();
            fixture.Render();
        }
        fixture.OpenByTouch();
        fixture.Step.DelayMs = 4400;
        Assert.Equal(delay, fixture.Vault.QuickActions().Single().Steps[0].DelayMs);
        fixture.Vm.CancelQuickActionEdit();
        Assert.Equal(delay, fixture.Vault.QuickActions().Single().Steps[0].DelayMs);
        return true;
    }, CancellationToken.None);

    [Fact]
    public Task TrackTapDoesNotChangeDelay() => _session.Dispatch(async () =>
    {
        using var fixture = await Fixture.CreateAsync(1500);
        var messages = new List<string>();
        var previousLog = App.DelayDiagnosticLog;
        App.DelayDiagnosticLog = messages.Add;
        try
        {
            fixture.OpenByTouch();
            var slider = fixture.Slider;
            var point = slider.TranslatePoint(new Point(slider.Bounds.Width * 0.86, slider.Bounds.Height / 2), fixture.Window)!.Value;
            var changes = new List<decimal?>();
            fixture.Step.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(fixture.Step.DelayMs)) changes.Add(fixture.Step.DelayMs); };
            using (var touch = fixture.Window.TouchBegin(point))
            {
                Assert.Equal(1500, fixture.Step.DelayMs);
                fixture.Window.TouchEnd(touch, point);
            }
            fixture.Render();
            Assert.Equal(1500, fixture.Step.DelayMs);
            Assert.Empty(changes);
            Assert.Contains(messages, message => message.Contains("pointer event=PointerPressed") && message.Contains("x="));
            Assert.Equal(1500, fixture.Vault.QuickActions().Single().Steps[0].DelayMs);
        }
        finally { App.DelayDiagnosticLog = previousLog; }
        return true;
    }, CancellationToken.None);

    [Fact]
    public Task ScrollingLongEditorAwayFromSliderKeepsDelays() => _session.Dispatch(async () =>
    {
        using var fixture = await Fixture.CreateAsync(1500, 6);
        fixture.Window.Height = 650;
        fixture.OpenByTouch();
        var scroll = fixture.Slider.GetVisualAncestors().OfType<ScrollViewer>().First();
        var start = scroll.TranslatePoint(new Point(scroll.Bounds.Width - 10, scroll.Bounds.Height - 30), fixture.Window)!.Value;
        using (var touch = fixture.Window.TouchBegin(start))
        {
            fixture.Window.TouchMove(touch, start + new Vector(0, -80));
            fixture.Window.TouchMove(touch, start + new Vector(0, -180));
            fixture.Window.TouchEnd(touch, start + new Vector(0, -180));
        }
        fixture.Render();
        Assert.True(scroll.Offset.Y > 0, $"Expected scrolling, offset={scroll.Offset.Y}");
        Assert.All(fixture.Vm.QuickActionSteps, step => Assert.Equal(1500, step.DelayMs));
        return true;
    }, CancellationToken.None);

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task VerticalGestureStartingOnSliderScrollsWithoutAnyDelayChange(bool thumb) => _session.Dispatch(async () =>
    {
        using var fixture = await Fixture.CreateAsync(1500, 6);
        fixture.Window.Height = 650;
        fixture.OpenByTouch();
        var slider = fixture.Slider;
        var scroll = slider.GetVisualAncestors().OfType<ScrollViewer>().First();
        var start = fixture.SliderPoint(thumb);
        var changes = new List<decimal?>();
        fixture.Step.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(fixture.Step.DelayMs)) changes.Add(fixture.Step.DelayMs); };
        using (var touch = fixture.Window.TouchBegin(start))
        {
            Assert.Equal(1500, fixture.Step.DelayMs);
            fixture.Window.TouchMove(touch, start + new Vector(2, -5));
            Assert.Equal(1500, fixture.Step.DelayMs);
            fixture.Window.TouchMove(touch, start + new Vector(0, -100));
            Assert.Equal(1500, fixture.Step.DelayMs);
            fixture.Window.TouchEnd(touch, start + new Vector(0, -100));
        }
        fixture.Render();
        Assert.True(scroll.Offset.Y > 0);
        Assert.Empty(changes);
        Assert.Equal(1500, fixture.Step.DelayMs);
        Assert.Equal(1500, fixture.Vault.QuickActions().Single().Steps[0].DelayMs);
        return true;
    }, CancellationToken.None);

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task HorizontalDragRequiresThresholdAndSnapsWithinRange(bool thumb) => _session.Dispatch(async () =>
    {
        using var fixture = await Fixture.CreateAsync(1500);
        var messages = new List<string>();
        var previousLog = App.DelayDiagnosticLog;
        App.DelayDiagnosticLog = messages.Add;
        try
        {
            fixture.OpenByTouch();
            var slider = fixture.Slider;
            var start = fixture.SliderPoint(thumb);
            using (var touch = fixture.Window.TouchBegin(start))
            {
                fixture.Window.TouchMove(touch, start + new Vector(9, 0));
                Assert.Equal(1500, fixture.Step.DelayMs);
                fixture.Window.TouchMove(touch, start + new Vector(40, 2));
                Assert.True(fixture.Step.DelayMs > 1500);
                Assert.Equal(0, fixture.Step.DelayMs % 100);
                fixture.Window.TouchMove(touch, start + new Vector(1000, 2));
                Assert.Equal(5000, fixture.Step.DelayMs);
                fixture.Window.TouchMove(touch, start + new Vector(-1000, 2));
                Assert.Equal(100, fixture.Step.DelayMs);
                fixture.Window.TouchEnd(touch, start + new Vector(-1000, 2));
            }
            Assert.Contains(messages, message => message.Contains("gesture=horizontal capture=Slider"));
            Assert.Contains(messages, message => message.Contains("source=slider-binding"));
            Assert.Equal(1500, fixture.Vault.QuickActions().Single().Steps[0].DelayMs);
        }
        finally { App.DelayDiagnosticLog = previousLog; }
        return true;
    }, CancellationToken.None);

    [Fact]
    public Task CancelBeforeDirectionRecognitionKeepsValueAndAllowsNextDrag() => _session.Dispatch(async () =>
    {
        using var fixture = await Fixture.CreateAsync(1500);
        fixture.OpenByTouch();
        var slider = fixture.Slider;
        var start = slider.TranslatePoint(new Point(slider.Bounds.Width * 0.8, slider.Bounds.Height / 2), fixture.Window)!.Value;
        using (var touch = fixture.Window.TouchBegin(start))
            fixture.Window.TouchMove(touch, start + new Vector(3, 4));
        Assert.Equal(1500, fixture.Step.DelayMs);
        using (var touch = fixture.Window.TouchBegin(start))
        {
            fixture.Window.TouchMove(touch, start + new Vector(50, 0));
            Assert.True(fixture.Step.DelayMs > 1500);
            fixture.Window.TouchEnd(touch, start + new Vector(50, 0));
        }
        return true;
    }, CancellationToken.None);

    [Fact]
    public Task DraggingThumbToTrackEndsReachesBothLimits() => _session.Dispatch(async () =>
    {
        using var fixture = await Fixture.CreateAsync(1500);
        fixture.OpenByTouch();
        var slider = fixture.Slider;
        var track = slider.GetVisualDescendants().OfType<Track>().Single();
        var thumb = slider.GetVisualDescendants().OfType<Thumb>().Single();
        var start = fixture.SliderPoint(true);
        var right = track.TranslatePoint(new Point(track.Bounds.Width - thumb.Bounds.Width / 2, track.Bounds.Height / 2), fixture.Window)!.Value;
        using (var touch = fixture.Window.TouchBegin(start))
        {
            fixture.Window.TouchMove(touch, right);
            Assert.Equal(5000, fixture.Step.DelayMs);
            fixture.Window.TouchEnd(touch, right);
        }
        fixture.Render();
        start = fixture.SliderPoint(true);
        var left = track.TranslatePoint(new Point(thumb.Bounds.Width / 2, track.Bounds.Height / 2), fixture.Window)!.Value;
        using (var touch = fixture.Window.TouchBegin(start))
        {
            fixture.Window.TouchMove(touch, left);
            Assert.Equal(100, fixture.Step.DelayMs);
            fixture.Window.TouchEnd(touch, left);
        }
        return true;
    }, CancellationToken.None);

    [Fact]
    public Task NumericDelayRemainsEditableWithoutRounding() => _session.Dispatch(async () =>
    {
        using var fixture = await Fixture.CreateAsync(1500);
        fixture.OpenByTouch();
        var input = fixture.Window.GetVisualDescendants().OfType<NumericUpDown>().Single(n => n.DataContext == fixture.Step);
        input.Value = 1555;
        Assert.Equal(1555, fixture.Step.DelayMs);
        Assert.Equal(1555, fixture.Step.DelaySliderValue);
        return true;
    }, CancellationToken.None);

    [Fact]
    public Task KeyboardCanStillAdjustDelay() => _session.Dispatch(async () =>
    {
        using var fixture = await Fixture.CreateAsync(1500);
        fixture.OpenByTouch();
        Assert.True(fixture.Slider.Focus());
        fixture.Window.KeyPress(Key.Right, RawInputModifiers.None, PhysicalKey.ArrowRight, null);
        Assert.Equal(1600, fixture.Step.DelayMs);
        return true;
    }, CancellationToken.None);

    private sealed class Fixture : IDisposable
    {
        private readonly string _directory = Path.Combine(Path.GetTempPath(), "passmgr-delay-" + Guid.NewGuid());
        public VaultStore Vault { get; }
        public MainViewModel Vm { get; }
        public Window Window { get; } = new() { Width = 440, Height = 1000 };
        public QuickActionStepViewModel Step => Vm.QuickActionSteps[0];
        public Slider Slider => Window.GetVisualDescendants().OfType<Slider>().Single(s => s.DataContext == Step);

        private Fixture(int delay, int count)
        {
            Directory.CreateDirectory(_directory);
            Vault = new VaultStore(Path.Combine(_directory, "vault.kdbx"));
            Vault.Create("test master password");
            Vault.SaveQuickActions(new[] { new QuickAction(Guid.NewGuid(), "Test", 0,
                Enumerable.Range(0, count).Select(_ => new QuickActionStep(QuickActionStepType.Delay, DelayMs: delay)).ToArray()) });
            Vault.Lock();
            Vm = new MainViewModel(Vault, null, null) { MasterPassword = "test master password" };
        }

        public static async Task<Fixture> CreateAsync(int delay, int count = 1)
        {
            var fixture = new Fixture(delay, count);
            await fixture.Vm.UnlockCommand.ExecuteAsync(null);
            fixture.Window.Content = new MainView { DataContext = fixture.Vm };
            fixture.Window.Show();
            fixture.Render();
            await Task.Delay(250);
            fixture.Render();
            return fixture;
        }

        public void OpenByTouch()
        {
            Vm.OpenQuickActionMenu(Vm.QuickActions[0]);
            Render();
            var button = Window.GetVisualDescendants().OfType<Button>().Single(b => Equals(b.Content, "Edytuj") && b.IsEffectivelyVisible);
            var point = button.TranslatePoint(new Rect(button.Bounds.Size).Center, Window)!.Value;
            using (var touch = Window.TouchBegin(point)) Window.TouchEnd(touch, point);
            Render();
            Assert.True(Vm.EditingQuickAction);
        }

        public void Render()
        {
            Window.UpdateLayout();
            using (Window.CaptureRenderedFrame()) { }
        }

        public Point SliderPoint(bool thumb)
        {
            var slider = Slider;
            if (!thumb)
                return slider.TranslatePoint(new Point(slider.Bounds.Width * 0.86, slider.Bounds.Height / 2), Window)!.Value;
            var handle = slider.GetVisualDescendants().OfType<Thumb>().Single();
            return handle.TranslatePoint(new Rect(handle.Bounds.Size).Center, Window)!.Value;
        }

        public void Dispose()
        {
            Window.Close();
            Vault.Dispose();
            Directory.Delete(_directory, true);
        }
    }
}
