using System.Windows;
using System.Windows.Media;
using System.Windows.Shapes;

namespace Mzry.UI;

/// <summary>
/// Uniform 1.5px-stroke line icons drawn on a 16-unit grid (original artwork, no third-party icon sets).
/// </summary>
public static class Icons
{
    public const string Close = "M4.5,4.5 L11.5,11.5 M11.5,4.5 L4.5,11.5";
    public const string Minimize = "M3.5,8 L12.5,8";
    public const string Maximize = "M4,4 H12 V12 H4 Z";
    public const string Restore = "M4,6 H10 V12 H4 Z M6,6 V4 H12 V10 H10";
    public const string Plus = "M8,3.5 V12.5 M3.5,8 H12.5";
    public const string Download = "M8,2.75 V10 M4.75,6.9 L8,10.15 L11.25,6.9 M3,13.25 H13";
    public const string Globe = "M8,2 A6,6 0 1 1 7.99,2 Z M2,8 H14 M8,2 C5.6,4.5 5.6,11.5 8,14 M8,2 C10.4,4.5 10.4,11.5 8,14";
    public const string Search = "M7,2.5 A4.5,4.5 0 1 1 6.99,2.5 Z M10.3,10.3 L13.5,13.5";
    public const string Folder = "M2.5,4.5 A1,1 0 0 1 3.5,3.5 H6.3 L7.6,5 H12.5 A1,1 0 0 1 13.5,6 V11.5 A1,1 0 0 1 12.5,12.5 H3.5 A1,1 0 0 1 2.5,11.5 Z";
    public const string Trash = "M3,4.5 H13 M6.25,4.5 V3 H9.75 V4.5 M4.25,4.5 L5,13 H11 L11.75,4.5 M6.75,7 V10.75 M9.25,7 V10.75";
    public const string Stop = "M4.5,4.5 L11.5,11.5 M11.5,4.5 L4.5,11.5";
    public const string Check = "M3.5,8.5 L6.5,11.25 L12.5,4.75";
    public const string Clock = "M8,2.25 A5.75,5.75 0 1 1 7.99,2.25 Z M8,5 V8.25 L10.25,9.5";
    public const string Image = "M2.75,3.5 H13.25 V12.5 H2.75 Z M2.75,10.5 L6,7.5 L9,10.25 L10.75,8.75 L13.25,11 M10.25,5.75 A0.5,0.5 0 1 1 10.24,5.75";
    public const string Save = "M8,2.5 V9 M5.25,6.5 L8,9.25 L10.75,6.5 M3,10.5 V13 H13 V10.5";
    public const string Copy = "M5.5,5.5 H12.5 V12.5 H5.5 Z M3.5,10.5 V3.5 H10.5";
    public const string Mask = "M2,6.5 C4.5,5.25 11.5,5.25 14,6.5 M3,7 C3,10.5 6.5,10.5 7,8.75 C7.3,8.2 8.7,8.2 9,8.75 C9.5,10.5 13,10.5 13,7 M5,4.75 L6,2.75 H10 L11,4.75";
    public const string Lock = "M4.5,7.5 H11.5 V13 H4.5 Z M5.75,7.5 V5.5 A2.25,2.25 0 0 1 10.25,5.5 V7.5";

    // mzry mark: a lowercase "m" built from two arches, with a small accent spark.
    public const string MarkM = "M5,17.5 V10.6 A3.05,3.05 0 0 1 11.1,10.6 V17.5 M11.1,10.6 A3.05,3.05 0 0 1 17.2,10.6 V17.5";

    public static Path Make(string data, double size = 16, Brush? stroke = null, double thickness = 1.5)
    {
        var p = new Path
        {
            Data = Geometry.Parse(data),
            Stroke = stroke ?? (Brush)Application.Current.Resources["B.Text2"],
            StrokeThickness = thickness,
            StrokeStartLineCap = PenLineCap.Round,
            StrokeEndLineCap = PenLineCap.Round,
            StrokeLineJoin = PenLineJoin.Round,
            Width = size,
            Height = size,
            Stretch = Stretch.None,
            SnapsToDevicePixels = false,
            IsHitTestVisible = false,
        };
        if (size != 16)
        {
            p.Stretch = Stretch.Fill;
            p.LayoutTransform = Transform.Identity;
            p.Width = size; p.Height = size;
            p.Stretch = Stretch.None;
            p.RenderTransform = new ScaleTransform(size / 16.0, size / 16.0);
            p.StrokeThickness = thickness * 16.0 / size;
        }
        return p;
    }

    /// <summary>The mzry brand mark as a self-contained visual (tile + glyph + spark).</summary>
    public static FrameworkElement Mark(double size)
    {
        var g = new System.Windows.Controls.Grid { Width = size, Height = size, IsHitTestVisible = false };
        var tile = new System.Windows.Controls.Border
        {
            CornerRadius = new CornerRadius(size * 0.28),
            BorderThickness = new Thickness(Math.Max(1, size / 32)),
            BorderBrush = new LinearGradientBrush(Color.FromArgb(0x55, 255, 255, 255), Color.FromArgb(0x10, 255, 255, 255), 90),
            Background = new LinearGradientBrush(Color.FromRgb(0x1C, 0x1E, 0x25), Color.FromRgb(0x0A, 0x0B, 0x0E), 90),
        };
        g.Children.Add(tile);
        var glyph = new Path
        {
            Data = Geometry.Parse(MarkM),
            Stroke = new LinearGradientBrush(Color.FromRgb(0xF4, 0xF5, 0xF7), Color.FromRgb(0xB9, 0xBE, 0xF0), 90),
            StrokeThickness = 2.1,
            StrokeStartLineCap = PenLineCap.Round,
            StrokeEndLineCap = PenLineCap.Round,
            StrokeLineJoin = PenLineJoin.Round,
            Stretch = Stretch.None,
            RenderTransform = new ScaleTransform(size / 22.0, size / 22.0),
        };
        g.Children.Add(glyph);
        var spark = new Ellipse
        {
            Width = size * 0.12, Height = size * 0.12,
            Fill = (Brush)Application.Current.Resources["B.Accent"],
            HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(size * 0.70, size * 0.20, 0, 0),
        };
        g.Children.Add(spark);
        return g;
    }
}
