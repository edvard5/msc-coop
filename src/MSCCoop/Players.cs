using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Steamworks;
using UnityEngine;

namespace MSCCoop
{
    // Local player -> network at 20 Hz; remote players drawn with snapshot interpolation.
    public class Players : MonoBehaviour
    {
        const float SendInterval = 0.05f;
        readonly Dictionary<ulong, RemotePlayer> remotes = new Dictionary<ulong, RemotePlayer>();
        float nextSend, nextLog;
        Core core;

        void Start()
        {
            core = Core.I;
            core.net.On(Msg.PlayerState, OnState);
        }

        public void OnScene(bool inGame) { Clear(); }

        public void Clear()
        {
            foreach (var r in remotes.Values) if (r != null) Destroy(r.gameObject);
            remotes.Clear();
        }

        public void Remove(CSteamID id)
        {
            RemotePlayer r;
            if (remotes.TryGetValue(id.m_SteamID, out r)) { if (r != null) Destroy(r.gameObject); remotes.Remove(id.m_SteamID); }
        }

        void Update()
        {
            if (core == null || !core.InGame || core.PlayerRoot == null) return;
            if (Core.GhostTest && Time.frameCount % 3 == 0) Ghost();
            if (!core.net.InLobby) return;
            if (Time.realtimeSinceStartup > nextLog)
            {
                nextLog = Time.realtimeSinceStartup + 10f;
                var parts = new List<string>();
                foreach (var kv in remotes) if (kv.Value != null) parts.Add(kv.Value.name + " at " + kv.Value.transform.position);
                Log.Info("me at " + core.PlayerRoot.position + "; remote players: " + (parts.Count == 0 ? "none yet" : string.Join(", ", parts.ToArray())));
            }
            if (Time.realtimeSinceStartup < nextSend) return;
            nextSend = Time.realtimeSinceStartup + SendInterval;
            try { SendState(); } catch (Exception e) { Log.Error("Players.SendState", e); }
        }

        // the local player's state; positions are the feet (bottom of the character controller)
        RemotePlayer.Snap LocalSnap()
        {
            var p = core.PlayerRoot;
            var cam = core.PlayerCamera != null ? core.PlayerCamera : p;
            var s = new RemotePlayer.Snap { t = Time.realtimeSinceStartup, yaw = cam.eulerAngles.y };
            s.pitch = cam.eulerAngles.x; if (s.pitch > 180f) s.pitch -= 360f;
            var cc = p.GetComponent<CharacterController>();
            s.pos = cc != null ? p.TransformPoint(cc.center) - Vector3.up * (cc.height * 0.5f * p.lossyScale.y) : p.position - Vector3.up * 0.9f;
            int veh; Transform vt = core.vehicles.VehicleContaining(p, out veh);
            s.veh = (sbyte)veh;
            // in a vehicle the capsule is not where the body is; the camera (eyes) is, so send that
            if (vt != null) { s.lpos = vt.InverseTransformPoint(cam.position); s.lyaw = Mathf.DeltaAngle(vt.eulerAngles.y, s.yaw); }
            return s;
        }

        void SendState()
        {
            var s = LocalSnap();
            var w = core.net.Writer(Msg.PlayerState);
            w.Write(s.t);
            W(w, s.pos); w.Write(s.yaw); w.Write(s.pitch);
            w.Write(s.veh);
            if (s.veh >= 0) { W(w, s.lpos); w.Write(s.lyaw); }
            core.net.SendAll(w, false);
        }

        // -coop-ghost (testing): a copy of yourself walks 2.5 m in front of the camera, screenshots go to the game folder
        RemotePlayer ghost; float ghostStart = -1f; int shots;
        void Ghost()
        {
            if (ghostStart < 0f) { ghostStart = Time.realtimeSinceStartup; ghost = RemotePlayer.Create("Ghost", 7); Log.Info("ghost spawned"); }
            var s = LocalSnap();
            var cam = core.PlayerCamera != null ? core.PlayerCamera : core.PlayerRoot;
            var fwd = Vector3.ProjectOnPlane(cam.forward, Vector3.up).normalized;
            float tt = Time.realtimeSinceStartup - ghostStart;
            // walk back and forth sideways for the first 8 s, then stand
            var side = Vector3.Cross(Vector3.up, fwd);
            float sway = tt < 8f ? Mathf.Sin(tt * 0.8f) * 1.5f : 0f;
            s.pos += fwd * 2.5f + side * sway; s.yaw += tt < 8f ? 90f : 180f; s.veh = -1;
            ghost.Add(s, Time.realtimeSinceStartup);
            if (shots < 3 && tt > 3f + shots * 3f) { Application.CaptureScreenshot("_MSCCoop_shot" + shots + ".png"); Log.Info("screenshot " + shots); shots++; }
        }

        void OnState(Member m, BinaryReader r)
        {
            if (!core.InGame) return;
            var s = new RemotePlayer.Snap { t = r.ReadSingle(), pos = R(r), yaw = r.ReadSingle(), pitch = r.ReadSingle(), veh = r.ReadSByte() };
            if (s.veh >= 0) { s.lpos = R(r); s.lyaw = r.ReadSingle(); }
            RemotePlayer rp;
            if (!remotes.TryGetValue(m.Id.m_SteamID, out rp) || rp == null)
            {
                rp = RemotePlayer.Create(m.Name, m.Id.m_SteamID);
                remotes[m.Id.m_SteamID] = rp;
            }
            rp.Add(s, Time.realtimeSinceStartup);
        }

        internal static void W(BinaryWriter w, Vector3 v) { w.Write(v.x); w.Write(v.y); w.Write(v.z); }
        internal static Vector3 R(BinaryReader r) { return new Vector3(r.ReadSingle(), r.ReadSingle(), r.ReadSingle()); }
    }

    public class RemotePlayer : MonoBehaviour
    {
        public struct Snap { public float t; public Vector3 pos; public float yaw, pitch; public sbyte veh; public Vector3 lpos; public float lyaw; }

        readonly List<Snap> buf = new List<Snap>();
        float offset; bool haveOffset; float interval = 0.05f, lastSender = -1f, jitter;
        Transform nameTag; TextMesh tagText;
        Model model;
        Vector3 lastPos; float speed, phase; bool sitting;

        // Body built from one of the game's own pedestrians (no assets shipped); simple figure if none is found.
        class Model
        {
            public Transform head, thighL, thighR, kneeL, kneeR, shoulderL, shoulderR, armL, armR;
            public readonly Dictionary<Transform, Quaternion> rest = new Dictionary<Transform, Quaternion>();
            public Animation anim; public string walk, idle;
            public float eyeHeight = 1.62f; // eyes above the feet when standing
        }

        public static RemotePlayer Create(string name, ulong id)
        {
            var root = new GameObject("MSCCoop_Player_" + name);
            var rp = root.AddComponent<RemotePlayer>();
            try { rp.model = BuildModel(root.transform, id); } catch (Exception e) { Log.Error("BuildModel", e); }
            if (rp.model == null) BuildSimple(root.transform, id);
            var tagGo = new GameObject("tag");
            tagGo.transform.parent = root.transform;
            tagGo.transform.localPosition = new Vector3(0, 2.05f, 0);
            var tm = tagGo.AddComponent<TextMesh>();
            var font = (Font)Resources.GetBuiltinResource(typeof(Font), "Arial.ttf");
            tm.font = font; tm.text = name; tm.characterSize = 0.05f; tm.fontSize = 48; tm.anchor = TextAnchor.MiddleCenter; tm.color = Color.white;
            tagGo.GetComponent<MeshRenderer>().material = font.material;
            rp.nameTag = tagGo.transform; rp.tagText = tm;
            return rp;
        }

        static Model BuildModel(Transform root, ulong id)
        {
            var humans = GameObject.Find("HUMANS");
            Transform walkers = humans != null ? humans.transform.Find("Randomizer/Walkers") : null;
            var sources = new List<Transform>();
            if (walkers != null)
                for (int i = 0; i < walkers.childCount; i++) { var c = walkers.GetChild(i).Find("Pivot/Char"); if (c != null && c.Find("bodymesh") != null) sources.Add(c); }
            if (sources.Count == 0) { Log.Info("no pedestrian model found, using a simple figure"); return null; }
            var src = sources[(int)(id % (ulong)sources.Count)];
            var ch = (GameObject)UnityEngine.Object.Instantiate(src.gameObject);
            ch.name = "Char";
            foreach (var c in ch.GetComponentsInChildren<Component>(true))
                if (c is PlayMakerFSM || c is AudioSource || c is Joint) UnityEngine.Object.DestroyImmediate(c);
            foreach (var c in ch.GetComponentsInChildren<Component>(true))
                if (c is Collider || c is Rigidbody) UnityEngine.Object.DestroyImmediate(c);
            ch.transform.parent = root;
            ch.transform.localPosition = new Vector3(0, 0.82f, 0);   // as under the pedestrian's Pivot (Pivot sits on the ground)
            ch.transform.localRotation = Quaternion.Euler(0, 270f, 0);
            ch.SetActive(true);
            foreach (var smr in ch.GetComponentsInChildren<SkinnedMeshRenderer>(true)) { smr.updateWhenOffscreen = true; smr.gameObject.SetActive(true); }

            var m = new Model();
            Func<string, Transform> F = n => Deep(ch.transform, n);
            m.head = F("HeadPivot"); m.thighL = F("thig_left"); m.thighR = F("thig_right"); m.kneeL = F("knee_left"); m.kneeR = F("knee_right");
            m.shoulderL = F("shoulder_left"); m.shoulderR = F("shoulder_right"); m.armL = F("arm_left"); m.armR = F("arm_right");
            var sk = ch.transform.Find("skeleton");
            m.anim = sk != null ? sk.GetComponent<Animation>() : null;
            var clips = new List<string>();
            if (m.anim != null)
            {
                foreach (AnimationState st in m.anim) clips.Add(st.name);
                m.walk = clips.FirstOrDefault(c => c.ToLower().Contains("walk"));
                m.idle = clips.FirstOrDefault(c => c.ToLower().Contains("idle") || c.ToLower().Contains("stand"));
                foreach (var a in ch.GetComponentsInChildren<Animation>(true)) if (a != m.anim) a.enabled = false; // gesture layers of the pedestrian
                // rest pose = the standing clip, not whatever stride the pedestrian was in when copied
                if (m.idle != null) { m.anim.Play(m.idle); m.anim.Sample(); }
            }
            foreach (var t in new[] { m.head, m.thighL, m.thighR, m.kneeL, m.kneeR, m.shoulderL, m.shoulderR, m.armL, m.armR }) if (t != null) m.rest[t] = t.localRotation;
            if (m.head != null) m.eyeHeight = m.head.position.y - root.position.y + 0.08f;
            Log.Info("player model from pedestrian " + src.parent.parent.name + ", clips: " + (clips.Count == 0 ? "none" : string.Join(", ", clips.ToArray())) + " walk=" + m.walk + " idle=" + m.idle);
            return m;
        }

        static Transform Deep(Transform t, string name)
        {
            if (t.name == name) return t;
            for (int i = 0; i < t.childCount; i++) { var r = Deep(t.GetChild(i), name); if (r != null) return r; }
            return null;
        }

        static void BuildSimple(Transform root, ulong id)
        {
            var color = Hsv((id % 97) / 97f, 0.6f, 0.9f);
            Prim(PrimitiveType.Capsule, root, new Vector3(0, 0.85f, 0), new Vector3(0.5f, 0.85f, 0.35f), color);
            var head = Prim(PrimitiveType.Sphere, root, new Vector3(0, 1.62f, 0), Vector3.one * 0.26f, new Color(0.95f, 0.8f, 0.7f)).transform;
            Prim(PrimitiveType.Cube, head, new Vector3(0, -0.05f, 0.5f), new Vector3(0.25f, 0.25f, 0.4f), new Color(0.9f, 0.7f, 0.6f));
        }

        static Color Hsv(float h, float s, float v)
        {
            float r = Mathf.Abs(h * 6f - 3f) - 1f, g = 2f - Mathf.Abs(h * 6f - 2f), b = 2f - Mathf.Abs(h * 6f - 4f);
            return new Color(Mathf.Lerp(1f, Mathf.Clamp01(r), s) * v, Mathf.Lerp(1f, Mathf.Clamp01(g), s) * v, Mathf.Lerp(1f, Mathf.Clamp01(b), s) * v);
        }

        static GameObject Prim(PrimitiveType t, Transform parent, Vector3 lp, Vector3 ls, Color c)
        {
            var g = GameObject.CreatePrimitive(t);
            var col = g.GetComponent<Collider>(); if (col != null) UnityEngine.Object.Destroy(col);
            g.transform.parent = parent; g.transform.localPosition = lp; g.transform.localScale = ls; g.transform.localRotation = Quaternion.identity;
            g.GetComponent<Renderer>().material.color = c;
            return g;
        }

        public void Add(Snap s, float now)
        {
            if (lastSender >= 0f)
            {
                if (s.t <= lastSender) return;
                interval = Mathf.Lerp(interval, Mathf.Clamp(s.t - lastSender, 0.02f, 0.3f), 0.1f);
            }
            lastSender = s.t;
            float off = now - s.t;
            if (!haveOffset || off < offset) { offset = off; haveOffset = true; }
            else offset = Mathf.Lerp(offset, off, 0.002f);
            jitter = Mathf.Lerp(jitter, Mathf.Abs(off - offset), 0.1f);
            if (buf.Count > 0 && (s.pos - buf[buf.Count - 1].pos).sqrMagnitude > 64f && s.veh < 0) { buf.Clear(); lastPos = s.pos; }
            buf.Add(s);
            if (buf.Count > 40) buf.RemoveAt(0);
        }

        void LateUpdate()
        {
            if (buf.Count == 0) return;
            float delay = Mathf.Clamp(0.05f + interval + jitter * 2.5f, 0.06f, 0.35f);
            float rt = Time.realtimeSinceStartup - offset - delay;
            Snap a = buf[0], b = buf[0]; float k = 0f;
            if (rt >= buf[buf.Count - 1].t) { a = b = buf[buf.Count - 1]; }
            else if (rt > buf[0].t)
            {
                for (int i = 0; i < buf.Count - 1; i++)
                    if (buf[i].t <= rt && rt <= buf[i + 1].t) { a = buf[i]; b = buf[i + 1]; k = (rt - a.t) / Mathf.Max(1e-4f, b.t - a.t); break; }
                while (buf.Count > 2 && buf[1].t < rt) buf.RemoveAt(0);
            }

            Vector3 pos; float yaw;
            Transform va = a.veh >= 0 ? Core.I.vehicles.Get(a.veh) : null;
            sitting = va != null && a.veh == b.veh;
            if (sitting)
            {
                pos = va.TransformPoint(Vector3.Lerp(a.lpos, b.lpos, k));
                yaw = va.eulerAngles.y + Mathf.LerpAngle(a.lyaw, b.lyaw, k);
            }
            else
            {
                pos = Vector3.Lerp(a.pos, b.pos, k);
                yaw = Mathf.LerpAngle(a.yaw, b.yaw, k);
            }
            float dt = Mathf.Max(Time.deltaTime, 1e-4f);
            var flat = pos - lastPos; flat.y = 0f;
            speed = Mathf.Lerp(speed, sitting ? 0f : Mathf.Min(flat.magnitude / dt, 8f), 1f - Mathf.Exp(-8f * dt));
            lastPos = pos;
            // seated: pos is the driver's eye position; hang the body below it (sitting does not change the spine)
            transform.position = sitting ? pos - Vector3.up * (model != null ? model.eyeHeight : 1.62f) : pos;
            transform.rotation = Quaternion.Euler(0, yaw, 0);
            Animate(Mathf.Lerp(a.pitch, b.pitch, k), dt);

            var cam = Camera.main;
            if (cam != null)
            {
                nameTag.rotation = Quaternion.LookRotation(nameTag.position - cam.transform.position);
                tagText.characterSize = Mathf.Clamp(Vector3.Distance(cam.transform.position, nameTag.position) * 0.004f, 0.03f, 0.4f);
            }
        }

        void Animate(float pitch, float dt)
        {
            if (model == null) return;
            var m = model;
            bool clipWalk = m.anim != null && m.walk != null && !sitting;
            if (sitting && m.anim != null && m.anim.isPlaying) m.anim.Stop();
            if (clipWalk)
            {
                if (speed > 0.3f) { m.anim.CrossFade(m.walk, 0.2f); m.anim[m.walk].speed = Mathf.Clamp(speed / 1.3f, 0.5f, 2.5f); }
                else if (m.idle != null) m.anim.CrossFade(m.idle, 0.3f);
                else m.anim.Stop();
            }
            // our own bones: start from the rest pose each frame, then bend in world space around the body's axes
            foreach (var kv in m.rest)
                if (!clipWalk || kv.Key == m.head) kv.Key.localRotation = kv.Value;
            var right = transform.right;
            if (sitting)
            {
                Bend(m.thighL, -85f, right); Bend(m.thighR, -85f, right); Bend(m.kneeL, 85f, right); Bend(m.kneeR, 85f, right);
            }
            else if (!clipWalk)
            {
                float amt = Mathf.Clamp01(speed / 1.5f);
                phase += dt * Mathf.Lerp(4f, 9f, Mathf.Clamp01(speed / 5f)) * (amt > 0.01f ? 1f : 0f);
                float sw = Mathf.Sin(phase) * 30f * amt;
                Bend(m.thighL, sw, right); Bend(m.thighR, -sw, right);
                Bend(m.kneeL, Mathf.Max(0f, Mathf.Sin(phase)) * 45f * amt, right); Bend(m.kneeR, Mathf.Max(0f, -Mathf.Sin(phase)) * 45f * amt, right);
                Bend(m.shoulderL, -sw * 0.7f, right); Bend(m.shoulderR, sw * 0.7f, right);
            }
            Bend(m.head, Mathf.Clamp(pitch, -60f, 60f), right);
        }

        static void Bend(Transform t, float deg, Vector3 axis) { if (t != null) t.rotation = Quaternion.AngleAxis(deg, axis) * t.rotation; }
    }
}
