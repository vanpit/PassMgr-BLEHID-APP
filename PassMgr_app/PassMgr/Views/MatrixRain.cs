using System;
using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Threading;
using Avalonia.VisualTree;

namespace PassMgr.Views;

/// <summary>Draws each stream as two sprites from a shared glyph atlas.</summary>
public sealed class MatrixRain : Control
{
    // Atlas layout: one row of head glyphs, then one vertical tail per column.
    private const int CellWidth = 18;
    private const int CellHeight = 16;
    private const int HeadGlyphCount = 20;
    private const int StreamCount = 24;
    private const int MinimumTailLength = 6;
    private static readonly TimeSpan FrameInterval = TimeSpan.FromMilliseconds(80);
    private static readonly Lazy<Bitmap> Texture = new(() =>
    {
        using var stream = AssetLoader.Open(new Uri("avares://PassMgr/Assets/MatrixRain.png"));
        return new Bitmap(stream);
    });

    private readonly DispatcherTimer _timer;
    private IActivatableLifetime? _lifetime;
    private bool _inBackground;
    private readonly Stopwatch _motion = new();
    private readonly Random _random = new(807);
    private readonly int[] _headGlyphs = new int[StreamCount];

    public MatrixRain()
    {
        _timer = new DispatcherTimer(DispatcherPriority.Background)
        {
            Interval = FrameInterval
        };
        _timer.Tick += (_, _) =>
        {
            for (var i = 0; i < _headGlyphs.Length; i++)
            {
                // Pick any different glyph; the head changes even on the slowest streams.
                _headGlyphs[i] = (_headGlyphs[i] + _random.Next(1, HeadGlyphCount)) % HeadGlyphCount;
            }
            InvalidateVisual();
        };
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == IsVisibleProperty || change.Property == IsEnabledProperty)
        {
            UpdateTimer();
            InvalidateVisual();
        }
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        _lifetime = Application.Current?.TryGetFeature(typeof(IActivatableLifetime)) as IActivatableLifetime;
        if (_lifetime is not null)
        {
            _lifetime.Activated += OnActivated;
            _lifetime.Deactivated += OnDeactivated;
        }
        UpdateTimer();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        StopAnimation();
        if (_lifetime is not null)
        {
            _lifetime.Activated -= OnActivated;
            _lifetime.Deactivated -= OnDeactivated;
            _lifetime = null;
        }
        _inBackground = false;
        base.OnDetachedFromVisualTree(e);
    }

    private void OnActivated(object? sender, ActivatedEventArgs e)
    {
        if (e.Kind != ActivationKind.Background) return;
        _inBackground = false;
        UpdateTimer();
    }

    private void OnDeactivated(object? sender, ActivatedEventArgs e)
    {
        if (e.Kind != ActivationKind.Background) return;
        _inBackground = true;
        UpdateTimer();
    }

    private void UpdateTimer()
    {
        if (!_inBackground && IsEnabled && IsEffectivelyVisible && this.IsAttachedToVisualTree())
        {
            _motion.Start();
            _timer.Start();
        }
        else
            StopAnimation();
    }

    private void StopAnimation()
    {
        _timer.Stop();
        _motion.Stop();
    }

    public override void Render(DrawingContext context)
    {
        var size = Bounds.Size;
        if (!IsEnabled || size.Width <= 0 || size.Height <= 0) return;

        var texture = Texture.Value;
        var pitch = size.Width / StreamCount;
        var scale = Math.Min(1, pitch / CellWidth);
        var glyphWidth = CellWidth * scale;
        var glyphHeight = CellHeight * scale;
        var seconds = _motion.Elapsed.TotalSeconds;
        using var clip = context.PushClip(new Rect(size));

        for (var stream = 0; stream < StreamCount; stream++)
        {
            var tailLength = MinimumTailLength + stream * 7 % 13;
            var tailHeight = tailLength * glyphHeight;
            var speed = 10 + stream * 13 % 25;
            var gap = 45 + stream * 71 % 180;
            var span = size.Height + tailHeight + glyphHeight + gap;
            var headY = (seconds * speed + span * (stream * 0.61803398875 % 1)) % span - gap;
            if (headY + glyphHeight <= 0 || headY - tailHeight >= size.Height)
                continue;

            var left = stream * pitch + (pitch - glyphWidth) / 2;
            context.DrawImage(texture,
                new Rect(stream * CellWidth, CellHeight, CellWidth, tailLength * CellHeight),
                new Rect(left, headY - tailHeight, glyphWidth, tailHeight));
            context.DrawImage(texture,
                new Rect(_headGlyphs[stream] * CellWidth, 0, CellWidth, CellHeight),
                new Rect(left, headY, glyphWidth, glyphHeight));
        }
    }
}
