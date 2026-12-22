using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Text;
using UnityEngine;

namespace MSCCoop
{
    // Developer tools, only when _MSCCoop_dev.txt exists in the game folder:
    //  - _MSCCoop_dev\packets.log: per-type counts every 5 s, every event message (not the position streams) in full
    //  - probes: any new/changed _MSCCoop_dev\*.dll is loaded and its static Probe.Run(Action<string>) is called on the
    //    main thread; output in _MSCCoop_dev\<name>.out.txt. Probes can use Dev.InjectReceive / Core.I.net to inject packets.
    public class Dev : MonoBehaviour
    {
        public static readonly bool Enabled = File.Exists("_MSCCoop_dev.txt");
        const string Dir = "_MSCCoop_dev";
        static readonly Dictionary<string, int> counts = new Dictionary<string, int>();
        static readonly List<string> pending = new List<string>();
        readonly Dictionary<string, DateTime> seen = new Dictionary<string, DateTime>();
        float nextFlush, nextScan;

        static bool IsStream(Msg t) { return t == Msg.PlayerState || t == Msg.VehicleState || t == Msg.ItemState; }

        public static void Packet(bool outgoing, string peer, byte[] data, int len)
        {
            if (!Enabled || len == 0) return;
            var t = (Msg)data[0];
            string k = (outgoing ? "out " : "in  ") + t;
            int c; counts.TryGetValue(k, out c); counts[k] = c + 1;
            if (!IsStream(t))
            {
                var sb = new StringBuilder();
                for (int i = 1; i < Math.Min(len, 65); i++) sb.Append(data[i].ToString("x2"));
                pending.Add(DateTime.Now.ToString("HH:mm:ss.fff") + " " + k + " " + peer + " " + len + "b " + sb + (len > 65 ? "..." : ""));
            }
        }

        // feed a packet into our own game as if it came from that member (default: the first other player)
        public static void InjectReceive(byte[] packet, Member from = null)
        {
            if (from == null) from = Core.I.net.Members.Find(m => !m.IsMe);
            if (from == null) { Log.Info("inject: nobody to pretend to be"); return; }
            Core.I.net.Dispatch(from, packet, packet.Length);
        }

        void Awake() { if (Enabled) { Directory.CreateDirectory(Dir); Log.Info("dev mode on"); } }

        void Update()
        {
            if (!Enabled) return;
            float now = Time.realtimeSinceStartup;
            if (now > nextFlush)
            {
                nextFlush = now + 5f;
                try
                {
                    var sb = new StringBuilder();
                    foreach (var l in pending) sb.AppendLine(l);
                    pending.Clear();
                    if (counts.Count > 0)
                    {
                        sb.Append(DateTime.Now.ToString("HH:mm:ss") + " counts/5s:");
                        foreach (var kv in counts) sb.Append(" [" + kv.Key + " " + kv.Value + "]");
                        sb.AppendLine(); counts.Clear();
                    }
                    if (sb.Length > 0) File.AppendAllText(Path.Combine(Dir, "packets.log"), sb.ToString());
                }
                catch { }
            }
            if (now > nextScan)
            {
                nextScan = now + 1f;
                try
                {
                    foreach (var f in Directory.GetFiles(Dir, "*.dll"))
                    {
                        var stamp = File.GetLastWriteTime(f);
                        DateTime old;
                        if (seen.TryGetValue(f, out old) && old == stamp) continue;
                        seen[f] = stamp;
                        RunProbe(f);
                    }
                }
                catch (Exception e) { Log.Error("dev probes", e); }
            }
        }

        static void RunProbe(string file)
        {
            string outPath = Path.Combine(Dir, Path.GetFileNameWithoutExtension(file) + ".out.txt");
            var lines = new List<string>();
            Action<string> log = s =>
            {
                lines.Add("[" + DateTime.Now.ToString("HH:mm:ss.fff") + "] " + s);
                try { File.WriteAllText(outPath, string.Join(Environment.NewLine, lines.ToArray()) + Environment.NewLine); } catch { }
            };
            try
            {
                var asm = Assembly.Load(File.ReadAllBytes(file));
                Type t = null;
                foreach (var x in asm.GetTypes()) if (x.Name == "Probe") { t = x; break; }
                var m = t == null ? null : t.GetMethod("Run", BindingFlags.Public | BindingFlags.Static);
                if (m == null) { log("no public static Probe.Run(Action<string>)"); return; }
                log("running " + Path.GetFileName(file));
                m.Invoke(null, new object[] { log });
            }
            catch (Exception e) { log("probe failed: " + (e.InnerException ?? e)); }
        }
    }
}
