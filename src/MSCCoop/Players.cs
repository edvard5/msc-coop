using System;
using System.Collections.Generic;
using System.IO;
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
            if (core == null || !core.InGame || !core.net.InLobby || core.PlayerRoot == null) return;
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

        void SendState()
        {
            var p = core.PlayerRoot;
            var cam = core.PlayerCamera != null ? core.PlayerCamera : p;
            float yaw = cam.eulerAngles.y;
            float pitch = cam.localEulerAngles.x; if (pitch > 180f) pitch -= 360f;
            int veh; Transform vt = core.vehicles.VehicleContaining(p, out veh);
            var w = core.net.Writer(Msg.PlayerState);
            w.Write(Time.realtimeSinceStartup);
            W(w, p.position); w.Write(yaw); w.Write(pitch);
            w.Write((sbyte)veh);
            if (vt != null) { W(w, vt.InverseTransformPoint(p.position)); w.Write(Mathf.DeltaAngle(vt.eulerAngles.y, yaw)); }
            core.net.SendAll(w, false);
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
        Transform head, nameTag;
        TextMesh tagText;

        public static RemotePlayer Create(string name, ulong id)
        {
            var root = new GameObject("MSCCoop_Player_" + name);
            var rp = root.AddComponent<RemotePlayer>();
            var color = Hsv((id % 97) / 97f, 0.6f, 0.9f);
            var body = Prim(PrimitiveType.Capsule, root.transform, new Vector3(0, 0.85f, 0), new Vector3(0.5f, 0.85f, 0.35f), color);
            body.name = "body";
            rp.head = Prim(PrimitiveType.Sphere, root.transform, new Vector3(0, 1.62f, 0), Vector3.one * 0.26f, new Color(0.95f, 0.8f, 0.7f)).transform;
            var nose = Prim(PrimitiveType.Cube, rp.head, new Vector3(0, -0.05f, 0.5f), new Vector3(0.25f, 0.25f, 0.4f), new Color(0.9f, 0.7f, 0.6f));
            nose.name = "nose";
            var tagGo = new GameObject("tag");
            tagGo.transform.parent = root.transform;
            tagGo.transform.localPosition = new Vector3(0, 2.0f, 0);
            var tm = tagGo.AddComponent<TextMesh>();
            var font = (Font)Resources.GetBuiltinResource(typeof(Font), "Arial.ttf");
            tm.font = font; tm.text = name; tm.characterSize = 0.05f; tm.fontSize = 48; tm.anchor = TextAnchor.MiddleCenter; tm.color = Color.white;
            tagGo.GetComponent<MeshRenderer>().material = font.material;
            rp.nameTag = tagGo.transform; rp.tagText = tm;
            return rp;
        }

        static Color Hsv(float h, float s, float v)
        {
            float r = Mathf.Abs(h * 6f - 3f) - 1f, g = 2f - Mathf.Abs(h * 6f - 2f), b = 2f - Mathf.Abs(h * 6f - 4f);
            return new Color(Mathf.Lerp(1f, Mathf.Clamp01(r), s) * v, Mathf.Lerp(1f, Mathf.Clamp01(g), s) * v, Mathf.Lerp(1f, Mathf.Clamp01(b), s) * v);
        }

        static GameObject Prim(PrimitiveType t, Transform parent, Vector3 lp, Vector3 ls, Color c)
        {
            var g = GameObject.CreatePrimitive(t);
            var col = g.GetComponent<Collider>(); if (col != null) Destroy(col);
            g.transform.parent = parent; g.transform.localPosition = lp; g.transform.localScale = ls; g.transform.localRotation = Quaternion.identity;
            g.GetComponent<Renderer>().material.color = c;
            return g;
        }

        public void Add(Snap s, float now)
        {
            if (lastSender >= 0f)
            {
                if (s.t <= lastSender) return; // old / duplicate
                float d = s.t - lastSender;
                interval = Mathf.Lerp(interval, Mathf.Clamp(d, 0.02f, 0.3f), 0.1f);
            }
            lastSender = s.t;
            float off = now - s.t;
            if (!haveOffset || off < offset) { offset = off; haveOffset = true; }
            else offset = Mathf.Lerp(offset, off, 0.002f); // slow drift so clock skew does not grow the delay
            jitter = Mathf.Lerp(jitter, Mathf.Abs(off - offset), 0.1f);
            if (buf.Count > 0 && (s.pos - buf[buf.Count - 1].pos).sqrMagnitude > 64f && s.veh < 0) buf.Clear(); // teleport
            buf.Add(s);
            if (buf.Count > 40) buf.RemoveAt(0);
        }

        void LateUpdate()
        {
            if (buf.Count == 0) return;
            float delay = Mathf.Clamp(0.05f + interval + jitter * 2.5f, 0.06f, 0.35f);
            float rt = Time.realtimeSinceStartup - offset - delay;
            Snap a = buf[0], b = buf[0]; float k = 0f;
            if (rt <= buf[0].t) { a = b = buf[0]; }
            else if (rt >= buf[buf.Count - 1].t) { a = b = buf[buf.Count - 1]; }
            else
            {
                for (int i = 0; i < buf.Count - 1; i++)
                    if (buf[i].t <= rt && rt <= buf[i + 1].t) { a = buf[i]; b = buf[i + 1]; k = (rt - a.t) / Mathf.Max(1e-4f, b.t - a.t); break; }
                while (buf.Count > 2 && buf[1].t < rt) buf.RemoveAt(0);
            }

            Vector3 pos; float yaw;
            Transform va = a.veh >= 0 ? Core.I.vehicles.Get(a.veh) : null;
            if (va != null && a.veh == b.veh)
            {
                // in a vehicle: place relative to our copy of the vehicle so the seat stays put
                pos = va.TransformPoint(Vector3.Lerp(a.lpos, b.lpos, k));
                yaw = va.eulerAngles.y + Mathf.LerpAngle(a.lyaw, b.lyaw, k);
            }
            else
            {
                pos = Vector3.Lerp(a.pos, b.pos, k);
                yaw = Mathf.LerpAngle(a.yaw, b.yaw, k);
            }
            // PLAYER's origin is the capsule middle in MSC; the avatar is built from the feet
            transform.position = pos - new Vector3(0, 0.9f, 0);
            transform.rotation = Quaternion.Euler(0, yaw, 0);
            head.localRotation = Quaternion.Euler(Mathf.Lerp(a.pitch, b.pitch, k), 0, 0);

            var cam = Camera.main;
            if (cam != null)
            {
                nameTag.rotation = Quaternion.LookRotation(nameTag.position - cam.transform.position);
                float dist = Vector3.Distance(cam.transform.position, nameTag.position);
                tagText.characterSize = Mathf.Clamp(dist * 0.004f, 0.03f, 0.4f);
            }
        }
    }
}
