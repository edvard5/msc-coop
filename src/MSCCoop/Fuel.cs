using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using HutongGames.PlayMaker;
using UnityEngine;

namespace MSCCoop
{
    // Fuel and fluids.
    //  - Levels in the vehicles (fuel, oil, coolant, brake and clutch fluid): they change in the game of whoever pours or
    //    drives; a change there goes to everyone.
    //  - The gas station pumps: whoever takes a nozzle, the pump's own nozzle is gone and the pump is locked for the
    //    others, the nozzle shows in their hand, and the counter shows what they fill.
    public class Fuel : MonoBehaviour
    {
        Core core;
        float setupAt = -1f, nextScan, nextSend;

        // ---------------- vehicle levels ----------------
        class Level { public int veh; public string key; public FsmFloat v; public float sent; }
        readonly Dictionary<string, Level> levels = new Dictionary<string, Level>();
        static readonly string[] FsmWords = { "fuel", "oil", "coolant", "brake", "clutch", "tank", "radiator", "fluid" };
        static readonly string[] VarWords = { "level", "fuel", "oil", "coolant", "fluid" };

        // ---------------- pumps ----------------
        class Pump { public PlayMakerFSM fsm; public GameObject pistol; public string id; public ulong user; }
        readonly Dictionary<string, Pump> pumps = new Dictionary<string, Pump>();
        Pump myPump; float nextCounter;
        readonly Dictionary<ulong, GameObject> handNozzle = new Dictionary<ulong, GameObject>();

        void Start()
        {
            core = Core.I;
            core.net.On(Msg.FluidLevel, OnLevel);
            core.net.On(Msg.PumpUse, OnPump);
            core.net.On(Msg.PumpCounter, OnCounter);
        }

        public void OnScene(bool inGame)
        {
            levels.Clear(); pumps.Clear(); myPump = null;
            foreach (var g in handNozzle.Values) if (g != null) Destroy(g);
            handNozzle.Clear();
            setupAt = inGame ? Time.realtimeSinceStartup + 9f : -1f;
        }

        static string PathIn(Transform t, Transform root) { var s = t.name; while (t.parent != null && t.parent != root) { t = t.parent; s = t.name + "/" + s; } return s; }

        void ScanLevels()
        {
            for (int i = 0; i < 128; i++)
            {
                var vt = core.vehicles.Get(i);
                if (vt == null) continue;
                foreach (var fsm in vt.GetComponentsInChildren<PlayMakerFSM>(true))
                {
                    var n = (fsm.name + " " + fsm.FsmName).ToLower();
                    if (!FsmWords.Any(w => n.Contains(w))) continue;
                    foreach (var f in fsm.FsmVariables.FloatVariables)
                    {
                        var vn = f.Name.ToLower();
                        if (!VarWords.Any(w => vn.Contains(w)) || vn.Contains("rate") || vn.Contains("flow") || vn.Contains("max") || vn.Contains("temp") || vn.Contains("pressure")) continue;
                        var key = i + "|" + PathIn(fsm.transform, vt) + "|" + fsm.FsmName + "|" + f.Name;
                        if (!levels.ContainsKey(key)) levels[key] = new Level { veh = i, key = key, v = f, sent = f.Value };
                    }
                }
            }
        }

        void SetupPumps()
        {
            foreach (var fsm in Resources.FindObjectsOfTypeAll<PlayMakerFSM>())
            {
                if (fsm.gameObject.hideFlags != HideFlags.None || fsm.FsmName != "Use" || fsm.transform.parent == null || fsm.transform.parent.name != "Functions") continue;
                var pumpRoot = fsm.transform.parent.parent;
                if (pumpRoot == null || !pumpRoot.name.StartsWith("GasolinePump")) continue;
                fsm.Fsm.InitData();
                var pistol = pumpRoot.Cast<Transform>().FirstOrDefault(t => t.name.StartsWith("gasoline_pistol"));
                var p = new Pump { fsm = fsm, pistol = pistol != null ? pistol.gameObject : null, id = pumpRoot.name };
                pumps[p.id] = p;
                var pp = p;
                FsmUtil.Insert(fsm, "Activate hand", () => { myPump = pp; Send(pp, true); }, 0);
                FsmUtil.Insert(fsm, "State 2", () => { if (myPump == pp) { myPump = null; Send(pp, false); } }, 0);
            }
            if (pumps.Count > 0) Log.Info("fuel: " + pumps.Count + " pumps");
        }

        void Send(Pump p, bool on)
        {
            if (!core.net.InLobby) return;
            var w = core.net.Writer(Msg.PumpUse); w.Write(p.id); w.Write(on); core.net.SendAll(w, true);
        }

        void Update()
        {
            if (core == null || !core.InGame) return;
            float now = Time.realtimeSinceStartup;
            if (setupAt > 0f && now > setupAt) { setupAt = -1f; try { SetupPumps(); } catch (Exception e) { Log.Error("Fuel.SetupPumps", e); } }
            if (!core.net.InLobby) return;
            if (now > nextScan) { nextScan = now + 15f; try { ScanLevels(); } catch (Exception e) { Log.Error("Fuel.ScanLevels", e); } }
            if (now > nextSend)
            {
                nextSend = now + 0.5f;
                foreach (var l in levels.Values)
                {
                    if (l.v == null) continue;
                    float d = Mathf.Abs(l.v.Value - l.sent);
                    if (d < 0.25f && !(d > 0.01f && Mathf.Abs(l.sent) > 0f && d / Mathf.Abs(l.sent) > 0.05f)) continue;
                    l.sent = l.v.Value;
                    var w = core.net.Writer(Msg.FluidLevel); w.Write(l.key); w.Write(l.v.Value); core.net.SendAll(w, true);
                }
            }
            // what the pump counts while I fill
            if (myPump != null && myPump.fsm != null && now > nextCounter)
            {
                nextCounter = now + 0.4f;
                var f = myPump.fsm.FsmVariables.FindFsmFloat("Fuel");
                if (f != null) { var w = core.net.Writer(Msg.PumpCounter); w.Write(myPump.id); w.Write(f.Value); core.net.SendAll(w, false); }
            }
        }

        void OnLevel(Member m, BinaryReader r)
        {
            string key = r.ReadString(); float v = r.ReadSingle();
            Level l;
            if (!core.InGame) return;
            if (!levels.TryGetValue(key, out l)) { ScanLevels(); if (!levels.TryGetValue(key, out l)) return; }
            if (l.v == null) return;
            l.v.Value = v; l.sent = v;
        }

        void OnPump(Member m, BinaryReader r)
        {
            string id = r.ReadString(); bool on = r.ReadBoolean();
            Pump p;
            if (!core.InGame || !pumps.TryGetValue(id, out p)) return;
            p.user = on ? m.Id.m_SteamID : 0;
            if (p.pistol != null) p.pistol.SetActive(!on);          // the nozzle is in their hand
            if (p.fsm != null) p.fsm.gameObject.SetActive(!on);     // and nobody else can take it meanwhile
            GameObject g;
            if (on)
            {
                var root = core.players.RootOf(m.Id.m_SteamID);
                if (root != null && p.pistol != null && (!handNozzle.TryGetValue(m.Id.m_SteamID, out g) || g == null))
                {
                    g = PlayerEvents.LookCopy(p.pistol);
                    if (g != null)
                    {
                        g.name = "MSCCoop_Nozzle"; g.transform.parent = root;
                        g.transform.localPosition = new Vector3(0.3f, 1.05f, 0.35f); g.transform.localRotation = Quaternion.Euler(0f, -90f, 0f);
                        handNozzle[m.Id.m_SteamID] = g;
                    }
                }
            }
            else if (handNozzle.TryGetValue(m.Id.m_SteamID, out g)) { if (g != null) Destroy(g); handNozzle.Remove(m.Id.m_SteamID); }
            Log.Info(m.Name + (on ? " took the nozzle at " : " put back the nozzle at ") + id);
        }

        // the counter: the pump's own display steps, without the payment (each player pays for their own fuel)
        void OnCounter(Member m, BinaryReader r)
        {
            string id = r.ReadString(); float v = r.ReadSingle();
            Pump p;
            if (!core.InGame || !pumps.TryGetValue(id, out p) || p.fsm == null) return;
            var f = p.fsm.FsmVariables.FindFsmFloat("Fuel"); if (f == null) return;
            f.Value = v;
            var st = p.fsm.FsmStates.FirstOrDefault(s => s.Name == "Calculate");
            if (st == null) return;
            foreach (var a in st.Actions)
            {
                if (a == null) continue;
                var tn = a.GetType().Name;
                if (tn == "FloatOperator" || tn == "SetFloatValue" || tn == "FloatMultiply" || tn == "ConvertFloatToString" || tn == "SetProperty")
                    try { a.OnEnter(); } catch { }
            }
        }

        public void OnMemberLeft(ulong id)
        {
            GameObject g; if (handNozzle.TryGetValue(id, out g)) { if (g != null) Destroy(g); handNozzle.Remove(id); }
            foreach (var p in pumps.Values) if (p.user == id) { p.user = 0; if (p.pistol != null) p.pistol.SetActive(true); if (p.fsm != null) p.fsm.gameObject.SetActive(true); }
        }
    }
}
