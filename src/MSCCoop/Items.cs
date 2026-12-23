using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using HutongGames.PlayMaker;
using Steamworks;
using UnityEngine;

namespace MSCCoop
{
    // Item / physics object sync.
    // Every loose item has one owner (the host at first). Only the owner simulates it and streams it while it moves;
    // everyone else holds their copy kinematic and plays the stream back, then puts it down exactly where the owner's
    // copy came to rest. Picking an item up, or knocking it over nearby, makes you the owner.
    public class Items : MonoBehaviour
    {
        const float SendInterval = 1f / 15f;
        const int MaxPerPacket = 18; // 18 x 56 bytes stays under Steam's 1200-byte limit for unreliable messages

        public class Item
        {
            public int id; public string key;
            public Rigidbody rb; public Transform tr;
            public ulong owner;
            public bool moving;               // owner side: currently being streamed
            public bool following;            // receiver side: kinematic, playing the stream
            public bool wasKinematic; public RigidbodyInterpolation wasInterp;
            public Vector3 guardVel; // last physics step, for the yeet guard
            public float lastRecv;
            public Interp interp = new Interp();
            public Vector3 lastVel, lastAng;
            public GameObject go; public bool gone;
            public bool naturalKinematic; // as the game had it when we first saw it
            public Vector3 lastSentPos;
            public int joints = -1; // joints on the object: one breaking (a log split with the ax) goes to everyone
            // the item's own state (bottles left in a crate, how much is eaten, fuel in a can...) and whether it is shown
            public PlayMakerFSM[] fsms; public Dictionary<string, float> vars; public bool lastActive = true;
        }

        readonly Dictionary<int, Item> byId = new Dictionary<int, Item>();
        readonly Dictionary<Rigidbody, Item> byRb = new Dictionary<Rigidbody, Item>();
        Core core;
        float nextScan, nextSend, sceneTime;
        int partsLayer = -1;
        FsmBool handEmpty; FsmGameObject handObject;
        Item held;
        bool snapshotAsked;
        int statSent, statRecv, statUnknown; float nextStats; readonly HashSet<int> unknownSeen = new HashSet<int>();

        void Start()
        {
            core = Core.I;
            core.net.On(Msg.ItemState, OnState);
            core.net.On(Msg.ItemRest, OnRest);
            core.net.On(Msg.ItemClaim, OnClaim);
            core.net.On(Msg.ItemSnapRequest, (m, r) => { if (core.net.IsHost) { core.spawner.SendState(m.Id); SendSnapshot(m.Id); core.vehicles.SendSnapshot(m.Id); core.doors.SendSnapshot(m.Id); } });
            core.net.On(Msg.ItemSnap, OnSnapshot);
            core.net.On(Msg.ItemVar, OnItemVar);
            core.net.On(Msg.ItemReconcile, OnReconcile);
            core.net.On(Msg.ItemActive, OnItemActive);
            core.net.On(Msg.ItemJoint, OnItemJoint);
            core.net.On(Msg.ItemGone, (m, r) =>
            {
                Item it; if (!byId.TryGetValue(r.ReadInt32(), out it) || it.gone) return;
                it.gone = true;
                if (it.go != null) { Log.Info(m.Name + " used up " + it.go.name); Destroy(it.go); }
            });
        }

        public void OnScene(bool inGame)
        {
            byId.Clear(); byRb.Clear(); held = null; snapshotAsked = false;
            handEmpty = null; handObject = null;
            sceneTime = Time.realtimeSinceStartup; nextScan = 0f;
            partsLayer = LayerMask.NameToLayer("Parts");
        }

        public int Count { get { return byId.Count; } }
        public GameObject ObjectOf(int id) { Item it; return byId.TryGetValue(id, out it) ? it.go : null; }
        public int IdOf(GameObject go) { if (go == null) return 0; var rb = go.GetComponent<Rigidbody>(); Item it; return rb != null && byRb.TryGetValue(rb, out it) ? it.id : 0; }
        public bool Holding { get { return held != null || (handEmpty != null && !handEmpty.Value); } }

        // ---------------- registry ----------------
        void Scan()
        {
            int added = 0;
            foreach (var rb in FindObjectsOfType<Rigidbody>())
            {
                if (byRb.ContainsKey(rb) || !IsItem(rb)) continue;
                int id = Ids.Of(rb.gameObject); // a part detached later keeps the id it got while attached
                Item old;
                if (byId.TryGetValue(id, out old)) { if (old.rb != null) continue; byRb.Remove(old.rb); } // same object, new rigidbody (re-detached)
                var it = new Item { id = id, rb = rb, tr = rb.transform, go = rb.gameObject, owner = old != null ? old.owner : HostId(), naturalKinematic = rb.isKinematic };
                byId[id] = it; byRb[rb] = it; added++;
            }
            // rigidbodies the game destroyed (part bolted on): forget the rigidbody, keep the id
            foreach (var k in byRb.Keys.Where(k => k == null).ToList()) byRb.Remove(k);
            // the whole object is gone (eaten, drunk, used up, burnt): it goes for everyone
            foreach (var it in byId.Values)
                if (!it.gone && it.go == null && !ReferenceEquals(it.go, null))
                {
                    it.gone = true;
                    if (core.net.InLobby) { var w = core.net.Writer(Msg.ItemGone); w.Write(it.id); core.net.SendAll(w, true); }
                }
            if (added > 0) Log.Info("items registered: +" + added + " = " + byId.Count);
        }

        // a newly spawned object, right away (its game ID is set by now, so the id matches the other games)
        public int Register(GameObject go, int forcedId = 0, ulong ownerId = 0)
        {
            if (go == null) return 0;
            var rb = go.GetComponent<Rigidbody>();
            if (rb == null) return 0;
            Item had;
            if (byRb.TryGetValue(rb, out had))
            {
                if (forcedId == 0 || had.id == forcedId) return had.id;
                byId.Remove(had.id); byRb.Remove(rb); // a copy made here: take the id the maker's game gave it
            }
            int id = forcedId != 0 ? forcedId : Ids.Of(go);
            if (forcedId != 0) Ids.Set(go, forcedId);
            Item old;
            if (byId.TryGetValue(id, out old) && old.rb != null && old.rb != rb) { if (forcedId == 0) return id; byRb.Remove(old.rb); }
            var it = new Item { id = id, rb = rb, tr = rb.transform, go = go, owner = forcedId != 0 && ownerId != 0 ? ownerId : core.net.Me.m_SteamID, naturalKinematic = rb.isKinematic };
            byId[id] = it; byRb[rb] = it;
            return id;
        }

        bool IsItem(Rigidbody rb)
        {
            var g = rb.gameObject;
            if (g.layer != partsLayer && g.layer != 0) return false;
            if (g.layer == 0 && g.tag != "PART") return false; // a few parts (e.g. the motor hoist) live on Default
            if (g.tag != "PART" && g.tag != "ITEM" && g.tag != "Untagged") return false;
            var root = rb.transform.root;
            if (root.name == "PLAYER" || core.vehicles.IsVehicleRoot(root) && g.tag != "PART") return false;
            return true;
        }

        ulong HostId() { return core.net.HostId.m_SteamID; }
        ulong Me { get { return core.net.Me.m_SteamID; } }
        bool Installed(Item it) { return it.tr == null || core.vehicles.IsVehicleRoot(it.tr.root); } // bolted onto a car: not ours to move

        // ---------------- per frame ----------------
        void FixedUpdate()
        {
            if (core == null || !core.InGame) return;
            Playback();
            YeetGuard();
            try
            {
                float now = Time.realtimeSinceStartup;
                if (now > nextScan) { nextScan = now + 5f; Scan(); }
                if (!core.net.InLobby) return;
                if (!core.net.IsHost && !snapshotAsked && now - sceneTime > 12f && byId.Count > 0)
                {
                    snapshotAsked = true;
                    core.net.SendTo(core.net.HostId, core.net.Writer(Msg.ItemSnapRequest), true);
                }
                TrackHand();
                if (now > nextStats)
                {
                    nextStats = now + 10f;
                    Log.Info("items: " + byId.Count + " known, I own " + byId.Values.Count(i => i.owner == Me) + ", playing back " + byId.Values.Count(i => i.following) +
                             "; last 10 s: sent " + statSent + ", received " + statRecv + ", for unknown items " + statUnknown + (held != null ? "; holding " + Ids.KeyFor(held.id) : ""));
                    statSent = statRecv = statUnknown = 0;
                }
                AutoClaim(now);
                if (now >= nextSend) { nextSend = now + SendInterval; SendOwned(); }
                if (now >= nextVars) { nextVars = now + 0.5f; WatchVars(); }
                if (core.net.IsHost && now >= nextReconcile) { nextReconcile = now + 3f; SendReconcile(); } // lying items that drifted apart: put back every 3 s
                foreach (var it in byId.Values)
                    if (it.following && now - it.lastRecv > 1.5f) Release(it, true); // owner went quiet without a rest message
            }
            catch (Exception e) { Log.Error("Items.FixedUpdate", e); }
        }

        void TrackHand()
        {
            if (handEmpty == null)
            {
                var pivot = FsmVariables.GlobalVariables.FindFsmGameObject("ItemPivot");
                if (pivot == null || pivot.Value == null) return;
                var hand = pivot.Value.transform.parent.Find("Hand");
                if (hand == null) return;
                var fsm = hand.GetComponents<PlayMakerFSM>().FirstOrDefault(f => f.FsmName == "PickUp");
                if (fsm == null) return;
                handEmpty = fsm.FsmVariables.FindFsmBool("HandEmpty");
                handObject = fsm.FsmVariables.FindFsmGameObject("RaycastHitObject");
                Log.Info("hand found");
            }
            Item now = null;
            if (handEmpty != null && !handEmpty.Value && handObject != null && handObject.Value != null)
            {
                var rb = handObject.Value.GetComponent<Rigidbody>();
                if (rb != null) byRb.TryGetValue(rb, out now);
            }
            if (now != held)
            {
                held = now;
                if (held != null && held.owner != Me) Claim(held);
            }
        }

        // you bumped into it, drove into it, kicked it: take it over so your physics result is the one everyone sees
        void AutoClaim(float now)
        {
            if (now - sceneTime < 15f || core.PlayerRoot == null) return;
            var me = core.PlayerRoot.position;
            foreach (var it in byId.Values)
            {
                if (it.owner == Me || it.following || it.rb == null || it.rb.isKinematic || it.rb.IsSleeping()) continue;
                if (it.rb.velocity.sqrMagnitude < 0.25f) continue;
                if ((it.tr.position - me).sqrMagnitude > 20f * 20f || Installed(it)) continue;
                if ((it.tr.position - me).magnitude > core.players.NearestRemote(it.tr.position)) continue; // they are closer: their bump
                Claim(it);
            }
        }

        void Claim(Item it)
        {
            if (it.following) Release(it, false);
            it.owner = Me;
            var w = core.net.Writer(Msg.ItemClaim); w.Write(it.id); core.net.SendAll(w, true);
        }

        void OnClaim(Member m, BinaryReader r)
        {
            Item it; if (!byId.TryGetValue(r.ReadInt32(), out it)) return;
            if (held == it) { Claim(it); return; } // it's in our hand: we keep it (they get our claim back)
            it.owner = m.Id.m_SteamID; it.moving = false;
        }

        // ---------------- owner: stream ----------------
        void SendOwned()
        {
            var batch = new List<Item>();
            foreach (var it in byId.Values)
            {
                if (it.owner != Me || it.rb == null || Installed(it)) continue;
                // the hand makes a held item kinematic: always send what we hold
                bool moving = it == held || !it.rb.isKinematic && !it.rb.IsSleeping() && (it.rb.velocity.sqrMagnitude > 0.0025f || it.rb.angularVelocity.sqrMagnitude > 0.01f);
                if (moving) { batch.Add(it); it.moving = true; }
                else if (it.moving) { it.moving = false; SendRest(it); }
            }
            for (int i = 0; i < batch.Count; i += MaxPerPacket)
            {
                var w = core.net.Writer(Msg.ItemState);
                int n = Math.Min(MaxPerPacket, batch.Count - i);
                w.Write(Time.realtimeSinceStartup); w.Write((byte)n);
                for (int k = 0; k < n; k++)
                {
                    var it = batch[i + k];
                    var vel = it.rb.isKinematic ? (it.tr.position - it.lastSentPos) / SendInterval : it.rb.velocity;
                    it.lastSentPos = it.tr.position;
                    w.Write(it.id); Players.W(w, it.tr.position); WQ(w, it.tr.rotation); Players.W(w, vel); Players.W(w, it.rb.isKinematic ? Vector3.zero : it.rb.angularVelocity);
                    w.Write(it == held); // in the hand: on the other screens it goes through things (placing stays easy)
                    statSent++;
                }
                core.net.SendAll(w, false);
            }
        }

        // ---------------- the items' own FSM variables and visibility ----------------
        float nextVars;
        readonly HashSet<Item> applyingVars = new HashSet<Item>();

        static Dictionary<string, float> Snapshot(PlayMakerFSM[] fsms)
        {
            var d = new Dictionary<string, float>();
            for (int i = 0; i < fsms.Length; i++)
            {
                var f = fsms[i]; if (f == null) continue;
                foreach (var v in f.FsmVariables.IntVariables) if (!IsGlobal(v)) d[i + ":i:" + v.Name] = v.Value;
                foreach (var v in f.FsmVariables.BoolVariables) if (!IsGlobal(v)) d[i + ":b:" + v.Name] = v.Value ? 1f : 0f;
                foreach (var v in f.FsmVariables.FloatVariables) if (!IsGlobal(v)) d[i + ":f:" + v.Name] = v.Value;
            }
            return d;
        }

        static bool IsGlobal(NamedVariable v) { return PlayMakerGlobals.Instance.Variables.GetVariable(v.Name) == v; }

        // changes made near us (we use the item) go to the others; time-driven drift far away does not
        void WatchVars()
        {
            if (core.PlayerRoot == null) return;
            var me = core.PlayerRoot.position;
            foreach (var it in byId.Values)
            {
                if (it.go == null || it.gone) continue;
                if (it.fsms == null) { it.fsms = it.go.GetComponents<PlayMakerFSM>(); it.vars = Snapshot(it.fsms); it.lastActive = it.go.activeSelf; continue; }
                bool near = it == held || (it.tr.position - me).sqrMagnitude < 4f * 4f;
                if (it.go.activeSelf != it.lastActive)
                {
                    it.lastActive = it.go.activeSelf;
                    if (near || !it.lastActive) { var w = core.net.Writer(Msg.ItemActive); w.Write(it.id); w.Write(it.lastActive); core.net.SendAll(w, true); }
                }
                int joints = it.go.GetComponents<Joint>().Length;
                if (it.joints >= 0 && joints < it.joints && near && it.go.tag != "PART")
                { var w = core.net.Writer(Msg.ItemJoint); w.Write(it.id); core.net.SendAll(w, true); }
                it.joints = joints;
                if (it.fsms.Length == 0) continue;
                var now = Snapshot(it.fsms);
                foreach (var kv in now)
                {
                    float old;
                    if (!it.vars.TryGetValue(kv.Key, out old) || old == kv.Value) continue;
                    bool isFloat = kv.Key.Contains(":f:");
                    if (near && (!isFloat || Mathf.Abs(kv.Value - old) >= 0.5f))
                    {
                        var w = core.net.Writer(Msg.ItemVar); w.Write(it.id); w.Write(kv.Key); w.Write(kv.Value); core.net.SendAll(w, true);
                        it.vars[kv.Key] = kv.Value;
                    }
                    else if (!isFloat) it.vars[kv.Key] = kv.Value;
                    else if (Mathf.Abs(kv.Value - old) >= 0.5f) it.vars[kv.Key] = kv.Value; // drift we don't send: keep the baseline current
                }
            }
        }

        void OnItemVar(Member m, BinaryReader r)
        {
            int id = r.ReadInt32(); string key = r.ReadString(); float val = r.ReadSingle();
            Item it; if (!byId.TryGetValue(id, out it) || it.go == null) return;
            if (it.fsms == null) { it.fsms = it.go.GetComponents<PlayMakerFSM>(); it.vars = Snapshot(it.fsms); }
            var p = key.Split(new[] { ':' }, 3);
            int fi; if (p.Length < 3 || !int.TryParse(p[0], out fi) || fi >= it.fsms.Length || it.fsms[fi] == null) return;
            var vars = it.fsms[fi].FsmVariables;
            if (p[1] == "i") { var v = vars.FindFsmInt(p[2]); if (v != null) v.Value = (int)val; }
            else if (p[1] == "b") { var v = vars.FindFsmBool(p[2]); if (v != null) v.Value = val != 0f; }
            else { var v = vars.FindFsmFloat(p[2]); if (v != null) v.Value = val; }
            it.vars[key] = val;
            if (Dev.Enabled) Log.Info(m.Name + ": " + it.go.name + " " + p[2] + " = " + val);
        }

        void OnItemJoint(Member m, BinaryReader r)
        {
            int id = r.ReadInt32();
            Item it; if (!byId.TryGetValue(id, out it) || it.go == null) return;
            foreach (var j in it.go.GetComponents<Joint>()) Destroy(j);
            it.joints = 0;
            Log.Info(m.Name + " broke " + it.go.name + " loose");
        }

        void OnItemActive(Member m, BinaryReader r)
        {
            int id = r.ReadInt32(); bool on = r.ReadBoolean();
            Item it; if (!byId.TryGetValue(id, out it) || it.go == null) return;
            it.lastActive = on;
            if (it.go.activeSelf != on) { it.go.SetActive(on); Log.Info(m.Name + (on ? " brought back " : " used up ") + it.go.name); }
        }

        // ---------------- slow self-correction: the host's resting items near other players ----------------
        float nextReconcile;

        void SendReconcile()
        {
            var list = byId.Values.Where(i => i.rb != null && !i.gone && i.owner == Me && !i.moving && !i.following && i != held && !Installed(i)
                                              && core.players.NearestRemote(i.tr.position) < 150f).ToList();
            for (int i = 0; i < list.Count; i += 150)
            {
                var w = core.net.Writer(Msg.ItemReconcile);
                int n = Math.Min(150, list.Count - i);
                w.Write((short)n);
                for (int k = 0; k < n; k++) { var it = list[i + k]; w.Write(it.id); Players.W(w, it.tr.position); WQ(w, it.tr.rotation); }
                core.net.SendAll(w, false);
            }
        }

        void OnReconcile(Member m, BinaryReader r)
        {
            if (!m.IsHost || !core.InGame) return;
            int n = r.ReadInt16(), fixedCount = 0;
            for (int k = 0; k < n; k++)
            {
                int id = r.ReadInt32(); var pos = Players.R(r); var rot = RQ(r);
                Item it;
                if (!byId.TryGetValue(id, out it) || it.rb == null || it.gone) continue;
                // only items the host is in charge of and nobody is using here
                if (it.owner != m.Id.m_SteamID || it.following || it == held || it.moving || Installed(it)) continue;
                if (!it.rb.isKinematic && !it.rb.IsSleeping() && it.rb.velocity.sqrMagnitude > 0.01f) continue; // moving here right now
                if ((it.tr.position - pos).sqrMagnitude < 0.25f * 0.25f) continue;
                it.tr.position = pos; it.tr.rotation = rot;
                if (!it.rb.isKinematic) { it.rb.velocity = Vector3.zero; it.rb.angularVelocity = Vector3.zero; it.rb.Sleep(); }
                fixedCount++;
            }
            if (fixedCount > 0) Log.Info("items corrected to the host's positions: " + fixedCount);
        }

        void SendRest(Item it)
        {
            var w = core.net.Writer(Msg.ItemRest);
            w.Write(it.id); Players.W(w, it.rb.position); WQ(w, it.rb.rotation);
            core.net.SendAll(w, true);
        }

        // ---------------- receiver ----------------
        void OnState(Member m, BinaryReader r)
        {
            if (!core.InGame) return;
            float t = r.ReadSingle(); int n = r.ReadByte();
            float now = Time.realtimeSinceStartup;
            for (int k = 0; k < n; k++)
            {
                int id = r.ReadInt32(); var pos = Players.R(r); var rot = RQ(r); var vel = Players.R(r); var ang = Players.R(r);
                bool carried = r.ReadBoolean();
                Item it;
                statRecv++;
                if (!byId.TryGetValue(id, out it) || it.rb == null)
                {
                    statUnknown++;
                    if (unknownSeen.Add(id)) Log.Info("update from " + m.Name + " for an item we don't have (id " + id + ")" + (it != null ? " - its rigidbody is gone here: " + Ids.KeyFor(id) : ""));
                    continue;
                }
                if (it.owner != m.Id.m_SteamID) { if (held == it) continue; it.owner = m.Id.m_SteamID; } // missed their claim
                if (Installed(it)) continue;
                if (!it.following)
                {
                    it.following = true; it.wasKinematic = it.rb.isKinematic; it.rb.isKinematic = true;
                    it.wasInterp = it.rb.interpolation; it.rb.interpolation = RigidbodyInterpolation.Interpolate;
                    it.interp.Reset();
                }
                it.rb.detectCollisions = !carried; // carried by them: passes through; thrown or pushed: hits things
                it.interp.Add(t, now, pos, rot, vel);
                it.lastRecv = now; it.lastVel = vel; it.lastAng = ang;
            }
        }

        void OnRest(Member m, BinaryReader r)
        {
            Item it; if (!byId.TryGetValue(r.ReadInt32(), out it) || it.rb == null) return;
            var pos = Players.R(r); var rot = RQ(r);
            if (it.owner != m.Id.m_SteamID || Installed(it)) return;
            if (it.following) Release(it, false);
            it.tr.position = pos; it.tr.rotation = rot;
            if (!it.rb.isKinematic) { it.rb.velocity = Vector3.zero; it.rb.angularVelocity = Vector3.zero; it.rb.Sleep(); }
        }

        void Release(Item it, bool keepMomentum)
        {
            it.following = false;
            if (it.rb == null) return;
            it.rb.detectCollisions = true;
            it.rb.interpolation = it.wasInterp;
            // back to normal physics: frozen only if the game itself keeps it frozen (bolted on), never because it happened
            // to be in a hand when the playback started
            it.rb.isKinematic = Installed(it) ? it.wasKinematic : it.naturalKinematic;
            if (!it.rb.isKinematic)
            {
                it.rb.velocity = keepMomentum ? it.lastVel : Vector3.zero;
                it.rb.angularVelocity = keepMomentum ? it.lastAng : Vector3.zero;
            }
        }

        // Played back as physics moves in the physics step (not by setting the position), so the item pushes the items it
        // runs into instead of passing through them; interpolation keeps it smooth between steps.
        // an item lying around that gets an impossible speed in one step (two games' physics fighting) keeps the one it had
        void YeetGuard()
        {
            foreach (var it in byId.Values)
            {
                if (it.rb == null || it.following || it == held || it.rb.isKinematic || it.rb.IsSleeping()) continue;
                var vel = it.rb.velocity;
                if (vel.magnitude > 20f && (vel - it.guardVel).magnitude > 15f) { it.rb.velocity = it.guardVel; it.rb.angularVelocity = Vector3.zero; continue; }
                it.guardVel = vel;
            }
        }

        void Playback()
        {
            float now = Time.realtimeSinceStartup;
            foreach (var it in byId.Values)
            {
                if (!it.following || it.tr == null || it.rb == null) continue;
                if (Installed(it))
                {
                    // bolted on while we were playing it back: from now on the game holds it in place, not the old stream
                    it.following = false; it.rb.detectCollisions = true; it.rb.interpolation = it.wasInterp;
                    continue;
                }
                Vector3 p; Quaternion q;
                if (it.interp.Sample(now, out p, out q)) { it.rb.MovePosition(p); it.rb.MoveRotation(q); }
            }
        }

        public void OnMemberLeft(CSteamID id)
        {
            ulong host = HostId();
            foreach (var it in byId.Values)
                if (it.owner == id.m_SteamID) { it.owner = host; if (it.following) Release(it, true); }
        }

        public void Clear() { foreach (var it in byId.Values) if (it.following) Release(it, false); }

        // a part FSM is about to take this object over (attach): stop playing back its movement
        public void Release(GameObject g)
        {
            Item it;
            if (byId.TryGetValue(Ids.Of(g), out it) && it.following) Release(it, false);
        }

        // ---------------- join snapshot ----------------
        void SendSnapshot(CSteamID to)
        {
            var list = byId.Values.Where(i => i.rb != null && !Installed(i)).ToList();
            for (int i = 0; i < list.Count; i += 200)
            {
                var w = core.net.Writer(Msg.ItemSnap);
                int n = Math.Min(200, list.Count - i);
                w.Write((short)n);
                for (int k = 0; k < n; k++) { var it = list[i + k]; w.Write(it.id); Players.W(w, it.tr.position); WQ(w, it.tr.rotation); w.Write(Ids.KeyFor(it.id)); }
                core.net.SendTo(to, w, true);
            }
            Log.Info("item snapshot sent: " + list.Count);
        }

        void OnSnapshot(Member m, BinaryReader r)
        {
            if (!core.InGame || !m.IsHost) return;
            int n = r.ReadInt16(), applied = 0, missing = 0;
            var theirs = new HashSet<int>();
            for (int k = 0; k < n; k++)
            {
                int id = r.ReadInt32(); var pos = Players.R(r); var rot = RQ(r); string key = r.ReadString();
                theirs.Add(id);
                Item it;
                if (!byId.TryGetValue(id, out it) || it.rb == null) { missing++; if (missing <= 20) Log.Info("  host has, we don't: " + key); continue; }
                if (Installed(it) || it == held) continue;
                if ((it.tr.position - pos).sqrMagnitude < 0.0001f) continue;
                it.tr.position = pos; it.tr.rotation = rot;
                if (!it.rb.isKinematic) { it.rb.velocity = Vector3.zero; it.rb.angularVelocity = Vector3.zero; it.rb.Sleep(); }
                applied++;
            }
            Log.Info("item snapshot from host: moved " + applied + ", unknown " + missing + " of " + n);
            int ours = 0;
            foreach (var it in byId.Values)
                if (!theirs.Contains(it.id) && it.rb != null && !Installed(it) && ++ours <= 20) Log.Info("  we have, host didn't send: " + Ids.KeyFor(it.id));
        }

        static void WQ(BinaryWriter w, Quaternion q) { w.Write(q.x); w.Write(q.y); w.Write(q.z); w.Write(q.w); }
        static Quaternion RQ(BinaryReader r) { return new Quaternion(r.ReadSingle(), r.ReadSingle(), r.ReadSingle(), r.ReadSingle()); }
    }

    // Snapshot interpolation timed by the sender's clock (shared by items).
    public class Interp
    {
        struct S { public float t; public Vector3 p, v; public Quaternion q; }
        readonly List<S> buf = new List<S>();
        float offset, interval = 0.066f, lastT = -1f, jitter; bool haveOffset;

        public void Reset() { buf.Clear(); haveOffset = false; lastT = -1f; }

        public void Add(float t, float now, Vector3 p, Quaternion q, Vector3 v)
        {
            if (lastT >= 0f) { if (t <= lastT) return; interval = Mathf.Lerp(interval, Mathf.Clamp(t - lastT, 0.01f, 0.4f), 0.1f); }
            lastT = t;
            float off = now - t;
            if (!haveOffset || off < offset) { offset = off; haveOffset = true; } else offset = Mathf.Lerp(offset, off, 0.002f);
            jitter = Mathf.Lerp(jitter, Mathf.Abs(off - offset), 0.1f);
            buf.Add(new S { t = t, p = p, q = q, v = v });
            if (buf.Count > 30) buf.RemoveAt(0);
        }

        public bool Sample(float now, out Vector3 p, out Quaternion q)
        {
            p = Vector3.zero; q = Quaternion.identity;
            if (buf.Count == 0) return false;
            float rt = now - offset - Mathf.Clamp(0.04f + interval + jitter * 2.5f, 0.05f, 0.35f);
            var last = buf[buf.Count - 1];
            if (rt >= last.t) { float ex = Mathf.Min(rt - last.t, 0.15f); p = last.p + last.v * ex; q = last.q; return true; }
            if (rt <= buf[0].t) { p = buf[0].p; q = buf[0].q; return true; }
            int i = 0; while (i < buf.Count - 2 && buf[i + 1].t < rt) i++;
            var a = buf[i]; var b = buf[i + 1];
            float k = (rt - a.t) / Mathf.Max(1e-4f, b.t - a.t), dt = b.t - a.t, k2 = k * k, k3 = k2 * k;
            p = (2 * k3 - 3 * k2 + 1) * a.p + (k3 - 2 * k2 + k) * dt * a.v + (-2 * k3 + 3 * k2) * b.p + (k3 - k2) * dt * b.v;
            q = Quaternion.Slerp(a.q, b.q, k);
            while (buf.Count > 2 && buf[1].t < rt) buf.RemoveAt(0);
            return true;
        }
    }
}
