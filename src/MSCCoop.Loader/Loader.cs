using System;
using System.IO;
using System.Reflection;

// Run by UnityDoorstop before Unity sets up its domain (only mscorlib is loaded then).
// Waits until System loads (Unity is up by then), then loads MSCCoop.dll and starts it.
namespace MSCCoop.Loader
{
    public static class Loader
    {
        static bool started;
        const string LogFile = "_MSCCoop_loader.txt";

        public static void Main()
        {
            try { File.WriteAllText(LogFile, "MSCCoop loader " + DateTime.Now.ToString("u") + Environment.NewLine); } catch { }
            if (Array.IndexOf(Environment.GetCommandLineArgs(), "-coop-disable") >= 0) { Log("disabled by -coop-disable"); return; }
            AppDomain.CurrentDomain.AssemblyLoad += OnLoad;
        }

        static void OnLoad(object sender, AssemblyLoadEventArgs e)
        {
            if (started || e.LoadedAssembly.GetName().Name != "System") return;
            started = true;
            AppDomain.CurrentDomain.AssemblyLoad -= OnLoad;
            try
            {
                string dll = Path.Combine(Path.Combine("mysummercar_Data", "Managed"), "MSCCoop.dll");
                var asm = Assembly.LoadFrom(dll);
                asm.GetType("MSCCoop.Entry").GetMethod("Start", BindingFlags.Public | BindingFlags.Static).Invoke(null, null);
                Log("started " + asm.GetName().Version);
            }
            catch (Exception ex) { Log("start failed: " + ex); }
        }

        static void Log(string s) { try { File.AppendAllText(LogFile, s + Environment.NewLine); } catch { } }
    }
}

namespace Doorstop
{
    // Doorstop 3.x calls the assembly entry point; some builds look for this instead.
    public static class Entrypoint { public static void Start() { MSCCoop.Loader.Loader.Main(); } }
}
