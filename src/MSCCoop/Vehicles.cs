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
            "RCO_RUSCKO12(270)", "KEKMET(350-400psi)", "JONNEZ ES(Clone)", "COMBINE(350-400psi)", "BOAT", // new ones only at the end: the index is the id
        };
        const float SendInterval = 1f / 25f;

        class Veh
        {
            public int index; public string name;
            public Transform tr;
            public Rigidbody rb;
            public Drivetrain dt;
            public Wheel[] wheels; public float[] wheelRot; public Vector3[] wheelLast;
            public bool dtWasEnabled;
            public bool streaming; public float stillSince;          // we simulate it and send it (driving it, or it moved near us)
            public Transform[] joints; public Quaternion[] jointRot; public bool haveJoints; // front loader arm etc.
            public GameObject driveTrigger; public ulong remoteDriver; public float remoteDriverUntil; // occupancy
            // remote control
            public ulong driver;
            public float lastRecv;
            public bool held, wasKinematic;
            public Vector3 guardVel, guardAng; // last physics step, for the yeet guard
            public RigidbodyInterpolation wasInterp;
            public readonly List<Snap> buf = new List<Snap>();
            public float offset, interval = SendInterval, lastSender = -1f, jitter; public bool haveOffset;
            public Snap last;
        }
        // moving parts of a vehicle that the driver controls (the tractor's front loader)
        static readonly string[] JointPaths = { "Frontloader/ArmPivot", "Frontloader/ArmPivot/Arm", "Frontloader/ArmPivot/Arm/LoaderPivot", "Frontloader/ArmPivot/Arm/LoaderPivot/Loader" };
        float sceneStart;

        struct Snap { public float t; public Vector3 pos, vel, ang; public Quaternion rot; public float rpm, throttle, steer; public int gear; }

        readonly List<Veh> vehs = new List<Veh>();
        Core core;
        float nextSend;
        int drivingIndex = -1;

        void Start()
        {
            core = Core.I;
            core.net.On(Msg.VehicleState, OnState);
            core.net.On(Msg.VehicleRelease, (m, r) =>
            {
                int i = r.ReadSByte(); var pos = Players.R(r); var rot = new Quaternion(r.ReadSingle(), r.ReadSingle(), r.ReadSingle(), r.ReadSingle());
                var v = Get_(i);
                ReadJoints(r, v);
                if (v == null || v.driver != m.Id.m_SteamID) return;
                v.tr.position = pos; v.tr.rotation = rot; ApplyJoints(v, 1f);
                Release(v, false); // came to rest at the same spot as on their screen
                if (v.rb != null && !v.rb.isKinematic) { v.rb.velocity = Vector3.zero; v.rb.angularVelocity = Vector3.zero; v.rb.Sleep(); }
            });
            core.net.On(Msg.VehicleSnap, OnSnapshot);
        }

        float nextFind;

        public void OnScene(bool inGame)
        {
            vehs.Clear(); drivingIndex = -1; nextFind = 0f; sceneStart = Time.realtimeSinceStartup;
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
                Add(go, i, Names[i]);
            }
        }

        void Add(GameObject go, int i, string name)
        {
            var wh = go.GetComponentsInChildren<Wheel>(true);
            var joints = JointPaths.Select(pth => go.transform.Find(pth)).Where(t => t != null).ToArray();
            var dtrig = go.GetComponentsInChildren<Transform>(true).FirstOrDefault(t => t.name == "DriveTrigger");
            vehs.Add(new Veh { index = i, name = name, tr = go.transform, rb = go.GetComponent<Rigidbody>(), dt = go.GetComponent<Drivetrain>(), wheels = wh, wheelRot = new float[wh.Length], wheelLast = new Vector3[wh.Length],
                               joints = joints, jointRot = new Quaternion[joints.Length], driveTrigger = dtrig != null ? dtrig.gameObject : null });
            Log.Info("vehicle found: " + name + (dtrig != null ? "" : " (no DriveTrigger: can't block a second driver)"));
        }

        // a vehicle made during the session (the spawner): synced like the others under an index the host gave it
        public const int FirstSpawned = 20;
        public void AddSpawned(GameObject go, int index, string name) { if (Get_(index) == null) Add(go, index, name + " #" + (index - FirstSpawned + 1)); }
        public static string[] Spawnable { get { return Names.Where(n => !n.StartsWith("SATSUMA")).ToArray(); } } // the Satsuma's parts live outside it

        public void Clear() { foreach (var v in vehs) if (v.held) Release(v, false); }
        public void OnMemberLeft(CSteamID id) { foreach (var v in vehs) { if (v.driver == id.m_SteamID) Release(v, true); if (v.remoteDriver == id.m_SteamID) v.remoteDriver = 0; } }

        Veh Get_(int index) { foreach (var v in vehs) if (v.index == index) return v; return null; }
        public bool IsVehicleRoot(Transform root) { foreach (var v in vehs) if (v.tr == root) return true; return Array.IndexOf(Names, root.name) >= 0; }

        // A vehicle nobody drives that suddenly gets a speed no push could give it in one physics step (two games' physics
        // fighting: a floor jack or an item played back into it) keeps the speed it had instead.
        void YeetGuard()
        {
            int driving = LocalDrivingIndex();
            foreach (var v in vehs)
            {
                if (v.rb == null || v.held || v.rb.isKinematic || v.index == driving || v.remoteDriver != 0) continue;
                var vel = v.rb.velocity;
                if (vel.magnitude > 12f && (vel - v.guardVel).magnitude > 9f)
                {
                    v.rb.velocity = v.guardVel; v.rb.angularVelocity = v.guardAng;
                    Log.Info("yeet stopped: " + v.name + " jumped to " + vel.magnitude.ToString("0") + " m/s in one step");
                    continue;
                }
                v.guardVel = vel; v.guardAng = v.rb.angularVelocity;
            }
        }

        public IEnumerable<Transform> RemoteDriven() { foreach (var v in vehs) if (v.held && v.tr != null) yield return v.tr; }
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
            Playback();
            YeetGuard();
            try
            {
                if (vehs.Count(x => x.index < Names.Length) < Names.Length && Time.realtimeSinceStartup > nextFind) { nextFind = Time.realtimeSinceStartup + 5f; FindMissing(); }
                int now = LocalDrivingIndex();
                if (now != drivingIndex)
                {
                    drivingIndex = now;
                    if (now >= 0) { var v = Get_(now); if (v != null && v.held) Release(v, false); { var dv = Get_(now); Log.Info("driving " + (dv != null ? dv.name : "?")); } }
                }
                float t = Time.realtimeSinceStartup;
                bool canClaim = core.net.InLobby && t - sceneStart > 15f && core.PlayerRoot != null;
                foreach (var v in vehs)
                {
                    if (v.rb == null) continue;
                    bool driving = v.index == drivingIndex, moving = Moving(v);
                    if (driving) v.streaming = true;
                    // nobody drives it but it moves here (pushed, lifted, towed, rolling): our physics result is the one to show
                    // (two players working at one car are about as close: the other's game keeps it for a while after it last moved
                    // it, and taking over needs being clearly closer, or both games' physics fight over it, e.g. on the floor jack)
                    else if (canClaim && !v.held && !v.streaming && moving && v.remoteDriver == 0 && (v.tr.position - core.PlayerRoot.position).sqrMagnitude < 40f * 40f
                             && t - v.lastRecv > 4f
                             && (v.tr.position - core.PlayerRoot.position).magnitude + 1.5f < core.players.NearestRemote(v.tr.position)) // the closest player moved it
                    { v.streaming = true; Log.Info("taking over " + v.name + " (moving near us)"); }
                    if (v.streaming && !driving)
                    {
                        if (moving) v.stillSince = t;
                        else if (t - v.stillSince > 1f) { v.streaming = false; SendRest(v); }
                    }
                }
                if (core.net.InLobby && t >= nextSend)
                {
                    nextSend = t + SendInterval;
                    foreach (var v in vehs) if (v.streaming && v.rb != null) SendState(v);
                }
                foreach (var v in vehs) if (v.held && t - v.lastRecv > 2f) Release(v, true); // sender went quiet
                // someone else is in the driver's seat: you can't get in to drive it as well
                foreach (var v in vehs)
                {
                    if (v.remoteDriver != 0 && t > v.remoteDriverUntil) { v.remoteDriver = 0; Log.Info(v.name + " is free"); }
                    if (v.driveTrigger != null)
                    {
                        bool block = v.remoteDriver != 0 && v.index != drivingIndex;
                        if (block == v.driveTrigger.activeSelf) v.driveTrigger.SetActive(!block);
                    }
                }
            }
            catch (Exception e) { Log.Error("Vehicles.FixedUpdate", e); }
        }

        static bool Moving(Veh v)
        {
            return !v.rb.isKinematic && !v.rb.IsSleeping() && (v.rb.velocity.sqrMagnitude > 0.04f || v.rb.angularVelocity.sqrMagnitude > 0.04f);
        }

        void SendRest(Veh v)
        {
            var w = core.net.Writer(Msg.VehicleRelease);
            w.Write((sbyte)v.index); Players.W(w, v.rb.position); var q = v.rb.rotation; w.Write(q.x); w.Write(q.y); w.Write(q.z); w.Write(q.w);
            WriteJoints(w, v);
            core.net.SendAll(w, true);
        }

        static void WriteJoints(BinaryWriter w, Veh v)
        {
            w.Write((byte)v.joints.Length);
            foreach (var j in v.joints) { var q = j.localRotation; w.Write(q.x); w.Write(q.y); w.Write(q.z); w.Write(q.w); }
        }

        static void ReadJoints(BinaryReader r, Veh v)
        {
            int n = r.ReadByte();
            for (int i = 0; i < n; i++)
            {
                var q = new Quaternion(r.ReadSingle(), r.ReadSingle(), r.ReadSingle(), r.ReadSingle());
                if (v != null && i < v.jointRot.Length) v.jointRot[i] = q;
            }
            if (v != null && n > 0) v.haveJoints = true;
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
            WriteJoints(w, v);
            w.Write(v.index == drivingIndex);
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
            ReadJoints(r, index == drivingIndex ? null : v);
            bool theyDrive = r.ReadBoolean();
            if (v != null && theyDrive)
            {
                if (v.remoteDriver != m.Id.m_SteamID) Log.Info(m.Name + " is driving " + v.name);
                v.remoteDriver = m.Id.m_SteamID; v.remoteDriverUntil = Time.realtimeSinceStartup + 1.5f;
            }
            if (v == null || v.rb == null || index == drivingIndex) return; // we drive it ourselves
            if (v.streaming) { v.streaming = false; Log.Info(m.Name + " took over " + v.name); } // they simulate it now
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
                v.rb.isKinematic = true; v.rb.interpolation = RigidbodyInterpolation.Interpolate; // moved by physics moves (pushes things)
                // the game's drivetrain would keep resetting rpm on a car that is not simulated here;
                // pause it and feed it the driver's rpm/throttle so the engine sound plays
                if (v.dt != null) { v.dtWasEnabled = v.dt.enabled; v.dt.enabled = false; }
                for (int i = 0; i < v.wheels.Length; i++) v.wheelLast[i] = v.wheels[i].transform.position;
                Log.Info(m.Name + " moves " + v.name);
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

        void Playback()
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
                if (v.rb != null) { v.rb.MovePosition(pos); v.rb.MoveRotation(rot); } else { v.tr.position = pos; v.tr.rotation = rot; }
                if (v.dt != null) { v.dt.rpm = Mathf.Lerp(v.dt.rpm, lastS.rpm, 0.3f); v.dt.gear = lastS.gear; v.dt.throttle = lastS.throttle; }
            }
        }

        static void ApplyJoints(Veh v, float k)
        {
            if (!v.haveJoints) return;
            for (int i = 0; i < v.joints.Length; i++) if (v.joints[i] != null) v.joints[i].localRotation = Quaternion.Slerp(v.joints[i].localRotation, v.jointRot[i], k);
        }

        // where every vehicle nobody drives is right now (sent to a player who joins)
        public void SendSnapshot(Steamworks.CSteamID to)
        {
            var list = vehs.Where(v => v.rb != null && v.index != drivingIndex && !v.held).ToList();
            var w = core.net.Writer(Msg.VehicleSnap);
            w.Write((byte)list.Count);
            foreach (var v in list) { w.Write((sbyte)v.index); Players.W(w, v.rb.position); var q = v.rb.rotation; w.Write(q.x); w.Write(q.y); w.Write(q.z); w.Write(q.w); WriteJoints(w, v); }
            core.net.SendTo(to, w, true);
        }

        void OnSnapshot(Member m, BinaryReader r)
        {
            if (!m.IsHost) return;
            int n = r.ReadByte();
            for (int k = 0; k < n; k++)
            {
                int i = r.ReadSByte(); var pos = Players.R(r); var rot = new Quaternion(r.ReadSingle(), r.ReadSingle(), r.ReadSingle(), r.ReadSingle());
                var v = Get_(i); ReadJoints(r, v);
                if (v == null || v.rb == null || i == drivingIndex || v.held) continue;
                v.tr.position = pos; v.tr.rotation = rot; ApplyJoints(v, 1f);
                if (!v.rb.isKinematic) { v.rb.velocity = Vector3.zero; v.rb.angularVelocity = Vector3.zero; v.rb.Sleep(); }
            }
            Log.Info("vehicle positions from host: " + n);
        }

        // wheels: spin from the ground speed at each wheel and steer like the driver's (after the game's own Wheel.Update)
        void LateUpdate()
        {
            float dt = Mathf.Max(Time.deltaTime, 1e-4f);
            foreach (var v in vehs)
            {
                if (!v.held || v.buf.Count == 0) continue;
                ApplyJoints(v, 1f - Mathf.Exp(-15f * dt)); // the arm follows the driver's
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
