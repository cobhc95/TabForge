using System;
using System.Runtime.InteropServices;
using Avalonia.Media.Imaging;
using Avalonia.Platform;

namespace TabForge.Avalonia.Platform;

// Owns: the subtle, theme-independent finish on the wood textures, applied once when decoded.
// Does not own: lighting, other fretboard materials, or the original image files (which stay untouched).
// Tests: FretboardWoodFinishTests.
internal static class FretboardWoodFinish
{
    internal static Bitmap Apply(Bitmap source)
    {
        var result = new WriteableBitmap(source.PixelSize, source.Dpi, PixelFormat.Bgra8888, AlphaFormat.Unpremul);
        try
        {
            using var locked = result.Lock();
            source.CopyPixels(locked, AlphaFormat.Unpremul);
            var width = source.PixelSize.Width * 4;
            var height = source.PixelSize.Height;
            if (width == 0 || height == 0) return result;
            // One row at a time through a small buffer: the whole image as one array would be a 3-4 MB large-object allocation.
            var row = new byte[width];
            var mean = new double[3];
            for (var y = 0; y < height; y++)
            {
                Marshal.Copy(locked.Address + y * locked.RowBytes, row, 0, width);
                Sum(row, mean);
            }
            for (var c = 0; c < 3; c++) mean[c] /= width / 4 * height;
            for (var y = 0; y < height; y++)
            {
                Marshal.Copy(locked.Address + y * locked.RowBytes, row, 0, width);
                Shade(row, mean);
                Marshal.Copy(row, 0, locked.Address + y * locked.RowBytes, width);
            }
            return result;
        }
        catch
        {
            result.Dispose();
            throw;
        }
    }

    /// <summary>Opaque wood BGRA pixels: 4% less grain contrast about each texture's own mean, then 6% darker.</summary>
    internal static void Calm(byte[] pixels)
    {
        if (pixels.Length == 0) return;
        // Separate channel means retain the individual wood's colour. No neighbouring samples or blur:
        // grain edges, knots and pores remain in exactly the same places at the original resolution.
        var mean = new double[3];
        Sum(pixels, mean);
        for (var c = 0; c < 3; c++) mean[c] /= pixels.Length / 4;
        Shade(pixels, mean);
    }

    private static void Sum(byte[] pixels, double[] mean)
    {
        for (var i = 0; i < pixels.Length; i += 4)
            for (var c = 0; c < 3; c++) mean[c] += pixels[i + c];
    }

    private static void Shade(byte[] pixels, double[] mean)
    {
        for (var i = 0; i < pixels.Length; i += 4)
            for (var c = 0; c < 3; c++)
                pixels[i + c] = (byte)Math.Clamp(Math.Round(0.94 * (mean[c] + 0.96 * (pixels[i + c] - mean[c]))), 0, 255);
    }
}
