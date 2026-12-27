// One exe, two roles: the tray icon that keeps running, and the panel it starts when you open it.
using System;
using System.IO;
using System.Runtime.CompilerServices;
using System.Threading;

[assembly: System.Reflection.AssemblyTitle("Audio Router")]
[assembly: System.Reflection.AssemblyProduct("Audio Router")]
[assembly: System.Reflection.AssemblyVersion("1.2.0.0")]

namespace AudioRouter
{
    static class Program
    {
        // Tests set this variable so they can run beside the copy you are using.
        static readonly string Instance = Environment.GetEnvironmentVariable("AUDIO_ROUTER_INSTANCE") ?? "AudioRouter";

        public static string ChoicesFile { get { return FileBesideApp("app-outputs.txt"); } }

        public static string FileBesideApp(string name) { return Path.Combine(AppDomain.CurrentDomain.BaseDirectory, name); }

        public static string Name(string signal) { return @"Local\" + Instance + "." + signal; }

        public static EventWaitHandle PanelSignal() { return new EventWaitHandle(false, EventResetMode.AutoReset, Name("Panel")); }

        public static void OnSignal(EventWaitHandle signal, Action action)
        {
            ThreadPool.RegisterWaitForSingleObject(signal, delegate { action(); }, null, Timeout.Infinite, false);
        }

        [STAThread]
        static void Main(string[] args)
        {
            if (args.Length == 2 && args[0] == "panel") RunPanel(int.Parse(args[1]));
            else Tray.Run();
        }

        // Kept separate so the tray process never loads the panel's large graphics libraries.
        [MethodImpl(MethodImplOptions.NoInlining)]
        static void RunPanel(int trayPid) { Panel.Run(trayPid); }
    }
}
