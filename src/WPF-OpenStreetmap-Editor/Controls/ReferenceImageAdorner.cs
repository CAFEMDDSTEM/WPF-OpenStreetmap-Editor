using System.Windows;
using System.Windows.Media;

namespace WPF_OpenStreetmap_Editor.Controls;

public sealed class ReferenceImageAdorner : FrameworkElement {
    private const double HandleRadius = 6.0;
    private Point[] _corners = [];

    public ReferenceImageAdorner() {
        IsHitTestVisible = false;
    }

    public IReadOnlyList<Point> Corners => _corners;

    public void SetCorners(IEnumerable<Point> corners) {
        _corners = [.. corners];
        InvalidateVisual();
    }

    protected override void OnRender(DrawingContext drawingContext) {
        base.OnRender(drawingContext);
        if (_corners.Length != 4) return;

        var accent = TryFindResource("Theme.AccentBrush") as Brush ?? SystemColors.HighlightBrush;
        var surface = TryFindResource("Theme.SurfaceBrush") as Brush ?? SystemColors.WindowBrush;
        var outline = new StreamGeometry();
        using (var context = outline.Open()) {
            context.BeginFigure(_corners[0], false, true);
            context.PolyLineTo(_corners.Skip(1).ToArray(), true, false);
        }
        outline.Freeze();

        drawingContext.DrawGeometry(null, new Pen(accent, 1.5), outline);
        foreach (var corner in _corners) {
            drawingContext.DrawEllipse(surface, new Pen(accent, 2), corner, HandleRadius, HandleRadius);
        }
    }
}
