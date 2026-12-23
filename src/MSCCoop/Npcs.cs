using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using HutongGames.PlayMaker;
using UnityEngine;

namespace MSCCoop
{
    // Pedestrians and traffic (TRAFFIC, NPC_CARS: highway cars, police, bus, friends' cars) move where they are on the
    // host. The host sends the ones near other players 10 times a second; the others play them back smoothly. Their own
    // AI keeps running underneath (animations, sounds) but the position comes from the host; with no data for a while
    // (the host has them switched off because it is far away) they run on their own again.
    public class Npcs : MonoBehaviour
    {
        const float SendInterval = 0.1f, Range = 400f;
        class Npc
        {
            public int id; public Transform tr; public Rigidbody rb; public Wheel[] wheels; public float[] wheelRot; public Vector3[] wheelLast;
            public Interp interp = new Interp(); public float lastRecv = -10f; public bool held, wasKinematic;
        }
        readonly Dictionary<int, Npc> byId = new Dictionary<int, Npc>();
        readonly HashSet<Transform> known = new HashSet<Transform>();
        Core core;
        float nextScan, nextSend;

        void Start()
        {
            core = Core.I;
            core.net.On(Msg.NpcState, OnState);
        }

        public void OnScene(bool inGame) { foreach (var n in byId.Values) Release(n); byId.Clear(); known.Clear(); nextScan = inGame ? Time.realtimeSinceStartup + 6f : float.MaxValue; }

        void Scan()
        {
            int added = 0;
            // traffic and NPC cars: the topmost rigidbodies under TRAFFIC and NPC_CARS
            foreach (var rootName in new[] { "TRAFFIC", "NPC_CARS" })
            {
                var root = GameObject.Find(rootName);
                if (root == null) continue;
                foreach (var rb in root.GetComponentsInChildren<Rigidbody>(true))
                {
                    var p = rb.transform.parent;
                    bool top = true;
                    for (; p != null; p = p.parent) if (p.GetComponent<Rigidbody>() != null) { top = false; break; }
                    if (!top || rb.GetComponent<Wheel>() != null) continue;
                    if (rb.mass < 200f) continue; // cars, not their loose bits
                    if (Add(rb.transform, rb)) added++;
                }
            }
            // pedestrians: the walkers' roots (they carry the "Move" FSM)
            var humans = GameObject.Find("HUMANS");
            if (humans != null)
                foreach (var fsm in humans.GetComponentsInChildren<PlayMakerFSM>(true))
                    if (fsm.FsmName == "Move" && Add(fsm.transform, null)) added++;
            if (added > 0) Log.Info("npcs: +" + added + " = " + byId.Count);
        }

        bool Add(Transform t, Rigidbody rb)
        {
            if (!known.Add(t)) return false;
            int id = Ids.Of(t.gameObject);
            if (byId.ContainsKey(id)) return false;
            var wh = t.GetComponentsInChildren<Wheel>(true);
            byId[id] = new Npc { id = id, tr = t, rb = rb, wheels = wh, wheelRot = new float[wh.Length], wheelLast = new Vector3[wh.Length] };
            return true;
        }

        void Update()
        {
            if (core == null || !core.InGame) return;
            float now = Time.realtimeSinceStartup;
            if (now > nextScan) { nextScan = now + 10f; try { Scan(); } catch (Exception e) { Log.Error("Npcs.Scan", e); } }
            if (!core.net.InLobby) return;
            if (core.net.IsHost) { if (now >= nextSend) { nextSend = now + SendInterval; Send(); } return; }
            foreach (var n in byId.Values)
            {
                if (!n.held) continue;
                if (n.tr == null || now - n.lastRecv > 2f) { Release(n); continue; }
            }
        }

        void Send()
        {
            var batch = new List<Npc>();
            foreach (var n in byId.Values)
            {
                if (n.tr == null || !n.tr.gameObject.activeInHierarchy) continue;
                if (core.players.NearestRemote(n.tr.position) > Range) continue;
                batch.Add(n);
            }
            for (int i = 0; i < batch.Count; i += 22) // 22 x 48 bytes: under Steam's 1200-byte unreliable limit
            {
                var w = core.net.Writer(Msg.NpcState);
                int c = Math.Min(22, batch.Count - i);
                w.Write(Time.realtimeSinceStartup); w.Write((byte)c);
                for (int k = 0; k < c; k++)
                {
                    var n = batch[i + k];
                    var vel = n.rb != null ? n.rb.velocity : Vector3.zero;
                    w.Write(n.id); Players.W(w, n.tr.position); var q = n.tr.rotation; w.Write(q.x); w.Write(q.y); w.Write(q.z); w.Write(q.w); Players.W(w, vel);
                }
                core.net.SendAll(w, false);
            }
        }

        void OnState(Member m, BinaryReader r)
        {
            if (!m.IsHost || !core.InGame) return;
            float t = r.ReadSingle(); int c = r.ReadByte(); float now = Time.realtimeSinceStartup;
            for (int k = 0; k < c; k++)
            {
                int id = r.ReadInt32(); var pos = Players.R(r); var q = new Quaternion(r.ReadSingle(), r.ReadSingle(), r.ReadSingle(), r.ReadSingle()); var vel = Players.R(r);
                Npc n;
                if (!byId.TryGetValue(id, out n) || n.tr == null || !n.tr.gameObject.activeInHierarchy) continue; // switched off here: leave it
                if (!n.held)
                {
                    n.held = true; n.interp.Reset();
                    if (n.rb != null) { n.wasKinematic = n.rb.isKinematic; n.rb.isKinematic = true; }
                    for (int i = 0; i < n.wheels.Length; i++) n.wheelLast[i] = n.wheels[i].transform.position;
                }
                n.interp.Add(t, now, pos, q, vel);
                n.lastRecv = now;
            }
        }

        void Release(Npc n)
        {
            n.held = false;
            if (n.rb != null) n.rb.isKinematic = n.wasKinematic;
        }

        // after the NPCs' own scripts have moved them: put them where they are on the host
        void LateUpdate()
        {
            if (core == null || !core.InGame || core.net.IsHost) return;
            float now = Time.realtimeSinceStartup, dt = Mathf.Max(Time.deltaTime, 1e-4f);
            foreach (var n in byId.Values)
            {
                if (!n.held || n.tr == null) continue;
                Vector3 p; Quaternion q;
                if (!n.interp.Sample(now, out p, out q)) continue;
                n.tr.position = p; n.tr.rotation = q;
                for (int i = 0; i < n.wheels.Length; i++)
                {
                    var w = n.wheels[i];
                    if (w == null || w.model == null) continue;
                    var wp = w.transform.position;
                    n.wheelRot[i] += Vector3.Dot(wp - n.wheelLast[i], w.transform.forward) / Mathf.Max(0.05f, w.radius);
                    n.wheelLast[i] = wp;
                    w.model.transform.localRotation = Quaternion.Euler(0f, w.maxSteeringAngle * w.steering, w.camber) * Quaternion.AngleAxis(57.29578f * n.wheelRot[i], Vector3.right);
                }
            }
        }
    }
}
