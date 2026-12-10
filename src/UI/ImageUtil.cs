using System;
using System.Collections.Generic;
using System.IO;
using Godot;

namespace WoodFinish.UI;

/// <summary>
/// Loading, orienting, shrinking and thumbnailing photos.
/// Everything except <see cref="Thumbnail"/> is safe to call from a worker thread.
/// </summary>
public static class ImageUtil
{
    /// <summary>Filters for a Godot FileDialog that picks photos.</summary>
    public static readonly string[] PhotoFilters = { "*.jpg, *.jpeg, *.png, *.webp ; Photos" };

    private const int ExifScanBytes = 256 * 1024;
    private const int ThumbnailCacheLimit = 300;

    private static readonly Dictionary<string, ImageTexture> ThumbnailCache = new();

    /// <summary>True for .jpg, .jpeg, .png and .webp files.</summary>
    public static bool IsSupported(string path)
    {
        string ext = Path.GetExtension(path ?? "").ToLowerInvariant();
        return ext == ".jpg" || ext == ".jpeg" || ext == ".png" || ext == ".webp";
    }

    /// <summary>
    /// EXIF orientation (1..8) of a JPEG file; 1 when there is none or the file is not a JPEG.
    /// Phone photos are stored sideways with this tag saying how to turn them.
    /// </summary>
    public static int ReadExifOrientation(string path)
    {
        try
        {
            byte[] buf = new byte[ExifScanBytes];
            int n = 0;
            using (var stream = new FileStream(path, FileMode.Open, System.IO.FileAccess.Read, FileShare.ReadWrite))
            {
                while (n < buf.Length)
                {
                    int got = stream.Read(buf, n, buf.Length - n);
                    if (got <= 0) break;
                    n += got;
                }
            }
            return FindOrientation(buf, n);
        }
        catch (Exception)
        {
            return 1;
        }
    }

    private static int FindOrientation(byte[] b, int n)
    {
        if (n < 4 || b[0] != 0xFF || b[1] != 0xD8) return 1;
        int pos = 2;
        while (pos + 4 <= n)
        {
            if (b[pos] != 0xFF) return 1;
            // Skip fill bytes.
            while (pos + 1 < n && b[pos + 1] == 0xFF) pos++;
            if (pos + 4 > n) return 1;
            int marker = b[pos + 1];
            if (marker == 0xDA || marker == 0xD9) return 1;
            if (marker == 0x01 || (marker >= 0xD0 && marker <= 0xD7))
            {
                pos += 2;
                continue;
            }
            int length = (b[pos + 2] << 8) | b[pos + 3];
            if (length < 2) return 1;
            if (marker == 0xE1 && length >= 8 && pos + 10 <= n
                && b[pos + 4] == (byte)'E' && b[pos + 5] == (byte)'x' && b[pos + 6] == (byte)'i'
                && b[pos + 7] == (byte)'f' && b[pos + 8] == 0 && b[pos + 9] == 0)
            {
                int end = Math.Min(n, pos + 2 + length);
                return ReadTiffOrientation(b, pos + 10, end);
            }
            pos += 2 + length;
        }
        return 1;
    }

    private static int ReadTiffOrientation(byte[] b, int tiff, int end)
    {
        if (tiff + 8 > end) return 1;
        bool little;
        if (b[tiff] == (byte)'I' && b[tiff + 1] == (byte)'I') little = true;
        else if (b[tiff] == (byte)'M' && b[tiff + 1] == (byte)'M') little = false;
        else return 1;

        if (Read16(b, tiff + 2, little) != 42) return 1;
        long ifd = tiff + (long)Read32(b, tiff + 4, little);
        if (ifd < tiff || ifd + 2 > end) return 1;

        int count = Read16(b, (int)ifd, little);
        for (int i = 0; i < count; i++)
        {
            long entry = ifd + 2 + 12L * i;
            if (entry + 12 > end) break;
            if (Read16(b, (int)entry, little) != 0x0112) continue;
            if (Read16(b, (int)entry + 2, little) != 3) return 1; // must be a SHORT
            int value = Read16(b, (int)entry + 8, little);
            return value >= 1 && value <= 8 ? value : 1;
        }
        return 1;
    }

    private static int Read16(byte[] b, int pos, bool little)
    {
        return little ? b[pos] | (b[pos + 1] << 8) : (b[pos] << 8) | b[pos + 1];
    }

    private static uint Read32(byte[] b, int pos, bool little)
    {
        return little
            ? (uint)(b[pos] | (b[pos + 1] << 8) | (b[pos + 2] << 16) | (b[pos + 3] << 24))
            : (uint)((b[pos] << 24) | (b[pos + 1] << 16) | (b[pos + 2] << 8) | b[pos + 3]);
    }

    /// <summary>
    /// Loads an image from disk and turns it upright according to its EXIF orientation
    /// (Godot ignores that tag). Returns null when the file cannot be read.
    /// </summary>
    public static Image? LoadOriented(string path)
    {
        Image? img = Image.LoadFromFile(path);
        if (img == null) return null;

        int orientation = ReadExifOrientation(path);
        if (orientation == 1) return img;

        if (img.IsCompressed()) img.Decompress();
        switch (orientation)
        {
            case 2:
                img.FlipX();
                break;
            case 3:
                img.Rotate180();
                break;
            case 4:
                img.FlipY();
                break;
            case 5:
                img.Rotate90(ClockDirection.Clockwise);
                img.FlipX();
                break;
            case 6:
                img.Rotate90(ClockDirection.Clockwise);
                break;
            case 7:
                img.Rotate90(ClockDirection.Clockwise);
                img.FlipY();
                break;
            case 8:
                img.Rotate90(ClockDirection.Counterclockwise);
                break;
        }
        return img;
    }

    /// <summary>Shrinks the image in place so its longest side is at most <paramref name="maxSize"/> pixels. Never enlarges. Returns the same image.</summary>
    public static Image FitWithin(Image image, int maxSize)
    {
        int w = image.GetWidth();
        int h = image.GetHeight();
        int longest = Math.Max(w, h);
        if (maxSize <= 0 || longest <= maxSize) return image;

        double scale = (double)maxSize / longest;
        int nw = Math.Max(1, (int)Math.Round(w * scale));
        int nh = Math.Max(1, (int)Math.Round(h * scale));
        if (image.IsCompressed()) image.Decompress();
        image.Resize(nw, nh, Image.Interpolation.Lanczos);
        return image;
    }

    /// <summary>
    /// Loads, orients, shrinks and writes the image. The target extension decides the format:
    /// .png is written as PNG, everything else as JPEG with <paramref name="quality"/> 1..100.
    /// Creates the target folder. Returns false when the source cannot be read.
    /// </summary>
    public static bool SaveResized(string sourcePath, string targetPath, int maxSize, int quality)
    {
        Image? img = LoadOriented(sourcePath);
        if (img == null) return false;
        FitWithin(img, maxSize);

        string? dir = Path.GetDirectoryName(Path.GetFullPath(targetPath));
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);

        Godot.Error result;
        if (Path.GetExtension(targetPath).ToLowerInvariant() == ".png")
        {
            result = img.SavePng(targetPath);
        }
        else
        {
            ToRgb8(img);
            result = img.SaveJpg(targetPath, QualityFraction(quality));
        }
        if (result != Godot.Error.Ok)
            throw new IOException($"The image could not be written to \"{targetPath}\" ({result}). Check that the folder is writable.");
        return true;
    }

    /// <summary>Oriented, shrunk JPEG bytes of a photo (for sending to Claude). Null when the file cannot be read.</summary>
    public static byte[]? ToJpegBytes(string path, int maxSize, int quality)
    {
        Image? img = LoadOriented(path);
        if (img == null) return null;
        FitWithin(img, maxSize);
        ToRgb8(img);
        return img.SaveJpgToBuffer(QualityFraction(quality));
    }

    /// <summary>JPEG has no alpha channel: flatten anything that is not plain RGB.</summary>
    private static void ToRgb8(Image img)
    {
        if (img.IsCompressed()) img.Decompress();
        if (img.GetFormat() != Image.Format.Rgb8) img.Convert(Image.Format.Rgb8);
    }

    private static float QualityFraction(int quality)
    {
        return Math.Clamp(quality, 1, 100) / 100f;
    }

    /// <summary>
    /// Square-bounded thumbnail texture of an image file, cached by path, size and file time.
    /// Null when the file cannot be read. Main thread only.
    /// </summary>
    public static Texture2D? Thumbnail(string path, int size)
    {
        if (string.IsNullOrEmpty(path) || !File.Exists(path)) return null;

        string key = $"{path}|{size}|{File.GetLastWriteTimeUtc(path).Ticks}";
        if (ThumbnailCache.TryGetValue(key, out ImageTexture? cached)) return cached;

        Image? img = LoadOriented(path);
        if (img == null) return null;
        FitWithin(img, size);
        ImageTexture texture = ImageTexture.CreateFromImage(img);

        if (ThumbnailCache.Count >= ThumbnailCacheLimit) ThumbnailCache.Clear();
        ThumbnailCache[key] = texture;
        return texture;
    }
}
