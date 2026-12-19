using System.Windows;
using System.Windows.Media;
using WPF_OpenStreetmap_Editor.Models;

namespace WPF_OpenStreetmap_Editor.Services;

public static class ReferenceImageGeometry {
    public static bool IsValidQuadrilateral(IReadOnlyList<GeoPoint> corners) {
        if (corners.Count != 4 || corners.Any(static point => !point.IsValid)) return false;

        var points = corners
            .Select(static point => GeoConverter.LatLonToPixelXY(point.Latitude, point.Longitude, 20))
            .Select(static pixel => new Point(pixel.PixelX, pixel.PixelY))
            .ToArray();
        var area = 0.0;
        var orientation = 0;
        for (var index = 0; index < points.Length; index++) {
            var next = points[(index + 1) % points.Length];
            var afterNext = points[(index + 2) % points.Length];
            area += points[index].X * next.Y - next.X * points[index].Y;
            var cross = Cross(next - points[index], afterNext - next);
            if (Math.Abs(cross) <= 1e-6) return false;
            var currentOrientation = Math.Sign(cross);
            if (orientation != 0 && currentOrientation != orientation) return false;
            orientation = currentOrientation;
        }

        return Math.Abs(area) > 1e-6 &&
            !SegmentsIntersect(points[0], points[1], points[2], points[3]) &&
            !SegmentsIntersect(points[1], points[2], points[3], points[0]);
    }

    public static IReadOnlyList<GeoPoint> CreateDefaultCorners(
        double centerLatitude,
        double centerLongitude,
        int zoom,
        Size viewport,
        MapDisplayTransform displayTransform,
        double aspectRatio = 1.0) {
        if (!double.IsFinite(aspectRatio) || aspectRatio <= 0) aspectRatio = 1.0;
        var maximumWidth = viewport.Width * 0.6;
        var maximumHeight = viewport.Height * 0.6;
        var imageWidth = maximumWidth;
        var imageHeight = imageWidth / aspectRatio;
        if (imageHeight > maximumHeight) {
            imageHeight = maximumHeight;
            imageWidth = imageHeight * aspectRatio;
        }
        var left = (viewport.Width - imageWidth) / 2.0;
        var top = (viewport.Height - imageHeight) / 2.0;
        Point[] positions = [
            new(left, top),
            new(left + imageWidth, top),
            new(left + imageWidth, top + imageHeight),
            new(left, top + imageHeight)
        ];
        var corners = positions.Select(position => VectorMapInteraction.ScreenToGeo(
            position,
            centerLatitude,
            centerLongitude,
            zoom,
            viewport,
            panOffsetX: 0,
            panOffsetY: 0,
            displayTransform: displayTransform)).ToList();
        return IsValidQuadrilateral(corners) ? corners : [];
    }

    public static Point[] ToScreenPoints(
        IReadOnlyList<GeoPoint> corners,
        MapDisplayTransform displayTransform,
        int zoom,
        double centerPixelX,
        double centerPixelY,
        double viewportWidth,
        double viewportHeight) {
        if (corners.Count != 4) return [];

        return corners.Select(corner => {
            var displayPoint = displayTransform.DocumentToDisplay(corner);
            var pixel = GeoConverter.LatLonToPixelXY(displayPoint.Latitude, displayPoint.Longitude, zoom);
            return new Point(
                viewportWidth / 2.0 + pixel.PixelX - centerPixelX,
                viewportHeight / 2.0 + pixel.PixelY - centerPixelY);
        }).ToArray();
    }

    public static Matrix CreateTriangleTransform(
        Point sourceOrigin,
        Point sourceX,
        Point sourceY,
        Point targetOrigin,
        Point targetX,
        Point targetY) {
        var sourceVectorX = sourceX - sourceOrigin;
        var sourceVectorY = sourceY - sourceOrigin;
        var determinant = sourceVectorX.X * sourceVectorY.Y - sourceVectorY.X * sourceVectorX.Y;
        if (determinant == 0) throw new ArgumentException("Source triangle must have nonzero area.");

        var targetVectorX = targetX - targetOrigin;
        var targetVectorY = targetY - targetOrigin;
        var m11 = (targetVectorX.X * sourceVectorY.Y - targetVectorY.X * sourceVectorX.Y) / determinant;
        var m21 = (sourceVectorX.X * targetVectorY.X - sourceVectorY.X * targetVectorX.X) / determinant;
        var m12 = (targetVectorX.Y * sourceVectorY.Y - targetVectorY.Y * sourceVectorX.Y) / determinant;
        var m22 = (sourceVectorX.X * targetVectorY.Y - sourceVectorY.X * targetVectorX.Y) / determinant;
        var offsetX = targetOrigin.X - sourceOrigin.X * m11 - sourceOrigin.Y * m21;
        var offsetY = targetOrigin.Y - sourceOrigin.X * m12 - sourceOrigin.Y * m22;
        return new Matrix(m11, m12, m21, m22, offsetX, offsetY);
    }

    public static Point[] ScaleFromOppositeCorner(
        IReadOnlyList<Point> corners,
        int cornerIndex,
        Point pointer,
        double minimumScale = 0.01) {
        if (corners.Count != 4 || cornerIndex < 0 || cornerIndex >= corners.Count) return [];

        var anchor = corners[(cornerIndex + 2) % corners.Count];
        var cornerVector = corners[cornerIndex] - anchor;
        var lengthSquared = cornerVector.LengthSquared;
        if (lengthSquared <= 1e-12) return [];

        var pointerVector = pointer - anchor;
        var scale = (pointerVector.X * cornerVector.X + pointerVector.Y * cornerVector.Y) / lengthSquared;
        scale = Math.Max(scale, minimumScale);
        return corners.Select(corner => anchor + (corner - anchor) * scale).ToArray();
    }

    public static int FindCornerIndex(IReadOnlyList<Point> corners, Point point, double hitRadius) {
        var hitRadiusSquared = hitRadius * hitRadius;
        for (var index = 0; index < corners.Count; index++) {
            var dx = corners[index].X - point.X;
            var dy = corners[index].Y - point.Y;
            if (dx * dx + dy * dy <= hitRadiusSquared) return index;
        }

        return -1;
    }

    public static bool ContainsPoint(IReadOnlyList<Point> polygon, Point point) {
        if (polygon.Count < 3) return false;

        var inside = false;
        for (var index = 0; index < polygon.Count; index++) {
            var current = polygon[index];
            var next = polygon[(index + 1) % polygon.Count];
            if ((current.Y > point.Y) != (next.Y > point.Y) &&
                point.X < (next.X - current.X) * (point.Y - current.Y) / (next.Y - current.Y) + current.X) {
                inside = !inside;
            }
        }

        return inside;
    }

    private static bool SegmentsIntersect(Point a, Point b, Point c, Point d) {
        var abC = Cross(b - a, c - a);
        var abD = Cross(b - a, d - a);
        var cdA = Cross(d - c, a - c);
        var cdB = Cross(d - c, b - c);
        return abC * abD < 0 && cdA * cdB < 0;
    }

    private static double Cross(Vector left, Vector right) {
        return left.X * right.Y - left.Y * right.X;
    }
}
