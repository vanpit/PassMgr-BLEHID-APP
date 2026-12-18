using Avalonia;
using Avalonia.Controls;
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

public static class GestureTestApp
{
    public static AppBuilder BuildAvaloniaApp() =>
        AppBuilder.Configure<App>().UseSkia().UseHeadless(new AvaloniaHeadlessPlatformOptions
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

        private Fixture(bool secondEntry)
        {
            Directory.CreateDirectory(_directory);
            Vault = new VaultStore(Path);
            Vault.Create("test master password");
            Vault.Add("Example", "alice", "secret");
            if (secondEntry) Vault.Add("Other", "bob", "other secret");
            Vault.Lock();
            Vm = new MainViewModel(Vault, Ble, null) { MasterPassword = "test master password" };
        }

        public static async Task<Fixture> CreateAsync(bool connected, bool secondEntry = false)
        {
            var fixture = new Fixture(secondEntry);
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
