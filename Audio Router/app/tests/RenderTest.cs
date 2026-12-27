// Draws the window to a PNG with sample data. Opens no window and never touches audio.
using System;
using System.Collections.Generic;
using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using AudioRouter;

static class RenderTest
{
    [STAThread]
    static void Main(string[] args)
    {
        var names = new DeviceNames(null);
        names.Set("b", "Speaker"); names.Set("c", "Headset");
        var view = new MainView(names);
        var s = new Snapshot();
        s.Devices.Add(new OutputDevice { Id = "a", Title = "Realtek HD Audio 2nd output", Detail = "Realtek(R) Audio", IsDefault = true });
        s.Devices.Add(new OutputDevice { Id = "b", Title = "Realtek(R) Audio", Detail = "Speakers" });
        s.Devices.Add(new OutputDevice { Id = "c", Title = "MU1000", Detail = "Speakers" });
        s.Devices.Add(new OutputDevice { Id = "d", Title = "1 - LC27RG50", Detail = "2- AMD High Definition Audio Device" });
        Add(s, "brave", "Brave Browser", null, true, "a", "c");
        Add(s, "discord", "Discord", "c", true, "a");
        Add(s, "dota2", "Dota 2", "b", true, "b");
        Add(s, "spotify", "Spotify", "b", true);
        Add(s, "godot", "Godot Engine", null, false);
        view.Show(s);
        view.ShowPeaks(new Dictionary<string, float> { { "dota2.exe", 0.4f }, { "brave.exe", 0.1f } });
        var root = (FrameworkElement)view.Window.Content;
        view.Window.Content = null;
        root.Resources = view.Window.Resources;
        System.Windows.Documents.TextElement.SetForeground(root, view.Window.Foreground);
        System.Windows.Documents.TextElement.SetFontFamily(root, view.Window.FontFamily);
        if (args.Length > 1) ((System.Windows.Controls.Button)view.Window.FindName("Names")).RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
        int w = (int)view.Window.Width, h = (int)view.Window.Height;
        root.Measure(new Size(w, h)); root.Arrange(new Rect(0, 0, w, h)); root.UpdateLayout();
        var bmp = new RenderTargetBitmap(w * 2, h * 2, 192, 192, PixelFormats.Pbgra32);
        bmp.Render(root);
        var png = new PngBitmapEncoder();
        png.Frames.Add(BitmapFrame.Create(bmp));
        using (var f = File.Create(args[0])) png.Save(f);
    }

    static void Add(Snapshot s, string exe, string name, string route, bool session, params string[] on)
    {
        s.Apps.Add(new AppAudio { Path = exe + ".exe", Name = name, RouteId = route, HasSession = session, PlayingOn = new List<string>(on), Volume = 0.8f });
    }
}
