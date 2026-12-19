using System.Windows;
using WPF_OpenStreetmap_Editor.Models;
using WPF_OpenStreetmap_Editor.Services;

namespace WPF_OpenStreetmap_Editor.Tests.Services;

public class ReferenceImageGeometryTests {
    [Fact]
    public void IsValidQuadrilateral_AcceptsRectangleAndRejectsCrossedCorners() {
        var rectangle = Rectangle();
        var crossed = new[] { rectangle[0], rectangle[2], rectangle[1], rectangle[3] };
        GeoPoint[] concave = [new(-1, 1), new(1, 1), new(0.2, 0.8), new(-1, -1)];

        Assert.True(ReferenceImageGeometry.IsValidQuadrilateral(rectangle));
        Assert.False(ReferenceImageGeometry.IsValidQuadrilateral(crossed));
        Assert.False(ReferenceImageGeometry.IsValidQuadrilateral(concave));
    }

    [Fact]
    public void IsValidQuadrilateral_RejectsInvalidCoordinatesAndDegenerateShapes() {
        var invalidCoordinate = Rectangle();
        invalidCoordinate[2] = new GeoPoint(181, 0);
        GeoPoint[] degenerate = [
            new GeoPoint(0, 0),
            new GeoPoint(0.001, 0),
            new GeoPoint(0.002, 0),
            new GeoPoint(0.003, 0)
        ];

        Assert.False(ReferenceImageGeometry.IsValidQuadrilateral(invalidCoordinate));
        Assert.False(ReferenceImageGeometry.IsValidQuadrilateral(degenerate));
    }

    [Fact]
    public void CreateDefaultCorners_PreservesAspectRatio() {
        const int zoom = 12;
        var viewport = new Size(1000, 800);
        var corners = ReferenceImageGeometry.CreateDefaultCorners(
            0,
            0,
            zoom,
            viewport,
            MapDisplayTransform.Identity,
            aspectRatio: 2.0);
        var center = GeoConverter.LatLonToPixelXY(0, 0, zoom);
        var screenCorners = ReferenceImageGeometry.ToScreenPoints(
            corners,
            MapDisplayTransform.Identity,
            zoom,
            center.PixelX,
            center.PixelY,
            viewport.Width,
            viewport.Height);
        var width = (screenCorners[1] - screenCorners[0]).Length;
        var height = (screenCorners[2] - screenCorners[1]).Length;

        Assert.Equal(4, screenCorners.Length);
        Assert.InRange(Math.Abs(width / height - 2.0), 0, 1e-6);
    }

    [Fact]
    public void CreateTriangleTransform_MapsEachSourceVertexToItsTarget() {
        var sourceOrigin = new Point(0, 0);
        var sourceX = new Point(100, 0);
        var sourceY = new Point(0, 100);
        var targetOrigin = new Point(20, 30);
        var targetX = new Point(180, 50);
        var targetY = new Point(40, 190);
        var transform = ReferenceImageGeometry.CreateTriangleTransform(
            sourceOrigin,
            sourceX,
            sourceY,
            targetOrigin,
            targetX,
            targetY);

        AssertPointNear(targetOrigin, transform.Transform(sourceOrigin));
        AssertPointNear(targetX, transform.Transform(sourceX));
        AssertPointNear(targetY, transform.Transform(sourceY));
    }

    [Fact]
    public void ScaleFromOppositeCorner_PreservesShapeAndAnchorsOppositeCorner() {
        Point[] original = [new(0, 0), new(200, 0), new(200, 100), new(0, 100)];

        var scaled = ReferenceImageGeometry.ScaleFromOppositeCorner(original, 2, new Point(400, 200));

        Assert.Equal(4, scaled.Length);
        AssertPointNear(new Point(0, 0), scaled[0]);
        AssertPointNear(new Point(400, 0), scaled[1]);
        AssertPointNear(new Point(400, 200), scaled[2]);
        AssertPointNear(new Point(0, 200), scaled[3]);
    }

    [Fact]
    public void ScaleFromOppositeCorner_PreservesAnglesOfRotatedRectangle() {
        Point[] original = [new(100, 100), new(200, 160), new(140, 260), new(40, 200)];

        var scaled = ReferenceImageGeometry.ScaleFromOppositeCorner(original, 2, new Point(160, 340));

        Assert.Equal(4, scaled.Length);
        AssertPointNear(new Point(100, 100), scaled[0]);
        AssertPointNear(new Point(250, 190), scaled[1]);
        AssertPointNear(new Point(160, 340), scaled[2]);
        AssertPointNear(new Point(10, 250), scaled[3]);
        Assert.Equal(0, (scaled[1] - scaled[0]).X * (scaled[2] - scaled[1]).X +
            (scaled[1] - scaled[0]).Y * (scaled[2] - scaled[1]).Y, 1e-8);
    }

    [Fact]
    public void ScaleFromOppositeCorner_DoesNotFlipWhenPointerCrossesAnchor() {
        Point[] original = [new(0, 0), new(100, 0), new(100, 50), new(0, 50)];

        var scaled = ReferenceImageGeometry.ScaleFromOppositeCorner(original, 2, new Point(-50, -25));

        Assert.Equal(4, scaled.Length);
        AssertPointNear(new Point(0, 0), scaled[0]);
        Assert.InRange(scaled[2].X, 0.001, 100);
        Assert.InRange(scaled[2].Y, 0.001, 50);
    }

    [Fact]
    public void HitTesting_FindsCornerAndInteriorSeparately() {
        Point[] corners = [
            new(10, 10),
            new(110, 10),
            new(110, 90),
            new(10, 90)
        ];

        Assert.Equal(2, ReferenceImageGeometry.FindCornerIndex(corners, new Point(114, 94), 8));
        Assert.True(ReferenceImageGeometry.ContainsPoint(corners, new Point(60, 50)));
        Assert.False(ReferenceImageGeometry.ContainsPoint(corners, new Point(150, 50)));
    }

    private static void AssertPointNear(Point expected, Point actual) {
        Assert.InRange(Math.Abs(actual.X - expected.X), 0, 1e-8);
        Assert.InRange(Math.Abs(actual.Y - expected.Y), 0, 1e-8);
    }

    private static GeoPoint[] Rectangle() => [
        new(-1, 1),
        new(1, 1),
        new(1, -1),
        new(-1, -1)
    ];
}
