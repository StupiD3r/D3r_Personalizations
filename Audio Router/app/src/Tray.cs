// The tray process: only an icon, so it can stay running at almost no cost. It must not use any WPF type.
using System;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;

namespace AudioRouter
{
    class Tray
    {
        readonly EventWaitHandle panelSignal = Program.PanelSignal();
        readonly ManualResetEvent stopWatching = new ManualResetEvent(false);
        Process panel;
        Thread watcher;

        [DllImport("user32.dll")]
        static extern bool AllowSetForegroundWindow(int pid);

        public static void Run()
        {
            // Opening the app again shows the panel of the one already running.
            bool first;
            var openSignal = new EventWaitHandle(false, EventResetMode.AutoReset, Program.Name("Show"), out first);
            if (!first)
            {
                AllowSetForegroundWindow(-1);
                openSignal.Set();
                return;
            }
            var tray = new Tray();
            using (var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream("icon.png"))
            using (var image = new Bitmap(stream))
            using (var small = new Bitmap(image, SystemInformation.SmallIconSize))
            using (var icon = new NotifyIcon { Icon = Icon.FromHandle(small.GetHicon()), Text = "Audio Router", Visible = true })
            {
                icon.ContextMenu = new ContextMenu(new[]
                {
                    new MenuItem("Open", delegate { tray.OpenPanel(); }) { DefaultItem = true },
                    new MenuItem("Quit", delegate { Application.Exit(); }),
                });
                icon.MouseClick += delegate(object s, MouseEventArgs e) { if (e.Button == MouseButtons.Left) tray.OpenPanel(); };
                Program.OnSignal(openSignal, tray.OpenPanel);
                tray.OpenPanel();
                Application.Run();
                icon.Visible = false;
            }
        }

        void OpenPanel()
        {
            lock (this)
            {
                if (panel != null && !panel.HasExited)
                {
                    AllowSetForegroundWindow(panel.Id);
                    panelSignal.Set();
                    return;
                }
                StopWatching(); // the panel handles waiting choices itself while it is open
                panelSignal.Reset();
                panel = Process.Start(new ProcessStartInfo(Assembly.GetExecutingAssembly().Location,
                    "panel " + Process.GetCurrentProcess().Id) { UseShellExecute = false });
                AllowSetForegroundWindow(panel.Id); // it needs focus to notice a click elsewhere
                panel.EnableRaisingEvents = true;
                panel.Exited += delegate { PanelClosed(); };
            }
        }

        void PanelClosed()
        {
            lock (this)
            {
                if (!panel.HasExited) return;
                if (panelSignal.WaitOne(0)) { OpenPanel(); return; } // clicked just as the panel was unloading
                StartWatching();
            }
        }

        // Windows only accepts an output once an app has made sound. Someone has to wait for that,
        // so check every few seconds, but only while such a choice exists.
        void StartWatching()
        {
            if (watcher != null || !File.Exists(Program.ChoicesFile)) return;
            if (!File.ReadAllLines(Program.ChoicesFile).Any(l => l.EndsWith("\twaiting"))) return;
            stopWatching.Reset();
            watcher = new Thread(Watch) { IsBackground = true };
            watcher.SetApartmentState(ApartmentState.MTA);
            watcher.Start();
        }

        void StopWatching()
        {
            if (watcher == null) return;
            stopWatching.Set();
            watcher.Join();
            watcher = null;
        }

        void Watch()
        {
            Engine engine;
            try { engine = new Engine(Program.ChoicesFile); }
            catch (Exception) { return; } // the panel reports this problem when it is opened
            while (engine.HasWaiting && !stopWatching.WaitOne(3000))
            {
                try { engine.Refresh(); }
                catch (COMException) { } // the device list changed mid-read; try again
                catch (IOException) { }
                GC.Collect(); // releases Windows audio handles
            }
        }
    }
}
