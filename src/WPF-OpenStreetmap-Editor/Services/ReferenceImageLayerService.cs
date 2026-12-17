using System.IO;
using System.Windows.Media.Imaging;
using PDFtoImage;
using WPF_OpenStreetmap_Editor.Models;

namespace WPF_OpenStreetmap_Editor.Services;

public static class ReferenceImageLayerService {
    private const int MaximumDecodedImageEdge = 4096;
    private const long MaximumInputFileBytes = 250L * 1024 * 1024;

    public static MapImageLayer Import(string path, IReadOnlyList<GeoPoint> corners) {
        var fullPath = Path.GetFullPath(path);
        if (!File.Exists(fullPath)) throw new FileNotFoundException("参考图文件不存在。", fullPath);
        if (new FileInfo(fullPath).Length > MaximumInputFileBytes) {
            throw new InvalidDataException("参考图文件不能超过 250 MB。");
        }
        if (!ReferenceImageGeometry.IsValidQuadrilateral(corners)) {
            throw new ArgumentException("参考图位置无效。", nameof(corners));
        }

        var extension = Path.GetExtension(fullPath);
        var previewPath = fullPath;
        var createdPreview = extension.Equals(".pdf", StringComparison.OrdinalIgnoreCase);
        if (!createdPreview && !IsSupportedImageExtension(extension)) {
            throw new NotSupportedException("仅支持 PNG、JPEG、BMP、GIF、TIFF 图片和 PDF 文件。");
        }

        try {
            if (createdPreview) {
                Directory.CreateDirectory(AppPaths.ReferenceImagesDirectory);
                previewPath = Path.Combine(AppPaths.ReferenceImagesDirectory, $"{Guid.NewGuid():N}.png");
                using var pdfStream = File.OpenRead(fullPath);
                using var imageStream = File.Create(previewPath);
                var pageSize = Conversion.GetPageSizes(pdfStream, leaveOpen: true, password: null).FirstOrDefault();
                if (pageSize.Width <= 0 || pageSize.Height <= 0) {
                    throw new InvalidDataException("PDF 文件没有可显示的页面。");
                }

                var pageWidth = pageSize.Width * 96.0 / 72.0;
                var pageHeight = pageSize.Height * 96.0 / 72.0;
                var scale = Math.Min(1.0, MaximumDecodedImageEdge / Math.Max(pageWidth, pageHeight));
                var options = new RenderOptions {
                    Dpi = 96,
                    Width = Math.Max(1, (int)Math.Round(pageWidth * scale)),
                    Height = Math.Max(1, (int)Math.Round(pageHeight * scale)),
                    UseTiling = true
                };
                pdfStream.Position = 0;
                Conversion.SavePng(imageStream, pdfStream, page: 0, leaveOpen: true, password: null, options);
            }

            LoadBitmap(previewPath);
            return MapImageLayer.FromReferenceImage(fullPath, previewPath, corners);
        } catch {
            if (createdPreview && File.Exists(previewPath)) File.Delete(previewPath);
            throw;
        }
    }

    public static void DeleteGeneratedPreview(MapImageLayer layer) {
        if (!Path.GetExtension(layer.ReferenceImagePath).Equals(".pdf", StringComparison.OrdinalIgnoreCase) ||
            string.IsNullOrWhiteSpace(layer.ReferencePreviewPath)) {
            return;
        }

        var previewPath = Path.GetFullPath(layer.ReferencePreviewPath);
        var cacheDirectory = Path.GetFullPath(AppPaths.ReferenceImagesDirectory)
            .TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        if (previewPath.StartsWith(cacheDirectory, StringComparison.OrdinalIgnoreCase) && File.Exists(previewPath)) {
            File.Delete(previewPath);
        }
    }

    public static BitmapSource LoadBitmap(string path) {
        if (!File.Exists(path)) throw new FileNotFoundException("Reference image preview file was not found.", path);
        if (new FileInfo(path).Length > MaximumInputFileBytes) {
            throw new InvalidDataException("Reference image/PDF files must be 250 MB or smaller.");
        }

        using var stream = File.OpenRead(path);
        var decoder = BitmapDecoder.Create(stream, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.None);
        var frame = decoder.Frames.FirstOrDefault() ?? throw new InvalidDataException("图片文件没有可显示的图像页。");
        if (frame.PixelWidth <= 0 || frame.PixelHeight <= 0) {
            throw new InvalidDataException("图片尺寸无效。");
        }

        var scale = Math.Min(1.0, MaximumDecodedImageEdge / (double)Math.Max(frame.PixelWidth, frame.PixelHeight));
        stream.Position = 0;
        var bitmap = new BitmapImage();
        bitmap.BeginInit();
        bitmap.CacheOption = BitmapCacheOption.OnLoad;
        bitmap.DecodePixelWidth = Math.Max(1, (int)Math.Round(frame.PixelWidth * scale));
        bitmap.DecodePixelHeight = Math.Max(1, (int)Math.Round(frame.PixelHeight * scale));
        bitmap.StreamSource = stream;
        bitmap.EndInit();
        bitmap.Freeze();
        return bitmap;
    }

    private static bool IsSupportedImageExtension(string extension) {
        return extension.ToLowerInvariant() is ".png" or ".jpg" or ".jpeg" or ".bmp" or ".gif" or ".tif" or ".tiff";
    }
}
