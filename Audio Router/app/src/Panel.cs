// The panel process: started by the tray icon, and gone again shortly after the panel is hidden.
using System;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;

namespace AudioRouter
{
    class Panel
    {
        const double Gap = 8;
        readonly MainView view = new MainView(new DeviceNames(Program.FileBesideApp("device-names.txt")));
        readonly Worker worker;
        // Reopening within this time is instant. After it, the panel gives its memory back.
        readonly DispatcherTimer unload = new DispatcherTimer { Interval = TimeSpan.FromSeconds(20) };
        DateTime hiddenAt;

        public static void Run(int trayPid)
        {
            // The panel is small and mostly still, so the processor draws it easily and graphics memory isn't needed.
            RenderOptions.ProcessRenderMode = RenderMode.SoftwareOnly;
            var application = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
            var panel = new Panel();
            var dispatcher = application.Dispatcher;
            Program.OnSignal(Program.PanelSignal(), () => dispatcher.BeginInvoke(new Action(panel.Toggle)));

            // Quit in the tray menu ends the tray process, and the panel follows it.
            Process tray;
            try { tray = Process.GetProcessById(trayPid); }
            catch (ArgumentException) { return; }
            tray.EnableRaisingEvents = true;
            tray.Exited += delegate { dispatcher.BeginInvoke(new Action(application.Shutdown)); };

            application.Startup += delegate { panel.Open(); };
            application.Run();
        }

        Panel()
        {
            worker = new Worker(view);
            view.RouteRequested = (app, id) => worker.Do(e => e.Route(app, id));
            view.VolumeRequested = (app, v) => worker.Do(e => e.SetVolume(app.Path, v));
            view.HideRequested = Hide;
            view.Window.Deactivated += delegate { Hide(); };
            view.Window.Closing += delegate(object s, System.ComponentModel.CancelEventArgs e)
            {
                if (Application.Current == null || Application.Current.Dispatcher.HasShutdownStarted) return;
                e.Cancel = true; // Alt+F4 hides; Quit in the icon's menu exits
                Hide();
            };
            unload.Tick += delegate { Application.Current.Shutdown(); };
        }

        // Clicking the icon first takes focus from an open panel and hides it. That click means "close".
        void Toggle()
        {
            if (DateTime.UtcNow - hiddenAt > TimeSpan.FromMilliseconds(400)) Open();
        }

        void Open()
        {
            unload.Stop();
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
            unload.Start();
        }
    }

    // Owns the engine on one background thread, so slow audio calls never freeze the window.
    class Worker
    {
        readonly BlockingCollection<Action<Engine>> jobs = new BlockingCollection<Action<Engine>>();
        readonly MainView view;
        volatile bool visible;
        int refreshes;
        bool wasSilent;

        public Worker(MainView view)
        {
            this.view = view;
            var t = new Thread(Run) { IsBackground = true };
            t.SetApartmentState(ApartmentState.MTA);
            t.Start();
        }

        // While hidden there is nothing to draw, so the thread sleeps until the panel opens again.
        public void SetVisible(bool value)
        {
            visible = value;
            if (value) Do(delegate { });
        }

        public void Do(Action<Engine> job) { jobs.Add(job); }

        void Run()
        {
            Engine engine;
            try { engine = new Engine(Program.ChoicesFile); }
            catch (Exception e)
            {
                Post(delegate { view.ShowError("This version of Windows doesn't allow per-app audio outputs: " + e.Message); });
                return;
            }
            DateTime next = DateTime.MinValue;
            while (true)
            {
                Action<Engine> job;
                if (jobs.TryTake(out job, visible ? 100 : Timeout.Infinite))
                {
                    try { job(engine); }
                    catch (Exception e) { Post(delegate { view.ShowError("Windows refused that change: " + e.Message); }); }
                    if (jobs.Count == 0 && next > DateTime.UtcNow.AddMilliseconds(200)) next = DateTime.UtcNow.AddMilliseconds(200);
                }
                if (!visible) continue;
                try
                {
                    if (DateTime.UtcNow >= next)
                    {
                        next = DateTime.UtcNow.AddSeconds(1);
                        // Without this, unused Windows audio handles pile up between collections.
                        if (++refreshes % 60 == 0) GC.Collect();
                        var snap = engine.Refresh();
                        Post(delegate { view.Show(snap); });
                    }
                    var peaks = engine.Peaks();
                    // Silence needs one update to clear the bars, then none.
                    bool silent = peaks.Values.All(p => p == 0);
                    if (!silent || !wasSilent) Post(delegate { view.ShowPeaks(peaks); });
                    wasSilent = silent;
                }
                catch (IOException) { next = DateTime.UtcNow.AddSeconds(1); }  // choices file briefly locked; try again
                catch (COMException) { next = DateTime.UtcNow.AddSeconds(1); } // the device list changed mid-read; try again
            }
        }

        void Post(Action a) { view.Window.Dispatcher.BeginInvoke(DispatcherPriority.Normal, a); }
    }
}
