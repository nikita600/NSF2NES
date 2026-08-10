using System.Buffers.Binary;
using System.IO.Compression;

namespace NSF2NES.Png2Chr;

/// <summary>
/// Минимальный PNG без внешних зависимостей: чтение (типы 0/2/3/4/6,
/// глубина 1/2/4/8/16, без interlace) и запись (truecolor 8 бит).
/// </summary>
public sealed class Image
{
    public int Width;
    public int Height;
    /// <summary>RGB, 3 байта на пиксель, построчно.</summary>
    public byte[] Rgb;

    public Image(int w, int h)
    {
        Width = w;
        Height = h;
        Rgb = new byte[w * h * 3];
    }

    public (byte r, byte g, byte b) Get(int x, int y)
    {
        int i = (y * Width + x) * 3;
        return (Rgb[i], Rgb[i + 1], Rgb[i + 2]);
    }

    // ---------------------------------------------------------------- чтение

    public static Image Load(string path)
    {
        byte[] data = File.ReadAllBytes(path);
        ReadOnlySpan<byte> sig = stackalloc byte[] { 137, 80, 78, 71, 13, 10, 26, 10 };
        if (data.Length < 8 || !data.AsSpan(0, 8).SequenceEqual(sig))
            throw new InvalidDataException($"{path}: это не PNG");

        int pos = 8;
        int width = 0, height = 0, bitDepth = 8, colorType = 6, interlace = 0;
        byte[] palette = null;
        var idat = new MemoryStream();

        while (pos + 8 <= data.Length)
        {
            int len = BinaryPrimitives.ReadInt32BigEndian(data.AsSpan(pos, 4));
            string type = System.Text.Encoding.ASCII.GetString(data, pos + 4, 4);
            int dataStart = pos + 8;
            if (len < 0 || dataStart + len > data.Length)
                throw new InvalidDataException("повреждённый PNG-чанк");

            switch (type)
            {
                case "IHDR":
                    width = BinaryPrimitives.ReadInt32BigEndian(data.AsSpan(dataStart, 4));
                    height = BinaryPrimitives.ReadInt32BigEndian(data.AsSpan(dataStart + 4, 4));
                    bitDepth = data[dataStart + 8];
                    colorType = data[dataStart + 9];
                    interlace = data[dataStart + 12];
                    break;
                case "PLTE":
                    palette = data.AsSpan(dataStart, len).ToArray();
                    break;
                case "IDAT":
                    idat.Write(data, dataStart, len);
                    break;
            }
            pos = dataStart + len + 4;
            if (type == "IEND") break;
        }

        if (width <= 0 || height <= 0) throw new InvalidDataException("нет IHDR");
        if (interlace != 0)
            throw new NotSupportedException("interlaced PNG не поддерживается, пересохрани без Adam7");

        idat.Position = 0;
        byte[] raw;
        using (var z = new ZLibStream(idat, CompressionMode.Decompress))
        using (var outMs = new MemoryStream())
        {
            z.CopyTo(outMs);
            raw = outMs.ToArray();
        }

        int channels = colorType switch
        {
            0 => 1, 2 => 3, 3 => 1, 4 => 2, 6 => 4,
            _ => throw new NotSupportedException($"color type {colorType}")
        };
        int bitsPerPixel = channels * bitDepth;
        int bpp = Math.Max(1, bitsPerPixel / 8);
        int stride = (width * bitsPerPixel + 7) / 8;

        byte[] lines = new byte[height * stride];
        int rp = 0;
        byte[] prev = new byte[stride];
        for (int y = 0; y < height; y++)
        {
            if (rp >= raw.Length) throw new InvalidDataException("PNG обрезан");
            int filter = raw[rp++];
            var cur = new byte[stride];
            Array.Copy(raw, rp, cur, 0, Math.Min(stride, raw.Length - rp));
            rp += stride;

            for (int i = 0; i < stride; i++)
            {
                int a = i >= bpp ? cur[i - bpp] : 0;
                int b = prev[i];
                int c = i >= bpp ? prev[i - bpp] : 0;
                int v = cur[i];
                cur[i] = filter switch
                {
                    0 => (byte)v,
                    1 => (byte)(v + a),
                    2 => (byte)(v + b),
                    3 => (byte)(v + (a + b) / 2),
                    4 => (byte)(v + Paeth(a, b, c)),
                    _ => throw new InvalidDataException($"неизвестный фильтр {filter}")
                };
            }
            Array.Copy(cur, 0, lines, y * stride, stride);
            prev = cur;
        }

        var img = new Image(width, height);
        int maxVal = (1 << bitDepth) - 1;

        for (int y = 0; y < height; y++)
        {
            int rowOff = y * stride;
            for (int x = 0; x < width; x++)
            {
                int r, g, b;
                if (bitDepth == 16)
                {
                    int o = rowOff + x * channels * 2;
                    int s0 = lines[o];
                    if (colorType == 0 || colorType == 4) r = g = b = s0;
                    else { r = s0; g = lines[o + 2]; b = lines[o + 4]; }
                }
                else if (bitDepth == 8)
                {
                    int o = rowOff + x * channels;
                    if (colorType == 3)
                    {
                        int idx = lines[o];
                        if (palette == null || idx * 3 + 2 >= palette.Length)
                            r = g = b = 0;
                        else { r = palette[idx * 3]; g = palette[idx * 3 + 1]; b = palette[idx * 3 + 2]; }
                    }
                    else if (colorType == 0 || colorType == 4) r = g = b = lines[o];
                    else { r = lines[o]; g = lines[o + 1]; b = lines[o + 2]; }
                }
                else
                {
                    // 1/2/4 бита: только grayscale и palette
                    int bitPos = x * bitDepth;
                    int byteIdx = rowOff + bitPos / 8;
                    int shift = 8 - bitDepth - (bitPos % 8);
                    int val = (lines[byteIdx] >> shift) & maxVal;
                    if (colorType == 3)
                    {
                        if (palette == null || val * 3 + 2 >= palette.Length) r = g = b = 0;
                        else { r = palette[val * 3]; g = palette[val * 3 + 1]; b = palette[val * 3 + 2]; }
                    }
                    else r = g = b = val * 255 / maxVal;
                }

                int di = (y * width + x) * 3;
                img.Rgb[di] = (byte)r;
                img.Rgb[di + 1] = (byte)g;
                img.Rgb[di + 2] = (byte)b;
            }
        }
        return img;
    }

    static int Paeth(int a, int b, int c)
    {
        int p = a + b - c;
        int pa = Math.Abs(p - a), pb = Math.Abs(p - b), pc = Math.Abs(p - c);
        if (pa <= pb && pa <= pc) return a;
        return pb <= pc ? b : c;
    }

    // ---------------------------------------------------------------- запись

    public void Save(string path)
    {
        using var fs = File.Create(path);
        fs.Write(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 });

        var ihdr = new byte[13];
        BinaryPrimitives.WriteInt32BigEndian(ihdr.AsSpan(0, 4), Width);
        BinaryPrimitives.WriteInt32BigEndian(ihdr.AsSpan(4, 4), Height);
        ihdr[8] = 8;   // bit depth
        ihdr[9] = 2;   // truecolor
        WriteChunk(fs, "IHDR", ihdr);

        int stride = Width * 3;
        var rawMs = new MemoryStream((stride + 1) * Height);
        for (int y = 0; y < Height; y++)
        {
            rawMs.WriteByte(0);                       // фильтр None
            rawMs.Write(Rgb, y * stride, stride);
        }

        byte[] compressed;
        using (var outMs = new MemoryStream())
        {
            using (var z = new ZLibStream(outMs, CompressionLevel.Optimal, true))
                z.Write(rawMs.GetBuffer(), 0, (int)rawMs.Length);
            compressed = outMs.ToArray();
        }
        WriteChunk(fs, "IDAT", compressed);
        WriteChunk(fs, "IEND", Array.Empty<byte>());
    }

    static void WriteChunk(Stream s, string type, byte[] payload)
    {
        Span<byte> len = stackalloc byte[4];
        BinaryPrimitives.WriteInt32BigEndian(len, payload.Length);
        s.Write(len);
        var t = System.Text.Encoding.ASCII.GetBytes(type);
        s.Write(t);
        s.Write(payload);
        uint crc = Crc32(t, payload);
        Span<byte> c = stackalloc byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(c, crc);
        s.Write(c);
    }

    static readonly uint[] CrcTable = BuildCrcTable();

    static uint[] BuildCrcTable()
    {
        var t = new uint[256];
        for (uint n = 0; n < 256; n++)
        {
            uint c = n;
            for (int k = 0; k < 8; k++)
                c = (c & 1) != 0 ? 0xEDB88320u ^ (c >> 1) : c >> 1;
            t[n] = c;
        }
        return t;
    }

    static uint Crc32(byte[] a, byte[] b)
    {
        uint c = 0xFFFFFFFFu;
        foreach (byte x in a) c = CrcTable[(c ^ x) & 0xFF] ^ (c >> 8);
        foreach (byte x in b) c = CrcTable[(c ^ x) & 0xFF] ^ (c >> 8);
        return c ^ 0xFFFFFFFFu;
    }

    // --------------------------------------------------------------- ресайз

    /// <summary>Разделимый ресайз с ядром Ланцоша (a=3).</summary>
    public Image Resize(int nw, int nh)
    {
        if (nw == Width && nh == Height) return this;
        var tmp = ResampleAxis(Rgb, Width, Height, nw, true);
        var outRgb = ResampleAxis(tmp, nw, Height, nh, false);
        return new Image(nw, nh) { Rgb = outRgb };
    }

    static double Lanczos(double x)
    {
        const double a = 3.0;
        x = Math.Abs(x);
        if (x < 1e-8) return 1.0;
        if (x >= a) return 0.0;
        double px = Math.PI * x;
        return a * Math.Sin(px) * Math.Sin(px / a) / (px * px);
    }

    static byte[] ResampleAxis(byte[] src, int w, int h, int target, bool horizontal)
    {
        int srcLen = horizontal ? w : h;
        int outW = horizontal ? target : w;
        int outH = horizontal ? h : target;
        var dst = new byte[outW * outH * 3];

        double scale = (double)target / srcLen;
        double support = scale < 1.0 ? 3.0 / scale : 3.0;
        double invScale = scale < 1.0 ? scale : 1.0;

        // веса считаем один раз на выходную координату
        var offsets = new int[target][];
        var weights = new double[target][];
        for (int i = 0; i < target; i++)
        {
            double center = (i + 0.5) / scale - 0.5;
            int lo = (int)Math.Floor(center - support);
            int hi = (int)Math.Ceiling(center + support);
            var offs = new List<int>();
            var ws = new List<double>();
            double sum = 0;
            for (int j = lo; j <= hi; j++)
            {
                double wgt = Lanczos((j - center) * invScale);
                if (wgt == 0) continue;
                offs.Add(Math.Clamp(j, 0, srcLen - 1));
                ws.Add(wgt);
                sum += wgt;
            }
            if (sum == 0) { offs.Add(Math.Clamp((int)Math.Round(center), 0, srcLen - 1)); ws.Add(1); sum = 1; }
            for (int k = 0; k < ws.Count; k++) ws[k] /= sum;
            offsets[i] = offs.ToArray();
            weights[i] = ws.ToArray();
        }

        for (int y = 0; y < outH; y++)
        {
            for (int x = 0; x < outW; x++)
            {
                int i = horizontal ? x : y;
                var offs = offsets[i];
                var ws = weights[i];
                double r = 0, g = 0, b = 0;
                for (int k = 0; k < offs.Length; k++)
                {
                    int sx = horizontal ? offs[k] : x;
                    int sy = horizontal ? y : offs[k];
                    int si = (sy * w + sx) * 3;
                    r += src[si] * ws[k];
                    g += src[si + 1] * ws[k];
                    b += src[si + 2] * ws[k];
                }
                int di = (y * outW + x) * 3;
                dst[di] = Clamp8(r);
                dst[di + 1] = Clamp8(g);
                dst[di + 2] = Clamp8(b);
            }
        }
        return dst;
    }

    static byte Clamp8(double v) => (byte)Math.Clamp(Math.Round(v), 0, 255);
}
