using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Steamworks;
using UnityEngine;

namespace MSCCoop
{
    // Vehicle sync: whoever is in the driver's seat simulates the vehicle and streams its state;
    // everyone else holds their copy kinematic and plays the stream back with snapshot interpolation.
    public class Vehicles : MonoBehaviour
    {
        // stable index = position in this list (same on every machine)
        static readonly string[] Names =
        {
            "SATSUMA(557kg, 248)", "HAYOSIKO(1500kg, 250)", "GIFU(750/450psi)", "FERNDALE(1630kg)",
            "RCO_RUSCKO12(270)", "KEKMET(350-400psi)", "JONNEZ ES(Clone)", "COMBINE(350-400psi)",
        };
        const float SendInterval = 1f / 25f;

        class Veh
        {
            public int index;
            public Transform tr;
            public Rigidbody rb;
            public Drivetrain dt;
            public Wheel[] wheels; public float[] wheelRot; public Vector3[] wheelLast;
            public bool dtWasEnabled;
            // remote control
            public ulong driver;
            public float lastRecv;
            public bool held, wasKinematic;
            public RigidbodyInterpolation wasInterp;
            public readonly List<Snap> buf = new List<Snap>();
            public float offset, interval = SendInterval, lastSender = -1f, jitter; public bool haveOffset;
            public Snap last;
        }
        struct Snap { public float t; public Vector3 pos, vel, ang; public Quaternion rot; public float rpm, throttle, steer; public int gear; }

        readonly List<Veh> vehs = new List<Veh>();
        Core core;
        float nextSend;
        int drivingIndex = -1;

        void Start()
        {
            core = Core.I;
            core.net.On(Msg.VehicleState, OnState);
            core.net.On(Msg.VehicleRelease, (m, r) => { int i = r.ReadSByte(); var v = Get_(i); if (v != null && v.driver == m.Id.m_SteamID) Release(v, true); });
        }

        float nextFind;

        public void OnScene(bool inGame)
        {
            vehs.Clear(); drivingIndex = -1; nextFind = 0f;
            if (inGame) FindMissing();
        }

        // some vehicles only become active a while after the scene loads; keep looking for the missing ones
        void FindMissing()
        {
            for (int i = 0; i < Names.Length; i++)
            {
                if (Get_(i) != null) continue;
                var go = GameObject.Find(Names[i]);
                if (go == null) continue;
                var wh = go.GetComponentsInChildren<Wheel>(true);
                vehs.Add(new Veh { index = i, tr = go.transform, rb = go.GetComponent<Rigidbody>(), dt = go.GetComponent<Drivetrain>(), wheels = wh, wheelRot = new float[wh.Length], wheelLast = new Vector3[wh.Length] });
                Log.Info("vehicle found: " + Names[i]);
            }
        }

        public void Clear() { foreach (var v in vehs) if (v.held) Release(v, false); }
        public void OnMemberLeft(CSteamID id) { foreach (var v in vehs) if (v.driver == id.m_SteamID) Release(v, true); }

        Veh Get_(int index) { foreach (var v in vehs) if (v.index == index) return v; return null; }
        public bool IsVehicleRoot(Transform root) { foreach (var v in vehs) if (v.tr == root) return true; return Array.IndexOf(Names, root.name) >= 0; }

        public Transform Get(int index) { var v = Get_(index); return v != null ? v.tr : null; }

        public Transform VehicleContaining(Transform t, out int index)
        {
            foreach (var v in vehs) if (v.tr != null && t.IsChildOf(v.tr)) { index = v.index; return v.tr; }
            index = -1; return null;
        }

        // ---------------- local driver ----------------
        void FixedUpdate()
        {
            if (core == null || !core.InGame) return;
            try
            {
                if (vehs.Count < Names.Length && Time.realtimeSinceStartup > nextFind) { nextFind = Time.realtimeSinceStartup + 5f; FindMissing(); }
                int now = LocalDrivingIndex();
                if (now != drivingIndex)
                {
                    if (drivingIndex >= 0 && core.net.InLobby) { var w = core.net.Writer(Msg.VehicleRelease); w.Write((sbyte)drivingIndex); core.net.SendAll(w, true); }
                    drivingIndex = now;
                    if (now >= 0) { var v = Get_(now); if (v != null && v.held) Release(v, false); Log.Info("driving " + Names[now]); }
                }
                if (drivingIndex >= 0 && core.net.InLobby && Time.realtimeSinceStartup >= nextSend)
                {
                    nextSend = Time.realtimeSinceStartup + SendInterval;
                    var v = Get_(drivingIndex);
                    if (v != null && v.rb != null) SendState(v);
                }
                float t = Time.realtimeSinceStartup;
                foreach (var v in vehs) if (v.held && t - v.lastRecv > 2f) Release(v, true); // driver went quiet
            }
            catch (Exception e) { Log.Error("Vehicles.FixedUpdate", e); }
        }

        int LocalDrivingIndex()
        {
            if (core.PlayerRoot == null || core.PlayerCurrentVehicle == null || string.IsNullOrEmpty(core.PlayerCurrentVehicle.Value)) return -1;
            int i; VehicleContaining(core.PlayerRoot, out i);
            return i;
        }

        void SendState(Veh v)
        {
            var w = core.net.Writer(Msg.VehicleState);
            w.Write((sbyte)v.index);
            w.Write(Time.realtimeSinceStartup);
            Players.W(w, v.rb.position);
            var q = v.rb.rotation; w.Write(q.x); w.Write(q.y); w.Write(q.z); w.Write(q.w);
            Players.W(w, v.rb.velocity); Players.W(w, v.rb.angularVelocity);
            w.Write(v.dt != null ? v.dt.rpm : 0f); w.Write((sbyte)(v.dt != null ? v.dt.gear : 0));
            w.Write(v.dt != null ? v.dt.throttle : 0f);
            w.Write(v.wheels.Length > 0 ? v.wheels.Max(x => Mathf.Abs(x.steering) > 0.001f ? x.steering : 0f) + v.wheels.Min(x => Mathf.Abs(x.steering) > 0.001f ? x.steering : 0f) : 0f);
            core.net.SendAll(w, false);
        }

        // ---------------- remote driver ----------------
        void OnState(Member m, BinaryReader r)
        {
            int index = r.ReadSByte();
            var s = new Snap { t = r.ReadSingle(), pos = Players.R(r) };
            s.rot = new Quaternion(r.ReadSingle(), r.ReadSingle(), r.ReadSingle(), r.ReadSingle());
            s.vel = Players.R(r); s.ang = Players.R(r); s.rpm = r.ReadSingle(); s.gear = r.ReadSByte(); s.throttle = r.ReadSingle(); s.steer = r.ReadSingle();
            var v = Get_(index);
            if (v == null || v.rb == null || index == drivingIndex) return; // we drive it ourselves
            float now = Time.realtimeSinceStartup;
            if (v.driver != m.Id.m_SteamID) { v.buf.Clear(); v.haveOffset = false; v.lastSender = -1f; v.driver = m.Id.m_SteamID; }
            if (v.lastSender >= 0f)
            {
                if (s.t <= v.lastSender) return;
                v.interval = Mathf.Lerp(v.interval, Mathf.Clamp(s.t - v.lastSender, 0.01f, 0.3f), 0.1f);
            }
            v.lastSender = s.t;
            float off = now - s.t;
            if (!v.haveOffset || off < v.offset) { v.offset = off; v.haveOffset = true; } else v.offset = Mathf.Lerp(v.offset, off, 0.002f);
            v.jitter = Mathf.Lerp(v.jitter, Mathf.Abs(off - v.offset), 0.1f);
            v.buf.Add(s); if (v.buf.Count > 40) v.buf.RemoveAt(0);
            v.last = s; v.lastRecv = now;
            if (!v.held)
            {
                v.held = true; v.wasKinematic = v.rb.isKinematic; v.wasInterp = v.rb.interpolation;
                v.rb.isKinematic = true; v.rb.interpolation = RigidbodyInterpolation.None;
                // the game's drivetrain would keep resetting rpm on a car that is not simulated here;
                // pause it and feed it the driver's rpm/throttle so the engine sound plays
                if (v.dt != null) { v.dtWasEnabled = v.dt.enabled; v.dt.enabled = false; }
                for (int i = 0; i < v.wheels.Length; i++) v.wheelLast[i] = v.wheels[i].transform.position;
                Log.Info(m.Name + " drives " + Names[index]);
            }
        }

        void Release(Veh v, bool keepMomentum)
        {
            if (!v.held) return;
            v.held = false;
            if (v.rb != null)
            {
                v.rb.isKinematic = v.wasKinematic; v.rb.interpolation = v.wasInterp;
                if (v.dt != null) v.dt.enabled = v.dtWasEnabled;
                if (keepMomentum && !v.rb.isKinematic) { v.rb.velocity = v.last.vel; v.rb.angularVelocity = v.last.ang; }
            }
            v.buf.Clear(); v.driver = 0;
        }

        void Update()
        {
            float now = Time.realtimeSinceStartup;
            foreach (var v in vehs)
            {
                if (!v.held || v.buf.Count == 0 || v.tr == null) continue;
                float delay = Mathf.Clamp(0.04f + v.interval + v.jitter * 2.5f, 0.05f, 0.3f);
                float rt = now - v.offset - delay;
                var buf = v.buf;
                Vector3 pos; Quaternion rot;
                var lastS = buf[buf.Count - 1];
                if (rt >= lastS.t)
                {
                    float ex = Mathf.Min(rt - lastS.t, 0.2f); // brief extrapolation on packet loss
                    pos = lastS.pos + lastS.vel * ex; rot = lastS.rot;
                }
                else if (rt <= buf[0].t) { pos = buf[0].pos; rot = buf[0].rot; }
                else
                {
                    int i = 0; while (i < buf.Count - 2 && buf[i + 1].t < rt) i++;
                    var a = buf[i]; var b = buf[i + 1];
                    float k = (rt - a.t) / Mathf.Max(1e-4f, b.t - a.t);
                    pos = Hermite(a.pos, a.vel, b.pos, b.vel, k, b.t - a.t);
                    rot = Quaternion.Slerp(a.rot, b.rot, k);
                    while (buf.Count > 2 && buf[1].t < rt) buf.RemoveAt(0);
                }
                v.tr.position = pos; v.tr.rotation = rot;
                if (v.dt != null) { v.dt.rpm = Mathf.Lerp(v.dt.rpm, lastS.rpm, 0.3f); v.dt.gear = lastS.gear; v.dt.throttle = lastS.throttle; }
            }
        }

        // wheels: spin from the ground speed at each wheel and steer like the driver's (after the game's own Wheel.Update)
        void LateUpdate()
        {
            float dt = Mathf.Max(Time.deltaTime, 1e-4f);
            foreach (var v in vehs)
            {
                if (!v.held || v.buf.Count == 0) continue;
                float steer = v.buf[v.buf.Count - 1].steer;
                for (int i = 0; i < v.wheels.Length; i++)
                {
                    var w = v.wheels[i];
                    if (w == null || w.model == null) continue;
                    var p = w.transform.position;
                    float fwd = Vector3.Dot(p - v.wheelLast[i], w.transform.forward) / dt;
                    v.wheelLast[i] = p;
                    v.wheelRot[i] += fwd / Mathf.Max(0.05f, w.radius) * dt;
                    float st = w.maxSteeringAngle != 0f ? steer * 0.5f : 0f; // steer was sent as max+min of the steering wheels
                    w.model.transform.localRotation = Quaternion.Euler(0f, w.maxSteeringAngle * st, w.camber + w.caster * st) * Quaternion.AngleAxis(57.29578f * v.wheelRot[i], Vector3.right);
                }
            }
        }

        // cubic Hermite between two samples using their velocities: follows curves instead of cutting corners
        static Vector3 Hermite(Vector3 p0, Vector3 v0, Vector3 p1, Vector3 v1, float t, float dt)
        {
            float t2 = t * t, t3 = t2 * t;
            return (2 * t3 - 3 * t2 + 1) * p0 + (t3 - 2 * t2 + t) * dt * v0 + (-2 * t3 + 3 * t2) * p1 + (t3 - t2) * dt * v1;
        }
    }
}
