using System;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Diagnostics;
using System.Linq;
using Avalonia;
using Avalonia.Animation;
using Avalonia.Animation.Easings;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Media.Transformation;
using Avalonia.Threading;
using Avalonia.VisualTree;
using PassMgr.ViewModels;

namespace PassMgr.Views;

public partial class MainView
{
    private StepDrag? _stepDrag;

    private void StepDragPressed(object? sender, PointerPressedEventArgs e)
    {
        if (_stepDrag is not null || sender is not Border handle ||
            handle.DataContext is not QuickActionStepViewModel step ||
            DataContext is not MainViewModel { EditingQuickAction: true } vm ||
            !e.GetCurrentPoint(handle).Properties.IsLeftButtonPressed ||
            this.FindControl<ItemsControl>("QuickActionSteps") is not { } items ||
            items.FindAncestorOfType<ScrollContentPresenter>() is not { } viewport ||
            viewport.FindAncestorOfType<ScrollViewer>() is not { } scroll ||
            TopLevel.GetTopLevel(handle) is not { } root) return;

        var index = vm.QuickActionSteps.IndexOf(step);
        if (index < 0) return;

        var rows = new Control[vm.QuickActionSteps.Count];
        for (var i = 0; i < rows.Length; i++)
        {
            if (items.ContainerFromIndex(i) is not { } row || row.Bounds.Height <= 0) return;
            rows[i] = row;
        }

        // The scroll recognizer may see the press to stop any previous fling.
        // All moves for this pointer are intercepted before it can recognize a new pan.
        e.Handled = true;
        CancelDelayGesture();
        var drag = new StepDrag(vm, handle, e.Pointer, root, viewport, scroll, rows, index, e.GetPosition(root));
        _stepDrag = drag;
        e.Pointer.Capture(handle);
        vm.QuickActionSteps.CollectionChanged += StepDragCollectionChanged;
        vm.PropertyChanged += StepDragEditorChanged;
        root.AddHandler(PointerPressedEvent, StepDragOtherPointerPressed, RoutingStrategies.Tunnel, true);
        root.AddHandler(KeyDownEvent, StepDragKeyDown, RoutingStrategies.Tunnel);
        if (root is Window window) window.Deactivated += StepDragDeactivated;
    }

    private void StepDragMoved(object? sender, PointerEventArgs e)
    {
        if (_stepDrag is not { } drag || e.Pointer != drag.Pointer) return;
        e.PreventGestureRecognition();
        e.Handled = true;
        drag.Position = e.GetPosition(drag.Root);
        if (!drag.Started)
        {
            if (Math.Abs(drag.Position.Y - drag.Origin.Y) < 2) return;
            drag.Start();
        }
        drag.Update();
    }

    private void StepDragReleased(object? sender, PointerReleasedEventArgs e)
    {
        if (_stepDrag is not { } drag || e.Pointer != drag.Pointer ||
            e.InitialPressMouseButton != MouseButton.Left) return;
        e.Handled = true;
        if (drag.Started)
        {
            drag.Position = e.GetPosition(drag.Root);
            drag.Update();
        }
        EndStepDrag(commit: drag.Started);
    }

    private void StepDragCaptureLost(object? sender, PointerCaptureLostEventArgs e)
    {
        if (_stepDrag is { } drag && e.Pointer == drag.Pointer && e.Pointer.Captured != drag.Handle)
            EndStepDrag();
    }

    private void StepDragCollectionChanged(object? sender, NotifyCollectionChangedEventArgs e) => EndStepDrag();

    private void StepDragEditorChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(MainViewModel.EditingQuickAction) && _stepDrag?.Vm.EditingQuickAction == false)
            EndStepDrag();
    }

    private void StepDragOtherPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (_stepDrag is { } drag && e.Pointer != drag.Pointer) EndStepDrag();
    }

    private void StepDragKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key != Key.Escape) return;
        e.Handled = true;
        EndStepDrag();
    }

    private void StepDragDeactivated(object? sender, EventArgs e) => EndStepDrag();

    private void EndStepDrag(bool commit = false)
    {
        if (_stepDrag is not { } drag) return;
        _stepDrag = null;
        drag.Vm.QuickActionSteps.CollectionChanged -= StepDragCollectionChanged;
        drag.Vm.PropertyChanged -= StepDragEditorChanged;
        drag.Root.RemoveHandler(PointerPressedEvent, StepDragOtherPointerPressed);
        drag.Root.RemoveHandler(KeyDownEvent, StepDragKeyDown);
        if (drag.Root is Window window) window.Deactivated -= StepDragDeactivated;
        drag.Reset();
        if (drag.Pointer.Captured == drag.Handle) drag.Pointer.Capture(null);
        if (commit && drag.Index != drag.Target)
        {
            var steps = drag.Vm.QuickActionSteps;
            drag.Vm.MoveQuickActionStep(steps[drag.Index], steps[drag.Target]);
        }
    }

    private sealed class StepDrag(
        MainViewModel vm, Border handle, IPointer pointer, TopLevel root,
        ScrollContentPresenter viewport, ScrollViewer scroll, Control[] rows, int index, Point origin)
    {
        private const double Hysteresis = 3;
        private const double EdgeSize = 64;
        private const double MaxScrollSpeed = 900;
        private readonly Rect[] _slots = rows.Select(row => row.Bounds).ToArray();
        private readonly double _initialOffset = scroll.Offset.Y;
        private readonly TranslateTransform _translation = new();
        private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromMilliseconds(16) };
        private long _lastTick;

        public MainViewModel Vm { get; } = vm;
        public Border Handle { get; } = handle;
        public IPointer Pointer { get; } = pointer;
        public TopLevel Root { get; } = root;
        public int Index { get; } = index;
        public int Target { get; private set; } = index;
        public Point Origin { get; } = origin;
        public Point Position { get; set; } = origin;
        public bool Started { get; private set; }

        public void Start()
        {
            Started = true;
            rows[Index].ZIndex = 1;
            rows[Index].RenderTransform = _translation;
            for (var i = 0; i < rows.Length; i++)
            {
                if (i == Index) continue;
                rows[i].RenderTransform = TransformOperations.Identity;
                rows[i].Transitions = new Transitions
                {
                    new TransformOperationsTransition
                    {
                        Property = RenderTransformProperty,
                        Duration = TimeSpan.FromMilliseconds(120),
                        Easing = new CubicEaseOut()
                    }
                };
            }

            _lastTick = Stopwatch.GetTimestamp();
            _timer.Tick += AutoScroll;
            _timer.Start();
        }

        public void Update()
        {
            var delta = Position.Y - Origin.Y + scroll.Offset.Y - _initialOffset;
            _translation.Y = delta;
            var top = _slots[Index].Top + delta;
            var bottom = _slots[Index].Bottom + delta;
            var target = Target;

            // Compare the leading edge with the neighbor's center at its preview destination,
            // not its animated position. The gap and hysteresis keep reversal thresholds apart.
            while (target + 1 < rows.Length && bottom > PreviewCenter(SlotAfter(target), target) + Hysteresis)
                target++;
            while (target > 0 && top < PreviewCenter(SlotBefore(target), target) - Hysteresis)
                target--;
            if (target == Target) return;

            for (var i = 0; i < rows.Length; i++)
            {
                if (i == Index || Shift(i, Target) == Shift(i, target)) continue;
                var operations = TransformOperations.CreateBuilder(1);
                operations.AppendTranslate(0, Shift(i, target));
                rows[i].RenderTransform = operations.Build();
            }
            Target = target;
        }

        private int SlotAfter(int target) => target < Index ? target : target + 1;
        private int SlotBefore(int target) => target > Index ? target : target - 1;
        private double PreviewCenter(int row, int target) => _slots[row].Center.Y + Shift(row, target);

        private double Shift(int row, int target)
        {
            if (row > Index && row <= target)
                return _slots[Index].Top - _slots[Index + 1].Top;
            if (row < Index && row >= target)
                return _slots[Index].Bottom - _slots[Index - 1].Bottom;
            return 0;
        }

        private void AutoScroll(object? sender, EventArgs e)
        {
            var now = Stopwatch.GetTimestamp();
            var seconds = Math.Min(0.05, Stopwatch.GetElapsedTime(_lastTick, now).TotalSeconds);
            _lastTick = now;
            if (Root.TranslatePoint(Position, viewport) is not Point point) return;
            var height = viewport.Bounds.Height;
            var edge = Math.Min(EdgeSize, height / 3);
            if (edge <= 0) return;
            var strength = point.Y < edge ? (point.Y - edge) / edge : (point.Y - (height - edge)) / edge;
            if (point.Y >= edge && point.Y <= height - edge) return;

            var oldOffset = scroll.Offset;
            var speed = Math.Clamp(strength, -1, 1);
            var y = Math.Clamp(oldOffset.Y + speed * Math.Abs(speed) * MaxScrollSpeed * seconds,
                0, Math.Max(0, scroll.Extent.Height - scroll.Viewport.Height));
            if (y == oldOffset.Y) return;
            scroll.SetCurrentValue(ScrollViewer.OffsetProperty, new Vector(oldOffset.X, y));
            Update();
        }

        public void Reset()
        {
            if (!Started) return;
            _timer.Stop();
            _timer.Tick -= AutoScroll;
            foreach (var row in rows)
            {
                row.ClearValue(TransitionsProperty);
                row.ClearValue(RenderTransformProperty);
            }
            rows[Index].ClearValue(ZIndexProperty);
        }
    }
}
