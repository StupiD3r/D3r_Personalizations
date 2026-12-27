using System;
using System.Collections.Concurrent;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows;
using System.Windows.Threading;

[assembly: System.Reflection.AssemblyTitle("Audio Router")]
[assembly: System.Reflection.AssemblyProduct("Audio Router")]
[assembly: System.Reflection.AssemblyVersion("1.0.0.0")]

namespace AudioRouter
{
    // Owns the engine on one background thread, so slow audio calls never freeze the window.
    class Worker
    {
        readonly BlockingCollection<Action<Engine>> jobs = new BlockingCollection<Action<Engine>>();
        readonly MainView view;
        volatile bool visible;
        int refreshes;

        public Worker(MainView view)
        {
            this.view = view;
            var t = new Thread(Run) { IsBackground = true };
            t.SetApartmentState(ApartmentState.MTA);
            t.Start();
        }

        // While hidden there is nothing to draw, so check less often. Waiting choices still get applied.
        public void SetVisible(bool value)
        {
            visible = value;
            if (value) Do(delegate { });
        }

        public void Do(Action<Engine> job) { jobs.Add(job); }

        void Run()
        {
            Engine engine;
            try { engine = new Engine(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "app-outputs.txt")); }
            catch (Exception e)
            {
                Post(delegate { view.ShowError("This version of Windows doesn't allow per-app audio outputs: " + e.Message); });
                return;
            }
            DateTime next = DateTime.MinValue;
            while (true)
            {
                Action<Engine> job;
                if (jobs.TryTake(out job, visible ? 100 : 1000))
                {
                    try { job(engine); }
                    catch (Exception e) { Post(delegate { view.ShowError("Windows refused that change: " + e.Message); }); }
                    if (jobs.Count == 0 && next > DateTime.UtcNow.AddMilliseconds(200)) next = DateTime.UtcNow.AddMilliseconds(200);
                }
                try
                {
                    if (DateTime.UtcNow >= next)
                    {
                        next = DateTime.UtcNow.AddSeconds(visible ? 1 : 2);
                        // The app runs for days. Without this, unused Windows audio handles pile up between collections.
                        if (++refreshes % 60 == 0) GC.Collect();
                        var snap = engine.Refresh();
                        Post(delegate { view.Show(snap); });
                    }
                    if (!visible) continue;
                    var peaks = engine.Peaks();
                    Post(delegate { view.ShowPeaks(peaks); });
                }
                catch (IOException) { next = DateTime.UtcNow.AddSeconds(1); }  // choices file briefly locked; try again
                catch (COMException) { next = DateTime.UtcNow.AddSeconds(1); } // the device list changed mid-read; try again
            }
        }

        void Post(Action a) { view.Window.Dispatcher.BeginInvoke(DispatcherPriority.Normal, a); }
    }

    static class Program
    {
        [STAThread]
        static void Main()
        {
            // Opening the app again shows the panel that is already running.
            bool first;
            var showSignal = new EventWaitHandle(false, EventResetMode.AutoReset, @"Local\AudioRouter.Show", out first);
            if (!first) { showSignal.Set(); return; }

            string names = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "device-names.txt");
            var view = new MainView(new DeviceNames(names));
            var worker = new Worker(view);
            view.RouteRequested = (app, id) => worker.Do(e => e.Route(app, id));
            view.VolumeRequested = (app, v) => worker.Do(e => e.SetVolume(app.Path, v));

            var application = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
            using (var tray = new Tray(view, worker, application.Shutdown))
            {
                ThreadPool.RegisterWaitForSingleObject(showSignal,
                    delegate { view.Window.Dispatcher.BeginInvoke(new Action(tray.Open)); }, null, -1, false);
                application.Startup += delegate { tray.Open(); };
                application.Run();
            }
        }
    }
}
