using System;
using System.Windows.Media;

namespace UsageBar.App.UI
{
    public static class Palette
    {
        public static Color Rgba(byte r, byte g, byte b, byte a)
        {
            return Color.FromArgb(a, r, g, b);
        }

        public static Color Rgb(byte r, byte g, byte b)
        {
            return Color.FromArgb(255, r, g, b);
        }

        public static Color Tone(string name, bool dark)
        {
            string key = (name ?? "").ToLowerInvariant();
            if (key == "claude") return dark ? Rgb(230, 128, 92) : Rgb(196, 85, 47);
            if (key == "codex") return dark ? Rgb(77, 182, 194) : Rgb(31, 127, 140);
            if (key == "agy") return dark ? Rgb(110, 155, 255) : Rgb(53, 99, 216);
            if (key == "agy2") return dark ? Rgb(143, 162, 214) : Rgb(111, 134, 191);
            if (key == "warn") return dark ? Rgb(255, 159, 10) : Rgb(255, 149, 0);
            if (key == "warnt") return dark ? Rgb(255, 179, 64) : Rgb(154, 83, 0);
            if (key == "crit") return dark ? Rgb(255, 69, 58) : Rgb(255, 59, 48);
            if (key == "critt") return dark ? Rgb(255, 105, 97) : Rgb(196, 40, 28);
            if (key == "multiplegreen") return dark ? Rgb(82, 232, 134) : Rgb(0, 123, 53);
            if (key == "secondary") return dark ? Rgba(255, 255, 255, 160) : Rgba(0, 0, 0, 145);
            if (key == "track") return dark ? Rgba(255, 255, 255, 44) : Rgba(0, 0, 0, 28);
            if (key == "panel") return dark ? Rgba(255, 255, 255, 18) : Rgba(0, 0, 0, 13);
            if (key == "tick") return dark ? Rgba(255, 255, 255, 230) : Rgba(0, 0, 0, 220);
            if (key == "bg") return dark ? Rgb(43, 43, 45) : Rgb(245, 245, 246);
            if (key == "border") return dark ? Rgba(255, 255, 255, 32) : Rgba(0, 0, 0, 26);
            if (key == "separator") return dark ? Rgba(255, 255, 255, 34) : Rgba(0, 0, 0, 24);
            if (key == "hover") return dark ? Rgba(255, 255, 255, 24) : Rgba(0, 0, 0, 16);
            if (key == "dragbg") return dark ? Rgba(48, 48, 52, 235) : Rgba(248, 248, 250, 235);
            return dark ? Rgb(242, 242, 244) : Rgb(28, 28, 30);
        }

        public static SolidColorBrush Brush(string name, bool dark)
        {
            SolidColorBrush b = new SolidColorBrush(Tone(name, dark));
            b.Freeze();
            return b;
        }

        public static SolidColorBrush StateTextBrush(string state, bool dark)
        {
            if (state == "warn") return Brush("warnT", dark);
            if (state == "crit") return Brush("critT", dark);
            return Brush("label", dark);
        }

        public static System.Drawing.Color DrawingTone(string name, bool dark)
        {
            Color c = Tone(name, dark);
            return System.Drawing.Color.FromArgb(c.A, c.R, c.G, c.B);
        }
    }
}
