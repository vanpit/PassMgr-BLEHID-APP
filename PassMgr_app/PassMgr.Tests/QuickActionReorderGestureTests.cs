using System.Collections.Specialized;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Media;
using Avalonia.VisualTree;
using PassMgr.ViewModels;

namespace PassMgr.Tests;

public sealed partial class QuickActionDelayGestureTests
{
    [Fact]
    public Task ReorderingPreviewsExistingMixedHeightRowsAndCommitsOnlyOnRelease() => _session.Dispatch(async () =>
    {
        using var fixture = await Fixture.CreateAsync(1555, 5);
        fixture.Window.Height = 1600;
        fixture.OpenByTouch();
        var steps = fixture.Vm.QuickActionSteps.ToArray();
        steps[0].StepType = "SHORTCUT";
        steps[0].Ctrl = true;
        steps[3].StepType = "TEXT";
        steps[3].Text = "example";
        fixture.Render();

        var items = StepItems(fixture);
        var originalRows = steps.Select(step => items.ContainerFromItem(step)!).ToArray();
        var source = originalRows[0];
        Assert.NotEqual(source.Bounds.Height, originalRows[1].Bounds.Height);
        var start = HandlePoint(fixture, steps[0]);
        var scroll = items.FindAncestorOfType<ScrollViewer>()!;
        var changes = new List<NotifyCollectionChangedAction>();
        fixture.Vm.QuickActionSteps.CollectionChanged += (_, e) => changes.Add(e.Action);

        using (var touch = fixture.Window.TouchBegin(start))
        {
            fixture.Window.TouchMove(touch, start + new Vector(0, 3));
            Assert.Equal(3, Assert.IsType<TranslateTransform>(source.RenderTransform).Y, 2);
            Assert.True(source.ZIndex > originalRows[1].ZIndex);

            var crossing = originalRows[1].Bounds.Center.Y - source.Bounds.Bottom;
            fixture.Window.TouchMove(touch, start + new Vector(0, crossing - 1));
            var before = originalRows[1].GetBaseValue(Visual.RenderTransformProperty).Value;
            fixture.Window.TouchMove(touch, start + new Vector(0, crossing + 4));
            var shifted = originalRows[1].GetBaseValue(Visual.RenderTransformProperty).Value;
            Assert.NotSame(before, shifted);
            fixture.Window.TouchMove(touch, start + new Vector(0, crossing - 1));
            Assert.Same(shifted, originalRows[1].GetBaseValue(Visual.RenderTransformProperty).Value);

            var far = start + new Vector(0, originalRows[3].Bounds.Center.Y - source.Bounds.Bottom + 8);
            fixture.Window.TouchMove(touch, far);
            Assert.Equal(0, scroll.Offset.Y);
            Assert.Empty(changes);
            Assert.Equal(originalRows, steps.Select(items.ContainerFromItem));
            fixture.Window.TouchEnd(touch, far);
        }

        fixture.Render();
        Assert.Equal(new[] { NotifyCollectionChangedAction.Move }, changes);
        Assert.Equal(new[] { steps[1], steps[2], steps[3], steps[0], steps[4] }, fixture.Vm.QuickActionSteps);
        for (var i = 1; i < steps.Length; i++)
            Assert.Same(originalRows[i], items.ContainerFromItem(steps[i]));
        Assert.Equal(1555, steps[1].DelayMs);
        Assert.True(steps[0].Ctrl);
        Assert.Equal("example", steps[3].Text);
        Assert.Null(source.RenderTransform);
        Assert.Equal(0, source.ZIndex);

        // Bring the moved row into view and drag it back in one motion.
        items.ContainerFromItem(steps[0])!.BringIntoView();
        fixture.Render();
        start = HandlePoint(fixture, steps[0]);
        using (var touch = fixture.Window.TouchBegin(start))
        {
            var far = start - new Vector(0, 1000);
            fixture.Window.TouchMove(touch, far);
            fixture.Window.TouchEnd(touch, far);
        }
        Assert.Equal(steps, fixture.Vm.QuickActionSteps);
        Assert.Equal(2, changes.Count);
        return true;
    }, CancellationToken.None);

    [Fact]
    public Task HandleAutoScrollsInBothDirectionsAndCaptureLossCancelsPreview() => _session.Dispatch(async () =>
    {
        using var fixture = await Fixture.CreateAsync(1500, 10);
        fixture.Window.Height = 650;
        fixture.OpenByTouch();
        var items = StepItems(fixture);
        var scroll = items.FindAncestorOfType<ScrollViewer>()!;
        var steps = fixture.Vm.QuickActionSteps.ToArray();
        var start = HandlePoint(fixture, steps[0]);
        var source = items.ContainerFromItem(steps[0])!;
        var lower = scroll.TranslatePoint(new Point(30, scroll.Bounds.Height - 4), fixture.Window)!.Value;
        using (var touch = fixture.Window.TouchBegin(start))
        {
            fixture.Window.TouchMove(touch, lower);
            await Task.Delay(180);
            var offset = scroll.Offset.Y;
            Assert.True(offset > 0);
            var upper = scroll.TranslatePoint(new Point(30, 4), fixture.Window)!.Value;
            fixture.Window.TouchMove(touch, upper);
            await Task.Delay(100);
            Assert.True(scroll.Offset.Y < offset);
            Assert.Equal(steps, fixture.Vm.QuickActionSteps);
        }
        fixture.Render();
        Assert.Equal(steps, fixture.Vm.QuickActionSteps);
        Assert.Null(source.RenderTransform);
        Assert.Equal(0, source.ZIndex);
        var stopped = scroll.Offset.Y;
        await Task.Delay(80);
        Assert.Equal(stopped, scroll.Offset.Y);

        scroll.Offset = default;
        fixture.Render();
        start = HandlePoint(fixture, steps[0]);
        using (var touch = fixture.Window.TouchBegin(start))
        {
            var end = start + new Vector(0, 160);
            fixture.Window.TouchMove(touch, end);
            fixture.Window.TouchEnd(touch, end);
        }
        Assert.Same(steps[0], fixture.Vm.QuickActionSteps[1]);
        return true;
    }, CancellationToken.None);

    private static ItemsControl StepItems(Fixture fixture) =>
        fixture.Window.GetVisualDescendants().OfType<ItemsControl>().Single(items => items.Name == "QuickActionSteps");

    private static Point HandlePoint(Fixture fixture, QuickActionStepViewModel step)
    {
        var handle = StepItems(fixture).ContainerFromItem(step)!.GetVisualDescendants().OfType<Border>()
            .Single(border => border.Name == "QuickActionStepHandle");
        return handle.TranslatePoint(new Rect(handle.Bounds.Size).Center, fixture.Window)!.Value;
    }
}
