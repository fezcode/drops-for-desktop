using System;
using System.Linq;
using System.Threading.Tasks;
using Avalonia.Input.Platform;
using SkiaSharp;

namespace Drops.Services;

/// <summary>
/// A picture that was copied, not a file: a screenshot, or an image copied out of a browser.
/// The web page sends these when they are pasted; this reads them off the system clipboard.
/// </summary>
public static class ClipboardImage
{
    // The names an encoded picture goes by on Windows, Linux and macOS.
    static readonly string[] Encoded =
    [
        "PNG", "image/png", "public.png",
        "JFIF", "image/jpeg", "public.jpeg",
        "GIF", "image/gif", "com.compuserve.gif",
        "image/webp", "org.webmproject.webp",
    ];

    // Windows' own bitmap formats have no name; Avalonia calls them by number (CF_DIB 8, CF_DIBV5 17).
    static readonly string[] Dibs = ["Unknown_Format_8", "Unknown_Format_17"];

    /// <summary>The copied picture and the extension it should be sent with, or null when there is none.</summary>
    public static async Task<(byte[] bytes, string ext)?> Read(IClipboard? clipboard)
    {
        if (clipboard == null) return null;
        try
        {
            var formats = await clipboard.GetFormatsAsync();
            if (formats == null) return null;
            foreach (var name in Encoded)
            {
                if (!formats.Contains(name)) continue;
                if (await clipboard.GetDataAsync(name) is byte[] bytes && Kind(bytes) is { } ext) return (bytes, ext);
            }
            foreach (var name in Dibs)
            {
                if (!formats.Contains(name)) continue;
                if (await clipboard.GetDataAsync(name) is byte[] dib && DibToPng(dib) is { } png) return (png, "png");
            }
        }
        catch (Exception)
        {
            // clipboard contents the platform cannot hand over
        }
        return null;
    }

    /// <summary>What the bytes are, by how they begin; null when they are not a picture this sends.</summary>
    public static string? Kind(byte[] b)
    {
        if (b.Length >= 8 && b[0] == 0x89 && b[1] == 0x50 && b[2] == 0x4E && b[3] == 0x47) return "png";
        if (b.Length >= 3 && b[0] == 0xFF && b[1] == 0xD8 && b[2] == 0xFF) return "jpg";
        if (b.Length >= 6 && b[0] == 'G' && b[1] == 'I' && b[2] == 'F' && b[3] == '8') return "gif";
        if (b.Length >= 12 && b[0] == 'R' && b[1] == 'I' && b[2] == 'F' && b[3] == 'F' && b[8] == 'W' && b[9] == 'E' && b[10] == 'B' && b[11] == 'P') return "webp";
        return null;
    }

    /// <summary>
    /// Turns a Windows device-independent bitmap (a .bmp without its 14-byte file header) into a PNG.
    /// Null when it cannot be read.
    /// </summary>
    public static byte[]? DibToPng(byte[] dib)
    {
        try
        {
            if (dib.Length < 40) return null;
            var headerSize = BitConverter.ToInt32(dib, 0);
            if (headerSize < 40 || headerSize > dib.Length) return null;
            int bitCount = BitConverter.ToUInt16(dib, 14);
            var compression = BitConverter.ToInt32(dib, 16);
            var colorsUsed = BitConverter.ToInt32(dib, 32);

            long offset = 14 + headerSize;
            // A plain 40-byte header is followed by the colour masks when it says so.
            if (headerSize == 40 && compression == 3) offset += 12;
            if (headerSize == 40 && compression == 6) offset += 16;
            if (bitCount <= 8) offset += 4L * (colorsUsed > 0 ? colorsUsed : 1 << bitCount);
            else if (colorsUsed > 0 && colorsUsed <= 256) offset += 4L * colorsUsed;
            if (offset > 14L + dib.Length) return null;

            var bmp = new byte[14 + dib.Length];
            bmp[0] = (byte)'B';
            bmp[1] = (byte)'M';
            BitConverter.GetBytes(bmp.Length).CopyTo(bmp, 2);
            BitConverter.GetBytes((int)offset).CopyTo(bmp, 10);
            Buffer.BlockCopy(dib, 0, bmp, 14, dib.Length);

            using var decoded = SKBitmap.Decode(bmp);
            if (decoded == null || decoded.Width == 0 || decoded.Height == 0) return null;
            using var bitmap = Opaque(decoded);
            using var image = SKImage.FromBitmap(bitmap ?? decoded);
            using var data = image.Encode(SKEncodedImageFormat.Png, 100);
            return data?.ToArray();
        }
        catch (Exception)
        {
            return null;
        }
    }

    /// <summary>
    /// Screenshots are often 32-bit with every alpha byte left at zero, which would come out as an
    /// empty picture. When nothing in the bitmap is visible, it is read again as fully opaque.
    /// </summary>
    static SKBitmap? Opaque(SKBitmap source)
    {
        if (source.AlphaType == SKAlphaType.Opaque || source.BytesPerPixel != 4) return null;
        if (source.ColorType != SKColorType.Bgra8888 && source.ColorType != SKColorType.Rgba8888) return null;
        var pixels = source.Bytes;
        for (var i = 3; i < pixels.Length; i += 4)
            if (pixels[i] != 0) return null;
        var copy = new SKBitmap(new SKImageInfo(source.Width, source.Height, source.ColorType, SKAlphaType.Opaque));
        if (copy.ByteCount != pixels.Length)
        {
            copy.Dispose();
            return null;
        }
        System.Runtime.InteropServices.Marshal.Copy(pixels, 0, copy.GetPixels(), pixels.Length);
        return copy;
    }
}
