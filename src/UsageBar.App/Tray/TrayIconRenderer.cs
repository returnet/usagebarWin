using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.Runtime.InteropServices;
using UsageBar.App.UI;
using UsageBar.Core.Logic;
using UsageBar.Core.Models;

namespace UsageBar.App.Tray
{
    public static class TrayIconRenderer
    {
        [DllImport("user32.dll")]
        private static extern int GetSystemMetrics(int nIndex);

        private const int SM_CXSMICON = 49;

        public static int RecommendedIconSize()
        {
            try
            {
                int sz = GetSystemMetrics(SM_CXSMICON);
                if (sz >= 16 && sz <= 64) return sz;
            }
            catch { }
            return 32;
        }

        public static Bitmap RenderIconBitmap(
            int size,
            IList<UsageRow> rows,
            IList<string> presentAgents,
            IList<string> absentAgents,
            AppSettings settings,
            bool dark)
        {
            Bitmap bmp = new Bitmap(size, size, PixelFormat.Format32bppArgb);
            using (Graphics g = Graphics.FromImage(bmp))
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
                g.Clear(Color.Transparent);

                string style = settings.IconStyle;
                if (style == "vbars" || style == "hbars")
                {
                    DrawBars(g, 0, 0, size, size, style, rows, presentAgents, settings.IconColor, dark);
                }
                else
                {
                    DrawPercentBadge(g, 0, 0, size, size, style, rows, presentAgents, absentAgents, settings, dark);
                }
            }
            return bmp;
        }

        public static Icon CreateTrayIcon(
            int size,
            IList<UsageRow> rows,
            IList<string> presentAgents,
            IList<string> absentAgents,
            AppSettings settings,
            bool dark)
        {
            using (Bitmap bmp = RenderIconBitmap(size, rows, presentAgents, absentAgents, settings, dark))
            {
                return CreateDib32Icon(bmp);
            }
        }

        /// <summary>
        /// Encodes a 32bpp ARGB Bitmap into an uncompressed BMP-in-ICO stream.
        /// Avoids Bitmap.GetHicon()'s double-premultiplied alpha bug on semi-transparent pixels.
        /// </summary>
        public static Icon CreateDib32Icon(Bitmap bmp)
        {
            int w = bmp.Width;
            int h = bmp.Height;
            int maskStride = ((w + 31) / 32) * 4;
            byte[] andBytes = new byte[maskStride * h];
            byte[] xorBytes = new byte[w * h * 4];

            Rectangle rect = new Rectangle(0, 0, w, h);
            BitmapData bd = bmp.LockBits(rect, ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
            try
            {
                for (int y = 0; y < h; y++)
                {
                    IntPtr srcRow = new IntPtr(bd.Scan0.ToInt64() + (long)(h - 1 - y) * bd.Stride);
                    Marshal.Copy(srcRow, xorBytes, y * w * 4, w * 4);
                }
            }
            finally
            {
                bmp.UnlockBits(bd);
            }

            // Build 1-bit AND mask for completely transparent pixels (defensive for older shells)
            for (int y = 0; y < h; y++)
            {
                int rowOffset = y * w * 4;
                int maskRowOffset = y * maskStride;
                for (int x = 0; x < w; x++)
                {
                    byte alpha = xorBytes[rowOffset + x * 4 + 3];
                    if (alpha == 0)
                    {
                        andBytes[maskRowOffset + (x >> 3)] |= (byte)(0x80 >> (x & 7));
                    }
                }
            }

            int imageSize = 40 + xorBytes.Length + andBytes.Length;
            using (System.IO.MemoryStream ms = new System.IO.MemoryStream(22 + imageSize))
            using (System.IO.BinaryWriter bw = new System.IO.BinaryWriter(ms))
            {
                // ICONDIR
                bw.Write((ushort)0);
                bw.Write((ushort)1); // ICO
                bw.Write((ushort)1); // 1 image

                // ICONDIRENTRY
                bw.Write((byte)(w >= 256 ? 0 : w));
                bw.Write((byte)(h >= 256 ? 0 : h));
                bw.Write((byte)0);
                bw.Write((byte)0);
                bw.Write((ushort)1); // color planes
                bw.Write((ushort)32); // bits per pixel
                bw.Write((uint)imageSize);
                bw.Write((uint)22);

                // BITMAPINFOHEADER
                bw.Write((uint)40);
                bw.Write((int)w);
                bw.Write((int)(h * 2)); // XOR + AND height
                bw.Write((ushort)1);
                bw.Write((ushort)32);
                bw.Write((uint)0); // BI_RGB
                bw.Write((uint)(xorBytes.Length + andBytes.Length));
                bw.Write((int)0);
                bw.Write((int)0);
                bw.Write((uint)0);
                bw.Write((uint)0);

                bw.Write(xorBytes);
                bw.Write(andBytes);
                bw.Flush();

                ms.Position = 0;
                return new Icon(ms);
            }
        }

        public static void DrawBars(
            Graphics g,
            float ox,
            float oy,
            float width,
            float height,
            string style,
            IList<UsageRow> rows,
            IList<string> presentAgents,
            bool colored,
            bool dark)
        {
            int n = presentAgents != null ? presentAgents.Count : 0;
            if (n == 0)
            {
                float d = Math.Min(width, height) * 0.58f;
                Color ringCol = dark ? Color.FromArgb(200, 242, 242, 244) : Color.FromArgb(200, 28, 28, 30);
                using (Pen p = new Pen(ringCol, Math.Max(1.6f, width / 11f)))
                {
                    g.DrawEllipse(p, ox + (width - d) / 2f, oy + (height - d) / 2f, d, d);
                }
                return;
            }
            if (n > 3) n = 3;

            Color trackCol = dark
                ? Color.FromArgb(115, 255, 255, 255)
                : Color.FromArgb(95, 0, 0, 0);
            Color monoFill = dark ? Color.FromArgb(245, 245, 247) : Color.FromArgb(24, 24, 26);

            // Both styles are the same layout: "across" spaces the bars, "along" is the fill direction.
            bool vertical = style == "vbars";
            float across = vertical ? width : height;
            float padAcross, padAlong, gap, thick;
            if (Math.Abs(width - height) < 0.5f && n == 3)
            {
                // Whole pixels keep three bars crisp on the small square tray icon.
                int sz = (int)Math.Round(width);
                gap = Math.Max(1f, (float)Math.Round(sz / 16f));
                padAlong = gap;
                thick = (float)Math.Floor((sz - gap * 2f - gap * 2f) / 3f);
                padAcross = (sz - (thick * 3f + gap * 2f)) / 2f;
            }
            else
            {
                padAcross = across * (vertical ? 0.08f : 0.14f);
                padAlong = vertical ? height * 0.08f : width * 0.06f;
                float avail = across - padAcross * 2f;
                gap = Math.Max(1f, avail * (vertical ? 0.12f : 0.16f));
                thick = (avail - gap * (n - 1)) / n;
                if (n == 1) thick = avail * (vertical ? 0.45f : 0.42f);
                padAcross = (across - (thick * n + gap * (n - 1))) / 2f;
            }
            float length = (vertical ? height : width) - padAlong * 2f;
            float rad = Math.Min(thick / 2f, Math.Max(1.2f, thick * 0.35f));

            for (int i = 0; i < n; i++)
            {
                string ag = presentAgents[i];
                int idx = SummaryLogic.LowestIndex(rows, presentAgents, ag);
                double v = idx >= 0 ? rows[idx].Remaining : -1;
                float offset = padAcross + i * (thick + gap);
                RectangleF track = vertical
                    ? new RectangleF(ox + offset, oy + padAlong, thick, length)
                    : new RectangleF(ox + padAlong, oy + offset, length, thick);
                FillRoundedRect(g, track, rad, trackCol);

                if (v > 0)
                {
                    float filled = (float)(length * Math.Min(100.0, v) / 100.0);
                    filled = Math.Min(length, Math.Max(filled, Math.Max(2f, thick * 0.65f)));
                    RectangleF fill = vertical
                        ? new RectangleF(track.X, oy + padAlong + length - filled, thick, filled)
                        : new RectangleF(track.X, track.Y, filled, thick);
                    FillRoundedRect(g, fill, rad, colored ? Palette.DrawingTone(ag, dark) : monoFill);
                }
            }
        }

        private static void DrawPercentBadge(
            Graphics g,
            float ox,
            float oy,
            float width,
            float height,
            string style,
            IList<UsageRow> rows,
            IList<string> presentAgents,
            IList<string> absentAgents,
            AppSettings settings,
            bool dark)
        {
            PercentChoice sel = SummaryLogic.PercentSelection(rows, presentAgents, absentAgents, settings, style, settings.PaceDelta);
            bool colored = settings.IconColor;
            Color mono = dark ? Color.FromArgb(245, 245, 247) : Color.FromArgb(24, 24, 26);

            string text = "\u2013";
            Color accent = dark ? Color.FromArgb(165, 245, 245, 247) : Color.FromArgb(165, 24, 24, 26);
            Color numColor = mono;

            if (sel.Index >= 0)
            {
                UsageRow r = rows[sel.Index];
                accent = colored ? Palette.DrawingTone(r.Key, dark) : mono;

                if (sel.Delta.HasValue)
                {
                    long roundedDelta = RowModel.RoundAwayFromZero(sel.Delta.Value);
                    if (roundedDelta > 0) text = "+" + roundedDelta;
                    else if (roundedDelta < 0) text = "\u2212" + (-roundedDelta);
                    else text = "0";
                    if (colored && roundedDelta < 0)
                    {
                        numColor = Palette.DrawingTone(r.Remaining <= 5 ? "critT" : "warnT", dark);
                    }
                }
                else
                {
                    long rem = RowModel.RoundAwayFromZero(r.Remaining);
                    text = rem.ToString(System.Globalization.CultureInfo.InvariantCulture);
                    if (r.State == "warn" || r.State == "crit")
                    {
                        accent = colored ? Palette.DrawingTone(r.State, dark) : mono;
                    }
                }
            }

            // The state/agent color is a thin frame, leaving everything inside it to the number.
            float frame = Math.Max(1f, (float)Math.Round(width / 16f));
            RectangleF edge = new RectangleF(ox + frame / 2f, oy + frame / 2f, width - frame, height - frame);
            using (GraphicsPath path = RoundedRectPath(edge, width * 0.16f))
            using (Pen pen = new Pen(accent, frame))
            {
                g.DrawPath(pen, path);
            }

            float pad = frame + 1f; // keep at least one clear pixel inside the frame
            DrawFittedText(g, text, numColor, new RectangleF(ox + pad, oy + pad, width - pad * 2f, height - pad * 2f));
        }

        // Scales the glyph outlines uniformly to the largest size that fits the box.
        private static void DrawFittedText(Graphics g, string text, Color color, RectangleF box)
        {
            using (FontFamily family = new FontFamily("Segoe UI"))
            using (GraphicsPath glyphs = new GraphicsPath())
            using (GraphicsPath digit = new GraphicsPath())
            using (Brush brush = new SolidBrush(color))
            using (Matrix fit = new Matrix())
            {
                glyphs.AddString(text, family, (int)FontStyle.Bold, 100f, PointF.Empty, StringFormat.GenericTypographic);
                digit.AddString("0", family, (int)FontStyle.Bold, 100f, PointF.Empty, StringFormat.GenericTypographic);
                RectangleF ink = glyphs.GetBounds();

                // Height comes from a digit so that the "no data" dash keeps its proportions.
                float scale = Math.Min(box.Height / digit.GetBounds().Height, box.Width / ink.Width);

                fit.Translate(box.X + box.Width / 2f, box.Y + box.Height / 2f);
                fit.Scale(scale, scale);
                fit.Translate(-(ink.X + ink.Width / 2f), -(ink.Y + ink.Height / 2f));
                glyphs.Transform(fit);
                g.FillPath(brush, glyphs);
            }
        }

        public static void RenderIconSheet(string outPath)
        {
            List<UsageRow> sampleRows = new List<UsageRow>
            {
                RowModel.MakeRowNumeric("Claude", "7d", 38, 100000 + 300000, 100000, 100000),
                RowModel.MakeRowNumeric("Codex", "7d", 57, 100000 + 200000, 100000, 100000),
                RowModel.MakeRowNumeric("agy Gemini", "7d", 17, 100000 + 500000, 100000, 100000)
            };
            // Adjust paces to match upstream docs/images/icons.png feel (-8%p, +12%p)
            sampleRows[0].Pace = 50; // remaining 62 -> +12%p
            sampleRows[0].State = "ok";
            sampleRows[1].Pace = 51; // remaining 43 -> -8%p
            sampleRows[1].State = "warn";
            sampleRows[2].Pace = 80; // remaining 83 -> +3%p
            sampleRows[2].State = "ok";

            List<string> present = new List<string> { "Claude", "Codex", "Agy" };
            List<string> absent = new List<string>();

            int width = 440;
            int height = 124;
            using (Bitmap bmp = new Bitmap(width, height, PixelFormat.Format32bppArgb))
            using (Graphics g = Graphics.FromImage(bmp))
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
                g.Clear(Color.Transparent);

                bool[][] variants = new[]
                {
                    new[] { true, false },
                    new[] { true, true },
                    new[] { false, false },
                    new[] { false, true }
                };

                string[] styles = new[] { "vbars", "hbars", "lowest", "agent", "lowest", "agent" };
                bool[] deltas = new[] { false, false, false, false, true, true };

                int rowY = 0;
                for (int v = 0; v < variants.Length; v++)
                {
                    bool colored = variants[v][0];
                    bool dark = variants[v][1];
                    Color bg = dark ? Color.FromArgb(30, 30, 32) : Color.FromArgb(236, 236, 238);
                    using (Brush bgBrush = new SolidBrush(bg))
                    {
                        g.FillRectangle(bgBrush, 0, rowY, width, 31);
                    }

                    int x = 16;
                    for (int s = 0; s < styles.Length; s++)
                    {
                        string st = styles[s];
                        bool showDelta = deltas[s];
                        if (st == "vbars" || st == "hbars")
                        {
                            float w = st == "vbars" ? 20f : 24f;
                            DrawBars(g, x, rowY + 6, w, 19, st, sampleRows, present, colored, dark);
                            x += 60;
                        }
                        else
                        {
                            AppSettings set = new AppSettings();
                            set.IconStyle = st;
                            set.IconColor = colored;
                            set.PaceDelta = showDelta;
                            set.AgentOrder = new List<string> { "Claude", "Codex", "Agy" };
                            DrawInlinePercentLabel(g, x, rowY + 5, 72, 21, st, showDelta, sampleRows, present, absent, set, dark);
                            x += 76;
                        }
                    }
                    rowY += 31;
                }

                bmp.Save(outPath, ImageFormat.Png);
            }
        }

        private static void DrawInlinePercentLabel(
            Graphics g, float x, float y, float w, float h,
            string style, bool showDelta,
            IList<UsageRow> rows, IList<string> present, IList<string> absent,
            AppSettings settings, bool dark)
        {
            PercentChoice sel = SummaryLogic.PercentSelection(rows, present, absent, settings, style, showDelta);
            if (sel.Index < 0) return;
            UsageRow r = rows[sel.Index];
            bool colored = settings.IconColor;
            Color glyphColor = colored ? Palette.DrawingTone(r.Key, dark) : (dark ? Color.White : Color.Black);
            Color textColor = dark ? Color.FromArgb(245, 245, 247) : Color.FromArgb(20, 20, 22);

            string glyph = "\u25CF";
            string numText;
            if (sel.Delta.HasValue)
            {
                numText = UsageBar.Core.Localization.Strings.DeltaText(sel.Delta.Value);
                if (colored && RowModel.RoundAwayFromZero(sel.Delta.Value) < 0)
                {
                    textColor = Palette.DrawingTone(r.Remaining <= 5 ? "critT" : "warnT", dark);
                }
            }
            else
            {
                if (r.State == "warn" || r.State == "crit")
                {
                    glyph = "\u25B2";
                    glyphColor = colored ? Palette.DrawingTone(r.State, dark) : (dark ? Color.White : Color.Black);
                }
                numText = UsageBar.Core.Localization.Strings.PctText(r.Remaining);
            }

            using (Font gf = new Font("Segoe UI Symbol", 11f, FontStyle.Regular, GraphicsUnit.Pixel))
            using (Font nf = new Font("Segoe UI", 12.5f, FontStyle.Bold, GraphicsUnit.Pixel))
            using (Brush gb = new SolidBrush(glyphColor))
            using (Brush nb = new SolidBrush(textColor))
            {
                g.DrawString(glyph, gf, gb, x, y + 3f);
                g.DrawString(numText, nf, nb, x + 13f, y + 2f);
            }
        }

        private static void FillRoundedRect(Graphics g, RectangleF rect, float radius, Color color)
        {
            if (rect.Width <= 0 || rect.Height <= 0) return;
            using (GraphicsPath path = RoundedRectPath(rect, radius))
            using (Brush brush = new SolidBrush(color))
            {
                g.FillPath(brush, path);
            }
        }

        private static GraphicsPath RoundedRectPath(RectangleF rect, float radius)
        {
            float d = radius * 2f;
            if (d > rect.Width) d = rect.Width;
            if (d > rect.Height) d = rect.Height;
            GraphicsPath path = new GraphicsPath();
            if (d <= 0.1f)
            {
                path.AddRectangle(rect);
                return path;
            }
            path.AddArc(rect.X, rect.Y, d, d, 180, 90);
            path.AddArc(rect.Right - d, rect.Y, d, d, 270, 90);
            path.AddArc(rect.Right - d, rect.Bottom - d, d, d, 0, 90);
            path.AddArc(rect.X, rect.Bottom - d, d, d, 90, 90);
            path.CloseFigure();
            return path;
        }
    }
}
