using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Media;
using Avalonia.Platform;
using Avalonia.Rendering.SceneGraph;
using Avalonia.Skia;
using Avalonia.Threading;
using Avalonia.VisualTree;
using SkiaSharp;

namespace PassMgr.Views;

/// <summary>A decorative rain layer with stationary, fading glyphs and batched atlas rendering.</summary>
public sealed class MatrixRain : Control
{
    // Keep visual tuning here. Glyph size also defines the vertical grid pitch.
    private const float ColumnPitch = 17;
    private const int MaximumColumns = 96;
    private const int FramesPerSecond = 30;
    private const double FarProbability = 0.38;
    private const float ColumnJitter = 0.16f;
    private const double MinimumGapSeconds = 0.35;
    private const double MaximumGapSeconds = 3.2;
    private const double MinimumMutationSeconds = 0.18;
    private const double MaximumMutationSeconds = 0.55;
    private const float CellVariation = 0.22f;
    private static readonly Depth Near = new(17, 74, 148, 14, MaximumTailLength, 0.73f, 1f);
    private static readonly Depth Far = new(12, 36, 82, 12, 23, 0.46f, 0.68f);

    // MatrixRain.png: 64 glyphs (16 per row) at each of eight tail and three head brightness levels.
    private const int TileSize = 24;
    private const int TileInset = 2;
    private const int GlyphCount = 64;
    private const int AtlasColumns = 16;
    private const int TailLevels = 8;
    private const int HeadLevels = 3;
    private const int MaximumTailLength = 28;
    private const int BatchStep = 64;
    private static readonly SKRect[] Sources = CreateSources();
    private static readonly Lazy<SKImage> Atlas = new(() =>
    {
        using var stream = AssetLoader.Open(new Uri("avares://PassMgr/Assets/MatrixRain.png"));
        using var data = SKData.Create(stream);
        return SKImage.FromEncodedData(data);
    });

    public static readonly StyledProperty<bool> IsAnimationPausedProperty =
        AvaloniaProperty.Register<MatrixRain, bool>(nameof(IsAnimationPaused));

    public bool IsAnimationPaused
    {
        get => GetValue(IsAnimationPausedProperty);
        set => SetValue(IsAnimationPausedProperty, value);
    }

    private readonly DispatcherTimer _timer;
    private readonly Stopwatch _motion = new();
    private readonly Random _random = new();
    private readonly ConcurrentDictionary<int, ConcurrentBag<AtlasFrame>> _frames = new();
    private readonly List<Visual> _ancestors = [];
    private Stream[] _streams = [];
    private IActivatableLifetime? _lifetime;
    private bool _inBackground;

    public MatrixRain()
    {
        _timer = new DispatcherTimer(DispatcherPriority.Background)
        {
            Interval = TimeSpan.FromSeconds(1d / FramesPerSecond)
        };
        _timer.Tick += (_, _) => InvalidateVisual();
        SizeChanged += (_, _) => UpdateTimer();
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == IsVisibleProperty || change.Property == IsEnabledProperty ||
            change.Property == IsAnimationPausedProperty)
        {
            UpdateTimer();
            InvalidateVisual();
        }
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        foreach (var ancestor in this.GetVisualAncestors())
        {
            ancestor.PropertyChanged += OnAncestorPropertyChanged;
            _ancestors.Add(ancestor);
        }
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
        foreach (var ancestor in _ancestors)
            ancestor.PropertyChanged -= OnAncestorPropertyChanged;
        _ancestors.Clear();

        if (_lifetime is not null)
        {
            _lifetime.Activated -= OnActivated;
            _lifetime.Deactivated -= OnDeactivated;
            _lifetime = null;
        }
        _inBackground = false;
        base.OnDetachedFromVisualTree(e);
    }

    private void OnAncestorPropertyChanged(object? sender, AvaloniaPropertyChangedEventArgs e)
    {
        if (e.Property == IsVisibleProperty)
            UpdateTimer();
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
        if (!_inBackground && !IsAnimationPaused && IsEnabled && IsEffectivelyVisible &&
            Bounds.Width > 0 && Bounds.Height > 0 && this.IsAttachedToVisualTree())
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
        if (!IsEnabled || !IsEffectivelyVisible || size.Width <= 0 || size.Height <= 0)
            return;

        var now = _motion.Elapsed.TotalSeconds;
        var columns = (int)Math.Clamp(Math.Round(size.Width / ColumnPitch), 1, MaximumColumns);
        if (_streams.Length != columns)
        {
            _streams = new Stream[columns];
            for (var i = 0; i < columns; i++)
            {
                var stream = new Stream();
                Reset(stream, now, size.Height, seed: true);
                _streams[i] = stream;
            }
        }

        var count = 0;
        foreach (var stream in _streams)
        {
            Advance(stream, now, size.Height);
            count += Math.Max(0, stream.LastVisible - stream.FirstVisible + 1);
        }

        if (count == 0)
            return;

        var capacity = (count + BatchStep - 1) / BatchStep * BatchStep;
        var pool = _frames.GetOrAdd(capacity, static _ => new ConcurrentBag<AtlasFrame>());
        if (!pool.TryTake(out var frame))
            frame = new AtlasFrame(pool, capacity);

        var pitch = (float)size.Width / columns;
        var index = 0;
        for (var column = 0; column < columns; column++)
        {
            var stream = _streams[column];
            var left = (column + 0.5f + stream.Offset) * pitch - stream.Size / 2;
            var scale = stream.Size / TileSize;
            var inset = TileInset * scale;

            for (var row = stream.FirstVisible; row <= stream.LastVisible; row++)
            {
                var cell = stream.Cells[row % MaximumTailLength];
                var age = stream.Position - row;
                int level;
                if (row == stream.HeadRow)
                {
                    level = TailLevels + Math.Clamp((int)((1 - age) * HeadLevels * stream.Brightness), 0, HeadLevels - 1);
                }
                else
                {
                    var remaining = Math.Max(0, 1 - (age - 1) / (stream.Length - 1));
                    var intensity = remaining * remaining * cell.Intensity * stream.Brightness;
                    level = Math.Clamp((int)(intensity * TailLevels), 0, TailLevels - 1);
                }

                frame.Sprites[index] = Sources[level * GlyphCount + cell.Glyph];
                frame.Transforms[index] = new SKRotationScaleMatrix(scale, 0, left + inset, row * stream.Size + inset);
                index++;
            }
        }

        // DrawAtlas uses the length of the arrays; pad the last bucket with degenerate quads.
        Array.Clear(frame.Transforms, index, capacity - index);
        frame.Bounds = new Rect(size);
        context.Custom(frame);
    }

    private void Reset(Stream stream, double now, double height, bool seed)
    {
        var depth = _random.NextDouble() < FarProbability ? Far : Near;
        stream.Size = depth.Size;
        stream.RowsPerSecond = Between(depth.MinimumSpeed, depth.MaximumSpeed) / depth.Size;
        stream.Length = _random.Next(depth.MinimumLength, depth.MaximumLength + 1);
        stream.Brightness = (float)Between(depth.MinimumBrightness, depth.MaximumBrightness);
        stream.Offset = (float)Between(-ColumnJitter, ColumnJitter);
        var gap = Between(MinimumGapSeconds, MaximumGapSeconds);
        var duration = (height / stream.Size + stream.Length - 1) / stream.RowsPerSecond;
        // Start at different points of the full cycle, including the exit and idle phases.
        stream.Start = seed ? now - Between(-gap, duration) : now + gap;
        stream.NextMutation = Math.Max(now, stream.Start) + NextMutationDelay();
        stream.HeadRow = -1;
    }

    private void Advance(Stream stream, double now, double bottom)
    {
        var position = (now - stream.Start) * stream.RowsPerSecond;
        var lastRow = (int)Math.Ceiling(bottom / stream.Size) - 1;
        var endRow = lastRow + stream.Length;
        if (position >= endRow)
        {
            // A stalled render loop can miss several exits. Redistribute those streams
            // instead of restarting them all at the top together.
            var overdue = (position - endRow) / stream.RowsPerSecond >= MinimumGapSeconds;
            Reset(stream, now, bottom, seed: overdue);
            position = (now - stream.Start) * stream.RowsPerSecond;
            lastRow = (int)Math.Ceiling(bottom / stream.Size) - 1;
        }

        if (position < 0)
        {
            stream.FirstVisible = 0;
            stream.LastVisible = -1;
            return;
        }

        stream.Position = (float)position;
        var head = (int)position;
        // Only populate slots that still belong to the tail, even after a delayed frame.
        var first = Math.Max(0, head - stream.Length + 1);
        for (var row = Math.Max(first, stream.HeadRow + 1); row <= head; row++)
            stream.Cells[row % MaximumTailLength] = new Cell(_random.Next(GlyphCount), NextIntensity());

        stream.HeadRow = head;
        stream.FirstVisible = first;
        stream.LastVisible = Math.Min(head, lastRow);
        if (now >= stream.NextMutation)
        {
            stream.NextMutation = now + NextMutationDelay();
            var lastMutable = Math.Min(head - 2, stream.LastVisible);
            if (first <= lastMutable)
            {
                var slot = _random.Next(first, lastMutable + 1) % MaximumTailLength;
                var glyph = (stream.Cells[slot].Glyph + _random.Next(1, GlyphCount)) % GlyphCount;
                stream.Cells[slot] = new Cell(glyph, NextIntensity());
            }
        }
    }

    private double Between(double min, double max) => min + _random.NextDouble() * (max - min);
    private double NextMutationDelay() => Between(MinimumMutationSeconds, MaximumMutationSeconds);
    private float NextIntensity() => (float)Between(1 - CellVariation, 1 + CellVariation);

    private static SKRect[] CreateSources()
    {
        var sources = new SKRect[(TailLevels + HeadLevels) * GlyphCount];
        for (var i = 0; i < sources.Length; i++)
        {
            var x = i % AtlasColumns * TileSize;
            var y = i / AtlasColumns * TileSize;
            sources[i] = new SKRect(x + TileInset, y + TileInset, x + TileSize - TileInset, y + TileSize - TileInset);
        }

        return sources;
    }

    private readonly record struct Depth(
        float Size, float MinimumSpeed, float MaximumSpeed, int MinimumLength, int MaximumLength,
        float MinimumBrightness, float MaximumBrightness);

    private readonly record struct Cell(int Glyph, float Intensity);

    private sealed class Stream
    {
        public readonly Cell[] Cells = new Cell[MaximumTailLength];
        public float Size, Offset, Brightness, Position;
        public double RowsPerSecond, Start, NextMutation;
        public int Length, HeadRow, FirstVisible, LastVisible;
    }

    // A snapshot belongs to Avalonia's renderer until Dispose, then its buffers can be reused by the UI thread.
    private sealed class AtlasFrame(ConcurrentBag<AtlasFrame> pool, int capacity) : ICustomDrawOperation
    {
        public readonly SKRect[] Sprites = new SKRect[capacity];
        public readonly SKRotationScaleMatrix[] Transforms = new SKRotationScaleMatrix[capacity];
        public Rect Bounds { get; set; }
        public bool HitTest(Point point) => false;
        public bool Equals(ICustomDrawOperation? other) => ReferenceEquals(this, other);
        public void Dispose() => pool.Add(this);

        public void Render(ImmediateDrawingContext context)
        {
            var feature = context.TryGetFeature<ISkiaSharpApiLeaseFeature>();
            if (feature is null)
                return;

            using var clip = context.PushClip(Bounds);
            using var lease = feature.Lease();
            lease.SkCanvas.DrawAtlas(Atlas.Value, Sprites, Transforms, new SKSamplingOptions(SKFilterMode.Linear));
        }
    }
}
