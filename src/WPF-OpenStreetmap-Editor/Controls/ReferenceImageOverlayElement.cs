using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using WPF_OpenStreetmap_Editor.Services;

namespace WPF_OpenStreetmap_Editor.Controls;

public sealed record QuadImageRenderItem(BitmapSource Source, IReadOnlyList<Point> Corners, double Opacity);

public sealed class ReferenceImageOverlayElement : FrameworkElement {
    private IReadOnlyList<QuadImageRenderItem> _images = [];

    public ReferenceImageOverlayElement() {
        IsHitTestVisible = false;
        RenderOptions.SetBitmapScalingMode(this, BitmapScalingMode.HighQuality);
    }

    public void SetImages(IEnumerable<QuadImageRenderItem> images) {
        _images = images.ToList();
        InvalidateVisual();
    }

    protected override void OnRender(DrawingContext drawingContext) {
        base.OnRender(drawingContext);

        foreach (var image in _images) {
            if (image.Opacity <= 0 || image.Corners.Count != 4) continue;
            drawingContext.PushOpacity(Math.Clamp(image.Opacity, 0.0, 1.0));
            DrawImageTriangle(
                drawingContext,
                image.Source,
                new Point(0, 0),
                new Point(image.Source.Width, 0),
                new Point(0, image.Source.Height),
                image.Corners[0],
                image.Corners[1],
                image.Corners[3]);
            DrawImageTriangle(
                drawingContext,
                image.Source,
                new Point(image.Source.Width, 0),
                new Point(image.Source.Width, image.Source.Height),
                new Point(0, image.Source.Height),
                image.Corners[1],
                image.Corners[2],
                image.Corners[3]);
            drawingContext.Pop();
        }
    }

    private static void DrawImageTriangle(
        DrawingContext drawingContext,
        BitmapSource source,
        Point sourceOrigin,
        Point sourceX,
        Point sourceY,
        Point targetOrigin,
        Point targetX,
        Point targetY) {
        var transform = new MatrixTransform(ReferenceImageGeometry.CreateTriangleTransform(
            sourceOrigin,
            sourceX,
            sourceY,
            targetOrigin,
            targetX,
            targetY));
        var clip = new StreamGeometry();
        using (var context = clip.Open()) {
            context.BeginFigure(sourceOrigin, true, true);
            context.LineTo(sourceX, true, false);
            context.LineTo(sourceY, true, false);
        }
        clip.Freeze();

        var drawing = new DrawingGroup {
            ClipGeometry = clip,
            Transform = transform
        };
        drawing.Children.Add(new ImageDrawing(source, new Rect(0, 0, source.Width, source.Height)));
        drawingContext.DrawDrawing(drawing);
    }
}
