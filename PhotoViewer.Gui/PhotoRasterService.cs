using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using Avalonia;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using SkiaSharp;

namespace PhotoViewer.Gui;

// слой реальной растровой отрисовки поверх модели Photo/PhotoEditor из ЛР3
public static class PhotoRasterService
{
    private static readonly Dictionary<string, (DateTime WriteTime, SKBitmap Bitmap)> SourceCache = new();
    private static readonly SKTypeface LabelTypeface = SKFontManager.Default.MatchCharacter('А') ?? SKTypeface.Default;

    private static readonly Regex CropRegex = new(@"^Обрезка: область \((-?\d+), (-?\d+), (\d+)x(\d+)\)$");
    private static readonly Regex PixelRegex = new(@"^Изменён пиксель \((-?\d+), (-?\d+)\) -> RGB\((\d+), (\d+), (\d+)\)$");
    private static readonly Regex BrightnessRegex = new(@"^Фильтр: (?:Осветление|Затемнение) \(([+-]?\d+)\)$");
    private static readonly Regex ColorShiftRegex = new(@"^Фильтр изменения цветов \(dR=(-?\d+), dG=(-?\d+), dB=(-?\d+)\)$");

    // открывает существующий файл изображения и создаёт Photo с его реальными размерами
    public static Photo OpenRealPhoto(string filePath)
    {
        Photo.ValidateFilePath(filePath);
        if (!File.Exists(filePath))
            throw new FileNotFoundException($"Файл '{filePath}' не найден.");

        var info = SKBitmap.DecodeBounds(filePath);
        if (info.Width <= 0 || info.Height <= 0)
            throw new InvalidOperationException("Не удалось прочитать изображение.");

        return new Photo(filePath, info.Width, info.Height);
    }

    // строит актуальный SKBitmap с учётом исходника с диска, коллажей, истории правок и надписей
    public static SKBitmap RenderBitmap(Photo photo, IReadOnlyList<Photo>? openPhotos = null)
    {
        ArgumentNullException.ThrowIfNull(photo);
        return RenderBitmapInternal(photo, openPhotos, new HashSet<Photo>());
    }

    // преобразует готовый SKBitmap в WriteableBitmap для отображения в Avalonia Image
    public static WriteableBitmap ToAvaloniaBitmap(SKBitmap source)
    {
        var bitmap = new WriteableBitmap(
            new PixelSize(source.Width, source.Height),
            new Vector(96, 96),
            PixelFormat.Bgra8888,
            AlphaFormat.Opaque);

        byte[] bytes = source.Bytes;
        int rowBytes = source.Width * 4;
        using var fb = bitmap.Lock();
        for (int y = 0; y < source.Height; y++)
            Marshal.Copy(bytes, y * rowBytes, fb.Address + y * fb.RowBytes, rowBytes);

        return bitmap;
    }

    // читает цвет одного пикселя из отрендеренного SKBitmap
    public static Pixel ReadPixel(SKBitmap bitmap, int x, int y)
    {
        var color = bitmap.GetPixel(x, y);
        return new Pixel(color.Red, color.Green, color.Blue);
    }

    // сохраняет отрендеренное изображение на диск в формате PNG, WebP или JPEG
    public static void SaveToImageFile(Photo photo, string outputPath, IReadOnlyList<Photo>? openPhotos = null)
    {
        Photo.ValidateFilePath(outputPath);
        using var bitmap = RenderBitmap(photo, openPhotos);
        using var image = SKImage.FromBitmap(bitmap);

        string ext = Path.GetExtension(outputPath).ToLowerInvariant();
        SKEncodedImageFormat format = ext switch
        {
            ".png" => SKEncodedImageFormat.Png,
            ".webp" => SKEncodedImageFormat.Webp,
            _ => SKEncodedImageFormat.Jpeg
        };

        using var data = image.Encode(format, 95)
            ?? throw new InvalidOperationException("Не удалось закодировать изображение.");
        using var stream = File.Open(outputPath, FileMode.Create, FileAccess.Write);
        data.SaveTo(stream);
    }

    private static SKBitmap RenderBitmapInternal(Photo photo, IReadOnlyList<Photo>? openPhotos, HashSet<Photo> visited)
    {
        visited.Add(photo);

        Photo initial = photo.History.Count > 0 ? photo.History[0] : photo;
        SKBitmap bitmap = BuildBaseBitmap(photo, initial, openPhotos, visited);

        foreach (string change in photo.Changes)
            bitmap = ApplyChange(bitmap, change);

        if (photo.Labels.Count > 0)
            DrawLabels(bitmap, photo.Labels);

        visited.Remove(photo);
        return bitmap;
    }

    private static SKBitmap BuildBaseBitmap(
        Photo photo,
        Photo initial,
        IReadOnlyList<Photo>? openPhotos,
        HashSet<Photo> visited)
    {
        if (photo.CollageItems.Count > 0)
        {
            var canvasBmp = new SKBitmap(initial.Width, initial.Height, SKColorType.Bgra8888, SKAlphaType.Opaque);
            using var canvas = new SKCanvas(canvasBmp);
            canvas.Clear(new SKColor(initial.BaseColor.R, initial.BaseColor.G, initial.BaseColor.B));

            foreach (var item in photo.CollageItems)
            {
                using var part = ResolveCollageItem(photo, item, openPhotos, visited);
                canvas.DrawBitmap(part, item.X, item.Y);
            }

            return canvasBmp;
        }

        if (File.Exists(photo.FilePath))
            return LoadOrScaleSource(photo.FilePath, initial.Width, initial.Height);

        var blank = new SKBitmap(initial.Width, initial.Height, SKColorType.Bgra8888, SKAlphaType.Opaque);
        blank.Erase(new SKColor(initial.BaseColor.R, initial.BaseColor.G, initial.BaseColor.B));
        return blank;
    }

    private static SKBitmap ResolveCollageItem(
        Photo owner,
        CollageItem item,
        IReadOnlyList<Photo>? openPhotos,
        HashSet<Photo> visited)
    {
        if (openPhotos != null)
        {
            foreach (var candidate in openPhotos)
            {
                if (!ReferenceEquals(candidate, owner)
                    && !visited.Contains(candidate)
                    && candidate.FilePath == item.PhotoPath
                    && candidate.Width == item.Width
                    && candidate.Height == item.Height)
                {
                    return RenderBitmapInternal(candidate, openPhotos, visited);
                }
            }
        }

        if (File.Exists(item.PhotoPath))
            return LoadOrScaleSource(item.PhotoPath, item.Width, item.Height);

        var fallback = new SKBitmap(Math.Max(1, item.Width), Math.Max(1, item.Height), SKColorType.Bgra8888, SKAlphaType.Opaque);
        fallback.Erase(SKColors.Black);
        return fallback;
    }

    private static SKBitmap LoadOrScaleSource(string filePath, int targetWidth, int targetHeight)
    {
        var cached = LoadSourceCached(filePath);
        if (cached.Width == targetWidth && cached.Height == targetHeight)
            return cached.Copy(SKColorType.Bgra8888);

        var info = new SKImageInfo(targetWidth, targetHeight, SKColorType.Bgra8888, SKAlphaType.Opaque);
        return cached.Resize(info, SKFilterQuality.Medium)
            ?? throw new InvalidOperationException("Не удалось масштабировать изображение.");
    }

    private static SKBitmap LoadSourceCached(string filePath)
    {
        DateTime writeTime = File.GetLastWriteTimeUtc(filePath);
        if (SourceCache.TryGetValue(filePath, out var entry) && entry.WriteTime == writeTime)
            return entry.Bitmap;

        using var decoded = SKBitmap.Decode(filePath)
            ?? throw new InvalidOperationException($"Не удалось декодировать файл '{filePath}'.");

        var converted = new SKBitmap(decoded.Width, decoded.Height, SKColorType.Bgra8888, SKAlphaType.Opaque);
        using (var canvas = new SKCanvas(converted))
        {
            canvas.Clear(SKColors.Black);
            canvas.DrawBitmap(decoded, 0, 0);
        }

        entry.Bitmap?.Dispose();
        SourceCache[filePath] = (writeTime, converted);
        return converted;
    }

    private static SKBitmap ApplyChange(SKBitmap bitmap, string change)
    {
        if (change == "Поворот на 90° вправо")
            return RotateBitmap(bitmap, clockwise: true);

        if (change == "Поворот на 90° влево")
            return RotateBitmap(bitmap, clockwise: false);

        if (change == "Фильтр: Инверсия цветов")
        {
            MapRgb(bitmap, (r, g, b) => ((byte)(255 - r), (byte)(255 - g), (byte)(255 - b)));
            return bitmap;
        }

        if (change == "Фильтр: Оттенки серого")
        {
            MapRgb(bitmap, (r, g, b) =>
            {
                byte gray = (byte)Math.Clamp((r * 30 + g * 59 + b * 11) / 100, 0, 255);
                return (gray, gray, gray);
            });
            return bitmap;
        }

        var crop = CropRegex.Match(change);
        if (crop.Success)
        {
            return CropBitmap(
                bitmap,
                int.Parse(crop.Groups[1].Value),
                int.Parse(crop.Groups[2].Value),
                int.Parse(crop.Groups[3].Value),
                int.Parse(crop.Groups[4].Value));
        }

        var pixel = PixelRegex.Match(change);
        if (pixel.Success)
        {
            int x = int.Parse(pixel.Groups[1].Value);
            int y = int.Parse(pixel.Groups[2].Value);
            if (x >= 0 && x < bitmap.Width && y >= 0 && y < bitmap.Height)
            {
                byte r = (byte)Math.Clamp(int.Parse(pixel.Groups[3].Value), 0, 255);
                byte g = (byte)Math.Clamp(int.Parse(pixel.Groups[4].Value), 0, 255);
                byte b = (byte)Math.Clamp(int.Parse(pixel.Groups[5].Value), 0, 255);
                bitmap.SetPixel(x, y, new SKColor(r, g, b));
            }
            return bitmap;
        }

        var bright = BrightnessRegex.Match(change);
        if (bright.Success)
        {
            int d = int.Parse(bright.Groups[1].Value);
            ShiftRgb(bitmap, d, d, d);
            return bitmap;
        }

        var shift = ColorShiftRegex.Match(change);
        if (shift.Success)
        {
            ShiftRgb(
                bitmap,
                int.Parse(shift.Groups[1].Value),
                int.Parse(shift.Groups[2].Value),
                int.Parse(shift.Groups[3].Value));
            return bitmap;
        }

        return bitmap;
    }

    private static SKBitmap CropBitmap(SKBitmap source, int x, int y, int width, int height)
    {
        var rect = SKRectI.Create(x, y, width, height);
        using var sub = new SKBitmap();
        SKBitmap copy = source.ExtractSubset(sub, rect)
            ? sub.Copy(SKColorType.Bgra8888)
            : CreateBlackBitmap(width, height);

        source.Dispose();
        return copy;
    }

    private static SKBitmap CreateBlackBitmap(int width, int height)
    {
        var bmp = new SKBitmap(width, height, SKColorType.Bgra8888, SKAlphaType.Opaque);
        bmp.Erase(SKColors.Black);
        return bmp;
    }

    private static SKBitmap RotateBitmap(SKBitmap source, bool clockwise)
    {
        int oldW = source.Width;
        int oldH = source.Height;
        int newW = oldH;
        int newH = oldW;
        var rotated = new SKBitmap(newW, newH, SKColorType.Bgra8888, SKAlphaType.Opaque);
        byte[] src = source.Bytes;
        byte[] dst = new byte[src.Length];

        for (int y = 0; y < oldH; y++)
        {
            for (int x = 0; x < oldW; x++)
            {
                int nx = clockwise ? oldH - 1 - y : y;
                int ny = clockwise ? x : oldW - 1 - x;
                int s = (y * oldW + x) * 4;
                int d = (ny * newW + nx) * 4;
                dst[d] = src[s];
                dst[d + 1] = src[s + 1];
                dst[d + 2] = src[s + 2];
                dst[d + 3] = src[s + 3];
            }
        }

        Marshal.Copy(dst, 0, rotated.GetPixels(), dst.Length);
        source.Dispose();
        return rotated;
    }

    private static void ShiftRgb(SKBitmap bitmap, int dr, int dg, int db) =>
        MapRgb(bitmap, (r, g, b) => (
            (byte)Math.Clamp(r + dr, 0, 255),
            (byte)Math.Clamp(g + dg, 0, 255),
            (byte)Math.Clamp(b + db, 0, 255)));

    private static void MapRgb(SKBitmap bitmap, Func<byte, byte, byte, (byte R, byte G, byte B)> map)
    {
        byte[] data = bitmap.Bytes;
        for (int i = 0; i < data.Length; i += 4)
        {
            var (r, g, b) = map(data[i + 2], data[i + 1], data[i]);
            data[i] = b;
            data[i + 1] = g;
            data[i + 2] = r;
            data[i + 3] = 255;
        }

        Marshal.Copy(data, 0, bitmap.GetPixels(), data.Length);
    }

    private static void DrawLabels(SKBitmap bitmap, IReadOnlyList<TextLabel> labels)
    {
        using var canvas = new SKCanvas(bitmap);
        float textSize = Math.Clamp(Math.Min(bitmap.Width, bitmap.Height) / 20f, 14f, 48f);
        using var paint = new SKPaint
        {
            Typeface = LabelTypeface,
            TextSize = textSize,
            IsAntialias = true
        };

        foreach (var label in labels)
        {
            paint.Color = new SKColor(label.Color.R, label.Color.G, label.Color.B);
            canvas.DrawText(label.Text, label.X, label.Y + textSize, paint);
        }
    }
}
