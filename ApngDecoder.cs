using System.Buffers.Binary;
using System.Drawing;
using System.Drawing.Imaging;
using System.Text;

namespace WeTypeJiqiCat;

public sealed class ApngFrame : IDisposable
{
    public Bitmap Image { get; }
    public int DelayMs { get; }

    public ApngFrame(Bitmap image, int delayMs)
    {
        Image = image;
        DelayMs = Math.Max(20, delayMs);
    }

    public void Dispose() => Image.Dispose();
}

public static class ApngDecoder
{
    private static readonly byte[] PngSig = { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A };

    private sealed class FrameSpec
    {
        public int Width;
        public int Height;
        public int XOffset;
        public int YOffset;
        public ushort DelayNum;
        public ushort DelayDen;
        public byte DisposeOp;
        public byte BlendOp;
        public List<byte[]> DataChunks = new();
    }

    public static List<ApngFrame> Decode(byte[] raw)
    {
        if (raw.Length < 8 || !raw.AsSpan(0, 8).SequenceEqual(PngSig))
            throw new InvalidDataException("Not a valid PNG/APNG stream.");

        byte[]? ihdrData = null;
        var sharedChunks = new List<(string Type, byte[] Data)>();
        bool hasActl = false;
        int canvasW = 0, canvasH = 0;

        var frames = new List<FrameSpec>();
        FrameSpec? current = null;
        bool sawIdatBeforeFctl = false;

        int pos = 8;
        while (pos + 12 <= raw.Length)
        {
            uint len = BinaryPrimitives.ReadUInt32BigEndian(raw.AsSpan(pos, 4));
            string type = Encoding.ASCII.GetString(raw, pos + 4, 4);
            int dataStart = pos + 8;
            if (dataStart + len + 4 > raw.Length) break;
            byte[] data = raw.AsSpan(dataStart, (int)len).ToArray();
            pos = dataStart + (int)len + 4;

            if (type == "IHDR")
            {
                ihdrData = data;
                canvasW = (int)BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(0, 4));
                canvasH = (int)BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(4, 4));
            }
            else if (type == "acTL")
            {
                hasActl = true;
            }
            else if (type == "fcTL")
            {
                current = new FrameSpec
                {
                    Width = (int)BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(4, 4)),
                    Height = (int)BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(8, 4)),
                    XOffset = (int)BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(12, 4)),
                    YOffset = (int)BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(16, 4)),
                    DelayNum = BinaryPrimitives.ReadUInt16BigEndian(data.AsSpan(20, 2)),
                    DelayDen = BinaryPrimitives.ReadUInt16BigEndian(data.AsSpan(22, 2)),
                    DisposeOp = data[24],
                    BlendOp = data[25]
                };
                frames.Add(current);
            }
            else if (type == "IDAT")
            {
                if (current != null)
                {
                    current.DataChunks.Add(data);
                }
                else
                {
                    sawIdatBeforeFctl = true;
                }
            }
            else if (type == "fdAT")
            {
                if (current != null && data.Length > 4)
                {
                    current.DataChunks.Add(data.AsSpan(4).ToArray());
                }
            }
            else if (type is "PLTE" or "tRNS" or "gAMA" or "cHRM" or "sRGB" or "iCCP")
            {
                sharedChunks.Add((type, data));
            }
            else if (type == "IEND")
            {
                break;
            }
        }

        if (!hasActl || frames.Count == 0 || ihdrData == null)
        {
            using var ms = new MemoryStream(raw);
            using var src = new Bitmap(ms);
            return new List<ApngFrame> { new ApngFrame(To32bppArgb(src), 100) };
        }

        // Ignore default image if it was not part of animation (IDAT before first fcTL)
        _ = sawIdatBeforeFctl;

        var result = new List<ApngFrame>(frames.Count);
        var canvas = new Bitmap(canvasW, canvasH, PixelFormat.Format32bppArgb);
        using (var gClear = Graphics.FromImage(canvas))
            gClear.Clear(Color.Transparent);

        foreach (var spec in frames)
        {
            if (spec.DataChunks.Count == 0) continue;

            Bitmap? backupPrev = null;
            if (spec.DisposeOp == 2)
                backupPrev = (Bitmap)canvas.Clone();

            byte[] framePng = BuildSinglePng(ihdrData, spec, sharedChunks);
            using (var ms = new MemoryStream(framePng))
            using (var subRaw = new Bitmap(ms))
            using (var sub = To32bppArgb(subRaw))
            {
                CompositeRegion(canvas, sub, spec.XOffset, spec.YOffset, spec.BlendOp);
            }

            int delayDen = spec.DelayDen == 0 ? 100 : spec.DelayDen;
            int delayMs = (int)Math.Round(spec.DelayNum * 1000.0 / delayDen);
            result.Add(new ApngFrame((Bitmap)canvas.Clone(), delayMs));

            if (spec.DisposeOp == 1)
            {
                ClearRegion(canvas, spec.XOffset, spec.YOffset, spec.Width, spec.Height);
            }
            else if (spec.DisposeOp == 2 && backupPrev != null)
            {
                canvas.Dispose();
                canvas = backupPrev;
                backupPrev = null;
            }
            backupPrev?.Dispose();
        }

        canvas.Dispose();
        return result;
    }

    private static Bitmap To32bppArgb(Bitmap src)
    {
        var dst = new Bitmap(src.Width, src.Height, PixelFormat.Format32bppArgb);
        using var g = Graphics.FromImage(dst);
        g.CompositingMode = System.Drawing.Drawing2D.CompositingMode.SourceCopy;
        g.DrawImage(src, 0, 0, src.Width, src.Height);
        return dst;
    }

    private static unsafe void ClearRegion(Bitmap canvas, int x0, int y0, int w, int h)
    {
        var rect = new Rectangle(0, 0, canvas.Width, canvas.Height);
        var bd = canvas.LockBits(rect, ImageLockMode.ReadWrite, PixelFormat.Format32bppArgb);
        try
        {
            int xStart = Math.Max(0, x0);
            int yStart = Math.Max(0, y0);
            int xEnd = Math.Min(canvas.Width, x0 + w);
            int yEnd = Math.Min(canvas.Height, y0 + h);
            byte* basePtr = (byte*)bd.Scan0;
            for (int y = yStart; y < yEnd; y++)
            {
                uint* row = (uint*)(basePtr + y * bd.Stride);
                for (int x = xStart; x < xEnd; x++)
                    row[x] = 0;
            }
        }
        finally
        {
            canvas.UnlockBits(bd);
        }
    }

    private static unsafe void CompositeRegion(Bitmap canvas, Bitmap sub, int ox, int oy, byte blendOp)
    {
        var cRect = new Rectangle(0, 0, canvas.Width, canvas.Height);
        var sRect = new Rectangle(0, 0, sub.Width, sub.Height);
        var cBd = canvas.LockBits(cRect, ImageLockMode.ReadWrite, PixelFormat.Format32bppArgb);
        var sBd = sub.LockBits(sRect, ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
        try
        {
            byte* cBase = (byte*)cBd.Scan0;
            byte* sBase = (byte*)sBd.Scan0;
            for (int sy = 0; sy < sub.Height; sy++)
            {
                int cy = oy + sy;
                if (cy < 0 || cy >= canvas.Height) continue;
                byte* cRow = cBase + cy * cBd.Stride;
                byte* sRow = sBase + sy * sBd.Stride;
                for (int sx = 0; sx < sub.Width; sx++)
                {
                    int cx = ox + sx;
                    if (cx < 0 || cx >= canvas.Width) continue;
                    int ci = cx * 4;
                    int si = sx * 4;
                    if (blendOp == 0)
                    {
                        cRow[ci] = sRow[si];
                        cRow[ci + 1] = sRow[si + 1];
                        cRow[ci + 2] = sRow[si + 2];
                        cRow[ci + 3] = sRow[si + 3];
                    }
                    else
                    {
                        int sa = sRow[si + 3];
                        if (sa == 0) continue;
                        if (sa == 255)
                        {
                            cRow[ci] = sRow[si];
                            cRow[ci + 1] = sRow[si + 1];
                            cRow[ci + 2] = sRow[si + 2];
                            cRow[ci + 3] = 255;
                        }
                        else
                        {
                            int da = cRow[ci + 3];
                            int invSa = 255 - sa;
                            int outA = sa + (da * invSa + 127) / 255;
                            if (outA == 0)
                            {
                                cRow[ci] = cRow[ci + 1] = cRow[ci + 2] = cRow[ci + 3] = 0;
                            }
                            else
                            {
                                for (int k = 0; k < 3; k++)
                                {
                                    int premul = sRow[si + k] * sa + (cRow[ci + k] * da * invSa + 127) / 255;
                                    cRow[ci + k] = (byte)Math.Clamp((premul + outA / 2) / outA, 0, 255);
                                }
                                cRow[ci + 3] = (byte)Math.Clamp(outA, 0, 255);
                            }
                        }
                    }
                }
            }
        }
        finally
        {
            sub.UnlockBits(sBd);
            canvas.UnlockBits(cBd);
        }
    }

    private static byte[] BuildSinglePng(byte[] origIhdr, FrameSpec spec, List<(string Type, byte[] Data)> shared)
    {
        using var ms = new MemoryStream(8192);
        ms.Write(PngSig, 0, 8);

        byte[] ihdr = (byte[])origIhdr.Clone();
        BinaryPrimitives.WriteUInt32BigEndian(ihdr.AsSpan(0, 4), (uint)spec.Width);
        BinaryPrimitives.WriteUInt32BigEndian(ihdr.AsSpan(4, 4), (uint)spec.Height);
        WriteChunk(ms, "IHDR", ihdr);

        foreach (var (t, d) in shared)
            WriteChunk(ms, t, d);

        foreach (var idat in spec.DataChunks)
            WriteChunk(ms, "IDAT", idat);

        WriteChunk(ms, "IEND", Array.Empty<byte>());
        return ms.ToArray();
    }

    private static void WriteChunk(Stream ms, string type, byte[] data)
    {
        Span<byte> lenBuf = stackalloc byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(lenBuf, (uint)data.Length);
        ms.Write(lenBuf);

        byte[] typeBytes = Encoding.ASCII.GetBytes(type);
        ms.Write(typeBytes, 0, 4);
        if (data.Length > 0) ms.Write(data, 0, data.Length);

        uint crc = ComputeCrc32(typeBytes, data);
        Span<byte> crcBuf = stackalloc byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(crcBuf, crc);
        ms.Write(crcBuf);
    }

    private static readonly uint[] CrcTable = BuildCrcTable();
    private static uint[] BuildCrcTable()
    {
        var t = new uint[256];
        for (uint n = 0; n < 256; n++)
        {
            uint c = n;
            for (int k = 0; k < 8; k++)
                c = (c & 1) != 0 ? (0xEDB88320u ^ (c >> 1)) : (c >> 1);
            t[n] = c;
        }
        return t;
    }

    private static uint ComputeCrc32(byte[] type, byte[] data)
    {
        uint c = 0xFFFFFFFFu;
        foreach (byte b in type) c = CrcTable[(c ^ b) & 0xFF] ^ (c >> 8);
        foreach (byte b in data) c = CrcTable[(c ^ b) & 0xFF] ^ (c >> 8);
        return c ^ 0xFFFFFFFFu;
    }
}
