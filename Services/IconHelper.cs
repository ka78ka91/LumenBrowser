using System.Globalization;
using System.Windows;
using System.Windows.Media;

namespace LumenBrowser;

/// <summary>把 Segoe MDL2 / Fluent 图标字形转成矢量 ImageSource（标签页默认图标、书签图标等）。</summary>
public static class IconHelper
{
    private static readonly Dictionary<string, ImageSource> Cache = new();

    public static ImageSource? Glyph(string glyph, double size, Brush brush)
    {
        var key = $"{glyph}|{size}|{brush}";
        if (Cache.TryGetValue(key, out var cached)) return cached;

        try
        {
            var typeface = new Typeface(new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"),
                FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);

            var ft = new FormattedText(glyph, CultureInfo.InvariantCulture,
                FlowDirection.LeftToRight, typeface, size, brush, 1.0);

            var geo = ft.BuildGeometry(new Point(0, 0));
            geo.Freeze();

            var drawing = new GeometryDrawing(brush, null, geo);
            var group = new DrawingGroup();
            group.Children.Add(drawing);

            var image = new DrawingImage(group);
            image.Freeze();

            Cache[key] = image;
            return image;
        }
        catch
        {
            return null;
        }
    }
}
