// The small panel: one row per app, with an output picker and a volume slider.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;

namespace AudioRouter
{
    public class MainView
    {
        const double NameWidth = 136;
        static readonly string[] Palette = { "#F0B73A", "#4CC2B0", "#F27D65", "#A99BF5", "#8CC65A", "#EE8DC0" };
        static readonly Brush Quiet = Paint("#A9AEA8"), Text = Paint("#ECEDE6"), Warn = Paint("#F0B73A"), Line = Paint("#323733");

        class Row
        {
            public AppAudio App;
            public Grid View;
            public TextBlock Status;
            public Rectangle Meter;
            public ComboBox Output;
            public Slider Volume;
            public DateTime RouteHold, VolumeHold;
            public bool Updating;
        }

        public readonly Window Window;
        public Action<AppAudio, string> RouteRequested = delegate { };
        public Action<AppAudio, float> VolumeRequested = delegate { };
        public Action HideRequested = delegate { };

        readonly StackPanel rowsPanel;
        readonly ScrollViewer scroll;
        readonly TextBlock error;
        readonly Button namesButton;
        readonly DeviceNames names;
        readonly Dictionary<string, Row> rows = new Dictionary<string, Row>();
        readonly Dictionary<string, ImageSource> icons = new Dictionary<string, ImageSource>();
        List<OutputDevice> devices = new List<OutputDevice>();
        string deviceKey, orderKey;
        Action saveNames; // set while the rename page is open

        public MainView(DeviceNames names)
        {
            this.names = names;
            using (var s = Assembly.GetExecutingAssembly().GetManifestResourceStream("Window.xaml"))
                Window = (Window)XamlReader.Load(s);
            rowsPanel = (StackPanel)Window.FindName("Rows");
            scroll = (ScrollViewer)Window.FindName("Scroll");
            error = (TextBlock)Window.FindName("Error");
            namesButton = (Button)Window.FindName("Names");
            namesButton.Click += delegate { if (saveNames == null) OpenNames(); else CloseNames(); };
            ((Button)Window.FindName("Hide")).Click += delegate { HideRequested(); };
            Window.KeyDown += delegate(object s, KeyEventArgs e) { if (e.Key == Key.Escape) HideRequested(); };
        }

        public void ShowError(string message) { error.Text = message; error.Visibility = Visibility.Visible; }

        public void ClearError() { error.Visibility = Visibility.Collapsed; }

        public void Show(Snapshot snap)
        {
            if (saveNames != null) return;
            string key = string.Join("|", snap.Devices.Select(d => d.Id + d.IsDefault));
            if (key != deviceKey)
            {
                if (rows.Values.Any(r => r.Output.IsDropDownOpen)) return; // don't pull the list from under the mouse
                deviceKey = key;
                devices = snap.Devices;
                rows.Clear();
                orderKey = null;
            }
            foreach (var gone in rows.Keys.Where(k => snap.Apps.All(a => a.Path != k)).ToList()) rows.Remove(gone);
            foreach (var app in snap.Apps)
            {
                Row row;
                if (!rows.TryGetValue(app.Path, out row)) rows[app.Path] = row = BuildRow(app);
                Update(row, app);
            }
            string order = string.Join("|", snap.Apps.Select(a => a.Path));
            if (order == orderKey || rows.Values.Any(r => r.Output.IsDropDownOpen)) return;
            orderKey = order;
            rowsPanel.Children.Clear();
            foreach (var a in snap.Apps) rowsPanel.Children.Add(rows[a.Path].View);
            if (snap.Apps.Count == 0)
                rowsPanel.Children.Add(new TextBlock { Text = "No apps are open. Start one and it will appear here.", Foreground = Quiet, Margin = new Thickness(0, 12, 0, 0), TextWrapping = TextWrapping.Wrap });
        }

        public void ShowPeaks(Dictionary<string, float> peaks)
        {
            foreach (var row in rows)
            {
                float p;
                peaks.TryGetValue(row.Key, out p);
                row.Value.Meter.Width = Math.Min(1, Math.Sqrt(p)) * (NameWidth - 40);
            }
        }

        Brush ColorOf(int index) { return Paint(Palette[index % Palette.Length]); }

        string NameOf(OutputDevice d) { return names.Get(d.Id) ?? d.Title; }

        string NameOf(string id)
        {
            var d = devices.FirstOrDefault(x => x.Id == id);
            return d == null ? "a disconnected output" : NameOf(d);
        }

        // The rename page takes the place of the app list until you click Done.
        void OpenNames()
        {
            if (devices.Count == 0) return;
            var boxes = new Dictionary<OutputDevice, TextBox>();
            rowsPanel.Children.Clear();
            for (int i = 0; i < devices.Count; i++)
            {
                var d = devices[i];
                var row = new Grid { Height = 36 };
                row.ColumnDefinitions.Add(new ColumnDefinition());
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(160) });
                row.Children.Add(new TextBlock { Text = d.Title, ToolTip = d.Title + "\n" + d.Detail, Foreground = ColorOf(i), VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(0, 0, 10, 0) });
                var box = new TextBox { Text = NameOf(d), MaxLength = 24, Padding = new Thickness(6, 3, 6, 3), VerticalAlignment = VerticalAlignment.Center, Background = Paint("#171917"), Foreground = Text, CaretBrush = Text, BorderBrush = Paint("#565C57") };
                AutomationProperties.SetName(box, "Name for " + d.Title);
                box.KeyDown += delegate(object s, KeyEventArgs e) { if (e.Key == Key.Enter) CloseNames(); };
                Grid.SetColumn(box, 1);
                row.Children.Add(box);
                rowsPanel.Children.Add(row);
                boxes[d] = box;
            }
            saveNames = delegate
            {
                foreach (var b in boxes)
                {
                    string name = b.Value.Text.Trim();
                    names.Set(b.Key.Id, name == b.Key.Title ? "" : name);
                }
            };
            namesButton.Content = "Done";
            scroll.ScrollToTop();
            boxes[devices[0]].Focus();
        }

        // Leave nothing half open: an open list would stay on screen without the panel, and typed names would be lost.
        public void BeforeHide()
        {
            foreach (var r in rows.Values) r.Output.IsDropDownOpen = false;
            CloseNames();
        }

        void CloseNames()
        {
            if (saveNames == null) return;
            ClearError();
            try { saveNames(); }
            catch (IOException e) { ShowError("Couldn't save the names: " + e.Message); }
            catch (UnauthorizedAccessException) { ShowError("Couldn't save the names. Move Audio Router to a folder you can write to."); }
            saveNames = null;
            namesButton.Content = "Rename outputs";
            var last = devices;
            var apps = rows.Values.Select(r => r.App).ToList();
            deviceKey = null; // rebuild every row with the new names
            scroll.ScrollToTop();
            Show(new Snapshot { Devices = last, Apps = apps });
        }

        Row BuildRow(AppAudio app)
        {
            var row = new Row { App = app, View = new Grid { Height = 42 } };
            row.View.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(NameWidth) });
            row.View.ColumnDefinitions.Add(new ColumnDefinition());
            row.View.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(84) });
            var rule = new Border { BorderBrush = Line, BorderThickness = new Thickness(0, 0, 0, 1) };
            Grid.SetColumnSpan(rule, 3);
            row.View.Children.Add(rule);

            var info = new DockPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 10, 0) };
            var icon = new Image { Source = IconOf(app.Path), Width = 20, Height = 20, Margin = new Thickness(0, 0, 8, 0) };
            DockPanel.SetDock(icon, Dock.Left);
            info.Children.Add(icon);
            var words = new StackPanel();
            words.Children.Add(new TextBlock { Text = app.Name, TextTrimming = TextTrimming.CharacterEllipsis, ToolTip = app.Name });
            row.Status = new TextBlock { FontSize = 11, Foreground = Quiet, TextTrimming = TextTrimming.CharacterEllipsis };
            words.Children.Add(row.Status);
            row.Meter = new Rectangle { Height = 2, Width = 0, HorizontalAlignment = HorizontalAlignment.Left };
            words.Children.Add(row.Meter);
            info.Children.Add(words);
            row.View.Children.Add(info);

            row.Output = new ComboBox { Height = 26, VerticalAlignment = VerticalAlignment.Center };
            AutomationProperties.SetName(row.Output, app.Name + " output");
            row.Output.Items.Add(Item("", "Default", "Follows the Windows default output", Text));
            for (int i = 0; i < devices.Count; i++)
                row.Output.Items.Add(Item(devices[i].Id, NameOf(devices[i]), devices[i].Title + "\n" + devices[i].Detail, ColorOf(i)));
            row.Output.SelectionChanged += delegate
            {
                var item = (ComboBoxItem)row.Output.SelectedItem;
                if (row.Updating || item == null) return;
                row.RouteHold = DateTime.UtcNow.AddSeconds(1.5);
                row.Meter.Fill = item.Foreground;
                ClearError();
                RouteRequested(row.App, (string)item.Tag == "" ? null : (string)item.Tag);
            };
            // A closed picker would otherwise change the output when you scroll past it.
            row.Output.PreviewMouseWheel += delegate(object s, MouseWheelEventArgs e)
            {
                if (row.Output.IsDropDownOpen) return;
                e.Handled = true;
                scroll.ScrollToVerticalOffset(scroll.VerticalOffset - e.Delta / 3.0);
            };
            Grid.SetColumn(row.Output, 1);
            row.View.Children.Add(row.Output);

            row.Volume = new Slider { Style = (Style)Window.FindResource("Volume"), Maximum = 1, SmallChange = 0.02, LargeChange = 0.1, IsMoveToPointEnabled = true, Margin = new Thickness(10, 0, 4, 0), VerticalAlignment = VerticalAlignment.Center };
            AutomationProperties.SetName(row.Volume, app.Name + " volume");
            row.Volume.ValueChanged += delegate
            {
                row.Volume.ToolTip = "Volume " + Math.Round(row.Volume.Value * 100) + "%";
                if (row.Updating) return;
                row.VolumeHold = DateTime.UtcNow.AddSeconds(1.5);
                VolumeRequested(row.App, (float)row.Volume.Value);
            };
            Grid.SetColumn(row.Volume, 2);
            row.View.Children.Add(row.Volume);
            return row;
        }

        static ComboBoxItem Item(string id, string name, string tip, Brush color)
        {
            return new ComboBoxItem { Tag = id, Content = name, ToolTip = tip, Foreground = color };
        }

        // Hold times stop a snapshot taken just before a click from undoing it on screen.
        void Update(Row row, AppAudio app)
        {
            row.App = app;
            if (DateTime.UtcNow > row.RouteHold && !row.Output.IsDropDownOpen)
            {
                row.Updating = true;
                var chosen = row.Output.Items.Cast<ComboBoxItem>().FirstOrDefault(i => (string)i.Tag == (app.RouteId ?? ""));
                row.Output.SelectedItem = chosen;
                row.Meter.Fill = chosen == null ? Quiet : chosen.Foreground;
                row.Updating = false;
            }
            row.Volume.IsEnabled = app.HasSession;
            if (DateTime.UtcNow > row.VolumeHold)
            {
                row.Updating = true;
                row.Volume.Value = app.Volume;
                row.Updating = false;
            }

            var target = app.RouteId ?? devices.Where(d => d.IsDefault).Select(d => d.Id).FirstOrDefault();
            string where = string.Join(", ", app.PlayingOn.Select(NameOf));
            bool stuck = app.PlayingOn.Count > 0 && !app.PlayingOn.Contains(target) && DateTime.UtcNow > row.RouteHold && !IsBrowser(app.Path);
            string text, tip = null;
            if (app.RouteId != null && devices.All(d => d.Id != app.RouteId)) text = "Disconnected";
            else if (app.Waiting) { text = "Waiting for sound"; tip = "Switches when this app first plays sound. Keep Audio Router running until then."; }
            else if (app.Muted) text = "Muted in Windows";
            else if (stuck)
            {
                text = "Not switched yet";
                tip = "Still playing on " + where + ". It switches the next time it reopens its audio.\nTo force that, change the output in the app's own sound settings, then set it back to Default.";
            }
            else if (app.PlayingOn.Count > 0) { text = "Playing"; tip = "Playing on " + where; }
            else text = app.HasSession ? "Silent" : "No sound yet";
            row.Status.Text = text;
            row.Status.ToolTip = tip;
            row.Status.Foreground = stuck ? Warn : Quiet;
        }

        // Routed tabs make a browser play on several outputs at once, which is expected.
        static bool IsBrowser(string path)
        {
            return new[] { "brave", "opera", "chrome", "msedge", "vivaldi" }.Contains(System.IO.Path.GetFileNameWithoutExtension(path).ToLowerInvariant());
        }

        ImageSource IconOf(string path)
        {
            ImageSource image;
            if (icons.TryGetValue(path, out image)) return image;
            try
            {
                using (var icon = System.Drawing.Icon.ExtractAssociatedIcon(path))
                    image = Imaging.CreateBitmapSourceFromHIcon(icon.Handle, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
            }
            catch (Exception) { image = null; } // an app without a readable icon still gets a row
            return icons[path] = image;
        }

        static Brush Paint(string hex)
        {
            var b = new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex));
            b.Freeze();
            return b;
        }
    }

    // Your own names for outputs, kept in a text file next to the app.
    public class DeviceNames
    {
        readonly string file;
        readonly Dictionary<string, string> map = new Dictionary<string, string>();

        public DeviceNames(string file)
        {
            this.file = file;
            if (file == null || !File.Exists(file)) return;
            foreach (var line in File.ReadAllLines(file))
            {
                int tab = line.IndexOf('\t');
                if (tab > 0) map[line.Substring(0, tab)] = line.Substring(tab + 1);
            }
        }

        public string Get(string id) { string n; return map.TryGetValue(id, out n) ? n : null; }

        public void Set(string id, string name)
        {
            if (name == "") map.Remove(id); else map[id] = name;
            if (file != null) File.WriteAllLines(file, map.Select(p => p.Key + "\t" + p.Value));
        }
    }
}
