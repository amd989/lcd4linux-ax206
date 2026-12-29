using System.ComponentModel;
using System.Globalization;
using SkiaSharp;
using ThemeEditor.Models;

namespace ThemeEditor.Mcp;

/// <summary>One shape of a drawn picture. Shapes are painted in order, later ones on top.</summary>
public sealed record Shape(
    [property: Description("rect, ellipse, line, arc, path or text.")]
    string Type,
    [property: Description("Left edge in pixels, 0-based (a widget at column C starts at x = C - 1). For line: start. For text: left, center or right of the text, by align.")]
    float X = 0,
    [property: Description("Top edge in pixels, 0-based (a widget at row R starts at y = R - 1). For line: start. For text: the baseline.")]
    float Y = 0,
    [property: Description("Width of a rect, ellipse or arc.")]
    float Width = 0,
    [property: Description("Height of a rect, ellipse or arc.")]
    float Height = 0,
    [property: Description("End of a line.")]
    float X2 = 0,
    [property: Description("End of a line.")]
    float Y2 = 0,
    [property: Description("Corner radius of a rect.")]
    float Radius = 0,
    [property: Description("Fill color, RRGGBB or RRGGBBAA where AA is opacity: ff is opaque, 00 invisible. (Widget colors in a config are the other way round.) Text uses this color too.")]
    string? Fill = null,
    [property: Description("Second color, for a gradient from fill to this one.")]
    string? FillTo = null,
    [property: Description("Gradient direction: down (default), right, diagonal or radial.")]
    string? Gradient = null,
    [property: Description("Outline color, same format as fill.")]
    string? Stroke = null,
    [property: Description("Outline or line thickness in pixels. Default 1.")]
    float StrokeWidth = 1,
    [property: Description("Start angle of an arc in degrees; 0 is right, 90 is down.")]
    float Start = 0,
    [property: Description("Length of an arc in degrees, clockwise.")]
    float Sweep = 360,
    [property: Description("SVG path data for type path, such as an icon: 'M2 2 L10 2 Z'. Drawn with its origin at x, y.")]
    string? Path = null,
    [property: Description("Scale of an SVG path. Default 1.")]
    float Scale = 1,
    [property: Description("Text to draw. For fixed labels only; anything that changes needs a Truetype widget.")]
    string? Text = null,
    [property: Description("Font file for text, as list_files shows it.")]
    string? Font = null,
    [property: Description("Text size in pixels. Widget sizes are points: 12 points are 16 pixels.")]
    float Size = 16,
    [property: Description("Text alignment around x: left (default), center or right.")]
    string? Align = null,
    [property: Description("Blur radius in pixels, for shadows and glows.")]
    float Blur = 0);

/// <summary>Draws backgrounds and icons from simple shapes.</summary>
public static class BackgroundPainter
{
    public const int MaxSide = 2048;
    private const long MaxPictureBytes = 64 * 1024 * 1024;

    /// <param name="onTopOf">PNG to paint over, or null to start from a transparent picture.</param>
    /// <param name="resolveFont">Finds a font file from its config path, or null when it isn't allowed or doesn't exist.</param>
    public static byte[] Draw(int width, int height, IReadOnlyList<Shape> shapes, byte[]? onTopOf, Func<string, string?> resolveFont)
    {
        CheckSize(width, height);
        using var bitmap = new SKBitmap(new SKImageInfo(width, height, SKColorType.Rgba8888, SKAlphaType.Premul));
        using (var canvas = new SKCanvas(bitmap))
        {
            canvas.Clear(SKColors.Transparent);
            if (onTopOf != null)
            {
                using var below = SKBitmap.Decode(onTopOf);
                if (below != null) canvas.DrawBitmap(below, 0, 0);
            }
            for (int i = 0; i < shapes.Count; i++)
            {
                try { DrawShape(canvas, shapes[i], resolveFont); }
                catch (EditException ex) { throw new EditException($"Shape {i + 1} ({shapes[i].Type}): {ex.Message}"); }
            }
        }
        return ToPng(bitmap);
    }

    /// <summary>Reads a picture and fits it to a size: cover crops, contain leaves transparent edges, stretch distorts.</summary>
    public static byte[] Fit(string file, int width, int height, string fit)
    {
        CheckSize(width, height);
        if (new FileInfo(file).Length > MaxPictureBytes) throw new EditException("That picture is larger than 64 MB.");
        using (var codec = SKCodec.Create(file))
        {
            if (codec == null) throw new EditException("That file isn't a picture this server can read.");
            if ((long)codec.Info.Width * codec.Info.Height > 100_000_000) throw new EditException("That picture has more than 100 megapixels.");
        }
        using var source = SKBitmap.Decode(file) ?? throw new EditException("That file isn't a picture this server can read.");

        float sx = (float)width / source.Width, sy = (float)height / source.Height;
        (sx, sy) = fit switch
        {
            "cover" => (Math.Max(sx, sy), Math.Max(sx, sy)),
            "contain" => (Math.Min(sx, sy), Math.Min(sx, sy)),
            "stretch" => (sx, sy),
            _ => throw new EditException($"Unknown fit '{fit}'. Use cover, contain or stretch."),
        };
        float w = source.Width * sx, h = source.Height * sy;
        var target = SKRect.Create((width - w) / 2, (height - h) / 2, w, h);

        using var bitmap = new SKBitmap(new SKImageInfo(width, height, SKColorType.Rgba8888, SKAlphaType.Premul));
        using (var canvas = new SKCanvas(bitmap))
        using (var paint = new SKPaint { FilterQuality = SKFilterQuality.High, IsAntialias = true })
        {
            canvas.Clear(SKColors.Transparent);
            canvas.DrawBitmap(source, target, paint);
        }
        return ToPng(bitmap);
    }

    /// <summary>Enlarges a picture without smoothing, to look at its pixels.</summary>
    public static byte[] Enlarge(SKBitmap source, int scale)
    {
        using var bitmap = new SKBitmap(new SKImageInfo(source.Width * scale, source.Height * scale, SKColorType.Rgba8888, SKAlphaType.Premul));
        using (var canvas = new SKCanvas(bitmap))
        using (var paint = new SKPaint { FilterQuality = SKFilterQuality.None })
            canvas.DrawBitmap(source, SKRect.Create(0, 0, bitmap.Width, bitmap.Height), paint);
        return ToPng(bitmap);
    }

    private static void CheckSize(int width, int height)
    {
        if (width is < 1 or > MaxSide || height is < 1 or > MaxSide)
            throw new EditException($"A picture has to be between 1 and {MaxSide} pixels wide and high.");
    }

    private static void DrawShape(SKCanvas canvas, Shape shape, Func<string, string?> resolveFont)
    {
        var box = SKRect.Create(shape.X, shape.Y, shape.Width, shape.Height);
        switch (shape.Type)
        {
            case "rect":
                NeedsSize(shape);
                Paint(canvas, shape, box, paint => canvas.DrawRoundRect(box, shape.Radius, shape.Radius, paint));
                break;

            case "ellipse":
                NeedsSize(shape);
                Paint(canvas, shape, box, paint => canvas.DrawOval(box, paint));
                break;

            case "arc":
                NeedsSize(shape);
                if (shape.Stroke == null) throw new EditException("An arc needs a stroke color.");
                Paint(canvas, shape with { Fill = null }, box, paint =>
                {
                    using var path = new SKPath();
                    if (Math.Abs(shape.Sweep) >= 360) path.AddOval(box);
                    else path.AddArc(box, shape.Start, shape.Sweep);
                    canvas.DrawPath(path, paint);
                });
                break;

            case "line":
                if (shape.Stroke == null) throw new EditException("A line needs a stroke color.");
                Paint(canvas, shape with { Fill = null }, box, paint => canvas.DrawLine(shape.X, shape.Y, shape.X2, shape.Y2, paint));
                break;

            case "path":
            {
                using var path = SKPath.ParseSvgPathData(shape.Path ?? "") ?? throw new EditException("The SVG path data can't be read.");
                path.Transform(SKMatrix.CreateScaleTranslation(shape.Scale, shape.Scale, shape.X, shape.Y));
                Paint(canvas, shape, path.Bounds, paint => canvas.DrawPath(path, paint));
                break;
            }

            case "text":
            {
                var file = shape.Font == null ? null : resolveFont(shape.Font);
                if (file == null || !File.Exists(file)) throw new EditException($"Font not found: '{shape.Font}'. See list_files.");
                using var typeface = SKTypeface.FromFile(file) ?? throw new EditException($"'{shape.Font}' isn't a font.");
                using var paint = NewPaint(shape);
                paint.Typeface = typeface;
                paint.TextSize = shape.Size;
                paint.SubpixelText = true;
                paint.TextAlign = shape.Align switch
                {
                    null or "left" => SKTextAlign.Left,
                    "center" => SKTextAlign.Center,
                    "right" => SKTextAlign.Right,
                    _ => throw new EditException($"Unknown align '{shape.Align}'. Use left, center or right."),
                };
                paint.Color = Color(shape.Fill ?? "ffffff");
                canvas.DrawText(shape.Text ?? "", shape.X, shape.Y, paint);
                break;
            }

            default:
                throw new EditException("Unknown type. Use rect, ellipse, line, arc, path or text.");
        }
    }

    private static void NeedsSize(Shape shape)
    {
        if (shape.Width <= 0 || shape.Height <= 0) throw new EditException("It needs a width and height.");
    }

    private static void Paint(SKCanvas canvas, Shape shape, SKRect box, Action<SKPaint> draw)
    {
        if (shape.Fill == null && shape.Stroke == null) throw new EditException("It needs a fill or a stroke color.");
        if (shape.Fill != null)
        {
            using var fill = NewPaint(shape);
            using var shader = shape.FillTo == null ? null : Gradient(shape, box);
            fill.Color = shader == null ? Color(shape.Fill) : SKColors.White;
            fill.Shader = shader;
            draw(fill);
        }
        if (shape.Stroke != null)
        {
            using var stroke = NewPaint(shape);
            stroke.Style = SKPaintStyle.Stroke;
            stroke.StrokeWidth = shape.StrokeWidth;
            stroke.StrokeCap = SKStrokeCap.Round;
            stroke.StrokeJoin = SKStrokeJoin.Round;
            stroke.Color = Color(shape.Stroke);
            draw(stroke);
        }
    }

    private static SKPaint NewPaint(Shape shape) => new()
    {
        IsAntialias = true,
        IsDither = true,
        MaskFilter = shape.Blur > 0 ? SKMaskFilter.CreateBlur(SKBlurStyle.Normal, shape.Blur) : null,
    };

    private static SKShader Gradient(Shape shape, SKRect box)
    {
        var colors = new[] { Color(shape.Fill!), Color(shape.FillTo!) };
        return shape.Gradient switch
        {
            null or "down" => Linear(new SKPoint(box.Left, box.Bottom)),
            "right" => Linear(new SKPoint(box.Right, box.Top)),
            "diagonal" => Linear(new SKPoint(box.Right, box.Bottom)),
            "radial" => SKShader.CreateRadialGradient(new SKPoint(box.MidX, box.MidY), Math.Max(1, Math.Max(box.Width, box.Height) / 2), colors, null, SKShaderTileMode.Clamp),
            _ => throw new EditException($"Unknown gradient '{shape.Gradient}'. Use down, right, diagonal or radial."),
        };

        SKShader Linear(SKPoint end) =>
            SKShader.CreateLinearGradient(new SKPoint(box.Left, box.Top), end, colors, null, SKShaderTileMode.Clamp);
    }

    private static SKColor Color(string value)
    {
        var hex = value.TrimStart('#');
        if (hex.Length is not (6 or 8) || !uint.TryParse(hex, NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out var c))
            throw new EditException($"'{value}' isn't a color. Use RRGGBB or RRGGBBAA.");
        return hex.Length == 6
            ? new SKColor((byte)(c >> 16), (byte)(c >> 8), (byte)c)
            : new SKColor((byte)(c >> 24), (byte)(c >> 16), (byte)(c >> 8), (byte)c);
    }

    private static byte[] ToPng(SKBitmap bitmap)
    {
        using var image = SKImage.FromBitmap(bitmap);
        using var png = image.Encode(SKEncodedImageFormat.Png, 100);
        return png.ToArray();
    }
}
