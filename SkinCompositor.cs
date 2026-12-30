using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO.Compression;

namespace WeTypeJiqiCat;

public sealed class SkinPack : IDisposable
{
    public List<ApngFrame> HorizontalFrames { get; } = new();
    public List<ApngFrame> VerticalFrames { get; } = new();
    public Bitmap? StatusBarHead { get; private set; }
    public string SkinName { get; private set; } = "极其猫条·星眠轻摇 1.2";

    public static SkinPack LoadFromSsf(string ssfPath)
    {
        var pack = new SkinPack();
        using var zip = ZipFile.OpenRead(ssfPath);

        byte[]? ReadEntry(string name)
        {
            var e = zip.Entries.FirstOrDefault(x => x.FullName.Equals(name, StringComparison.OrdinalIgnoreCase));
            if (e == null) return null;
            using var s = e.Open();
            using var ms = new MemoryStream();
            s.CopyTo(ms);
            return ms.ToArray();
        }

        var catBytes = ReadEntry("cat.png");
        if (catBytes != null)
            pack.HorizontalFrames.AddRange(ApngDecoder.Decode(catBytes));

        var vertBytes = ReadEntry("vertical.png");
        if (vertBytes != null)
            pack.VerticalFrames.AddRange(ApngDecoder.Decode(vertBytes));

        var barBytes = ReadEntry("bar.png");
        if (barBytes != null)
        {
            using var ms = new MemoryStream(barBytes);
            using var fullBar = new Bitmap(ms);
            // Crop cat head region on the left of bar.png (x: 0..72, y: 0..56)
            int headW = Math.Min(72, fullBar.Width);
            var head = new Bitmap(headW, fullBar.Height, PixelFormat.Format32bppPArgb);
            using var g = Graphics.FromImage(head);
            g.Clear(Color.Transparent);
            g.DrawImage(fullBar, new Rectangle(0, 0, headW, fullBar.Height), new Rectangle(0, 0, headW, fullBar.Height), GraphicsUnit.Pixel);
            pack.StatusBarHead = head;
        }

        if (pack.HorizontalFrames.Count == 0)
            throw new InvalidOperationException("Skin pack missing cat.png frames.");

        return pack;
    }

    public void Dispose()
    {
        foreach (var f in HorizontalFrames) f.Dispose();
        foreach (var f in VerticalFrames) f.Dispose();
        StatusBarHead?.Dispose();
    }
}

public readonly record struct RenderResult(Bitmap Surface, int ScreenX, int ScreenY);

public static class SkinCompositor
{
    // Measured exact pixel anchors on cat.png (420x144):
    // Top border: y=36..42, inner text cavity: y=43..99 (height 57), bottom border: y=100..107
    // Left cap (cat head + paws): x=0..157, inner text left edge aligns at x=104
    // Right cap (stars + feet + tail): x=335..419 (w=85), inner text right edge aligns at x=366
    private const float H_SrcW = 420f;
    private const float H_SrcH = 144f;
    private const float H_InnerTop = 43f;
    private const float H_InnerBottom = 100f;
    private const float H_InnerH = H_InnerBottom - H_InnerTop; // 57
    private const float H_LeftSlice = 158f;
    private const float H_RightSliceStart = 335f;
    private const float H_RightSliceW = H_SrcW - H_RightSliceStart; // 85
    private const float H_InnerLeft = 104f;
    private const float H_InnerRight = 366f;

    // Measured exact pixel anchors on vertical.png (212x224):
    // Inner white box: x=86..200 (w=114), y=39..213 (h=174)
    private const float V_SrcW = 212f;
    private const float V_SrcH = 224f;
    private const float V_LeftSlice = 102f;
    private const float V_RightSliceW = 32f;
    private const float V_TopSlice = 140f;
    private const float V_BottomSliceH = 25f;
    private const float V_InnerLeft = 86f;
    private const float V_InnerRight = 200f;
    private const float V_InnerTop = 39f;
    private const float V_InnerBottom = 213f;

    public static RenderResult RenderCandidateOverlay(
        Bitmap frame,
        bool isVertical,
        Rectangle candRect,
        AppConfig cfg)
    {
        return isVertical
            ? RenderVertical(frame, candRect, cfg)
            : RenderHorizontal(frame, candRect, cfg);
    }

    private static RenderResult RenderHorizontal(Bitmap src, Rectangle cand, AppConfig cfg)
    {
        // Choose crisp scale so inner border aligns naturally with WeType candidate height
        float rawScale = (cand.Height / H_InnerH) * (float)cfg.Scale;
        float scale = Math.Clamp(rawScale, 0.78f, 1.58f);

        // When WeType is taller than 57 * scale (e.g. tall multi-row expansion), stretch the inner band cleanly
        float scaledInnerH = H_InnerH * scale;
        float extraH = Math.Max(0f, cand.Height - scaledInnerH);

        int outH = Math.Max(cand.Height + 24, (int)Math.Ceiling(H_SrcH * scale + extraH));

        int leftArtBeforeCand = (int)Math.Round(H_InnerLeft * scale);
        int rightArtAfterCand = (int)Math.Round((H_SrcW - H_InnerRight) * scale);
        int topArtAboveCand = (int)Math.Round(H_InnerTop * scale);

        int outW = Math.Max(
            (int)Math.Ceiling((H_LeftSlice + H_RightSliceW) * scale),
            leftArtBeforeCand + cand.Width + rightArtAfterCand);

        int leftSliceDstW = (int)Math.Round(H_LeftSlice * scale);
        int rightSliceDstW = (int)Math.Round(H_RightSliceW * scale);
        int midDstX = leftSliceDstW;
        int midDstW = Math.Max(0, outW - leftSliceDstW - rightSliceDstW);

        var surface = new Bitmap(outW, outH, PixelFormat.Format32bppPArgb);
        using (var g = Graphics.FromImage(surface))
        {
            g.Clear(Color.Transparent);
            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
            g.SmoothingMode = SmoothingMode.HighQuality;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;

            using var ia = new ImageAttributes();
            ia.SetWrapMode(WrapMode.TileFlipXY);

            if (extraH < 1.5f)
            {
                // Clean 3-slice horizontal render (1:1 aspect ratio on cat head and tail)
                // Left cap
                g.DrawImage(src,
                    new Rectangle(0, 0, leftSliceDstW, outH),
                    0, 0, (int)H_LeftSlice, (int)H_SrcH, GraphicsUnit.Pixel, ia);

                // Middle stretchable top/bottom border
                if (midDstW > 0)
                {
                    g.DrawImage(src,
                        new Rectangle(midDstX, 0, midDstW, outH),
                        (int)H_LeftSlice, 0, (int)(H_RightSliceStart - H_LeftSlice), (int)H_SrcH, GraphicsUnit.Pixel, ia);
                }

                // Right cap (stars + feet + wagging tail)
                g.DrawImage(src,
                    new Rectangle(outW - rightSliceDstW, 0, rightSliceDstW, outH),
                    (int)H_RightSliceStart, 0, (int)H_RightSliceW, (int)H_SrcH, GraphicsUnit.Pixel, ia);
            }
            else
            {
                // Tall horizontal candidate box: keep cat head & tail centered without distorting cat,
                // and stretch top/bottom purple border cleanly to hug full candidate height
                int catCenterY = (int)Math.Round((outH - H_SrcH * scale) / 2f);
                int catDrawH = (int)Math.Round(H_SrcH * scale);

                // Draw top border band & bottom border band along full middle
                int topBandSrcH = (int)H_InnerTop + 2; // 0..45
                int botBandSrcY = (int)H_InnerBottom - 2; // 98..144
                int botBandSrcH = (int)H_SrcH - botBandSrcY;
                int topBandDstH = (int)Math.Round(topBandSrcH * scale);
                int botBandDstH = (int)Math.Round(botBandSrcH * scale);

                if (midDstW > 0)
                {
                    g.DrawImage(src,
                        new Rectangle(midDstX, 0, midDstW, topBandDstH),
                        (int)H_LeftSlice, 0, (int)(H_RightSliceStart - H_LeftSlice), topBandSrcH, GraphicsUnit.Pixel, ia);
                    g.DrawImage(src,
                        new Rectangle(midDstX, outH - botBandDstH, midDstW, botBandDstH),
                        (int)H_LeftSlice, botBandSrcY, (int)(H_RightSliceStart - H_LeftSlice), botBandSrcH, GraphicsUnit.Pixel, ia);
                }

                // Left & right animated caps centered vertically
                g.DrawImage(src,
                    new Rectangle(0, catCenterY, leftSliceDstW, catDrawH),
                    0, 0, (int)H_LeftSlice, (int)H_SrcH, GraphicsUnit.Pixel, ia);
                g.DrawImage(src,
                    new Rectangle(outW - rightSliceDstW, catCenterY, rightSliceDstW, catDrawH),
                    (int)H_RightSliceStart, 0, (int)H_RightSliceW, (int)H_SrcH, GraphicsUnit.Pixel, ia);
            }

            // Punch out WeType's candidate text interior so WeType's native Direct2D rendering
            // shines straight through at 100% sharpness (works in both Light & Dark modes)
            int inset = Math.Max(0, cfg.CutoutInset);
            var hole = new Rectangle(
                leftArtBeforeCand + inset,
                topArtAboveCand + inset,
                Math.Max(8, cand.Width - inset * 2),
                Math.Max(8, cand.Height - inset * 2));

            PunchRoundedHole(g, hole, cfg.CornerRadius);
        }

        int screenX = cand.Left - leftArtBeforeCand + cfg.OffsetX;
        int screenY = cand.Top - topArtAboveCand + cfg.OffsetY;
        return new RenderResult(surface, screenX, screenY);
    }

    private static RenderResult RenderVertical(Bitmap src, Rectangle cand, AppConfig cfg)
    {
        float scale = Math.Clamp((float)cfg.Scale, 0.75f, 1.4f);

        int leftArt = (int)Math.Round(V_InnerLeft * scale);
        int rightArt = (int)Math.Round((V_SrcW - V_InnerRight) * scale);
        int topArt = (int)Math.Round(V_InnerTop * scale);
        int botArt = (int)Math.Round((V_SrcH - V_InnerBottom) * scale);

        int outW = Math.Max((int)Math.Ceiling((V_LeftSlice + V_RightSliceW) * scale), leftArt + cand.Width + rightArt);
        int outH = Math.Max((int)Math.Ceiling((V_TopSlice + V_BottomSliceH) * scale), topArt + cand.Height + botArt);

        int ls = (int)Math.Round(V_LeftSlice * scale);
        int rs = (int)Math.Round(V_RightSliceW * scale);
        int ts = (int)Math.Round(V_TopSlice * scale);
        int bs = (int)Math.Round(V_BottomSliceH * scale);
        int mw = Math.Max(0, outW - ls - rs);
        int mh = Math.Max(0, outH - ts - bs);

        int srcMidW = (int)(V_SrcW - V_LeftSlice - V_RightSliceW);
        int srcMidH = (int)(V_SrcH - V_TopSlice - V_BottomSliceH);

        var surface = new Bitmap(outW, outH, PixelFormat.Format32bppPArgb);
        using (var g = Graphics.FromImage(surface))
        {
            g.Clear(Color.Transparent);
            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
            g.SmoothingMode = SmoothingMode.HighQuality;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;

            using var ia = new ImageAttributes();
            ia.SetWrapMode(WrapMode.TileFlipXY);

            // 9-slice draw
            void DrawPatch(int dx, int dy, int dw, int dh, int sx, int sy, int sw, int sh)
            {
                if (dw <= 0 || dh <= 0 || sw <= 0 || sh <= 0) return;
                g.DrawImage(src, new Rectangle(dx, dy, dw, dh), sx, sy, sw, sh, GraphicsUnit.Pixel, ia);
            }

            int rSrcX = (int)(V_SrcW - V_RightSliceW);
            int bSrcY = (int)(V_SrcH - V_BottomSliceH);

            DrawPatch(0, 0, ls, ts, 0, 0, (int)V_LeftSlice, (int)V_TopSlice);
            DrawPatch(ls, 0, mw, ts, (int)V_LeftSlice, 0, srcMidW, (int)V_TopSlice);
            DrawPatch(outW - rs, 0, rs, ts, rSrcX, 0, (int)V_RightSliceW, (int)V_TopSlice);

            DrawPatch(0, ts, ls, mh, 0, (int)V_TopSlice, (int)V_LeftSlice, srcMidH);
            DrawPatch(ls, ts, mw, mh, (int)V_LeftSlice, (int)V_TopSlice, srcMidW, srcMidH);
            DrawPatch(outW - rs, ts, rs, mh, rSrcX, (int)V_TopSlice, (int)V_RightSliceW, srcMidH);

            DrawPatch(0, outH - bs, ls, bs, 0, bSrcY, (int)V_LeftSlice, (int)V_BottomSliceH);
            DrawPatch(ls, outH - bs, mw, bs, (int)V_LeftSlice, bSrcY, srcMidW, (int)V_BottomSliceH);
            DrawPatch(outW - rs, outH - bs, rs, bs, rSrcX, bSrcY, (int)V_RightSliceW, (int)V_BottomSliceH);

            int inset = Math.Max(0, cfg.CutoutInset);
            var hole = new Rectangle(
                leftArt + inset,
                topArt + inset,
                Math.Max(8, cand.Width - inset * 2),
                Math.Max(8, cand.Height - inset * 2));
            PunchRoundedHole(g, hole, cfg.CornerRadius);
        }

        int screenX = cand.Left - leftArt + cfg.OffsetX;
        int screenY = cand.Top - topArt + cfg.OffsetY;
        return new RenderResult(surface, screenX, screenY);
    }

    private static void PunchRoundedHole(Graphics g, Rectangle rect, int radius)
    {
        int r = Math.Clamp(radius, 0, Math.Min(rect.Width, rect.Height) / 2);
        g.CompositingMode = CompositingMode.SourceCopy;
        using var path = new GraphicsPath();
        if (r <= 1)
        {
            path.AddRectangle(rect);
        }
        else
        {
            int d = r * 2;
            path.AddArc(rect.Left, rect.Top, d, d, 180, 90);
            path.AddArc(rect.Right - d, rect.Top, d, d, 270, 90);
            path.AddArc(rect.Right - d, rect.Bottom - d, d, d, 0, 90);
            path.AddArc(rect.Left, rect.Bottom - d, d, d, 90, 90);
            path.CloseFigure();
        }
        using var clearBrush = new SolidBrush(Color.FromArgb(0, 0, 0, 0));
        g.FillPath(clearBrush, path);
        g.CompositingMode = CompositingMode.SourceOver;
    }
}
