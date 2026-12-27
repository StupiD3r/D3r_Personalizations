// Talks to Windows audio: lists outputs and app sessions, and sets each app's output.
// Every COM call must happen on one MTA thread (see Worker in Program.cs).
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;

namespace AudioRouter
{
    public class OutputDevice
    {
        public string Id;
        public string Title;
        public string Detail;
        public bool IsDefault;
    }

    public class AppAudio
    {
        public string Path;
        public string Name;
        public List<uint> Pids = new List<uint>();
        public bool HasSession;
        public string RouteId;          // null = follow the Windows default
        public bool Waiting;            // chosen, but Windows only accepts it once the app makes sound
        public List<string> PlayingOn = new List<string>();
        public float Volume = 1f;
        public bool Muted;
    }

    public class Snapshot
    {
        public List<OutputDevice> Devices = new List<OutputDevice>();
        public List<AppAudio> Apps = new List<AppAudio>();
    }

    public class Engine
    {
        class Session
        {
            public string AppPath;
            public string DeviceId;
            public uint Pid;
            public bool Active;
            public object Control;
        }

        readonly IMMDeviceEnumerator enumerator = (IMMDeviceEnumerator)new MMDeviceEnumeratorCom();
        readonly PolicyConfig policy = new PolicyConfig();
        readonly Dictionary<string, string> names = new Dictionary<string, string>();
        readonly uint ownPid = (uint)Process.GetCurrentProcess().Id;
        List<Session> sessions = new List<Session>();
        readonly Stopwatch sessionAge = new Stopwatch();

        public bool IncludeSelf;

        // Windows can neither set nor report the output of an app that hasn't opened audio yet.
        // So remember each app's output, and apply a waiting choice when its first sound starts.
        class Choice { public string DeviceId; public bool Waiting; }
        readonly Dictionary<string, Choice> choices = new Dictionary<string, Choice>(StringComparer.OrdinalIgnoreCase);
        readonly string choicesFile;

        public Engine() : this(null) { }

        public Engine(string choicesFile)
        {
            this.choicesFile = choicesFile;
            if (choicesFile == null || !File.Exists(choicesFile)) return;
            foreach (var line in File.ReadAllLines(choicesFile))
            {
                var p = line.Split('\t');
                if (p.Length == 3) choices[p[0]] = new Choice { DeviceId = p[1] == "" ? null : p[1], Waiting = p[2] == "waiting" };
            }
        }

        public bool HasWaiting { get { return choices.Values.Any(c => c.Waiting); } }

        void Remember(string path, string deviceId, bool waiting)
        {
            Choice old;
            bool known = choices.TryGetValue(path, out old);
            if (known ? old.DeviceId == deviceId && old.Waiting == waiting : deviceId == null && !waiting) return;
            choices[path] = new Choice { DeviceId = deviceId, Waiting = waiting };
            if (choicesFile != null)
                File.WriteAllLines(choicesFile, choices.Select(c => c.Key + "\t" + c.Value.DeviceId + "\t" + (c.Value.Waiting ? "waiting" : "set")));
        }

        void ReadRoute(AppAudio app)
        {
            Choice choice;
            choices.TryGetValue(app.Path, out choice);
            if (app.HasSession)
            {
                if (choice != null && choice.Waiting && TrySet(app.Pids, choice.DeviceId) != 0)
                {
                    app.RouteId = choice.DeviceId;
                    app.Waiting = true;
                    return;
                }
                app.RouteId = policy.Get(app.Pids[0]);
                Remember(app.Path, app.RouteId, false);
            }
            else if (choice != null)
            {
                app.RouteId = choice.DeviceId;
                app.Waiting = choice.Waiting;
            }
        }

        public Snapshot Refresh()
        {
            var snap = new Snapshot();
            var found = new List<Session>();
            var apps = new Dictionary<string, AppAudio>();

            string defaultId = null;
            IMMDevice def;
            if (enumerator.GetDefaultAudioEndpoint(0, 1, out def) == 0) def.GetId(out defaultId);

            IMMDeviceCollection devices;
            Check(enumerator.EnumAudioEndpoints(0, 1, out devices));
            uint count;
            devices.GetCount(out count);
            for (uint i = 0; i < count; i++)
            {
                IMMDevice device;
                if (devices.Item(i, out device) != 0) continue;
                string id;
                device.GetId(out id);
                snap.Devices.Add(Describe(device, id, id == defaultId));
                try { ReadSessions(device, id, found); }
                catch (COMException) { }        // device unplugged while reading
                catch (InvalidCastException) { }
            }
            foreach (var group in snap.Devices.GroupBy(d => d.Title).Where(g => g.Count() > 1).ToList())
                foreach (var d in group) { var t = d.Title; d.Title = d.Detail; d.Detail = t; }

            foreach (var s in found)
            {
                var app = GetApp(apps, s.AppPath, s.Pid, null);
                app.HasSession = true;
            }
            foreach (var pair in apps)
            {
                var own = found.Where(s => s.AppPath == pair.Key).ToList();
                pair.Value.PlayingOn = own.Where(s => s.Active).Select(s => s.DeviceId).Distinct().ToList();
                var main = own.FirstOrDefault(s => s.Active) ?? own[0];
                var vol = (ISimpleAudioVolume)main.Control;
                vol.GetMasterVolume(out pair.Value.Volume);
                vol.GetMute(out pair.Value.Muted);
            }
            AddOpenWindows(apps);
            foreach (var app in apps.Values) ReadRoute(app);

            sessions = found;
            sessionAge.Restart();
            snap.Apps = apps.Values.OrderBy(a => a.HasSession ? 0 : 1)
                .ThenBy(a => a.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
            return snap;
        }

        public Dictionary<string, float> Peaks()
        {
            var result = new Dictionary<string, float>();
            foreach (var s in sessions)
            {
                float peak = 0;
                try { ((IAudioMeterInformation)s.Control).GetPeakValue(out peak); }
                catch (COMException) { }
                catch (InvalidCastException) { }
                float old;
                if (!result.TryGetValue(s.AppPath, out old) || peak > old) result[s.AppPath] = peak;
            }
            return result;
        }

        // deviceId null puts the app back on the Windows default.
        public void Route(AppAudio app, string deviceId)
        {
            int error = TrySet(app.Pids, deviceId);
            if (error == InvalidArgument) Remember(app.Path, deviceId, true); // no audio opened yet
            else if (error != 0) Marshal.ThrowExceptionForHR(error);
            else Remember(app.Path, deviceId, false);
        }

        const int InvalidArgument = unchecked((int)0x80070057);

        // An app can have several processes; it is enough that Windows accepts one of them.
        int TrySet(IEnumerable<uint> pids, string deviceId)
        {
            int error = InvalidArgument;
            bool any = false;
            foreach (var pid in pids)
            {
                int hr = policy.Set(pid, deviceId);
                if (hr == 0) any = true; else error = hr;
            }
            return any ? 0 : error;
        }

        public void SetVolume(string appPath, float volume)
        {
            // An app that just switched output has a new session that an older list would miss.
            if (!sessionAge.IsRunning || sessionAge.ElapsedMilliseconds > 250) Refresh();
            var ctx = Guid.Empty;
            foreach (var s in sessions.Where(x => x.AppPath == appPath))
            {
                var v = (ISimpleAudioVolume)s.Control;
                v.SetMasterVolume(Math.Max(0, Math.Min(1, volume)), ref ctx);
                v.SetMute(false, ref ctx);
            }
        }

        void ReadSessions(IMMDevice device, string deviceId, List<Session> into)
        {
            var iid = typeof(IAudioSessionManager2).GUID;
            object o;
            Check(device.Activate(ref iid, 23, IntPtr.Zero, out o));
            IAudioSessionEnumerator list;
            Check(((IAudioSessionManager2)o).GetSessionEnumerator(out list));
            int n;
            list.GetCount(out n);
            for (int i = 0; i < n; i++)
            {
                IAudioSessionControl2 c;
                if (list.GetSession(i, out c) != 0) continue;
                int state;
                uint pid;
                c.GetState(out state);
                c.GetProcessId(out pid);
                if (state == 2 || pid == 0 || c.IsSystemSoundsSession() == 0) continue;
                if (pid == ownPid && !IncludeSelf) continue;
                string path = Native.ProcessPath(pid);
                if (path == null) continue;
                into.Add(new Session { AppPath = path, DeviceId = deviceId, Pid = pid, Active = state == 1, Control = c });
            }
        }

        void AddOpenWindows(Dictionary<string, AppAudio> apps)
        {
            string windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows) + "\\";
            foreach (var w in Native.OpenWindows())
            {
                if (w.Key == ownPid) continue;
                string path = Native.ProcessPath(w.Key);
                if (path == null) continue;
                if (!apps.ContainsKey(path) && path.StartsWith(windows, StringComparison.OrdinalIgnoreCase)) continue;
                GetApp(apps, path, w.Key, w.Value);
            }
        }

        AppAudio GetApp(Dictionary<string, AppAudio> apps, string path, uint pid, string windowTitle)
        {
            AppAudio app;
            if (!apps.TryGetValue(path, out app))
                apps[path] = app = new AppAudio { Path = path };
            string name;
            if (!names.TryGetValue(path, out name))
            {
                try { name = FileVersionInfo.GetVersionInfo(path).FileDescription; }
                catch (FileNotFoundException) { }
                if (!string.IsNullOrWhiteSpace(name)) names[path] = name = name.Trim();
                else if (windowTitle != null) names[path] = name = windowTitle;
                else name = System.IO.Path.GetFileNameWithoutExtension(path);
            }
            app.Name = name;
            if (!app.Pids.Contains(pid)) app.Pids.Add(pid);
            return app;
        }

        readonly Dictionary<string, string[]> deviceNames = new Dictionary<string, string[]>();

        OutputDevice Describe(IMMDevice device, string id, bool isDefault)
        {
            string[] known;
            if (deviceNames.TryGetValue(id, out known))
                return new OutputDevice { Id = id, IsDefault = isDefault, Title = known[0], Detail = known[1] };
            IPropertyStore store;
            Check(device.OpenPropertyStore(0, out store));
            var d = new OutputDevice { Id = id, IsDefault = isDefault };
            d.Title = Read(store, new Guid("a45c254e-df1c-4efd-8020-67d146a850e0"), 2) ?? "Output";
            d.Detail = Read(store, new Guid("026e516e-b814-414b-83cd-856d6fef4822"), 2) ?? "";
            deviceNames[id] = new[] { d.Title, d.Detail };
            return d;
        }

        static string Read(IPropertyStore store, Guid fmtid, uint pid)
        {
            var key = new PropertyKey { FmtId = fmtid, Pid = pid };
            PropVariant v;
            if (store.GetValue(ref key, out v) != 0) return null;
            string s = v.Vt == 31 ? Marshal.PtrToStringUni(v.Pointer) : null;
            Native.PropVariantClear(ref v);
            return s;
        }

        static void Check(int hr) { if (hr != 0) Marshal.ThrowExceptionForHR(hr); }
    }

    // The same undocumented interface the Windows "App volume and device preferences" page uses.
    // Windows remembers the choice per app, so it survives restarts.
    class PolicyConfig
    {
        const string Prefix = @"\\?\SWD#MMDEVAPI#";
        const string RenderSuffix = "#{e6327cad-dcec-4949-ae8a-991e976a79d2}";
        readonly IPolicyConfig10 v10;
        readonly IPolicyConfig11 v11;

        public PolicyConfig()
        {
            object o;
            var iid = typeof(IPolicyConfig11).GUID;
            if (Native.RoGetActivationFactory("Windows.Media.Internal.AudioPolicyConfig", ref iid, out o) == 0)
            {
                v11 = (IPolicyConfig11)o;
                return;
            }
            iid = typeof(IPolicyConfig10).GUID;
            Marshal.ThrowExceptionForHR(Native.RoGetActivationFactory("Windows.Media.Internal.AudioPolicyConfig", ref iid, out o));
            v10 = (IPolicyConfig10)o;
        }

        public int Set(uint pid, string deviceId)
        {
            string full = deviceId == null ? "" : Prefix + deviceId + RenderSuffix;
            IntPtr h = IntPtr.Zero;
            if (full != "") Marshal.ThrowExceptionForHR(Native.WindowsCreateString(full, full.Length, out h));
            try
            {
                // Same two roles, in the same order, that Windows Settings writes.
                int media = SetRole(pid, 1, h);
                int console = SetRole(pid, 0, h);
                return media != 0 ? media : console;
            }
            finally { if (h != IntPtr.Zero) Native.WindowsDeleteString(h); }
        }

        int SetRole(uint pid, int role, IntPtr h)
        {
            return v11 != null ? v11.SetEndpoint(pid, 0, role, h) : v10.SetEndpoint(pid, 0, role, h);
        }

        public string Get(uint pid)
        {
            string s;
            int hr = v11 != null ? v11.GetEndpoint(pid, 0, 1, out s) : v10.GetEndpoint(pid, 0, 1, out s);
            if (hr != 0 || string.IsNullOrEmpty(s) || !s.StartsWith(Prefix, StringComparison.OrdinalIgnoreCase)) return null;
            s = s.Substring(Prefix.Length);
            int hash = s.IndexOf('#');
            return hash < 0 ? s : s.Substring(0, hash);
        }
    }

    static class Native
    {
        [DllImport("combase.dll", ExactSpelling = true)]
        public static extern int RoGetActivationFactory([MarshalAs(UnmanagedType.HString)] string classId, ref Guid iid,
            [MarshalAs(UnmanagedType.IInspectable)] out object factory);
        [DllImport("combase.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
        public static extern int WindowsCreateString(string s, int length, out IntPtr h);
        [DllImport("combase.dll", ExactSpelling = true)]
        public static extern int WindowsDeleteString(IntPtr h);
        [DllImport("ole32.dll")]
        public static extern int PropVariantClear(ref PropVariant v);

        [DllImport("kernel32.dll", SetLastError = true)]
        static extern IntPtr OpenProcess(uint access, bool inherit, uint pid);
        [DllImport("kernel32.dll")]
        static extern bool CloseHandle(IntPtr h);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern bool QueryFullProcessImageName(IntPtr h, int flags, StringBuilder name, ref int size);

        delegate bool EnumProc(IntPtr hwnd, IntPtr p);
        [DllImport("user32.dll")] static extern bool EnumWindows(EnumProc f, IntPtr p);
        [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr h);
        [DllImport("user32.dll")] static extern IntPtr GetWindow(IntPtr h, uint cmd);
        [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetWindowText(IntPtr h, StringBuilder s, int max);

        public static string ProcessPath(uint pid)
        {
            IntPtr h = OpenProcess(0x1000, false, pid);
            if (h == IntPtr.Zero) return null;
            try
            {
                var sb = new StringBuilder(1024);
                int size = sb.Capacity;
                return QueryFullProcessImageName(h, 0, sb, ref size) ? sb.ToString() : null;
            }
            finally { CloseHandle(h); }
        }

        public static List<KeyValuePair<uint, string>> OpenWindows()
        {
            var list = new List<KeyValuePair<uint, string>>();
            EnumWindows(delegate(IntPtr h, IntPtr p)
            {
                if (!IsWindowVisible(h) || GetWindow(h, 4) != IntPtr.Zero) return true;
                var sb = new StringBuilder(256);
                if (GetWindowText(h, sb, sb.Capacity) == 0) return true;
                uint pid;
                GetWindowThreadProcessId(h, out pid);
                list.Add(new KeyValuePair<uint, string>(pid, sb.ToString()));
                return true;
            }, IntPtr.Zero);
            return list;
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    struct PropertyKey { public Guid FmtId; public uint Pid; }

    [StructLayout(LayoutKind.Sequential)]
    struct PropVariant { public ushort Vt; ushort r1, r2, r3; public IntPtr Pointer; IntPtr extra; }

    [ComImport, Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")]
    class MMDeviceEnumeratorCom { }

    [ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IMMDeviceEnumerator
    {
        [PreserveSig] int EnumAudioEndpoints(int flow, int stateMask, out IMMDeviceCollection devices);
        [PreserveSig] int GetDefaultAudioEndpoint(int flow, int role, out IMMDevice device);
    }

    [ComImport, Guid("0BD7A1BE-7A1A-44DB-8397-CC5392387B5E"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IMMDeviceCollection
    {
        [PreserveSig] int GetCount(out uint count);
        [PreserveSig] int Item(uint index, out IMMDevice device);
    }

    [ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IMMDevice
    {
        [PreserveSig] int Activate(ref Guid iid, int clsCtx, IntPtr p, [MarshalAs(UnmanagedType.IUnknown)] out object o);
        [PreserveSig] int OpenPropertyStore(int access, out IPropertyStore store);
        [PreserveSig] int GetId([MarshalAs(UnmanagedType.LPWStr)] out string id);
    }

    [ComImport, Guid("886d8eeb-8cf2-4446-8d02-cdba1dbdcf99"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IPropertyStore
    {
        [PreserveSig] int GetCount(out uint count);
        [PreserveSig] int GetAt(uint index, out PropertyKey key);
        [PreserveSig] int GetValue(ref PropertyKey key, out PropVariant value);
    }

    [ComImport, Guid("77AA99A0-1BD6-484F-8BC7-2C654C9A9B6F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IAudioSessionManager2
    {
        void Unused1();
        void Unused2();
        [PreserveSig] int GetSessionEnumerator(out IAudioSessionEnumerator list);
    }

    [ComImport, Guid("E2F5BB11-0570-40CA-ACDD-3AA01277DEE8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IAudioSessionEnumerator
    {
        [PreserveSig] int GetCount(out int count);
        [PreserveSig] int GetSession(int index, out IAudioSessionControl2 session);
    }

    [ComImport, Guid("bfb7ff88-7239-4fc9-8fa2-07c950be9c6d"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IAudioSessionControl2
    {
        [PreserveSig] int GetState(out int state);
        void Unused1(); void Unused2(); void Unused3(); void Unused4();
        void Unused5(); void Unused6(); void Unused7(); void Unused8();
        void Unused9(); void Unused10();
        [PreserveSig] int GetProcessId(out uint pid);
        [PreserveSig] int IsSystemSoundsSession();
    }

    [ComImport, Guid("87CE5498-68D6-44E5-9215-6DA47EF883D8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface ISimpleAudioVolume
    {
        [PreserveSig] int SetMasterVolume(float level, ref Guid context);
        [PreserveSig] int GetMasterVolume(out float level);
        [PreserveSig] int SetMute([MarshalAs(UnmanagedType.Bool)] bool mute, ref Guid context);
        [PreserveSig] int GetMute([MarshalAs(UnmanagedType.Bool)] out bool mute);
    }

    [ComImport, Guid("C02216F6-8C67-4B5B-9D00-D008E73E0064"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IAudioMeterInformation
    {
        [PreserveSig] int GetPeakValue(out float peak);
    }

    // Windows 10 and Windows 11 expose the same methods under different interface ids.
    [ComImport, Guid("2a59116d-6c4f-45e0-a74f-707e3fef9258"), InterfaceType(ComInterfaceType.InterfaceIsIInspectable)]
    interface IPolicyConfig10
    {
        void U1(); void U2(); void U3(); void U4(); void U5(); void U6(); void U7(); void U8(); void U9(); void U10();
        void U11(); void U12(); void U13(); void U14(); void U15(); void U16(); void U17(); void U18(); void U19();
        [PreserveSig] int SetEndpoint(uint pid, int flow, int role, IntPtr deviceId);
        [PreserveSig] int GetEndpoint(uint pid, int flow, int role, [MarshalAs(UnmanagedType.HString)] out string deviceId);
    }

    [ComImport, Guid("ab3d4648-e242-459f-b02f-541c70306324"), InterfaceType(ComInterfaceType.InterfaceIsIInspectable)]
    interface IPolicyConfig11
    {
        void U1(); void U2(); void U3(); void U4(); void U5(); void U6(); void U7(); void U8(); void U9(); void U10();
        void U11(); void U12(); void U13(); void U14(); void U15(); void U16(); void U17(); void U18(); void U19();
        [PreserveSig] int SetEndpoint(uint pid, int flow, int role, IntPtr deviceId);
        [PreserveSig] int GetEndpoint(uint pid, int flow, int role, [MarshalAs(UnmanagedType.HString)] out string deviceId);
    }
}
