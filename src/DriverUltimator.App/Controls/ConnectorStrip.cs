using System.Diagnostics;
using Avalonia;
using Avalonia.Animation.Easings;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Threading;

namespace DriverUltimator.App.Controls;

/// <summary>
/// The hero's signature element: a row of edge-connector contacts, one per device,
/// sitting on a board edge. Filled green means up to date, filled amber means an update,
/// hollow means the device has no working driver. Hundreds of devices fold into
/// proportional runs. While a scan runs, a light travels along the empty pads.
/// </summary>
public sealed class ConnectorStrip : Control
{
    public static readonly StyledProperty<IReadOnlyList<StatusTone>?> ContactsProperty =
        AvaloniaProperty.Register<ConnectorStrip, IReadOnlyList<StatusTone>?>(nameof(Contacts));

    public static readonly StyledProperty<bool> IsSweepingProperty =
        AvaloniaProperty.Register<ConnectorStrip, bool>(nameof(IsSweeping));

    public static readonly StyledProperty<bool> ReduceMotionProperty =
        AvaloniaProperty.Register<ConnectorStrip, bool>(nameof(ReduceMotion));

    private const double Pitch = 18;
    private const double ContactWidth = 12;
    private const double ContactHeight = 34;
    private const double EdgeHeight = 3;
    private const int PlaceholderCount = 24;

    // State-change motion: each contact takes its new tone over 160 ms on a strong ease-out.
    // When a scan lands, the contacts seat left to right; the whole wave stays under ~400 ms.
    private const double ContactMs = 160;
    private const double MaxStaggerMs = 30;
    private const double WaveMs = 240;
    private const double SeatOffset = 3;
    private static readonly SplineEasing EaseOut = new(0.23, 1, 0.32, 1);

    private readonly DispatcherTimer _timer;
    private readonly DispatcherTimer _motionTimer;
    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private double _sweep;
    private bool _attached;

    // Per contact: the tone it is leaving, when its change started (ms on _clock), and whether it seats.
    private StatusTone[] _from = [];
    private double[] _start = [];
    private bool _seat;
    private double _waveStart = double.NegativeInfinity;

    static ConnectorStrip()
    {
        AffectsRender<ConnectorStrip>(ContactsProperty, IsSweepingProperty);
        AffectsMeasure<ConnectorStrip>(ContactsProperty);
    }

    public ConnectorStrip()
    {
        _timer = new DispatcherTimer(TimeSpan.FromMilliseconds(33), DispatcherPriority.Render, (_, _) =>
        {
            _sweep += 0.6;
            InvalidateVisual();
        });
        _motionTimer = new DispatcherTimer(TimeSpan.FromMilliseconds(16), DispatcherPriority.Render, (_, _) =>
        {
            if (!IsMoving)
            {
                _motionTimer!.Stop();
            }

            InvalidateVisual();
        });
    }

    public IReadOnlyList<StatusTone>? Contacts
    {
        get => GetValue(ContactsProperty);
        set => SetValue(ContactsProperty, value);
    }

    public bool IsSweeping
    {
        get => GetValue(IsSweepingProperty);
        set => SetValue(IsSweepingProperty, value);
    }

    public bool ReduceMotion
    {
        get => GetValue(ReduceMotionProperty);
        set => SetValue(ReduceMotionProperty, value);
    }

    private int Count => Contacts is { Count: > 0 } c ? c.Count : PlaceholderCount;

    protected override Size MeasureOverride(Size availableSize)
    {
        var width = Count * Pitch;
        if (!double.IsInfinity(availableSize.Width))
        {
            width = Math.Min(width, availableSize.Width);
        }

        return new Size(width, ContactHeight + EdgeHeight + 1);
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == ContactsProperty)
        {
            BeginToneChange(change.GetOldValue<IReadOnlyList<StatusTone>?>(), change.GetNewValue<IReadOnlyList<StatusTone>?>());
        }
        else if (change.Property == IsSweepingProperty || change.Property == ReduceMotionProperty)
        {
            UpdateTimer();
        }
        else if (change.Property == ThemeVariantScope.ActualThemeVariantProperty)
        {
            InvalidateVisual();
        }
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        _attached = true;
        UpdateTimer();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        _attached = false;
        _timer.Stop();
        _motionTimer.Stop();
    }

    private void UpdateTimer()
    {
        var run = IsSweeping && !ReduceMotion && _attached;
        if (run && !_timer.IsEnabled)
        {
            _sweep = -4;
            _timer.Start();
        }
        else if (!run && _timer.IsEnabled)
        {
            _timer.Stop();
            InvalidateVisual();
        }
    }

    private bool IsMoving =>
        _clock.Elapsed.TotalMilliseconds < Math.Max(_waveStart + WaveMs, _start.Length == 0 ? 0 : _start.Max() + ContactMs);

    /// <summary>
    /// A new set of contacts (a scan landed, or installing began) seats left to right from blank pads.
    /// The same set with some tones changed (a driver finished) cross-fades only the changed contacts,
    /// and a contact already mid-change keeps going instead of restarting.
    /// </summary>
    private void BeginToneChange(IReadOnlyList<StatusTone>? old, IReadOnlyList<StatusTone>? next)
    {
        if (next is not { Count: > 0 } || ReduceMotion || !_attached)
        {
            _from = [];
            _start = [];
            _waveStart = double.NegativeInfinity;
            return;
        }

        var now = _clock.Elapsed.TotalMilliseconds;
        if (old is not { Count: > 0 } || old.Count != next.Count || _from.Length != next.Count)
        {
            var stagger = next.Count > 1 ? Math.Min(MaxStaggerMs, WaveMs / (next.Count - 1)) : 0;
            _from = [.. Enumerable.Repeat(StatusTone.Neutral, next.Count)];
            _start = [.. Enumerable.Range(0, next.Count).Select(i => now + (i * stagger))];
            _seat = true;
            _waveStart = now;
        }
        else
        {
            _seat = false;
            for (var i = 0; i < next.Count; i++)
            {
                if (old[i] != next[i])
                {
                    _from[i] = old[i];
                    _start[i] = now;
                }
            }
        }

        if (!_motionTimer.IsEnabled)
        {
            _motionTimer.Start();
        }
    }

    /// <summary>0 to 1 eased progress of contact <paramref name="i"/>'s current tone change.</summary>
    private double ProgressOf(int i, double now) =>
        i >= _start.Length ? 1 : EaseOut.Ease(Math.Clamp((now - _start[i]) / ContactMs, 0, 1));

    private IBrush Brush(string key) =>
        this.TryFindResource(key, ActualThemeVariant, out var value) && value is IBrush brush ? brush : Brushes.Gray;

    public override void Render(DrawingContext context)
    {
        var width = Bounds.Width;
        var edgeTop = ContactHeight + 1;
        context.FillRectangle(Brush("LineBrush"), new Rect(0, edgeTop, width, EdgeHeight));

        var contacts = Contacts is { Count: > 0 } c ? c : null;
        var n = contacts?.Count ?? PlaceholderCount;
        var pitch = Math.Min(Pitch, width / n);
        var contactWidth = pitch * (ContactWidth / Pitch);

        var now = _clock.Elapsed.TotalMilliseconds;
        if (contacts is not null && contactWidth < 3)
        {
            // Folded runs reveal left to right as one wave.
            var reveal = ReduceMotion ? 1 : EaseOut.Ease(Math.Clamp((now - _waveStart) / WaveMs, 0, 1));
            using (context.PushClip(new Rect(0, 0, width * reveal, ContactHeight + 1)))
            {
                RenderRuns(context, contacts, width);
            }

            return;
        }

        for (var i = 0; i < n; i++)
        {
            var tone = contacts?[i] ?? StatusTone.Neutral;
            var rect = new Rect((i * pitch) + ((pitch - contactWidth) / 2), 1, contactWidth, ContactHeight);
            var p = contacts is null || ReduceMotion ? 1 : ProgressOf(i, now);
            if (p >= 1)
            {
                DrawContact(context, rect, tone);
            }
            else
            {
                // Leaving tone fades out; the new one fades in and, when seating, settles the last 3 px.
                using (context.PushOpacity(1 - p))
                {
                    DrawContact(context, rect, i < _from.Length ? _from[i] : StatusTone.Neutral);
                }

                var settle = _seat ? (1 - p) * SeatOffset : 0;
                using (context.PushOpacity(p))
                {
                    DrawContact(context, rect.Translate(new Vector(0, settle)), tone);
                }
            }

            if (IsSweeping && contacts is null)
            {
                var distance = Math.Abs(i - _sweep);
                var glow = ReduceMotion ? 0 : Math.Max(0, 1 - (distance / 3));
                if (glow > 0)
                {
                    using (context.PushOpacity(glow))
                    {
                        context.DrawRectangle(Brush("AccentBrush"), null, rect, 2, 2);
                    }
                }
            }
        }

        if (_sweep > n + 4)
        {
            _sweep = -4;
        }
    }

    private void DrawContact(DrawingContext context, Rect rect, StatusTone tone)
    {
        switch (tone)
        {
            case StatusTone.UpToDate:
                context.DrawRectangle(Brush("AccentBrush"), null, rect, 2, 2);
                break;
            case StatusTone.Update:
                context.DrawRectangle(Brush("UpdateFillBrush"), null, rect, 2, 2);
                break;
            case StatusTone.Missing:
            case StatusTone.NoDriver:
                // Hollow: an empty socket.
                context.DrawRectangle(null, new Pen(Brush("MissingBrush"), 2), rect.Deflate(1), 2, 2);
                break;
            default:
                context.DrawRectangle(Brush("PadBrush"), null, rect, 2, 2);
                break;
        }
    }

    /// <summary>Too many devices for single contacts: draw one proportional run per status.</summary>
    private void RenderRuns(DrawingContext context, IReadOnlyList<StatusTone> contacts, double width)
    {
        var groups = contacts.GroupBy(t => t).OrderBy(g => g.Key switch
        {
            StatusTone.Missing or StatusTone.NoDriver => 0,
            StatusTone.Update => 1,
            _ => 2,
        }).ToList();
        const double gap = 4;
        var usable = width - (gap * (groups.Count - 1));
        var x = 0.0;
        foreach (var group in groups)
        {
            var w = Math.Max(4, usable * group.Count() / contacts.Count);
            DrawContact(context, new Rect(x, 1, w, ContactHeight), group.Key);
            x += w + gap;
        }
    }
}
