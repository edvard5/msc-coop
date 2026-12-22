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

        readonly Dictionary<ulong, Appearance> looks = new Dictionary<ulong, Appearance>();
        float nextLook;
        public bool Preview;
        public static byte TestGesture; // developer probes
        RemotePlayer preview;

        void Start()
        {
            core = Core.I;
            core.net.On(Msg.PlayerState, OnState);
            core.net.On(Msg.Appearance, (m, r) =>
            {
                var a = Appearance.Parse(r.ReadString());
                looks[m.Id.m_SteamID] = a;
                RemotePlayer rp;
                if (remotes.TryGetValue(m.Id.m_SteamID, out rp) && rp != null) rp.SetAppearance(a);
            });
            Character.Changed += () => { nextLook = 0f; if (preview != null) preview.SetAppearance(Character.Local); };
        }

        void SendLook()
        {
            var w = core.net.Writer(Msg.Appearance); w.Write(Character.Local.Serialize()); core.net.SendAll(w, true);
        }

        // a copy of yourself standing in front of the camera while the character window is open
        void UpdatePreview()
        {
            if (!Preview || !core.InGame || core.PlayerRoot == null)
            {
                if (preview != null) { Destroy(preview.gameObject); preview = null; }
                return;
            }
            if (preview == null) preview = RemotePlayer.Create("You", core.net.Me.m_SteamID, Character.Local);
            var s = LocalSnap();
            var cam = core.PlayerCamera != null ? core.PlayerCamera : core.PlayerRoot;
            var fwd = Vector3.ProjectOnPlane(cam.forward, Vector3.up).normalized;
            s.pos += fwd * 2.2f; s.yaw = Quaternion.LookRotation(-fwd).eulerAngles.y; s.pitch = 0f; s.veh = -1;
            s.gesture = TestGesture != 0 ? TestGesture : (byte)LocalGesture(); // shows your own gestures too
            preview.Add(s, Time.realtimeSinceStartup);
        }

        public void OnScene(bool inGame) { Clear(); Character.ResetCatalog(); Preview = false; }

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
            if (core == null) return;
            UpdatePreview();
            if (!core.InGame || core.PlayerRoot == null) return;
            if (Core.GhostTest && Time.frameCount % 3 == 0) Ghost();
            if (!core.net.InLobby) return;
            if (Time.realtimeSinceStartup > nextLook) { nextLook = Time.realtimeSinceStartup + 15f; SendLook(); }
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

        // what the local player's hands are doing: the game shows these as small first-person animations under the camera
        [Flags] public enum Gesture : byte { None = 0, Wave = 1, Finger = 2, Drink = 4, Smoke = 8, Punch = 16, Hold = 32, Watch = 64, Crouch = 128 }
        static readonly string[] GestureObjects = { "Hello", "MiddleFinger", "Drink", "Smoking", "Fist", "Lift", "Watch", "Hand Push", "Fuel" };
        Animation[] gestureAnims; float standHeight;

        Gesture LocalGesture()
        {
            var g = Gesture.None;
            if (core.PlayerCamera != null && gestureAnims == null)
            {
                gestureAnims = new Animation[GestureObjects.Length];
                for (int i = 0; i < GestureObjects.Length; i++)
                {
                    var t = core.PlayerCamera.Find(GestureObjects[i]);
                    gestureAnims[i] = t != null ? t.GetComponentsInChildren<Animation>(true).FirstOrDefault() : null;
                }
            }
            if (gestureAnims != null)
                for (int i = 0; i < gestureAnims.Length; i++)
                {
                    var a = gestureAnims[i];
                    if (a == null || !a.gameObject.activeInHierarchy) continue;
                    switch (GestureObjects[i])
                    {
                        case "Hello": g |= Gesture.Wave; break;
                        case "MiddleFinger": g |= Gesture.Finger; break;
                        case "Drink": g |= Gesture.Drink; break;
                        case "Smoking": g |= Gesture.Smoke; break;
                        case "Fist": g |= Gesture.Punch; break;
                        case "Watch": g |= Gesture.Watch; break;
                        default: g |= Gesture.Hold; break; // lifting, pushing, fuel pistol
                    }
                }
            if (core.items.Holding) g |= Gesture.Hold;
            var cc = core.PlayerRoot.GetComponent<CharacterController>();
            if (cc != null)
            {
                if (cc.height > standHeight) standHeight = cc.height;
                if (cc.height < standHeight * 0.8f) g |= Gesture.Crouch;
            }
            return g;
        }

        void SendState()
        {
            var s = LocalSnap();
            s.gesture = (byte)LocalGesture();
            var w = core.net.Writer(Msg.PlayerState);
            w.Write(s.t);
            W(w, s.pos); w.Write(s.yaw); w.Write(s.pitch);
            w.Write(s.veh);
            if (s.veh >= 0) { W(w, s.lpos); w.Write(s.lyaw); }
            w.Write(s.gesture);
            core.net.SendAll(w, false);
        }

        // -coop-ghost (testing): a copy of yourself walks 2.5 m in front of the camera, screenshots go to the game folder
        RemotePlayer ghost; float ghostStart = -1f; int shots;
        void Ghost()
        {
            if (ghostStart < 0f) { ghostStart = Time.realtimeSinceStartup; ghost = RemotePlayer.Create("Ghost", 7, Character.Local); Log.Info("ghost spawned"); }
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
            s.gesture = r.ReadByte();
            RemotePlayer rp;
            if (!remotes.TryGetValue(m.Id.m_SteamID, out rp) || rp == null)
            {
                Appearance a; looks.TryGetValue(m.Id.m_SteamID, out a);
                rp = RemotePlayer.Create(m.Name, m.Id.m_SteamID, a);
                remotes[m.Id.m_SteamID] = rp;
            }
            rp.Add(s, Time.realtimeSinceStartup);
        }

        internal static void W(BinaryWriter w, Vector3 v) { w.Write(v.x); w.Write(v.y); w.Write(v.z); }
        internal static Vector3 R(BinaryReader r) { return new Vector3(r.ReadSingle(), r.ReadSingle(), r.ReadSingle()); }
    }

    public class RemotePlayer : MonoBehaviour
    {
        public struct Snap { public float t; public Vector3 pos; public float yaw, pitch; public sbyte veh; public Vector3 lpos; public float lyaw; public byte gesture; }

        readonly List<Snap> buf = new List<Snap>();
        float offset; bool haveOffset; float interval = 0.05f, lastSender = -1f, jitter;
        Transform nameTag; TextMesh tagText;
        Model model;
        ulong id; Appearance look;
        readonly List<GameObject> bodyParts = new List<GameObject>();
        Vector3 lastPos; float speed, phase; bool sitting;
        Players.Gesture gesture; float gestureBlend;

        // Body built from one of the game's own pedestrians (no assets shipped); simple figure if none is found.
        class Model
        {
            public Transform head, thighL, thighR, kneeL, kneeR, shoulderL, shoulderR, armL, armR, handL, handR;
            public readonly Dictionary<Transform, Quaternion> rest = new Dictionary<Transform, Quaternion>();
            public Animation anim; public string walk, idle;
            public float eyeHeight = 1.62f; // eyes above the feet when standing
            public GameObject body;
        }

        public static RemotePlayer Create(string name, ulong id, Appearance look)
        {
            var root = new GameObject("MSCCoop_Player_" + name);
            var rp = root.AddComponent<RemotePlayer>();
            rp.id = id; rp.look = look ?? new Appearance();
            rp.BuildBody();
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

        void BuildBody()
        {
            foreach (var g in bodyParts) if (g != null) Destroy(g);
            bodyParts.Clear(); model = null;
            try { model = BuildModel(transform, id, look); } catch (Exception e) { Log.Error("BuildModel", e); }
            if (model != null) bodyParts.Add(model.body);
            else bodyParts.AddRange(BuildSimple(transform, id));
        }

        // a new look: same body only needs other textures, another body is rebuilt
        public void SetAppearance(Appearance a)
        {
            var old = look; look = a ?? new Appearance();
            if (model != null && model.body != null && old != null && old.SameBody(look)) Character.Dress(model.body, look);
            else BuildBody();
        }

        static Model BuildModel(Transform root, ulong id, Appearance look)
        {
            var sources = Character.Bodies;
            if (sources.Count == 0) { Log.Info("no pedestrian model found, using a simple figure"); return null; }
            var src = sources.FirstOrDefault(b => Character.BodyName(b) == look.Body) ?? sources[(int)(id % (ulong)sources.Count)];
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
            Character.Dress(ch, look);

            var m = new Model { body = ch };
            Func<string, Transform> F = n => Deep(ch.transform, n);
            m.head = F("HeadPivot"); m.thighL = F("thig_left"); m.thighR = F("thig_right"); m.kneeL = F("knee_left"); m.kneeR = F("knee_right");
            m.shoulderL = F("shoulder_left"); m.shoulderR = F("shoulder_right"); m.armL = F("arm_left"); m.armR = F("arm_right");
            m.handL = F("hand_left"); m.handR = F("hand_right");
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
            foreach (var t in new[] { m.head, m.thighL, m.thighR, m.kneeL, m.kneeR, m.shoulderL, m.shoulderR, m.armL, m.armR, m.handL, m.handR }) if (t != null) m.rest[t] = t.localRotation;
            // bodies from other NPCs sit differently in their hierarchy: put the feet on the ground
            var ankle = F("ankle_left"); var ankle2 = F("ankle_right");
            if (ankle != null && ankle2 != null)
            {
                float foot = Mathf.Min(ankle.position.y, ankle2.position.y) - 0.07f - root.position.y;
                if (Mathf.Abs(foot) > 0.03f && Mathf.Abs(foot) < 1.5f) ch.transform.position -= Vector3.up * foot;
            }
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

        static GameObject[] BuildSimple(Transform root, ulong id)
        {
            var color = Hsv((id % 97) / 97f, 0.6f, 0.9f);
            var body = Prim(PrimitiveType.Capsule, root, new Vector3(0, 0.85f, 0), new Vector3(0.5f, 0.85f, 0.35f), color);
            var head = Prim(PrimitiveType.Sphere, root, new Vector3(0, 1.62f, 0), Vector3.one * 0.26f, new Color(0.95f, 0.8f, 0.7f));
            Prim(PrimitiveType.Cube, head.transform, new Vector3(0, -0.05f, 0.5f), new Vector3(0.25f, 0.25f, 0.4f), new Color(0.9f, 0.7f, 0.6f));
            return new[] { body, head };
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
            gesture = (Players.Gesture)b.gesture;
            if ((gesture & Players.Gesture.Crouch) != 0 && !sitting) transform.position -= Vector3.up * 0.35f;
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
            // the walk clip moves the limbs while walking; standing still nothing does, so start every frame from the rest pose
            bool clipMoving = clipWalk && speed > 0.3f;
            bool armsOurs = gesture != Players.Gesture.None || gestureBlend > 0f;
            foreach (var kv in m.rest)
            {
                bool arm = kv.Key == m.shoulderL || kv.Key == m.shoulderR || kv.Key == m.armL || kv.Key == m.armR || kv.Key == m.handL || kv.Key == m.handR;
                if (!clipMoving || kv.Key == m.head || (arm && armsOurs)) kv.Key.localRotation = kv.Value;
            }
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
            Gestures(m, pitch, dt);
        }

        // arm poses for what the player's hands are doing, aimed in world space (works for any body's bone axes)
        void Gestures(Model m, float pitch, float dt)
        {
            var g = gesture;
            gestureBlend = Mathf.MoveTowards(gestureBlend, g == Players.Gesture.None || g == Players.Gesture.Crouch ? 0f : 1f, dt * 6f);
            var up = Vector3.up; var fwd = transform.forward; var right = transform.right;
            var look = Quaternion.AngleAxis(Mathf.Clamp(pitch, -50f, 50f), right) * fwd; // arms follow where they look
            float t = Time.time;
            if ((g & Players.Gesture.Crouch) != 0 && !sitting)
            {
                Bend(m.thighL, -70f, right); Bend(m.thighR, -70f, right); Bend(m.kneeL, 110f, right); Bend(m.kneeR, 110f, right);
            }
            if (gestureBlend <= 0.01f) return;
            float w = gestureBlend;
            if ((g & Players.Gesture.Wave) != 0) { Aim(m.shoulderR, m.armR, up + right * 0.4f, w); Aim(m.armR, m.handR, up + right * Mathf.Sin(t * 9f) * 0.5f, w); }
            else if ((g & Players.Gesture.Finger) != 0) { Aim(m.shoulderR, m.armR, look + up * 0.3f, w); Aim(m.armR, m.handR, up + look * 0.2f, w); }
            else if ((g & Players.Gesture.Punch) != 0) { Aim(m.shoulderR, m.armR, look, w); Aim(m.armR, m.handR, look, w); }
            else if ((g & (Players.Gesture.Drink | Players.Gesture.Smoke)) != 0 && m.head != null)
            {
                float lift = (g & Players.Gesture.Smoke) != 0 ? 0.5f + 0.5f * Mathf.Sin(t * 1.3f) : 1f; // smoking: hand to the mouth and back
                Aim(m.shoulderR, m.armR, fwd * 0.9f - up * 0.25f + right * 0.35f, w); // elbow out in front
                if (m.armR != null) Aim(m.armR, m.handR, Vector3.Lerp(fwd - up * 0.5f, m.head.position + fwd * 0.1f - m.armR.position, lift), w); // hand to the mouth
            }
            else if ((g & Players.Gesture.Hold) != 0)
            {
                Aim(m.shoulderR, m.armR, look - up * 0.4f + right * 0.1f, w); Aim(m.armR, m.handR, look, w);
                Aim(m.shoulderL, m.armL, look - up * 0.4f - right * 0.1f, w); Aim(m.armL, m.handL, look, w);
            }
            if ((g & Players.Gesture.Watch) != 0) { Aim(m.shoulderL, m.armL, fwd * 0.3f - up, w); Aim(m.armL, m.handL, fwd + right * 0.6f + up * 0.3f, w); }
        }

        // turn a bone so the direction to its child points along dir (blended by w)
        static void Aim(Transform bone, Transform child, Vector3 dir, float w)
        {
            if (bone == null || child == null || dir.sqrMagnitude < 1e-6f) return;
            var cur = child.position - bone.position;
            if (cur.sqrMagnitude < 1e-6f) return;
            var target = Quaternion.FromToRotation(cur, dir.normalized) * bone.rotation;
            bone.rotation = Quaternion.Slerp(bone.rotation, target, w);
        }

        static void Bend(Transform t, float deg, Vector3 axis) { if (t != null) t.rotation = Quaternion.AngleAxis(deg, axis) * t.rotation; }
    }
}
