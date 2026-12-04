using System.IO.Compression;
using System.Text;
using SpektraLab.Core.Interop;
using SpektraLab.Core.Storage;

namespace SpektraLab.Tests;

internal sealed class TempDirScope : IDisposable
{
    public string Root { get; }
    public AppPaths Paths { get; }

    public TempDirScope(string prefix = "spktest")
    {
        Root = Path.Combine(Path.GetTempPath(), $"{prefix}_{Guid.NewGuid():N}");
        Directory.CreateDirectory(Root);
        Paths = new AppPaths(Path.Combine(Root, "appdata"));
        Paths.EnsureCreated();
    }

    public void Dispose()
    {
        try { if (Directory.Exists(Root)) Directory.Delete(Root, recursive: true); } catch { }
    }
}

internal static class SyntheticFrames
{
    /// <summary>
    /// Creates an in-memory scene-linear ProPhoto float32 frame with mid-grey background + saturated color patches.
    /// Aspect 149x100 (~3:2) works directly with overscan "135".
    /// </summary>
    public static SpkFloatFrameHandle CreateColorCheckerFrame(int width = 149, int height = 100)
    {
        var rgb = new float[width * height * 3];
        for (int y = 0; y < height; y++)
        {
            float v = (float)y / height;
            for (int x = 0; x < width; x++)
            {
                float u = (float)x / width;
                float r = 0.18f, g = 0.18f, b = 0.18f;
                if (u < 0.3f && v < 0.4f) { r = 0.45f; g = 0.12f; b = 0.08f; }
                else if (u > 0.7f && v < 0.4f) { r = 0.10f; g = 0.42f; b = 0.16f; }
                else if (u < 0.3f && v > 0.6f) { r = 0.08f; g = 0.16f; b = 0.48f; }
                else if (u > 0.7f && v > 0.6f) { r = 0.65f; g = 0.62f; b = 0.58f; }
                else
                {
                    float grad = 0.08f + 0.35f * u;
                    r = grad * (0.9f + 0.2f * v);
                    g = grad;
                    b = grad * (1.1f - 0.2f * v);
                }
                int idx = (y * width + x) * 3;
                rgb[idx] = r;
                rgb[idx + 1] = g;
                rgb[idx + 2] = b;
            }
        }
        return EngineActor.CreateFloatFrame((uint)width, (uint)height, 3, rgb);
    }

    /// <summary>
    /// Writes a minimal uncompressed 24-bit RGB BMP file that WIC and stb_image both decode natively.
    /// </summary>
    public static void WriteBmpRgb24(string path, int width, int height, byte r, byte g, byte b)
    {
        int rowStride = ((width * 3 + 3) / 4) * 4;
        int pixelBytes = rowStride * height;
        int fileSize = 54 + pixelBytes;
        using var fs = File.Create(path);
        using var bw = new BinaryWriter(fs);
        // BITMAPFILEHEADER
        bw.Write((byte)'B'); bw.Write((byte)'M');
        bw.Write(fileSize);
        bw.Write(0);
        bw.Write(54);
        // BITMAPINFOHEADER
        bw.Write(40);
        bw.Write(width);
        bw.Write(-height); // top-down
        bw.Write((short)1);
        bw.Write((short)24);
        bw.Write(0);
        bw.Write(pixelBytes);
        bw.Write(2835);
        bw.Write(2835);
        bw.Write(0);
        bw.Write(0);

        byte[] row = new byte[rowStride];
        for (int x = 0; x < width; x++)
        {
            row[x * 3 + 0] = b;
            row[x * 3 + 1] = g;
            row[x * 3 + 2] = r;
        }
        for (int y = 0; y < height; y++) bw.Write(row);
    }

    /// <summary>
    /// Decodes an 8-bit RGB/RGBA PNG written by our exporter for exact pixel-level SurfaceAgreementTests.
    /// </summary>
    public static (int Width, int Height, int Channels, byte[] Pixels) DecodePng8(string path)
    {
        byte[] file = File.ReadAllBytes(path);
        int pos = 8; // skip 8-byte PNG signature
        int w = 0, h = 0, colorType = 0;
        using var idat = new MemoryStream();

        while (pos + 8 <= file.Length)
        {
            int len = ReadInt32BE(file, pos);
            string type = Encoding.ASCII.GetString(file, pos + 4, 4);
            int dataStart = pos + 8;
            if (type == "IHDR")
            {
                w = ReadInt32BE(file, dataStart);
                h = ReadInt32BE(file, dataStart + 4);
                colorType = file[dataStart + 9];
            }
            else if (type == "IDAT")
            {
                idat.Write(file, dataStart, len);
            }
            else if (type == "IEND")
            {
                break;
            }
            pos = dataStart + len + 4;
        }

        int bpp = colorType == 6 ? 4 : 3;
        idat.Position = 0;
        using var zlib = new ZLibStream(idat, CompressionMode.Decompress);
        int stride = w * bpp;
        byte[] raw = new byte[h * (stride + 1)];
        int total = 0;
        while (total < raw.Length)
        {
            int n = zlib.Read(raw, total, raw.Length - total);
            if (n <= 0) break;
            total += n;
        }

        byte[] outPx = new byte[w * h * bpp];
        for (int y = 0; y < h; y++)
        {
            int srcRow = y * (stride + 1);
            byte filter = raw[srcRow];
            int dstRow = y * stride;
            int prevRow = (y - 1) * stride;
            for (int x = 0; x < stride; x++)
            {
                byte xByte = raw[srcRow + 1 + x];
                byte a = x >= bpp ? outPx[dstRow + x - bpp] : (byte)0;
                byte b = y > 0 ? outPx[prevRow + x] : (byte)0;
                byte c = (x >= bpp && y > 0) ? outPx[prevRow + x - bpp] : (byte)0;
                byte recon = filter switch
                {
                    0 => xByte,
                    1 => (byte)(xByte + a),
                    2 => (byte)(xByte + b),
                    3 => (byte)(xByte + ((a + b) >> 1)),
                    4 => (byte)(xByte + Paeth(a, b, c)),
                    _ => xByte
                };
                outPx[dstRow + x] = recon;
            }
        }
        return (w, h, bpp, outPx);
    }

    private static byte Paeth(byte a, byte b, byte c)
    {
        int p = a + b - c;
        int pa = Math.Abs(p - a), pb = Math.Abs(p - b), pc = Math.Abs(p - c);
        if (pa <= pb && pa <= pc) return a;
        return pb <= pc ? b : c;
    }

    private static int ReadInt32BE(byte[] buf, int o) =>
        (buf[o] << 24) | (buf[o + 1] << 16) | (buf[o + 2] << 8) | buf[o + 3];
}
