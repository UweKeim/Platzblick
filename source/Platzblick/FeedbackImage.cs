using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Platzblick;

internal static class FeedbackImage
{
    internal static BitmapSource Load(string path)
    {
        using var file = File.OpenRead(path);
        if (file.Length is 0 or > 32 * 1024 * 1024) throw new InvalidDataException();
        var decoder = BitmapDecoder.Create(file, BitmapCreateOptions.IgnoreColorProfile, BitmapCacheOption.OnDemand);
        if (decoder is not (PngBitmapDecoder or JpegBitmapDecoder)) throw new InvalidDataException();
        BitmapSource source = decoder.Frames[0];
        int w = source.PixelWidth, h = source.PixelHeight;
        if (w > 32768 || h > 32768 || (long)w * h > 64_000_000) throw new InvalidDataException();
        double scale = Math.Min(4096d / Math.Max(w, h), Math.Sqrt(8_000_000d / (w * h)));
        if (scale < 1) source = Resize(source, scale);
        w = source.PixelWidth;
        h = source.PixelHeight;
        // A fresh, opaque surface drops metadata, hidden colour channels and source file references.
        var pixels = new byte[w * h * 4];
        new FormatConvertedBitmap(source, PixelFormats.Pbgra32, null, 0).CopyPixels(pixels, w * 4, 0);
        for (int i = 0; i < pixels.Length; i += 4)
        {
            byte white = (byte)(255 - pixels[i + 3]);
            pixels[i] += white;
            pixels[i + 1] += white;
            pixels[i + 2] += white;
            pixels[i + 3] = 255;
        }
        var result = BitmapSource.Create(w, h, 96, 96, PixelFormats.Bgra32, null, pixels, w * 4);
        result.Freeze();
        return result;
    }

    static BitmapSource Resize(BitmapSource source, double scale) => new TransformedBitmap(source, new ScaleTransform(
        Math.Max(1, Math.Floor(source.PixelWidth * scale)) / source.PixelWidth,
        Math.Max(1, Math.Floor(source.PixelHeight * scale)) / source.PixelHeight));

    internal static void Blackout(WriteableBitmap bitmap, Rect area, Size preview)
    {
        area.Intersect(new Rect(preview));
        if (area.IsEmpty || area.Width <= 0 || area.Height <= 0) return;
        double sx = bitmap.PixelWidth / preview.Width, sy = bitmap.PixelHeight / preview.Height;
        int x = (int)Math.Floor(area.Left * sx), y = (int)Math.Floor(area.Top * sy);
        int right = Math.Min(bitmap.PixelWidth, (int)Math.Ceiling(area.Right * sx));
        int bottom = Math.Min(bitmap.PixelHeight, (int)Math.Ceiling(area.Bottom * sy));
        var rect = new Int32Rect(x, y, right - x, bottom - y);
        int[] pixels = new int[rect.Width * rect.Height];
        Array.Fill(pixels, unchecked((int)0xff000000));
        bitmap.WritePixels(rect, pixels, rect.Width * 4, 0);
    }

    internal static byte[] Encode(BitmapSource image)
    {
        while (true)
        {
            using var stream = new MemoryStream();
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(image));
            encoder.Save(stream);
            if (stream.Length <= 2 * 1024 * 1024) return stream.ToArray();
            image = Resize(image, .75);
        }
    }
}
