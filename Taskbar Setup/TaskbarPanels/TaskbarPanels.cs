// Clips the Windows 10 taskbar into three floating rounded panels: Start, apps, tray + clock.
// Changes nothing permanently: "TaskbarPanels.exe --off" stops it and restores the plain bar.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;
using Accessibility;

static class TaskbarPanels
{
    const int Gap = 3, Side = 6, Pad = 5, Radius = 14; // at 100% scale; Radius is the corner ellipse size

    [StructLayout(LayoutKind.Sequential)] struct RECT { public int L, T, R, B; }
    delegate void WinEventProc(IntPtr hook, uint ev, IntPtr hwnd, int obj, int child, uint thread, uint time);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern IntPtr FindWindow(string c, string n);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern IntPtr FindWindowEx(IntPtr p, IntPtr a, string c, string n);
    [DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr h, out RECT r);
    [DllImport("user32.dll")] static extern int SetWindowRgn(IntPtr h, IntPtr rgn, bool redraw);
    [DllImport("user32.dll")] static extern int GetWindowRgnBox(IntPtr h, out RECT r);
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
    [DllImport("user32.dll")] static extern IntPtr SetWinEventHook(uint min, uint max, IntPtr mod, WinEventProc p, uint pid, uint tid, uint flags);
    [DllImport("user32.dll")] static extern bool UnhookWinEvent(IntPtr hook);
    [DllImport("user32.dll")] static extern bool SetProcessDPIAware();
    [DllImport("gdi32.dll")] static extern IntPtr CreateRoundRectRgn(int l, int t, int r, int b, int w, int h);
    [DllImport("gdi32.dll")] static extern IntPtr CreateRectRgn(int l, int t, int r, int b);
    [DllImport("gdi32.dll")] static extern int CombineRgn(IntPtr d, IntPtr a, IntPtr b, int mode);
    [DllImport("gdi32.dll")] static extern bool DeleteObject(IntPtr o);

    [DllImport("oleacc.dll")] static extern int AccessibleObjectFromWindow(IntPtr h, uint id, ref Guid iid, [MarshalAs(UnmanagedType.Interface)] out object o);
    [DllImport("oleacc.dll")] static extern int AccessibleChildren(IAccessible p, int start, int n, [Out] object[] kids, out int got);

    static readonly AutoResetEvent Dirty = new AutoResetEvent(true);
    static EventWaitHandle quit;
    static IntPtr bar, hook, listHwnd, trayHwnd;
    static IAccessible list;
    static WinEventProc proc;
    static string last = "";
    static float scale = 1;

    [STAThread]
    static void Main(string[] args)
    {
        SetProcessDPIAware();
        bool off = args.Length > 0 && args[0] == "--off";
        bool first;
        using (var mutex = new Mutex(true, "TaskbarPanels.Instance", out first))
        {
            quit = new EventWaitHandle(false, EventResetMode.ManualReset, "TaskbarPanels.Quit");
            if (off)
            {
                if (!first)
                {
                    quit.Set();
                    try { mutex.WaitOne(5000); } catch (AbandonedMutexException) { }
                }
                Restore();
                return;
            }
            if (!first) return;
            using (var g = Graphics.FromHwnd(IntPtr.Zero)) scale = g.DpiX / 96f;

            proc = delegate(IntPtr k, uint ev, IntPtr w, int obj, int child, uint th, uint time) { if (w == listHwnd || w == trayHwnd || w == bar) Dirty.Set(); };
            var ui = new System.Windows.Forms.Timer { Interval = 2000 };
            ui.Tick += delegate { Attach(); WallpaperColor.Check(); };
            ui.Start();
            Attach();
            WallpaperColor.Check();

            var worker = new Thread(Work) { IsBackground = true };
            worker.SetApartmentState(ApartmentState.MTA);
            worker.Start();
            Application.Run();
            worker.Join(3000);
            Restore();
        }
    }

    [DllImport("user32.dll")] static extern bool SetWindowPos(IntPtr h, IntPtr after, int x, int y, int cx, int cy, uint flags);

    // Windows draws the "app is open" line at the very bottom of the bar, where the panel is clipped.
    // Lifting the app strip by the clipped amount puts that line inside the panel. Only y changes; CenterTaskbar owns x.
    static void LiftApps(IntPtr tl, IntPtr parent, int lift)
    {
        RECT a, p;
        if (!GetWindowRect(tl, out a) || !GetWindowRect(parent, out p)) return;
        if (a.T - p.T != -lift) SetWindowPos(tl, IntPtr.Zero, a.L - p.L, -lift, 0, 0, 0x4015);
    }

    static int S(int v) { return (int)Math.Round(v * scale); }

    static void Restore()
    {
        IntPtr h = FindWindow("Shell_TrayWnd", null);
        if (h == IntPtr.Zero) return;
        IntPtr sw = FindWindowEx(FindWindowEx(h, IntPtr.Zero, "ReBarWindow32", null), IntPtr.Zero, "MSTaskSwWClass", null);
        LiftApps(FindWindowEx(sw, IntPtr.Zero, "MSTaskListWClass", null), sw, 0);
        SetWindowRgn(h, IntPtr.Zero, true);
    }

    // Follows the taskbar, including after Explorer restarts. Hooks need the message loop thread.
    static void Attach()
    {
        if (quit.WaitOne(0)) { Application.ExitThread(); return; }
        IntPtr h = FindWindow("Shell_TrayWnd", null);
        if (h == bar) return;
        if (hook != IntPtr.Zero) UnhookWinEvent(hook);
        hook = IntPtr.Zero;
        bar = h;
        if (h == IntPtr.Zero) return;
        uint pid, tid = GetWindowThreadProcessId(h, out pid);
        hook = SetWinEventHook(0x8000, 0x800B, IntPtr.Zero, proc, pid, tid, 0); // create .. location change
        Dirty.Set();
    }

    static void Work()
    {
        while (!quit.WaitOne(0))
        {
            // Idle: one check every 3 s. After a taskbar change: follow it closely until it settles.
            if (Dirty.WaitOne(3000))
            {
                var t = Stopwatch.StartNew();
                while (t.ElapsedMilliseconds < 300 && !quit.WaitOne(0))
                {
                    if (Dirty.WaitOne(0) && Update()) t.Restart();
                    else Update();
                    Thread.Sleep(40);
                }
            }
            Update();
        }
    }

    static bool Update()
    {
        try
        {
            IntPtr h = FindWindow("Shell_TrayWnd", null);
            RECT b, tr;
            if (h == IntPtr.Zero || !GetWindowRect(h, out b)) return false;
            if (b.R - b.L < b.B - b.T) return false; // vertical bars are left alone
            IntPtr tray = FindWindowEx(h, IntPtr.Zero, "TrayNotifyWnd", null);
            IntPtr rebar = FindWindowEx(h, IntPtr.Zero, "ReBarWindow32", null);
            IntPtr sw = FindWindowEx(rebar, IntPtr.Zero, "MSTaskSwWClass", null);
            IntPtr tl = FindWindowEx(sw, IntPtr.Zero, "MSTaskListWClass", null);
            if (tray == IntPtr.Zero || tl == IntPtr.Zero || !GetWindowRect(tray, out tr)) return false;
            trayHwnd = tray;
            LiftApps(tl, sw, S(Gap));
            RECT rb; GetWindowRect(rebar, out rb);

            int top = S(Gap), bottom = b.B - b.T - S(Gap), width = b.R - b.L;
            var panels = new List<Rectangle>();
            int start = rb.L - b.L;
            if (start > S(Side) * 2) panels.Add(Rectangle.FromLTRB(S(Side), top, start - S(Side), bottom));

            if (list == null || tl != listHwnd)
            {
                Guid iid = typeof(IAccessible).GUID;
                object o;
                AccessibleObjectFromWindow(tl, 0xFFFFFFFC, ref iid, out o);
                list = (IAccessible)o; listHwnd = tl;
            }
            int l = int.MaxValue, r = int.MinValue, got;
            var kids = new object[list.accChildCount];
            AccessibleChildren(list, 0, kids.Length, kids, out got);
            for (int i = 0; i < got; i++)
            {
                var own = kids[i] as IAccessible;
                object id = own == null ? kids[i] : 0;
                var a = own ?? list;
                int x, y, w, ht;
                a.accLocation(out x, out y, out w, out ht, id);
                if (w < 4 || (int)a.get_accRole(id) != 43) continue; // 43 = button; hidden ones have no width
                l = Math.Min(l, x); r = Math.Max(r, x + w);
            }
            if (r > l) panels.Add(Rectangle.FromLTRB(l - b.L - S(Pad), top, r - b.L + S(Pad), bottom));
            // Show desktop button: its own full-height strip at the screen edge, so the very corner is clickable.
            IntPtr desk = FindWindowEx(tray, IntPtr.Zero, "TrayShowDesktopButtonWClass", null);
            RECT dr;
            bool hasDesk = desk != IntPtr.Zero && GetWindowRect(desk, out dr) && dr.R > dr.L;
            int trayRight = width - S(Side);
            Rectangle strip = Rectangle.Empty;
            if (hasDesk)
            {
                GetWindowRect(desk, out dr);
                strip = Rectangle.FromLTRB(dr.L - b.L, 0, width, b.B - b.T);
                trayRight = strip.Left - S(4);
            }
            panels.Add(Rectangle.FromLTRB(tr.L - b.L - S(Pad), top, trayRight, bottom));

            string key = h + "|" + strip + "|" + string.Join("|", panels);
            RECT box;
            bool intact = GetWindowRgnBox(h, out box) > 1;
            if (key == last && intact) return false;
            last = key;

            IntPtr all = IntPtr.Zero;
            foreach (var p in panels)
            {
                IntPtr one = CreateRoundRectRgn(p.Left, p.Top, p.Right + 1, p.Bottom + 1, S(Radius), S(Radius));
                if (all == IntPtr.Zero) { all = one; continue; }
                CombineRgn(all, all, one, 2);
                DeleteObject(one);
            }
            if (hasDesk)
            {
                IntPtr edge = CreateRectRgn(strip.Left, strip.Top, strip.Right, strip.Bottom);
                CombineRgn(all, all, edge, 2);
                DeleteObject(edge);
            }
            if (SetWindowRgn(h, all, true) == 0) DeleteObject(all); // on success Windows owns the region
            return true;
        }
        catch (Exception) { list = null; return false; } // taskbar is being rebuilt; retry on the next pass
    }
}
