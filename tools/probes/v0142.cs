using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using UnityEngine;
using HutongGames.PlayMaker;
using MSCCoop;

public static class Probe
{
    public static Action<string> L;
    public static void Run(Action<string> log) { L = log; var g = new GameObject("probe_v0142"); UnityEngine.Object.DontDestroyOnLoad(g); g.AddComponent<V0142>(); log("started"); }
}

public class V0142 : MonoBehaviour
{
    float t0 = -1f, next; int step; Member f; Rigidbody a, b; int aid; Vector3 aStart, bStart, target;
    static void V(BinaryWriter w, Vector3 v) { w.Write(v.x); w.Write(v.y); w.Write(v.z); }
    static void Q(BinaryWriter w, Quaternion q) { w.Write(q.x); w.Write(q.y); w.Write(q.z); w.Write(q.w); }
    void Send(BinaryWriter w) { Dev.InjectReceive(((MemoryStream)w.BaseStream).ToArray(), f); }
    static string Path(Transform t) { var s = t.name; while (t.parent != null) { t = t.parent; s = t.name + "/" + s; } return s; }

    static string Act(FsmStateAction a)
    {
        var sb = new StringBuilder(a.GetType().Name);
        foreach (var fi in a.GetType().GetFields())
        {
            object v; try { v = fi.GetValue(a); } catch { continue; }
            string s = null;
            if (v is FsmString) s = ((FsmString)v).Value;
            else if (v is FsmEvent) s = ((FsmEvent)v).Name;
            else if (v is FsmOwnerDefault) { var o = (FsmOwnerDefault)v; s = o.OwnerOption == OwnerDefaultOption.UseOwner ? "owner" : o.GameObject != null ? (o.GameObject.Value != null ? Path(o.GameObject.Value.transform) : "var " + o.GameObject.Name) : null; }
            else if (v is FsmGameObject) s = ((FsmGameObject)v).Value != null ? Path(((FsmGameObject)v).Value.transform) : "var " + ((FsmGameObject)v).Name;
            else if (v is FsmBool) s = ((FsmBool)v).Name != "" ? ((FsmBool)v).Name : ((FsmBool)v).Value.ToString();
            else if (v is FsmFloat) s = ((FsmFloat)v).Name != "" ? ((FsmFloat)v).Name : ((FsmFloat)v).Value.ToString();
            else if (v is FsmEventTarget) { var et = (FsmEventTarget)v; s = et.target + (et.gameObject != null && et.gameObject.GameObject != null && et.gameObject.GameObject.Value != null ? ":" + Path(et.gameObject.GameObject.Value.transform) : ""); }
            if (!string.IsNullOrEmpty(s)) sb.Append(" " + fi.Name + "=" + s);
        }
        return sb.ToString();
    }

    static void DumpFsm(StringBuilder sb, PlayMakerFSM fsm)
    {
        fsm.Fsm.InitData();
        sb.AppendLine("== " + Path(fsm.transform) + " [" + fsm.FsmName + "] active " + fsm.gameObject.activeInHierarchy + " state " + fsm.ActiveStateName);
        foreach (var st in fsm.FsmStates)
        {
            sb.AppendLine("  " + st.Name + " -> " + string.Join(", ", st.Transitions.Select(t => (t.FsmEvent != null ? t.FsmEvent.Name : "?") + ">" + t.ToState).ToArray()));
            foreach (var x in st.Actions) if (x != null) sb.AppendLine("      " + Act(x));
        }
        sb.AppendLine("  bools: " + string.Join(", ", fsm.FsmVariables.BoolVariables.Select(v => v.Name + "=" + v.Value).ToArray()));
    }

    void Update()
    {
        if (!Core.I.InGame || Core.I.PlayerRoot == null) return;
        if (t0 < 0f) { t0 = Time.realtimeSinceStartup; next = t0 + 18f; return; }
        float now = Time.realtimeSinceStartup;
        if (now < next) return;
        try { Step(now); } catch (Exception e) { Probe.L("probe error: " + e); Destroy(gameObject); }
    }

    void Step(float now)
    {
        var me = Core.I.PlayerRoot;
        if (step == 0)
        {
            // dumps: helmet, sauna, fuses, garage switch
            var sb = new StringBuilder();
            foreach (var fsm in Resources.FindObjectsOfTypeAll<PlayMakerFSM>())
            {
                if (fsm.gameObject.hideFlags != HideFlags.None) continue;
                var p = Path(fsm.transform);
                if (p.StartsWith("ITEMS/helmet") || p.Contains("SAUNA") && !p.Contains("Door") || p.Contains("ElectricAppliances") || p.Contains("switch_garage") || p.Contains("MainSwitch") || p.ToLower().Contains("steam") && !p.StartsWith("Steam"))
                    DumpFsm(sb, fsm);
            }
            sb.AppendLine("=== OBJECTS NAMED sauna/steam/kiuas/stove/loyly");
            foreach (var t in Resources.FindObjectsOfTypeAll<Transform>())
            {
                if (t.gameObject.hideFlags != HideFlags.None) continue;
                var n = t.name.ToLower();
                if (!(n.Contains("sauna") || n.Contains("steam") || n.Contains("kiuas") || n.Contains("stove") || n.Contains("loyly") || n.Contains("löyly") || n.Contains("ladle") || n.Contains("kauha"))) continue;
                if (Path(t).StartsWith("Systems/Steam")) continue;
                sb.AppendLine(Path(t) + " active " + t.gameObject.activeInHierarchy + " comps " + string.Join(",", t.GetComponents<Component>().Select(c => c.GetType().Name + (c is PlayMakerFSM ? ":" + ((PlayMakerFSM)c).FsmName : "")).ToArray()));
            }
            foreach (var fsm in Resources.FindObjectsOfTypeAll<PlayMakerFSM>())
            {
                if (fsm.gameObject.hideFlags != HideFlags.None) continue;
                var pl = Path(fsm.transform).ToLower();
                if ((pl.Contains("sauna") && !pl.Contains("door")) || pl.Contains("kiuas") || pl.Contains("ladle") || pl.Contains("kauha") || (pl.Contains("steam") && !pl.StartsWith("systems/steam") && !pl.Contains("radiator"))) DumpFsm(sb, fsm);
            }
            File.WriteAllText("_MSCCoop_dev/v0142dump.txt", sb.ToString());
            // does the player check catch the helmet now?
            var helmet = Resources.FindObjectsOfTypeAll<PlayMakerFSM>().FirstOrDefault(x => x.FsmName == "Use" && x.name == "helmet(itemx)");
            if (helmet != null)
            {
                var tp = typeof(Interact).GetMethod("TouchesPlayer", BindingFlags.NonPublic | BindingFlags.Instance);
                Probe.L("helmet State 1 acts on the player: " + tp.Invoke(Core.I.interact, new object[] { helmet, "State 1" }));
            }
            else Probe.L("no helmet found");

            f = new Member { Id = new Steamworks.CSteamID(76561190000000005UL), Name = "simfriend" };
            Core.I.net.Members.Add(f);
            // two loose items near the player: a moves into b
            var items = UnityEngine.Object.FindObjectsOfType<Rigidbody>().Where(r => r.gameObject.layer == LayerMask.NameToLayer("Parts") && !r.isKinematic && r.mass < 5f && r.transform.root.name == "ITEMS")
                .OrderBy(r => (r.position - me.position).sqrMagnitude).Take(2).ToList();
            a = items[0]; b = items[1];
            aid = Ids.Of(a.gameObject);
            // put b on the ground in front, a 1.5 m to its side
            var fwd = me.forward; fwd.y = 0; fwd.Normalize(); var side = Vector3.Cross(Vector3.up, fwd);
            bStart = me.position + fwd * 2.5f + Vector3.up * 0.3f; b.position = bStart; b.velocity = Vector3.zero;
            aStart = bStart - side * 1.5f; target = bStart + side * 1.5f;
            Probe.L("a=" + a.name + " b=" + b.name);
            a.position = aStart + Vector3.up * 0.3f;
            next = now + 2f; step = 100; return; // let both settle
        }
        if (step == 100)
        {
            bStart = b.position;
            var side = (target - aStart).normalized;
            aStart = bStart - side * 1.5f; target = bStart + side * 1.5f;
            var w = Core.I.net.Writer(Msg.ItemClaim); w.Write(aid); Send(w);
            Probe.L("b settled at " + bStart);
            next = now + 0.2f; step = 1; return;
        }
        if (step >= 1 && step <= 30)
        {
            float k = step / 30f;
            var w = Core.I.net.Writer(Msg.ItemState); w.Write(Time.realtimeSinceStartup); w.Write((byte)1);
            w.Write(aid); V(w, Vector3.Lerp(aStart, target, k)); Q(w, Quaternion.identity); V(w, (target - aStart) / 2f); V(w, Vector3.zero);
            Send(w);
            next = now + 0.066f; step++; return;
        }
        if (step == 31)
        {
            Probe.L("item b pushed " + (b.position - bStart).magnitude.ToString("0.00") + " m by the played-back item (0 = passed through)");
            var w = Core.I.net.Writer(Msg.ItemRest); w.Write(aid); V(w, target); Q(w, Quaternion.identity); Send(w);
            next = now + 0.5f; step++; return;
        }
        if (step == 32)
        {
            // fake friend stands 2.5 m in front, facing us, and pees
            var fwd = Core.I.PlayerCamera != null ? Core.I.PlayerCamera.forward : me.forward; fwd.y = 0; fwd.Normalize();
            var pos = me.position + fwd * 2.5f;
            float yaw = Quaternion.LookRotation(-fwd).eulerAngles.y;
            for (int i = 0; i < 3; i++)
            {
                var w = Core.I.net.Writer(Msg.PlayerState); w.Write(Time.realtimeSinceStartup + i * 0.05f); V(w, pos); w.Write(yaw); w.Write(0f); w.Write((sbyte)-1); w.Write((byte)0); Send(w);
            }
            next = now + 1f; step++; return;
        }
        if (step == 33)
        {
            var w = Core.I.net.Writer(Msg.PlayerPee); w.Write(true); Send(w);
            var root = Core.I.players.RootOf(f.Id.m_SteamID);
            Probe.L("friend avatar: " + (root != null));
            next = now + 1.5f; step++; return;
        }
        if (step == 34)
        {
            var fx = GameObject.Find("MSCCoop_Pee");
            if (fx != null) foreach (var pe in fx.GetComponentsInChildren<ParticleEmitter>(true)) Probe.L("emitter: emit " + pe.emit + " min " + pe.minEmission + " max " + pe.maxEmission + " energy " + pe.minEnergy + "-" + pe.maxEnergy + " size " + pe.minSize + " localVel " + pe.localVelocity + " worldVel " + pe.worldVelocity + " world " + pe.useWorldSpace + " particles " + pe.particleCount + " fwd " + pe.transform.forward);
            if (fx != null)
                Probe.L("pee clone: active " + fx.activeInHierarchy + ", particle systems " + fx.GetComponentsInChildren<ParticleSystem>(true).Length + " (playing " + fx.GetComponentsInChildren<ParticleSystem>(true).Count(p => p.isPlaying) + "), emitters " + fx.GetComponentsInChildren<ParticleEmitter>(true).Length
                    + ", renderers " + string.Join(",", fx.GetComponentsInChildren<Renderer>(true).Select(r => r.GetType().Name + (r.enabled ? "" : "(off)")).ToArray()) + ", components " + string.Join(",", fx.GetComponentsInChildren<Component>(true).Select(c => c.GetType().Name).Distinct().ToArray()));
            else Probe.L("pee clone not made");
            Application.CaptureScreenshot("_MSCCoop_pee.png");
            next = now + 2f; step++; return;
        }
        if (step == 35) { Core.I.net.Members.Remove(f); Probe.L("done"); Destroy(gameObject); }
    }
}
