using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEngine;

namespace MSCCoop
{
    // Doors that swing on hinges (car doors, hatches, house doors with a HingeJoint): the clicks that open them are synced
    // as interactions, the swing itself here. Whoever is closest to a door that moves streams its angle; the others hold
    // their copy still and follow. A player who joins gets the host's angle of every door (the game itself does not save
    // which doors are open, so every world loads with them shut).
    public class Doors : MonoBehaviour
    {
        class Door { public int id; public Transform tr; public Rigidbody rb; public bool streaming, following, wasKinematic; public float lastRecv, stillSince; public Quaternion target; }
        readonly Dictionary<int, Door> byId = new Dictionary<int, Door>();
        Core core;
        float nextScan = float.MaxValue, nextSend;

        void Start()
        {
            core = Core.I;
            core.net.On(Msg.DoorState, OnState);
            core.net.On(Msg.DoorSnap, OnSnap);
        }

        public void OnScene(bool inGame) { byId.Clear(); nextScan = inGame ? Time.realtimeSinceStartup + 8f : float.MaxValue; }

        void Scan()
        {
            int added = 0;
            foreach (var hj in Resources.FindObjectsOfTypeAll<HingeJoint>())
            {
                if (hj == null || hj.gameObject.hideFlags != HideFlags.None || hj.transform.root.name == "PLAYER") continue;
                var n = hj.name.ToLower();
                if (!n.Contains("door") && !n.Contains("hatch") && !n.Contains("hood") && !n.Contains("lid") && !(hj.transform.parent != null && hj.transform.parent.name.ToLower().Contains("door"))) continue;
                var rb = hj.GetComponent<Rigidbody>();
                if (rb == null) continue;
                int id = Ids.Of(hj.transform, "door");
                if (byId.ContainsKey(id)) continue;
                byId[id] = new Door { id = id, tr = hj.transform, rb = rb };
                added++;
            }
            if (added > 0) Log.Info("doors: +" + added + " = " + byId.Count);
        }

        void FixedUpdate()
        {
            if (core == null || !core.InGame) return;
            float now = Time.realtimeSinceStartup;
            if (now > nextScan) { nextScan = now + 30f; try { Scan(); } catch (Exception e) { Log.Error("Doors.Scan", e); } }
            if (!core.net.InLobby || core.PlayerRoot == null) return;
            var me = core.PlayerRoot.position;
            List<Door> send = null;
            foreach (var d in byId.Values)
            {
                if (d.tr == null || d.rb == null) continue;
                if (d.following)
                {
                    if (now - d.lastRecv > 1.2f) Release(d);
                    continue;
                }
                bool moving = !d.rb.isKinematic && d.rb.angularVelocity.sqrMagnitude > 0.01f;
                if (moving && !d.streaming)
                {
                    // the closest player moved it (opened it, walked into it, drove off with it swinging)
                    float mine = (d.tr.position - me).magnitude;
                    if (mine < 30f && mine <= core.players.NearestRemote(d.tr.position)) d.streaming = true;
                }
                if (!d.streaming) continue;
                if (moving) d.stillSince = now; else if (now - d.stillSince > 0.6f) d.streaming = false;
                (send ?? (send = new List<Door>())).Add(d);
            }
            if (send == null || now < nextSend) return;
            nextSend = now + 0.066f;
            for (int i = 0; i < send.Count; i += 30)
            {
                var w = core.net.Writer(Msg.DoorState);
                int c = Math.Min(30, send.Count - i);
                w.Write((byte)c);
                for (int k = 0; k < c; k++) { var d = send[i + k]; w.Write(d.id); WQ(w, d.tr.localRotation); w.Write(!d.streaming); }
                core.net.SendAll(w, false);
            }
        }

        void OnState(Member m, BinaryReader r)
        {
            int c = r.ReadByte();
            for (int k = 0; k < c; k++)
            {
                int id = r.ReadInt32(); var q = RQ(r); bool last = r.ReadBoolean();
                Door d;
                if (!core.InGame || !byId.TryGetValue(id, out d) || d.tr == null || d.rb == null) continue;
                if (d.streaming) { if (m.Id.m_SteamID < core.net.Me.m_SteamID) continue; d.streaming = false; } // both moved it: one wins
                if (!d.following) { d.following = true; d.wasKinematic = d.rb.isKinematic; d.rb.isKinematic = true; }
                d.target = q; d.lastRecv = Time.realtimeSinceStartup;
                if (last) { d.tr.localRotation = q; Release(d); }
            }
        }

        void Release(Door d)
        {
            d.following = false;
            if (d.rb != null) { d.rb.isKinematic = d.wasKinematic; if (!d.rb.isKinematic) { d.rb.velocity = Vector3.zero; d.rb.angularVelocity = Vector3.zero; } }
        }

        void Update()
        {
            if (core == null || !core.InGame) return;
            float k = 1f - Mathf.Exp(-18f * Time.deltaTime);
            foreach (var d in byId.Values) if (d.following && d.tr != null) d.tr.localRotation = Quaternion.Slerp(d.tr.localRotation, d.target, k);
        }

        // ---------------- join: every door as the host has it ----------------
        public void SendSnapshot(Steamworks.CSteamID to)
        {
            var list = byId.Values.Where(d => d.tr != null).ToList();
            for (int i = 0; i < list.Count; i += 100)
            {
                var w = core.net.Writer(Msg.DoorSnap);
                int c = Math.Min(100, list.Count - i);
                w.Write((short)c);
                for (int k = 0; k < c; k++) { w.Write(list[i + k].id); WQ(w, list[i + k].tr.localRotation); }
                core.net.SendTo(to, w, true);
            }
        }

        void OnSnap(Member m, BinaryReader r)
        {
            if (!m.IsHost || !core.InGame) return;
            int c = r.ReadInt16(), moved = 0;
            for (int k = 0; k < c; k++)
            {
                int id = r.ReadInt32(); var q = RQ(r);
                Door d;
                if (!byId.TryGetValue(id, out d) || d.tr == null) continue;
                if (Quaternion.Angle(d.tr.localRotation, q) < 2f) continue;
                d.tr.localRotation = q;
                if (d.rb != null && !d.rb.isKinematic) { d.rb.velocity = Vector3.zero; d.rb.angularVelocity = Vector3.zero; }
                moved++;
            }
            if (moved > 0) Log.Info("doors set as the host has them: " + moved);
        }

        static void WQ(BinaryWriter w, Quaternion q) { w.Write(q.x); w.Write(q.y); w.Write(q.z); w.Write(q.w); }
        static Quaternion RQ(BinaryReader r) { return new Quaternion(r.ReadSingle(), r.ReadSingle(), r.ReadSingle(), r.ReadSingle()); }
    }
}
