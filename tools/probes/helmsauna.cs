using System;
using System.IO;
using System.Linq;
using System.Text;
using UnityEngine;
using HutongGames.PlayMaker;
using MSCCoop;

public static class Probe
{
    public static Action<string> L;
    public static void Run(Action<string> log) { L = log; var g = new GameObject("probe_helmsauna"); UnityEngine.Object.DontDestroyOnLoad(g); g.AddComponent<HelmSauna>(); log("started"); }
}

public class HelmSauna : MonoBehaviour
{
    float t0 = -1f, next; int step; Member f;
    static void V(BinaryWriter w, Vector3 v) { w.Write(v.x); w.Write(v.y); w.Write(v.z); }
    void Send(BinaryWriter w) { Dev.InjectReceive(((MemoryStream)w.BaseStream).ToArray(), f); }
    static string Path(Transform t) { var s = t.name; while (t.parent != null) { t = t.parent; s = t.name + "/" + s; } return s; }
    void Update()
    {
        if (!Core.I.InGame || Core.I.PlayerRoot == null) return;
        if (t0 < 0f) { t0 = Time.realtimeSinceStartup; next = t0 + 18f; return; }
        float now = Time.realtimeSinceStartup; if (now < next) return;
        try { Step(now); } catch (Exception e) { Probe.L("probe error: " + e); Destroy(gameObject); }
    }
    void Step(float now)
    {
        var me = Core.I.PlayerRoot;
        if (step == 0)
        {
            // the house sauna's stove: whatever the thrown water can hit (tag Trigger) near the sauna with a heat value
            var sb = new StringBuilder();
            var saunaDoor = Resources.FindObjectsOfTypeAll<Transform>().FirstOrDefault(t => t.name == "DoorSauna" && t.root.name == "YARD");
            var c = saunaDoor != null ? saunaDoor.position : Vector3.zero;
            sb.AppendLine("sauna door at " + c);
            foreach (var fsm in Resources.FindObjectsOfTypeAll<PlayMakerFSM>())
            {
                if (fsm.gameObject.hideFlags != HideFlags.None || (fsm.transform.position - c).magnitude > 8f) continue;
                fsm.Fsm.InitData();
                sb.AppendLine("== " + Path(fsm.transform) + " [" + fsm.FsmName + "] tag " + fsm.gameObject.tag + " globals " + string.Join(",", fsm.Fsm.GlobalTransitions.Select(g => (g.FsmEvent != null ? g.FsmEvent.Name : "?") + ">" + g.ToState).ToArray()) + " states " + string.Join(",", fsm.FsmStates.Select(s => s.Name).ToArray()));
            }
            File.WriteAllText("_MSCCoop_dev/sauna.txt", sb.ToString());

            f = new Member { Id = new Steamworks.CSteamID(76561190000000009UL), Name = "simfriend" };
            Core.I.net.Members.Add(f);
            var fwd = me.forward; fwd.y = 0; fwd.Normalize();
            var pos = me.position + fwd * 1.8f; float yaw = Quaternion.LookRotation(-fwd).eulerAngles.y;
            for (int i = 0; i < 3; i++) { var w = Core.I.net.Writer(Msg.PlayerState); w.Write(Time.realtimeSinceStartup + i * 0.05f); V(w, pos); w.Write(yaw); w.Write(0f); w.Write((sbyte)-1); w.Write((byte)0); Send(w); }
            next = now + 1f; step++; return;
        }
        if (step == 1)
        {
            var w = Core.I.net.Writer(Msg.PlayerHelmet); w.Write(true); Send(w);
            next = now + 1f; step++; return;
        }
        if (step == 2)
        {
            var head = Core.I.players.HeadOf(f.Id.m_SteamID);
            if (Core.I.PlayerCamera != null && head != null) { var look = head.position - Core.I.PlayerCamera.position; Core.I.PlayerCamera.rotation = Quaternion.LookRotation(look); }
            var h = GameObject.Find("MSCCoop_Helmet");
            Probe.L("helmet: " + (h != null ? "active " + h.activeInHierarchy + " at " + h.transform.position + ", head at " + head.position : "missing"));
            next = now + 0.2f; step++; return;
        }
        if (step == 3) { Application.CaptureScreenshot("_MSCCoop_helmet2.png"); next = now + 1.5f; step++; return; }
        if (step == 4) { Core.I.net.Members.Remove(f); Probe.L("done"); Destroy(gameObject); }
    }
}
