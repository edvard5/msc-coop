using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEngine;

namespace MSCCoop
{
    // Passenger seats in every vehicle (the game only has the driver's). Near a free seat, the passenger key sits you
    // there: you ride along parented to the vehicle (so the others see you seated in it), looking around freely; the key
    // again gets you out beside it. One player per seat: taken seats are announced and refreshed while someone sits.
    // Also: a vehicle someone else drives is moved by the sync, which doesn't push a walking player; a player who ends up
    // inside one is pushed out of it.
    public class Seats : MonoBehaviour
    {
        public static KeyCode Key = KeyCode.G;
        Core core;

        // seat head positions in the vehicle's space, from where the driver's head is
        static List<Vector3> SeatsFor(string name, Vector3 d)
        {
            var mirror = new Vector3(-d.x, d.y, d.z);
            var l = new List<Vector3>();
            if (name.StartsWith("JONNEZ")) { l.Add(new Vector3(0f, d.y + 0.05f, d.z - 0.45f)); return l; }      // behind the rider
            if (name.StartsWith("BOAT")) { l.Add(new Vector3(0f, d.y, d.z + 1.3f)); l.Add(new Vector3(0f, d.y, d.z + 2.3f)); return l; }
            if (name.StartsWith("KEKMET")) { l.Add(new Vector3(-d.x * 0.9f, d.y, d.z + 0.15f)); return l; }   // beside the driver
            l.Add(mirror);
            if (name.StartsWith("HAYOSIKO") || name.StartsWith("GIFU")) l.Add(new Vector3(0f, d.y, d.z));     // middle of the bench
            if (name.StartsWith("SATSUMA") || name.StartsWith("FERNDALE") || name.StartsWith("RCO_RUSCKO"))
            { l.Add(new Vector3(d.x, d.y - 0.03f, d.z - 0.85f)); l.Add(new Vector3(-d.x, d.y - 0.03f, d.z - 0.85f)); } // back seat
            return l;
        }

        class Ride { public Transform veh; public int index; public List<Vector3> seats; }
        readonly Dictionary<Transform, Ride> rides = new Dictionary<Transform, Ride>();

        // taken seats: (vehicle index, seat) -> who, until when
        readonly Dictionary<long, KeyValuePair<ulong, float>> taken = new Dictionary<long, KeyValuePair<ulong, float>>();
        static long SeatKey(int veh, int seat) { return ((long)veh << 8) | (uint)seat; }

        // where I sit
        Ride myRide; int mySeat = -1; float nextAnnounce;
        Behaviour motorComp; CharacterController cc;
        string hint = "";

        void Start()
        {
            core = Core.I;
            core.net.On(Msg.Seat, OnSeat);
        }

        public void OnScene(bool inGame) { rides.Clear(); taken.Clear(); myRide = null; mySeat = -1; hint = ""; }
        public bool Seated { get { return myRide != null; } }
        public string Hint { get { return hint; } }

        Ride RideOf(Transform veh, int index)
        {
            Ride r;
            if (rides.TryGetValue(veh, out r)) return r;
            var head = veh.GetComponentsInChildren<Transform>(true).FirstOrDefault(t => t.name == "DriverHeadPivot");
            if (head == null) { rides[veh] = null; return null; }
            var d = veh.InverseTransformPoint(head.position);
            r = new Ride { veh = veh, index = index, seats = SeatsFor(veh.name, d) };
            rides[veh] = r;
            return r;
        }

        bool Free(int veh, int seat)
        {
            KeyValuePair<ulong, float> who;
            return !taken.TryGetValue(SeatKey(veh, seat), out who) || who.Value < Time.realtimeSinceStartup || who.Key == core.net.Me.m_SteamID;
        }

        void Update()
        {
            hint = "";
            if (core == null || !core.InGame || core.PlayerRoot == null || core.UiOpen) return;
            var player = core.PlayerRoot;

            if (myRide != null)
            {
                if (myRide.veh == null || !myRide.veh.gameObject.activeInHierarchy) { StandUp(false); return; }
                if (Input.GetKeyDown(Key)) { StandUp(true); return; }
                if (core.net.InLobby && Time.realtimeSinceStartup > nextAnnounce) { nextAnnounce = Time.realtimeSinceStartup + 2f; Announce(true); }
                return;
            }
            if (!core.net.InLobby) return;
            // driving yourself: the game's own seat
            if (core.PlayerCurrentVehicle != null && !string.IsNullOrEmpty(core.PlayerCurrentVehicle.Value)) return;
            if (player.parent != null) return;

            // the nearest free seat in reach
            var cam = core.PlayerCamera != null ? core.PlayerCamera.position : player.position + Vector3.up * 1.6f;
            var look = core.PlayerCamera != null ? core.PlayerCamera.forward : player.forward;
            Ride best = null; int bestSeat = -1; float bestD = 20f; // the seat you look at (smallest angle), within reach
            for (int i = 0; i < 128; i++)
            {
                var vt = core.vehicles.Get(i);
                if (vt == null || (vt.position - cam).sqrMagnitude > 100f) continue;
                var r = RideOf(vt, i);
                if (r == null) continue;
                for (int s = 0; s < r.seats.Count; s++)
                {
                    var to = vt.TransformPoint(r.seats[s]) - cam;
                    if (to.magnitude > 2.6f) continue;
                    float ang = Vector3.Angle(look, to);
                    if (ang < bestD && Free(i, s)) { bestD = ang; best = r; bestSeat = s; }
                }
            }
            if (best == null) return;
            hint = "[" + Key + "] sit as passenger";
            if (Input.GetKeyDown(Key)) SitDown(best, bestSeat);
        }

        void LateUpdate()
        {
            if (myRide == null || myRide.veh == null || core.PlayerRoot == null) return;
            var player = core.PlayerRoot;
            if (player.parent != myRide.veh) player.parent = myRide.veh;
            // the eyes at the seat
            var eye = core.PlayerCamera != null ? core.PlayerCamera.position - player.position : Vector3.up * 1.6f;
            player.position = myRide.veh.TransformPoint(myRide.seats[mySeat]) - eye;
        }

        void SitDown(Ride r, int seat)
        {
            var player = core.PlayerRoot;
            motorComp = player.GetComponent("CharacterMotor") as Behaviour;
            cc = player.GetComponent<CharacterController>();
            if (motorComp != null) motorComp.enabled = false;
            if (cc != null) cc.enabled = false;
            var f = r.veh.forward; f.y = 0f; if (f.sqrMagnitude > 0.01f) player.rotation = Quaternion.LookRotation(f); // facing the front
            player.parent = r.veh;
            myRide = r; mySeat = seat;
            Announce(true);
            core.Toast("Passenger seat. [" + Key + "] to get out.");
            Log.Info("sat in " + r.veh.name + " seat " + seat);
        }

        void StandUp(bool announce)
        {
            var player = core.PlayerRoot;
            var r = myRide; int seatOf = mySeat;
            if (announce && r != null) Announce(false);
            myRide = null; mySeat = -1;
            if (player == null) return;
            player.parent = null;
            if (r != null && r.veh != null) player.position = ExitSpot(r, seatOf);
            var rot = player.rotation.eulerAngles; player.rotation = Quaternion.Euler(0f, rot.y, 0f);
            if (cc != null) cc.enabled = true;
            if (motorComp != null) { motorComp.enabled = true; motorComp.SendMessage("SetVelocity", Vector3.zero, SendMessageOptions.DontRequireReceiver); } // no fall speed carried over
        }

        // ground beside the seat (or around the vehicle), never the vehicle itself
        Vector3 ExitSpot(Ride r, int seat)
        {
            var veh = r.veh;
            var seatW = veh.TransformPoint(r.seats[Mathf.Clamp(seat, 0, r.seats.Count - 1)]);
            float sx = veh.InverseTransformPoint(seatW).x;
            var tries = new List<Vector3>();
            var side = sx >= 0 ? veh.right : -veh.right;
            tries.Add(seatW + side * 1.7f); tries.Add(seatW - side * 1.7f);
            tries.Add(veh.position - veh.forward * 3.5f); tries.Add(veh.position + veh.forward * 3.5f);
            foreach (var t in tries)
            {
                var from = new Vector3(t.x, Mathf.Max(t.y, veh.position.y) + 3f, t.z);
                var hits = Physics.RaycastAll(from, Vector3.down, 12f);
                float best = float.MaxValue; Vector3 ground = Vector3.zero;
                foreach (var h in hits)
                {
                    if (h.collider == null || h.collider.isTrigger || h.collider.transform.IsChildOf(veh) || h.collider.transform.root.name == "PLAYER") continue;
                    if (h.distance < best) { best = h.distance; ground = h.point; }
                }
                if (best < float.MaxValue) return ground + Vector3.up * 0.15f;
            }
            // nothing found close by: from high up
            RaycastHit hit;
            if (Physics.Raycast(veh.position + side * 2f + Vector3.up * 60f, Vector3.down, out hit, 120f)) return hit.point + Vector3.up * 0.15f;
            return veh.position + side * 2f + Vector3.up * 1f;
        }

        void Announce(bool on)
        {
            if (myRide == null && on) return;
            var r = myRide;
            var w = core.net.Writer(Msg.Seat);
            w.Write(r != null ? r.index : -1); w.Write((byte)Math.Max(0, mySeat)); w.Write(on);
            core.net.SendAll(w, true);
        }

        void OnSeat(Member m, BinaryReader r)
        {
            int veh = r.ReadInt32(); int seat = r.ReadByte(); bool on = r.ReadBoolean();
            if (veh < 0) return;
            var key = SeatKey(veh, seat);
            if (on) taken[key] = new KeyValuePair<ulong, float>(m.Id.m_SteamID, Time.realtimeSinceStartup + 5f);
            else taken.Remove(key);
        }

        // ---------------- not walking through vehicles someone else drives ----------------
        readonly Dictionary<Transform, Bounds> localBox = new Dictionary<Transform, Bounds>();

        Bounds BoxOf(Transform veh)
        {
            Bounds b;
            if (localBox.TryGetValue(veh, out b)) return b;
            bool any = false;
            foreach (var c in veh.GetComponentsInChildren<Collider>())
            {
                if (c.isTrigger || !c.enabled) continue;
                var wb = c.bounds;
                // the collider's box corners into the vehicle's space
                for (int i = 0; i < 8; i++)
                {
                    var corner = wb.center + Vector3.Scale(wb.extents, new Vector3((i & 1) == 0 ? -1 : 1, (i & 2) == 0 ? -1 : 1, (i & 4) == 0 ? -1 : 1));
                    var lp = veh.InverseTransformPoint(corner);
                    if (!any) { b = new Bounds(lp, Vector3.zero); any = true; } else b.Encapsulate(lp);
                }
            }
            if (!any) b = new Bounds(Vector3.zero, Vector3.zero);
            // a little smaller than the collider boxes (they overestimate a turned vehicle)
            b.extents = new Vector3(b.extents.x * 0.85f, b.extents.y, b.extents.z * 0.9f);
            localBox[veh] = b;
            return b;
        }

        void FixedUpdate()
        {
            if (core == null || !core.InGame || core.PlayerRoot == null || myRide != null || !core.net.InLobby) return;
            var player = core.PlayerRoot;
            if (player.parent != null) return;
            var c = player.GetComponent<CharacterController>();
            if (c == null || !c.enabled) return;
            foreach (var vt in core.vehicles.RemoteDriven())
            {
                if (vt == null || (vt.position - player.position).sqrMagnitude > 400f) continue;
                var b = BoxOf(vt);
                if (b.size == Vector3.zero) continue;
                var lp = vt.InverseTransformPoint(player.position + Vector3.up * 0.9f);
                const float r = 0.35f;
                if (lp.y < b.min.y - 0.9f || lp.y > b.max.y) continue;
                float dx1 = lp.x - (b.min.x - r), dx2 = (b.max.x + r) - lp.x, dz1 = lp.z - (b.min.z - r), dz2 = (b.max.z + r) - lp.z;
                if (dx1 <= 0 || dx2 <= 0 || dz1 <= 0 || dz2 <= 0) continue;
                // inside it: out by the shortest way, sideways or to the front/back
                float m = Mathf.Min(Mathf.Min(dx1, dx2), Mathf.Min(dz1, dz2));
                Vector3 push = m == dx1 ? -vt.right * dx1 : m == dx2 ? vt.right * dx2 : m == dz1 ? -vt.forward * dz1 : vt.forward * dz2;
                push.y = 0f;
                c.Move(push);
            }
        }
    }
}
