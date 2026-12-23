using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;

namespace DriverUltimator.App.Controls;

/// <summary>What a status means. Always shown as icon plus words, never colour alone.</summary>
public enum StatusTone
{
    /// <summary>Nothing known yet (empty state pads).</summary>
    Neutral,
    UpToDate,
    Update,
    Missing,
    NoDriver,
    Working,
    Installed,
    Restart,
    Failed,
}

/// <summary>A 16 px status glyph whose shape and colour both follow <see cref="Tone"/>.</summary>
public sealed class StatusIcon : Control
{
    public static readonly StyledProperty<StatusTone> ToneProperty =
        AvaloniaProperty.Register<StatusIcon, StatusTone>(nameof(Tone));

    static StatusIcon()
    {
        AffectsRender<StatusIcon>(ToneProperty);
    }

    public StatusTone Tone
    {
        get => GetValue(ToneProperty);
        set => SetValue(ToneProperty, value);
    }

    public static (string Geometry, string Brush) Keys(StatusTone tone) => tone switch
    {
        StatusTone.UpToDate => ("IconCheck", "AccentBrush"),
        StatusTone.Installed => ("IconCheck", "AccentBrush"),
        StatusTone.Update => ("IconUpdate", "UpdateBrush"),
        StatusTone.Missing => ("IconMissing", "MissingBrush"),
        StatusTone.Failed => ("IconFailed", "MissingBrush"),
        StatusTone.Restart => ("IconRestart", "UpdateBrush"),
        StatusTone.NoDriver => ("IconNoDriver", "MutedInkBrush"),
        StatusTone.Working => ("IconUpdate", "MutedInkBrush"),
        _ => ("IconNoDriver", "MutedInkBrush"),
    };

    protected override Size MeasureOverride(Size availableSize) => new(16, 16);

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == ThemeVariantScope.ActualThemeVariantProperty)
        {
            InvalidateVisual();
        }
    }

    public override void Render(DrawingContext context)
    {
        var (geometryKey, brushKey) = Keys(Tone);
        if (!this.TryFindResource(geometryKey, ActualThemeVariant, out var g) || g is not Geometry geometry
            || !this.TryFindResource(brushKey, ActualThemeVariant, out var b) || b is not IBrush brush)
        {
            return;
        }

        var size = Math.Min(Bounds.Width, Bounds.Height);
        var scale = size / 24.0;
        var pen = new Pen(brush, 1.75 / scale, lineCap: PenLineCap.Round, lineJoin: PenLineJoin.Round);
        using (context.PushTransform(Matrix.CreateScale(scale, scale)))
        {
            context.DrawGeometry(null, pen, geometry);
        }
    }
}
