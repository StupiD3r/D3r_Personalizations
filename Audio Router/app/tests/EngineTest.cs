// Starts silent player processes, routes each to a different output, and checks Windows really moved it.
// Every player is its own exe copy, because Windows remembers outputs per exe. All run at the same time.
// "EngineTest list" only prints what is running; it changes nothing.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using AudioRouter;

static class EngineTest
{
    class Case { public string Kind, Exe; public OutputDevice Target; public Process Player; public bool Saved, Live, Restarted; }

    [MTAThread]
    static int Main(string[] args)
    {
        if (args.Contains("wasapi")) { Wasapi(); return 0; }

        var engine = new Engine();
        var snap = engine.Refresh();
        foreach (var d in snap.Devices) Console.WriteLine("OUT  {0} | {1}{2}", d.Title, d.Detail, d.IsDefault ? "  (default)" : "");
        foreach (var a in snap.Apps)
            Console.WriteLine("APP  {0} | session={1} vol={2:0.00} route={3} playing=[{4}]", a.Name, a.HasSession, a.Volume,
                Title(snap, a.RouteId), string.Join(", ", a.PlayingOn.Select(p => Title(snap, p))));
        if (args.Contains("list")) return 0;

        string self = Process.GetCurrentProcess().MainModule.FileName;
        string dir = Path.Combine(Path.GetTempPath(), "AudioRouterTest" + Process.GetCurrentProcess().Id);
        Directory.CreateDirectory(dir);
        var cases = new List<Case>();
        foreach (var kind in new[] { "wasapi" })
            foreach (var d in snap.Devices)
            {
                var c = new Case { Kind = kind, Target = d, Exe = Path.Combine(dir, kind + cases.Count + ".exe") };
                File.Copy(self, c.Exe);
                c.Player = Start(c);
                cases.Add(c);
            }
        try
        {
            Until(() => { var s = engine.Refresh(); return cases.All(c => Playing(s, c).Count > 0); });
            foreach (var c in cases) engine.Route(App(c), c.Target.Id);
            Until(() =>
            {
                var s = engine.Refresh();
                foreach (var c in cases)
                {
                    var app = s.Apps.FirstOrDefault(a => a.Path == c.Exe);
                    c.Saved |= app != null && app.RouteId == c.Target.Id;
                    c.Live |= Playing(s, c).SequenceEqual(new[] { c.Target.Id });
                }
                return cases.All(c => c.Live);
            });
            foreach (var c in cases) { c.Player.Kill(); c.Player.WaitForExit(); c.Player = Start(c); }
            Until(() =>
            {
                var s = engine.Refresh();
                foreach (var c in cases) c.Restarted |= Playing(s, c).SequenceEqual(new[] { c.Target.Id });
                return cases.All(c => c.Restarted);
            });
        }
        finally
        {
            foreach (var c in cases)
            {
                try { engine.Route(App(c), null); } catch (Exception) { }
                c.Player.Kill();
                c.Player.WaitForExit();
            }
            Directory.Delete(dir, true);
        }
        foreach (var c in cases)
            Console.WriteLine("{0}  {1,-6} -> {2}: saved={3} moved-live={4} after-restart={5}",
                c.Saved && c.Live && c.Restarted ? "PASS" : "FAIL", c.Kind, c.Target.Title, c.Saved, c.Live, c.Restarted);
        return cases.Count(c => !c.Saved || !c.Live || !c.Restarted);
    }

    static AppAudio App(Case c) { return new AppAudio { Path = c.Exe, Pids = { (uint)c.Player.Id } }; }

    static Process Start(Case c)
    {
        return Process.Start(new ProcessStartInfo(c.Exe, c.Kind) { UseShellExecute = false, CreateNoWindow = true });
    }

    static List<string> Playing(Snapshot s, Case c)
    {
        var app = s.Apps.FirstOrDefault(a => a.Path == c.Exe);
        return app == null ? new List<string>() : app.PlayingOn;
    }

    static void Until(Func<bool> done)
    {
        var clock = Stopwatch.StartNew();
        while (!done() && clock.ElapsedMilliseconds < 5000) Thread.Sleep(150);
    }

    static string Title(Snapshot s, string id)
    {
        var d = s.Devices.FirstOrDefault(x => x.Id == id);
        return id == null ? "default" : d == null ? "(disconnected)" : d.Title;
    }

    static void Wasapi()
    {
        // Reopens audio every second: Windows applies a new output when a simple app opens its next stream.
        for (int i = 0; i < 30; i++)
        {
            IMMDevice device;
            object o;
            ((IMMDeviceEnumerator)new MMDeviceEnumeratorCom()).GetDefaultAudioEndpoint(0, 1, out device);
            var iid = typeof(IAudioClient).GUID;
            Marshal.ThrowExceptionForHR(device.Activate(ref iid, 23, IntPtr.Zero, out o));
            var client = (IAudioClient)o;
            IntPtr format;
            client.GetMixFormat(out format);
            Marshal.ThrowExceptionForHR(client.Initialize(0, 0, 10000000, 0, format, IntPtr.Zero));
            Marshal.ThrowExceptionForHR(client.Start());
            Thread.Sleep(1000);
            client.Stop();
            Marshal.FinalReleaseComObject(client);
        }
    }

    [ComImport, Guid("1CB9AD4C-DBFA-4c32-B178-C2F568A703B2"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IAudioClient
    {
        [PreserveSig] int Initialize(int share, int flags, long duration, long period, IntPtr format, IntPtr session);
        void U1(); void U2(); void U3(); void U4();
        [PreserveSig] int GetMixFormat(out IntPtr format);
        void U5();
        [PreserveSig] int Start();
        [PreserveSig] int Stop();
    }
}
