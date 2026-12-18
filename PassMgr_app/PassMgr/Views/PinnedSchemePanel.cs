using System;
using System.Linq;
using Avalonia;
using Avalonia.Animation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using PassMgr.ViewModels;

namespace PassMgr.Views;

public sealed class PinnedSchemePanel : StackPanel
{
    private readonly DispatcherTimer _hold = new() { Interval = TimeSpan.FromMilliseconds(500) };
    private IPointer? _pointer;
    private TopLevel? _root;
    private Point _origin;
    private int _from;
    private int _to;
    private bool _dragging;
    private Control? _pressed;
    private Slot[] _slots = Array.Empty<Slot>();
    private Border? _outline;
    private EntryViewModel? _entry;

    public PinnedSchemePanel()
    {
        Orientation = Orientation.Horizontal;
        Spacing = 8;
        Background = Brushes.Transparent;
        AddHandler(PointerPressedEvent, Pressed, RoutingStrategies.Tunnel);
        _hold.Tick += StartDragging;
    }

    private void Pressed(object? sender, PointerPressedEventArgs e)
    {
        if (_pointer is not null || DataContext is not EntryViewModel { CanReorderSchemes: true } entry ||
            !e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) return;
        var position = e.GetPosition(this);
        var index = -1;
        for (var i = 0; i < Children.Count; i++)
            if (Children[i].Bounds.Contains(position)) { index = i; break; }
        if (index < 0 || TopLevel.GetTopLevel(this) is not { } root) return;

        // Own the tap as well, so neither a completed hold nor a canceled scroll can click the button.
        e.Handled = true;
        _pointer = e.Pointer;
        _entry = entry;
        _pressed = Children[index];
        _origin = position;
        _from = _to = index;
        _root = root;
        root.AddHandler(PointerMovedEvent, Moved, RoutingStrategies.Tunnel, true);
        root.AddHandler(PointerReleasedEvent, Released, RoutingStrategies.Tunnel, true);
        root.AddHandler(PointerPressedEvent, OtherPointerPressed, RoutingStrategies.Tunnel, true);
        root.AddHandler(KeyDownEvent, KeyPressed, RoutingStrategies.Tunnel, true);
        if (root is Window window) window.Deactivated += Deactivated;
        App.PinnedSchemeDragCanceled += Cancel;
        _hold.Start();
    }

    private void StartDragging(object? sender, EventArgs e)
    {
        _hold.Stop();
        if (_pointer is null || _pressed is null || _entry?.CanReorderSchemes != true ||
            !IsEffectivelyVisible || Children.Count != _entry.Schemes.Count)
        {
            Cancel();
            return;
        }
        _slots = Children.Select(child => new Slot(child)).ToArray();
        _dragging = true;
        _pointer.Capture(this);
        _pressed.ZIndex = 1;
        _outline = _pressed.GetVisualDescendants().OfType<Border>()
            .FirstOrDefault(border => border.Classes.Contains("scheme-drag-outline"));
        _outline?.Classes.Add("dragging");
        _slots[_from].Scale.ScaleX = _slots[_from].Scale.ScaleY = 1.1;
        App.PinnedSchemeDragHaptic?.Invoke();
    }

    private void Moved(object? sender, PointerEventArgs e)
    {
        if (e.Pointer != _pointer) return;
        if (_entry?.CanReorderSchemes != true || !IsEffectivelyVisible)
        {
            Cancel();
            return;
        }
        var position = e.GetPosition(this);
        if (!_dragging)
        {
            if (Math.Abs(position.X - _origin.X) > 8 || Math.Abs(position.Y - _origin.Y) > 8)
                Cancel();
            return;
        }
        e.PreventGestureRecognition();
        e.Handled = true;
        UpdatePreview(position);
    }

    private void UpdatePreview(Point position)
    {
        var dragged = _slots[_from];
        var left = Math.Clamp(dragged.Bounds.X + position.X - _origin.X,
            _slots[0].Bounds.X, _slots[^1].Bounds.X);
        dragged.Translation.X = left - dragged.Bounds.X;
        var center = left + dragged.Bounds.Width / 2;
        _to = 0;
        for (var i = 1; i < _slots.Length; i++)
            if (center >= (_slots[i - 1].Bounds.Center.X + _slots[i].Bounds.Center.X) / 2) _to = i;
        for (var i = 0; i < _slots.Length; i++)
        {
            if (i == _from) continue;
            var target = i;
            if (_from < _to && i > _from && i <= _to) target--;
            else if (_from > _to && i >= _to && i < _from) target++;
            var slot = _slots[i];
            slot.Translation.Transitions ??= new Transitions
            {
                new DoubleTransition { Property = TranslateTransform.XProperty, Duration = TimeSpan.FromMilliseconds(140) }
            };
            slot.Translation.X = _slots[target].Bounds.X - slot.Bounds.X;
        }
    }

    private async void Released(object? sender, PointerReleasedEventArgs e)
    {
        if (e.Pointer != _pointer) return;
        e.Handled = true;
        if (_entry?.CanReorderSchemes != true || !IsEffectivelyVisible)
        {
            Cancel();
            return;
        }
        var dragging = _dragging;
        var entry = _entry;
        var pressed = _pressed;
        var position = e.GetPosition(this);
        if (dragging)
        {
            e.PreventGestureRecognition();
            UpdatePreview(position);
        }
        var from = _from;
        var to = _to;
        var tap = !dragging && pressed is not null && pressed.Bounds.Contains(position);
        Cancel();
        if (dragging && entry is not null && from != to)
            await entry.ReorderSchemesAsync(from, to);
        else if (tap && pressed?.DataContext is InputSchemeButtonViewModel { CanExecute: true } button)
            button.ExecuteCommand.Execute(null);
    }

    private void OtherPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (_pointer is not null && e.Pointer != _pointer) Cancel();
    }

    private void KeyPressed(object? sender, KeyEventArgs e)
    {
        if (e.Key != Key.Escape) return;
        e.Handled = true;
        Cancel();
    }

    private void Deactivated(object? sender, EventArgs e) => Cancel();

    protected override void OnPointerCaptureLost(PointerCaptureLostEventArgs e)
    {
        if (e.Pointer == _pointer) Cancel();
        base.OnPointerCaptureLost(e);
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        Cancel();
        base.OnDetachedFromVisualTree(e);
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == BoundsProperty || change.Property == DataContextProperty ||
            change.Property == IsVisibleProperty)
            Cancel();
    }

    private void Cancel()
    {
        _hold.Stop();
        var pointer = _pointer;
        _pointer = null;
        _dragging = false;
        _outline?.Classes.Remove("dragging");
        _outline = null;
        foreach (var slot in _slots)
        {
            slot.Control.RenderTransform = null;
            slot.Control.ZIndex = 0;
        }
        _slots = Array.Empty<Slot>();
        _pressed = null;
        _entry = null;
        if (_root is { } root)
        {
            root.RemoveHandler(PointerMovedEvent, Moved);
            root.RemoveHandler(PointerReleasedEvent, Released);
            root.RemoveHandler(PointerPressedEvent, OtherPointerPressed);
            root.RemoveHandler(KeyDownEvent, KeyPressed);
            if (root is Window window) window.Deactivated -= Deactivated;
        }
        _root = null;
        App.PinnedSchemeDragCanceled -= Cancel;
        if (pointer?.Captured == this) pointer.Capture(null);
    }

    private sealed class Slot
    {
        public Control Control { get; }
        public Rect Bounds { get; }
        public TranslateTransform Translation { get; } = new();
        public ScaleTransform Scale { get; } = new(1, 1);
        public Slot(Control control)
        {
            Control = control;
            Bounds = control.Bounds;
            control.RenderTransformOrigin = RelativePoint.Center;
            control.RenderTransform = new TransformGroup { Children = { Scale, Translation } };
        }
    }
}
