using System;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using UnityEngine;
using MSCCoop;

// dev probe: a fake second player sends player state, a driven Satsuma, a door swing and Opus voice into our game
public static class Probe
{
    public static Action<string> L;
    public static void Run(Action<string> log) { L = log; var g = new GameObject("probe_coopsim"); UnityEngine.Object.DontDestroyOnLoad(g); g.AddComponent<CoopSim>(); log("started"); }
}

public class CoopSim : MonoBehaviour
{
    [DllImport("msccoop_voice")] static extern IntPtr mv_enc_create(int bitrate);
    [DllImport("msccoop_voice")] static extern int mv_encode(IntPtr e, float[] pcm, int frame, byte[] output, int max);

    Member f; float t0 = -1f, next; int step; Transform car, door; Rigidbody carRb, doorRb; Vector3 carStart; Quaternion doorStart; int doorId; HingeJoint hinge; float swing; IntPtr enc; ushort seq;
    static void V(BinaryWriter w, Vector3 v) { w.Write(v.x); w.Write(v.y); w.Write(v.z); }
    static void Q(BinaryWriter w, Quaternion q) { w.Write(q.x); w.Write(q.y); w.Write(q.z); w.Write(q.w); }
    void Send(BinaryWriter w) { Dev.InjectReceive(((MemoryStream)w.BaseStream).ToArray(), f); }

    void PlayerState(Vector3 feet, sbyte veh)
    {
        var w = Core.I.net.Writer(Msg.PlayerState); w.Write(Time.realtimeSinceStartup); V(w, feet); w.Write(0f); w.Write(0f); w.Write(veh);
        if (veh >= 0) { V(w, new Vector3(0, 1.2f, 0)); w.Write(0f); }
        w.Write((byte)0); Send(w);
    }

    void CarState(Vector3 p, bool driving)
    {
        var w = Core.I.net.Writer(Msg.VehicleState);
        w.Write((sbyte)0); w.Write(Time.realtimeSinceStartup); V(w, p); Q(w, car.rotation); V(w, car.forward * 3f); V(w, Vector3.zero);
        w.Write(2500f); w.Write((sbyte)1); w.Write(0.6f); w.Write(0f); w.Write((byte)0); w.Write(driving); Send(w);
    }

    void Update()
    {
        if (!Core.I.InGame || Core.I.PlayerRoot == null) return;
        if (t0 < 0f) { t0 = Time.realtimeSinceStartup; next = t0 + 15f; return; }
        float now = Time.realtimeSinceStartup;
        if (now < next) return;
        try { Step(now); } catch (Exception e) { Probe.L("probe error: " + e); Destroy(gameObject); }
    }

    void Step(float now)
    {
        var me = Core.I.PlayerRoot.position;
        if (step == 0)
        {
            f = new Member { Id = new Steamworks.CSteamID(76561190000000003UL), Name = "simfriend" };
            Core.I.net.Members.Add(f); // so P2P-less lookups (players, voice) treat it as a member
            car = GameObject.Find("SATSUMA(557kg, 248)").transform; carRb = car.GetComponent<Rigidbody>(); carStart = car.position;
            var hj = Resources.FindObjectsOfTypeAll<HingeJoint>().FirstOrDefault(h => h.name.ToLower().Contains("door") && h.transform.root.name.StartsWith("SATSUMA"))
                  ?? Resources.FindObjectsOfTypeAll<HingeJoint>().FirstOrDefault(h => h.name.ToLower().Contains("door") && h.gameObject.activeInHierarchy);
            door = hj != null ? hj.transform : null; doorRb = hj != null ? hj.GetComponent<Rigidbody>() : null;
            if (door != null) { hinge = hj; doorId = Ids.Of(door, "door"); doorStart = door.localRotation;
                var lim = hj.limits; swing = hj.useLimits ? Mathf.Clamp(Mathf.Abs(lim.max) > Mathf.Abs(lim.min) ? lim.max : lim.min, -70f, 70f) : 60f;
                Probe.L("hinge axis " + hj.axis + " limits " + (hj.useLimits ? lim.min + ".." + lim.max : "none") + " spring " + hj.useSpring + " motor " + hj.useMotor + "; swinging " + swing); }
            Probe.L("car at " + carStart + ", door " + (door != null ? door.name : "none"));
            PlayerState(me + new Vector3(2, 0, 0), -1);
            next = now + 1f; step++; return;
        }
        if (step >= 1 && step <= 30)
        {
            // drive the Satsuma 4.5 m forward over 2 s, the fake player sitting in it
            float k = step / 30f;
            CarState(carStart + car.forward * 4.5f * k, true);
            PlayerState(me, 0);
            if (step == 15) Probe.L("while driven: car kinematic " + carRb.isKinematic + ", enter trigger blocked " + IsBlocked());
            next = now + 0.066f; step++; return;
        }
        if (step == 31)
        {
            Probe.L("car moved " + (car.position - carStart).magnitude.ToString("0.00") + " m (sent 4.5)");
            var w = Core.I.net.Writer(Msg.VehicleRelease); w.Write((sbyte)0); V(w, carStart + car.forward * 4.5f); Q(w, car.rotation); w.Write((byte)0); Send(w);
            next = now + 2.5f; step++; return;
        }
        if (step == 32)
        {
            Probe.L("after release: car kinematic " + carRb.isKinematic + ", enter trigger blocked " + IsBlocked());
            if (door == null) { step = 50; return; }
            next = now; step = 33; return;
        }
        if (step >= 33 && step <= 48)
        {
            float k = (step - 32) / 16f;
            var w = Core.I.net.Writer(Msg.DoorState); w.Write((byte)1); w.Write(doorId); Q(w, doorStart * Quaternion.AngleAxis(swing * k, hinge.axis)); w.Write(step == 48); Send(w);
            next = now + 0.066f; step++; return;
        }
        if (step == 49)
        {
            Probe.L("door right after the last state: " + Quaternion.Angle(doorStart, door.localRotation).ToString("0") + " deg (sent " + Mathf.Abs(swing).ToString("0") + ")");
            next = now + 1.5f; step = 90; return;
        }
        if (step == 90)
        {
            Probe.L("door 1.5 s later: " + Quaternion.Angle(doorStart, door.localRotation).ToString("0") + " deg, kinematic " + (doorRb != null && doorRb.isKinematic));
            next = now; step = 50; return;
        }
        if (step >= 50 && step <= 74)
        {
            // half a second of a 220 Hz tone as Opus voice from the fake player
            if (enc == IntPtr.Zero) enc = mv_enc_create(128000);
            var pcm = new float[960]; for (int i = 0; i < 960; i++) pcm[i] = 0.3f * Mathf.Sin(2f * Mathf.PI * 220f * ((step - 50) * 960 + i) / 48000f);
            var buf = new byte[1500]; int n = mv_encode(enc, pcm, 960, buf, buf.Length);
            seq++;
            var w = Core.I.net.Writer(Msg.VoiceData); w.Write(seq); w.Write((ushort)n); w.Write(buf, 0, n); Send(w);
            PlayerState(me + new Vector3(2, 0, 0), -1);
            if (step == 60) Probe.L("voice packet " + n + " bytes; fake player talking: " + Core.I.voiceChat.IsTalking(f.Id.m_SteamID));
            next = now + 0.02f; step++; return;
        }
        if (step == 75)
        {
            Core.I.net.Members.Remove(f);
            Probe.L("done"); Destroy(gameObject);
        }
    }

    bool IsBlocked()
    {
        var dt = car.GetComponentsInChildren<Transform>(true).FirstOrDefault(t => t.name == "DriveTrigger");
        return dt != null && !dt.gameObject.activeSelf;
    }
}
