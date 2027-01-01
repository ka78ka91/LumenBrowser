using System.Windows;
using System.Windows.Documents;
using System.Windows.Media;

namespace LumenBrowser;

/// <summary>
/// Lumen 设计语言矢量图标：绘制来自 Themes/Icons.xaml 的几何（24 网格，描边 1.75）。
/// 颜色继承所在控件的前景色，用法：
/// &lt;l:LmIcon Data="{StaticResource Lm.Icon.Search}" Width="16" Height="16" /&gt;
/// </summary>
public sealed class LmIcon : FrameworkElement
{
    public static readonly DependencyProperty DataProperty = DependencyProperty.Register(
        nameof(Data), typeof(Geometry), typeof(LmIcon),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty FillDataProperty = DependencyProperty.Register(
        nameof(FillData), typeof(Geometry), typeof(LmIcon),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty ForegroundProperty =
        TextElement.ForegroundProperty.AddOwner(typeof(LmIcon),
            new FrameworkPropertyMetadata(SystemColors.ControlTextBrush,
                FrameworkPropertyMetadataOptions.Inherits));

    public Geometry? Data
    {
        get => (Geometry?)GetValue(DataProperty);
        set => SetValue(DataProperty, value);
    }

    /// <summary>填充部分（如锁芯圆点、实心星），与描边部分叠加。</summary>
    public Geometry? FillData
    {
        get => (Geometry?)GetValue(FillDataProperty);
        set => SetValue(FillDataProperty, value);
    }

    public Brush Foreground
    {
        get => (Brush)GetValue(ForegroundProperty);
        set => SetValue(ForegroundProperty, value);
    }

    protected override void OnRender(DrawingContext dc)
    {
        var geometry = Data ?? FillData;
        if (geometry == null) return;

        var w = ActualWidth;
        var h = ActualHeight;
        if (w <= 0 || h <= 0 || double.IsNaN(w) || double.IsNaN(h)) return;

        var src = geometry.Bounds;
        if (src.Width <= 0 || src.Height <= 0) return;

        // 24 网格等比缩放并居中
        var scale = Math.Min(w / src.Width, h / src.Height);
        if (scale <= 0 || double.IsInfinity(scale) || double.IsNaN(scale)) return;
        var dx = (w - src.Width * scale) / 2 - src.Left * scale;
        var dy = (h - src.Height * scale) / 2 - src.Top * scale;

        var fg = Foreground;
        if (Data != null)
        {
            var pen = new Pen(fg, 1.75)
            {
                StartLineCap = PenLineCap.Round,
                EndLineCap = PenLineCap.Round,
                LineJoin = PenLineJoin.Round,
            };
            pen.Freeze();
            dc.PushTransform(new MatrixTransform(scale, 0, 0, scale, dx, dy));
            dc.DrawGeometry(null, pen, Data);
            if (FillData != null) dc.DrawGeometry(fg, null, FillData);
            dc.Pop();
        }
        else if (FillData != null)
        {
            dc.PushTransform(new MatrixTransform(scale, 0, 0, scale, dx, dy));
            dc.DrawGeometry(fg, null, FillData);
            dc.Pop();
        }
    }
}
