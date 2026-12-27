// The icon in the notification area, and showing or hiding the panel above it.
using System;
using System.Drawing;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Windows;
using Forms = System.Windows.Forms;

namespace AudioRouter
{
    class Tray : IDisposable
    {
        const double Gap = 8;
        readonly MainView view;
        readonly Worker worker;
        readonly Forms.NotifyIcon icon;
        readonly IntPtr iconHandle;
        DateTime hiddenAt;

        [DllImport("user32.dll")]
        static extern bool DestroyIcon(IntPtr h);

        public Tray(MainView view, Worker worker, Action quit)
        {
            this.view = view;
            this.worker = worker;
            using (var s = Assembly.GetExecutingAssembly().GetManifestResourceStream("icon.png"))
            using (var image = new Bitmap(s))
            using (var small = new Bitmap(image, Forms.SystemInformation.SmallIconSize))
                iconHandle = small.GetHicon();
            icon = new Forms.NotifyIcon { Icon = Icon.FromHandle(iconHandle), Text = "Audio Router", Visible = true };
            icon.ContextMenu = new Forms.ContextMenu(new[]
            {
                new Forms.MenuItem("Open", delegate { Open(); }) { DefaultItem = true },
                new Forms.MenuItem("Quit", delegate { Hide(); quit(); }),
            });
            icon.MouseClick += delegate(object s, Forms.MouseEventArgs e)
            {
                if (e.Button != Forms.MouseButtons.Left) return;
                // Clicking the icon first takes focus from an open panel and hides it. That click means "close".
                if (DateTime.UtcNow - hiddenAt > TimeSpan.FromMilliseconds(400)) Open();
            };
            view.HideRequested = Hide;
            view.Window.Deactivated += delegate { Hide(); };
            view.Window.Closing += delegate(object s, System.ComponentModel.CancelEventArgs e)
            {
                if (Application.Current == null || Application.Current.Dispatcher.HasShutdownStarted) return;
                e.Cancel = true; // Alt+F4 hides; Quit in the icon's menu exits
                Hide();
            };
        }

        public void Open()
        {
            var area = SystemParameters.WorkArea;
            view.Window.Left = area.Right - view.Window.Width - Gap;
            view.Window.Top = area.Bottom - view.Window.Height - Gap;
            view.Window.Show();
            view.Window.Activate();
            worker.SetVisible(true);
        }

        void Hide()
        {
            if (!view.Window.IsVisible) return;
            hiddenAt = DateTime.UtcNow;
            view.BeforeHide();
            view.Window.Hide();
            worker.SetVisible(false);
        }

        public void Dispose()
        {
            icon.Visible = false;
            icon.Dispose();
            DestroyIcon(iconHandle);
        }
    }
}
