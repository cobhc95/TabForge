using System;
using System.Runtime.InteropServices;
using SkiaSharp;
using TabForge.Services.Import;

namespace TabForge.Avalonia.Platform;

// Owns: decoding PNG, JPEG and GIF pictures (no other format reaches the native codecs) to grey for the PDF picture import (in the import worker): the size is read from the header and
//   checked before any pixel is decoded, rows are decoded one at a time and box-averaged down so the long side fits, transparency is
//   laid on white paper.
// Does not own: which pictures are read or the pixel budget (PdfImageRef), or what is on them (RasterPageReader).
// Tests: PdfRasterImportTests.
/// <summary>The app's <see cref="IPictureDecoder"/>, on the SkiaSharp codecs Avalonia already ships.</summary>
internal sealed class SkiaPictureDecoder : IPictureDecoder
{
    public GreyImage? Decode(ReadOnlySpan<byte> data, long maxPixels, int maxLongSide)
    {
        // SKCodec sniffs every format it knows (BMP, ICO, WBMP, WebP...): only JPEG, PNG and GIF are handed to it, and kept by what it found.
        if (PdfImageRef.KindOf(data) is null) return null;
        using var skData = SKData.CreateCopy(data.ToArray());
        using var codec = SKCodec.Create(skData);
        if (codec is null || codec.EncodedFormat is not (SKEncodedImageFormat.Jpeg or SKEncodedImageFormat.Png or SKEncodedImageFormat.Gif)) return null;
        int width = codec.Info.Width, height = codec.Info.Height;
        if (width <= 0 || height <= 0 || (long)width * height > maxPixels) return null;   // header size: nothing decoded yet
        var factor = Math.Max(1, (Math.Max(width, height) + maxLongSide - 1) / maxLongSide);
        var info = new SKImageInfo(width, height, SKColorType.Rgba8888, SKAlphaType.Unpremul);
        int outWidth = (width + factor - 1) / factor, outHeight = (height + factor - 1) / factor;
        var sums = new int[outWidth * outHeight];
        var counts = new int[outWidth * outHeight];
        var row = new byte[width * 4];
        var handle = GCHandle.Alloc(row, GCHandleType.Pinned);
        try
        {
            if (codec.StartScanlineDecode(info) == SKCodecResult.Success && codec.ScanlineOrder == SKCodecScanlineOrder.TopDown)
            {
                for (var y = 0; y < height; y++)
                {
                    if (codec.GetScanlines(handle.AddrOfPinnedObject(), 1, row.Length) != 1) Array.Fill(row, (byte)255);   // a short file reads as paper
                    Add(row, y / factor, factor, outWidth, sums, counts);
                }
            }
            else
            {
                // Interlaced PNG and bottom-up pictures have no row order to stream: decode whole, still within the header-checked size.
                using var bitmap = new SKBitmap(info);
                var result = codec.GetPixels(info, bitmap.GetPixels());
                if (result is not (SKCodecResult.Success or SKCodecResult.IncompleteInput)) return null;
                var pixels = bitmap.GetPixelSpan();
                for (var y = 0; y < height; y++)
                {
                    pixels.Slice(y * info.RowBytes, row.Length).CopyTo(row);
                    Add(row, y / factor, factor, outWidth, sums, counts);
                }
            }
        }
        finally
        {
            handle.Free();
        }
        var grey = new byte[outWidth * outHeight];
        for (var i = 0; i < grey.Length; i++) grey[i] = (byte)(counts[i] == 0 ? 255 : sums[i] / counts[i]);
        return new GreyImage(outWidth, outHeight, grey);
    }

    private static void Add(byte[] row, int outY, int factor, int outWidth, int[] sums, int[] counts)
    {
        for (var x = 0; x * 4 < row.Length; x++)
        {
            int a = row[x * 4 + 3], g = PdfImageRef.Grey(row[x * 4], row[x * 4 + 1], row[x * 4 + 2]);
            var at = outY * outWidth + x / factor;
            sums[at] += (g * a + 255 * (255 - a)) / 255;   // transparent parts are paper
            counts[at]++;
        }
    }
}
