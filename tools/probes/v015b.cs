using System;
using System.IO;
using System.Linq;
using UnityEngine;
using MSCCoop;
using HutongGames.PlayMaker;

public static class Probe
{
    public static Action<string> L;
    public static void Run(Action<string> log) { L = log; var g = new GameObject("probe_v015b"); UnityEngine.Object.DontDestroyOnLoad(g); g.AddComponent<V015b>(); log("started"); }
}

public class V015b : MonoBehaviour
{
    float t0 = -1f, next; int step; Member f; GameObject bat;
    static void V(BinaryWriter w, Vector3 v) { w.Write(v.x); w.Write(v.y); w.Write(v.z); }
    void Send(BinaryWriter w) { Dev.InjectReceive(((MemoryStream)w.BaseStream).ToArray(), f); }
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
            f = new Member { Id = new Steamworks.CSteamID(76561190000000007UL), Name = "simfriend" };
            Core.I.net.Members.Add(f);
            var fwd = Core.I.PlayerCamera != null ? Core.I.PlayerCamera.forward : me.forward; fwd.y = 0; fwd.Normalize();
            var pos = me.position + fwd * 1.6f; float yaw = Quaternion.LookRotation(-fwd).eulerAngles.y;
            for (int i = 0; i < 3; i++) { var w = Core.I.net.Writer(Msg.PlayerState); w.Write(Time.realtimeSinceStartup + i * 0.05f); V(w, pos); w.Write(yaw); w.Write(0f); w.Write((sbyte)-1); w.Write((byte)0); Send(w); }
            next = now + 1f; step++; return;
        }
        if (step == 1)
        {
            var w = Core.I.net.Writer(Msg.PlayerHelmet); w.Write(true); Send(w);
            var h = GameObject.Find("MSCCoop_Helmet"); Probe.L("helmet on avatar: " + (h != null && h.activeInHierarchy));
            next = now + 1.5f; step++; return;
        }
        if (step == 2)
        {
            if (Core.I.PlayerCamera != null) Core.I.PlayerCamera.LookAt(Core.I.players.HeadOf(f.Id.m_SteamID));
            next = now + 0.3f; step++; return;
        }
        if (step == 3)
        {
            Application.CaptureScreenshot("_MSCCoop_helmet.png");
            // charger: a battery from the friend
            bat = UnityEngine.Object.FindObjectsOfType<PlayMakerFSM>().Where(x => x.FsmName == "Use" && x.FsmVariables.FindFsmFloat("ChargeMax") != null && x.GetComponent<Rigidbody>() != null).Select(x => x.gameObject).FirstOrDefault();
            if (bat == null) { Probe.L("no battery in this world"); next = now + 1f; step = 9; return; }
            var ch = GameObject.Find("YARD/Building/Garage/BatteryCharger/TriggerCharger");
            bat.transform.position = ch.transform.position + Vector3.up * 0.1f;
            var rb = bat.GetComponent<Rigidbody>(); rb.velocity = Vector3.zero;
            int id = Core.I.items.IdOf(bat);
            Probe.L("battery " + bat.name + " id " + id);
            var w = Core.I.net.Writer(Msg.ChargerAttach); w.Write(id); Send(w);
            next = now + 2f; step++; return;
        }
        if (step == 4)
        {
            var clamps = GameObject.Find("YARD/Building/Garage/BatteryCharger").transform.Find("Clamps");
            var plus = Resources.FindObjectsOfTypeAll<Transform>().First(t => t.name == "ClampPlus" && t.root.name == "YARD");
            Probe.L("clamps on battery: " + (clamps == null ? "clamps moved (good)" : "no") + ", ClampPlus parent " + (plus.parent != null ? plus.parent.name : "-") + ", charger state " + Resources.FindObjectsOfTypeAll<PlayMakerFSM>().First(x => x.name == "TriggerCharger").ActiveStateName);
            next = now + 1f; step = 9; return;
        }
        if (step == 9) { Core.I.net.Members.Remove(f); Probe.L("done"); Destroy(gameObject); }
    }
}
