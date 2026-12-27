// Gives the taskbar the colour of the wallpaper just behind it, and follows the wallpaper when it changes.
// Windows takes the taskbar colour from its accent palette, so this also tints Windows' own highlights.
using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using Microsoft.Win32;

static class WallpaperColor
{
    const string AccentKey = @"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Explorer\Accent";
    static string seen;
    static int busy;

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    static extern IntPtr SendMessageTimeout(IntPtr h, uint m, IntPtr w, string l, uint flags, uint ms, out IntPtr r);

    // Cheap enough for every timer tick: the picture is only opened when its path or date changes.
    public static void Check()
    {
        var path = Registry.GetValue(@"HKEY_CURRENT_USER\Control Panel\Desktop", "WallPaper", null) as string;
        if (string.IsNullOrEmpty(path) || !File.Exists(path)) return;
        string key = path + File.GetLastWriteTimeUtc(path).Ticks;
        if (key == seen || Interlocked.Exchange(ref busy, 1) == 1) return;
        ThreadPool.QueueUserWorkItem(delegate
        {
            try { Apply(BottomColor(path)); seen = key; }
            catch (Exception) { } // the picture is still being written; the next tick tries again
            finally { GC.Collect(); busy = 0; }
        });
    }

    static Color BottomColor(string path)
    {
        using (var file = File.OpenRead(path))
        using (var image = Image.FromStream(file, false, false))
        using (var small = new Bitmap(64, 4))
        using (var g = Graphics.FromImage(small))
        {
            g.InterpolationMode = InterpolationMode.HighQualityBilinear;
            int strip = Math.Max(1, image.Height / 12);
            g.DrawImage(image, new Rectangle(0, 0, 64, 4), new Rectangle(0, image.Height - strip, image.Width, strip), GraphicsUnit.Pixel);
            int r = 0, gr = 0, b = 0;
            for (int x = 0; x < 64; x++)
                for (int y = 0; y < 4; y++) { var c = small.GetPixel(x, y); r += c.R; gr += c.G; b += c.B; }
            return Color.FromArgb(r / 256, gr / 256, b / 256);
        }
    }

    static void Apply(Color c)
    {
        // Dim bright pictures until white text is readable. Scaling all three channels keeps the colour the same.
        while (Luminance(c) > 0.16) c = Color.FromArgb(c.R * 96 / 100, c.G * 96 / 100, c.B * 96 / 100);
        // Averaging washes colour out, so give a little back.
        double hue = c.GetHue(), sat = Math.Min(0.6, c.GetSaturation() * 1.4), light = Math.Max(0.1, c.GetBrightness());

        // Lightest to darkest; Windows paints the taskbar with the sixth shade.
        var shades = new[] { 0.86, 0.76, 0.66, 0.56, Math.Min(0.5, light + 0.08), light, light * 0.7 }
            .Select(l => FromHsl(hue, sat, l)).ToList();
        shades.Add(shades[3]);
        var palette = shades.SelectMany(s => new byte[] { s.R, s.G, s.B, 0 }).ToArray();
        var current = Registry.GetValue(AccentKey, "AccentPalette", null) as byte[];
        if (current != null && current.SequenceEqual(palette)) return;

        Registry.SetValue(AccentKey, "AccentPalette", palette, RegistryValueKind.Binary);
        Registry.SetValue(AccentKey, "AccentColorMenu", Abgr(shades[3]), RegistryValueKind.DWord);
        Registry.SetValue(AccentKey, "StartColorMenu", Abgr(shades[4]), RegistryValueKind.DWord);
        IntPtr r;
        SendMessageTimeout((IntPtr)0xffff, 0x1A, IntPtr.Zero, "ImmersiveColorSet", 2, 2000, out r);
    }

    static int Abgr(Color c) { return unchecked((int)(0xFF000000u | (uint)c.B << 16 | (uint)c.G << 8 | c.R)); }

    static double Luminance(Color c)
    {
        Func<byte, double> f = v => { double s = v / 255.0; return s <= 0.03928 ? s / 12.92 : Math.Pow((s + 0.055) / 1.055, 2.4); };
        return 0.2126 * f(c.R) + 0.7152 * f(c.G) + 0.0722 * f(c.B);
    }

    static Color FromHsl(double h, double s, double l)
    {
        double a = s * Math.Min(l, 1 - l);
        Func<int, int> f = n =>
        {
            double k = (n + h / 30) % 12;
            return (int)Math.Round(255 * (l - a * Math.Max(-1, Math.Min(Math.Min(k - 3, 9 - k), 1))));
        };
        return Color.FromArgb(f(0), f(8), f(4));
    }
}
