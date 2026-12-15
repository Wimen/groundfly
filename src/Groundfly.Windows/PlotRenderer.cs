using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using Groundfly.Core;

namespace Groundfly.Windows;

internal static class PlotRenderer
{
    public static SolidColorBrush Paint(string color) => (SolidColorBrush)new BrushConverter().ConvertFromString(color)!;
    static readonly int[] Data = [118, 193, 151, 226, 252, 322];

    public static void Draw(Canvas plot, Chart state)
    {
        plot.Children.Clear();
        double w = plot.ActualWidth, h = plot.ActualHeight;
        if (w < 230 || h < 100) return;
        Brush accent = Paint(state.Color == Target.Blue ? "#3465DF" : "#E17424");
        bool side = state.Legend == Target.Right;
        double area = w - (side ? 140 : 52), baseline = h - (side ? 28 : 58);
        double Y(int value) => baseline - value * (baseline - 16) / 400;
        void Place(UIElement item, double x, double y)
        {
            Canvas.SetLeft(item, x);
            Canvas.SetTop(item, y);
            plot.Children.Add(item);
        }
        void Label(string text, double x, double y) =>
            Place(new TextBlock { Text = text, FontSize = 12, Foreground = Paint("#536B80") }, x, y);
        for (int i = 0; i <= 400; i += 100)
        {
            Place(new Line { X2 = area, Stroke = Paint("#DFE7EF") }, 42, Y(i));
            Label(i.ToString(), 0, Y(i) - 9);
        }
        var line = new Polyline { Stroke = accent, StrokeThickness = 3, StrokeLineJoin = PenLineJoin.Round };
        if (state.Kind == Target.Line) plot.Children.Add(line);
        for (int i = 0; i < Data.Length; i++)
        {
            double x = 42 + (i + .5) * area / Data.Length, y = Y(Data[i]);
            if (state.Kind == Target.Bar)
            {
                double width = area / 11;
                Place(new Rectangle { Width = width, Height = baseline - y, RadiusX = 4, RadiusY = 4, Fill = accent }, x - width / 2, y);
            }
            else
            {
                line.Points.Add(new Point(x, y));
                Place(new Ellipse { Width = 11, Height = 11, Stroke = accent, StrokeThickness = 3, Fill = Brushes.White }, x - 5.5, y - 5.5);
            }
            Label($"{i + 1} 月", x - 10, baseline + 6);
            Label(Data[i].ToString(), x - 10, y - 24);
        }
        double lx = side ? w - 84 : w / 2 - 34, ly = side ? h / 2 - 9 : h - 22;
        Place(new Ellipse { Width = 10, Height = 10, Fill = accent }, lx, ly + 5);
        Label("新增用户", lx + 16, ly);
    }
}
