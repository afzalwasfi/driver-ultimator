using System.Globalization;
using Avalonia;
using Avalonia.Media;

namespace DriverUltimator.App.Branding;

/// <summary>
/// The Driver Ultimator mark: a solder-green tile carrying a silkscreen-white chip (a DIP
/// package seen from above, pin-1 notch on the left) whose die holds a rising check.
/// The master design is drawn on a 256 grid and used as is from 128 px up; 40 to 127 px
/// snap it to the pixel grid. 16, 20, 24 and 32 px are hand-placed on the pixel grid with
/// three pins a side, no notch and heavier strokes.
/// </summary>
public static class IconArt
{
    public static readonly Color TileTop = Color.Parse("#11845F");
    public static readonly Color TileBottom = Color.Parse("#0A5A42");
    public static readonly Color TileEdge = Color.Parse("#084A36");
    public static readonly Color Silkscreen = Color.Parse("#F4F6F5");
    public static readonly Color Ink = Color.Parse("#0B6E4F");

    // ----- Master geometry, 256 x 256 -----
    public const string TilePath = "M64,8 H192 A56,56 0 0 1 248,64 V192 A56,56 0 0 1 192,248 H64 A56,56 0 0 1 8,192 V64 A56,56 0 0 1 64,8 Z";

    public const string RimPath = "M64,9.5 H192 A54.5,54.5 0 0 1 246.5,64 V192 A54.5,54.5 0 0 1 192,246.5 H64 A54.5,54.5 0 0 1 9.5,192 V64 A54.5,54.5 0 0 1 64,9.5 Z";

    /// <summary>Chip body with the pin-1 notch cut into its left edge.</summary>
    public const string BodyPath = "M72,84 H184 A12,12 0 0 1 196,96 V160 A12,12 0 0 1 184,172 H72 A12,12 0 0 1 60,160 V140 A12,12 0 0 0 60,116 V96 A12,12 0 0 1 72,84 Z";

    /// <summary>Four pins above and four below, rounded at their free ends.</summary>
    public const string PinsPath =
        "M78,86 V58 A4,4 0 0 1 82,54 H90 A4,4 0 0 1 94,58 V86 Z " +
        "M106,86 V58 A4,4 0 0 1 110,54 H118 A4,4 0 0 1 122,58 V86 Z " +
        "M134,86 V58 A4,4 0 0 1 138,54 H146 A4,4 0 0 1 150,58 V86 Z " +
        "M162,86 V58 A4,4 0 0 1 166,54 H174 A4,4 0 0 1 178,58 V86 Z " +
        "M78,170 V198 A4,4 0 0 0 82,202 H90 A4,4 0 0 0 94,198 V170 Z " +
        "M106,170 V198 A4,4 0 0 0 110,202 H118 A4,4 0 0 0 122,198 V170 Z " +
        "M134,170 V198 A4,4 0 0 0 138,202 H146 A4,4 0 0 0 150,198 V170 Z " +
        "M162,170 V198 A4,4 0 0 0 166,202 H174 A4,4 0 0 0 178,198 V170 Z";

    /// <summary>The check: a short stroke down, then a long one rising to the upper right.</summary>
    public const string CheckPath = "M99,130 L119,150 L158,107";

    public const double CheckWidth = 18;

    /// <summary>Hand-placed small sizes, in whole pixels.</summary>
    private sealed record Small(
        int Inset, double TileRadius, Rect Body, double BodyRadius,
        double[] PinX, double PinWidth, double PinTop, double PinBottom,
        Point[] Check, double CheckStroke, (int X, int Y)[]? CheckPixels = null);

    private static readonly Dictionary<int, Small> SmallSizes = new()
    {
        // 16 to 24 px: the check is pixel art, a two-pixel staircase, so it stays crisp.
        [16] = new(0, 3.5, new Rect(2, 4, 12, 8), 1, [3, 7, 11], 2, 2, 14, [], 0,
            [(4, 7), (5, 8), (6, 9), (4, 8), (5, 9), (6, 10), (7, 9), (8, 8), (9, 7), (10, 6), (11, 5), (7, 10), (8, 9), (9, 8), (10, 7), (11, 6)]),
        [20] = new(0, 4.5, new Rect(3, 6, 14, 8), 1.5, [5, 9, 13], 2, 4, 16, [], 0,
            [(6, 9), (7, 10), (8, 11), (6, 10), (7, 11), (8, 12), (9, 11), (10, 10), (11, 9), (12, 8), (13, 7), (9, 12), (10, 11), (11, 10), (12, 9), (13, 8)]),
        [24] = new(1, 5, new Rect(4, 8, 16, 8), 1.5, [6, 11, 16], 2, 5, 19, [], 0,
            [(8, 11), (9, 12), (10, 13), (8, 12), (9, 13), (10, 14), (11, 13), (12, 12), (13, 11), (14, 10), (15, 9), (11, 14), (12, 13), (13, 12), (14, 11), (15, 10)]),
        [32] = new(1, 7, new Rect(5, 11, 22, 10), 2, [8, 15, 22], 2, 7, 25, [new(9.8, 16), new(13.6, 19.2), new(21.8, 12.6)], 3),
    };

    /// <summary>Draws the icon filling a size x size square at the origin.</summary>
    public static void Draw(DrawingContext context, int size)
    {
        if (size < 40)
        {
            var key = size <= 17 ? 16 : size <= 21 ? 20 : size <= 27 ? 24 : 32;
            var scale = size / (double)key;
            using (context.PushTransform(Matrix.CreateScale(scale, scale)))
            {
                DrawSmall(context, key, SmallSizes[key]);
            }

            return;
        }

        // Below 128 the master's edges fall between pixels (40, 48, 64 and 96 come out soft),
        // so those sizes snap the same shapes to whole pixels. From 128 up the master is used as is.
        if (size < 128)
        {
            DrawMedium(context, size);
            return;
        }

        var masterScale = size / 256.0;
        using (context.PushTransform(Matrix.CreateScale(masterScale, masterScale)))
        {
            DrawMaster(context);
        }
    }

    /// <summary>
    /// The master design fitted to the pixel grid: tile, body and pin edges land on whole
    /// pixels, pins get a whole-pixel width and pitch and are centred. Arcs and the check stay smooth.
    /// </summary>
    private static void DrawMedium(DrawingContext context, int s)
    {
        var k = s / 256.0;
        static int R(double v) => (int)Math.Round(v, MidpointRounding.AwayFromZero);

        var inset = R(8 * k);
        var tile = new Rect(inset, inset, s - (2 * inset), s - (2 * inset));
        var tileRadius = 56 * k;
        context.DrawRectangle(TileBrush(), null, tile, tileRadius, tileRadius);
        context.DrawRectangle(null, new Pen(new SolidColorBrush(Colors.White, 0.16), 1), tile.Deflate(0.5), tileRadius - 0.5, tileRadius - 0.5);
        context.DrawRectangle(SheenBrush(), null, tile, tileRadius, tileRadius);

        var silk = new SolidColorBrush(Silkscreen);
        var pitch = R(28 * k);
        var pinWidth = pitch - Math.Max(1, R(12 * k));
        var span = (3 * pitch) + pinWidth;
        var firstPin = (s - span) / 2;
        var bodyLeft = R(60 * k);
        var bodyTop = R(84 * k);
        var bodyBottom = s - bodyTop;
        var pinTop = R(54 * k);
        var pinEnd = 4 * k;
        for (var i = 0; i < 4; i++)
        {
            var x = firstPin + (i * pitch);
            context.DrawRectangle(silk, null, new Rect(x, pinTop, pinWidth, bodyTop - pinTop + pinEnd), pinEnd, pinEnd);
            context.DrawRectangle(silk, null, new Rect(x, bodyBottom - pinEnd, pinWidth, s - pinTop - bodyBottom + pinEnd), pinEnd, pinEnd);
        }

        var body = new StreamGeometry();
        using (var g = body.Open())
        {
            var right = s - bodyLeft;
            var r = 12 * k;
            var notch = Math.Max(2, R(12 * k));
            var mid = s / 2.0;
            g.BeginFigure(new Point(bodyLeft + r, bodyTop), true);
            g.LineTo(new Point(right - r, bodyTop));
            g.ArcTo(new Point(right, bodyTop + r), new Size(r, r), 0, false, SweepDirection.Clockwise);
            g.LineTo(new Point(right, bodyBottom - r));
            g.ArcTo(new Point(right - r, bodyBottom), new Size(r, r), 0, false, SweepDirection.Clockwise);
            g.LineTo(new Point(bodyLeft + r, bodyBottom));
            g.ArcTo(new Point(bodyLeft, bodyBottom - r), new Size(r, r), 0, false, SweepDirection.Clockwise);
            g.LineTo(new Point(bodyLeft, mid + notch));
            g.ArcTo(new Point(bodyLeft, mid - notch), new Size(notch, notch), 0, false, SweepDirection.CounterClockwise);
            g.LineTo(new Point(bodyLeft, bodyTop + r));
            g.ArcTo(new Point(bodyLeft + r, bodyTop), new Size(r, r), 0, false, SweepDirection.Clockwise);
            g.EndFigure(true);
        }

        context.DrawGeometry(silk, null, body);

        using (context.PushTransform(Matrix.CreateScale(k, k)))
        {
            var pen = new Pen(new SolidColorBrush(Ink), CheckWidth, lineCap: PenLineCap.Round, lineJoin: PenLineJoin.Round);
            context.DrawGeometry(null, pen, Geometry.Parse(CheckPath));
        }
    }

    private static void DrawMaster(DrawingContext context)
    {
        var tile = Geometry.Parse(TilePath);
        context.DrawGeometry(TileBrush(), null, tile);

        // A faint light rim keeps the tile's edge on dark docks; a soft sheen gives gentle depth.
        context.DrawGeometry(null, new Pen(new SolidColorBrush(Colors.White, 0.16), 3), Geometry.Parse(RimPath));
        context.DrawGeometry(SheenBrush(), null, tile);

        var silk = new SolidColorBrush(Silkscreen);
        context.DrawGeometry(silk, null, Geometry.Parse(PinsPath));
        context.DrawGeometry(silk, null, Geometry.Parse(BodyPath));
        var pen = new Pen(new SolidColorBrush(Ink), CheckWidth, lineCap: PenLineCap.Round, lineJoin: PenLineJoin.Round);
        context.DrawGeometry(null, pen, Geometry.Parse(CheckPath));
    }

    private static void DrawSmall(DrawingContext context, int s, Small spec)
    {
        var tile = new Rect(spec.Inset, spec.Inset, s - (2 * spec.Inset), s - (2 * spec.Inset));
        context.DrawRectangle(TileBrush(), null, tile, spec.TileRadius, spec.TileRadius);
        context.DrawRectangle(null, new Pen(new SolidColorBrush(TileEdge), 1), tile.Deflate(0.5), spec.TileRadius - 0.5, spec.TileRadius - 0.5);

        var silk = new SolidColorBrush(Silkscreen);
        foreach (var x in spec.PinX)
        {
            context.FillRectangle(silk, new Rect(x, spec.PinTop, spec.PinWidth, spec.Body.Top - spec.PinTop));
            context.FillRectangle(silk, new Rect(x, spec.Body.Bottom, spec.PinWidth, spec.PinBottom - spec.Body.Bottom));
        }

        context.DrawRectangle(silk, null, spec.Body, spec.BodyRadius, spec.BodyRadius);

        if (spec.CheckPixels is { } pixels)
        {
            var ink = new SolidColorBrush(Ink);
            foreach (var (x, y) in pixels)
            {
                context.FillRectangle(ink, new Rect(x, y, 1, 1));
            }

            return;
        }

        var check = new StreamGeometry();
        using (var g = check.Open())
        {
            g.BeginFigure(spec.Check[0], false);
            g.LineTo(spec.Check[1]);
            g.LineTo(spec.Check[2]);
            g.EndFigure(false);
        }

        context.DrawGeometry(null, new Pen(new SolidColorBrush(Ink), spec.CheckStroke, lineCap: PenLineCap.Round, lineJoin: PenLineJoin.Round), check);
    }

    private static LinearGradientBrush TileBrush() => new()
    {
        StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative),
        EndPoint = new RelativePoint(0, 1, RelativeUnit.Relative),
        GradientStops = { new GradientStop(TileTop, 0), new GradientStop(TileBottom, 1) },
    };

    private static LinearGradientBrush SheenBrush() => new()
    {
        StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative),
        EndPoint = new RelativePoint(0, 1, RelativeUnit.Relative),
        GradientStops = { new GradientStop(Color.FromArgb(36, 255, 255, 255), 0), new GradientStop(Color.FromArgb(0, 255, 255, 255), 0.5) },
    };

    /// <summary>The master design as SVG, built from the same path strings.</summary>
    public static string ToSvg()
    {
        static string Hex(Color c) => string.Create(CultureInfo.InvariantCulture, $"#{c.R:X2}{c.G:X2}{c.B:X2}");
        var width = CheckWidth.ToString(CultureInfo.InvariantCulture);
        return $"""
            <svg xmlns="http://www.w3.org/2000/svg" width="256" height="256" viewBox="0 0 256 256">
              <title>Driver Ultimator</title>
              <defs>
                <linearGradient id="tile" x1="0" y1="0" x2="0" y2="1">
                  <stop offset="0" stop-color="{Hex(TileTop)}"/>
                  <stop offset="1" stop-color="{Hex(TileBottom)}"/>
                </linearGradient>
                <linearGradient id="sheen" x1="0" y1="0" x2="0" y2="1">
                  <stop offset="0" stop-color="#FFFFFF" stop-opacity="0.14"/>
                  <stop offset="0.5" stop-color="#FFFFFF" stop-opacity="0"/>
                </linearGradient>
              </defs>
              <path d="{TilePath}" fill="url(#tile)"/>
              <path d="{RimPath}" fill="none" stroke="#FFFFFF" stroke-opacity="0.16" stroke-width="3"/>
              <path d="{TilePath}" fill="url(#sheen)"/>
              <path d="{PinsPath}" fill="{Hex(Silkscreen)}"/>
              <path d="{BodyPath}" fill="{Hex(Silkscreen)}"/>
              <path d="{CheckPath}" fill="none" stroke="{Hex(Ink)}" stroke-width="{width}" stroke-linecap="round" stroke-linejoin="round"/>
            </svg>

            """;
    }
}
