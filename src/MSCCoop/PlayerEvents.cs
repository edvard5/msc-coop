using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using HutongGames.PlayMaker;
using UnityEngine;

namespace MSCCoop
{
    // Things that happen to a player's own body:
    //  - Death. In co-op the game's death (which tears down the player, shows the obituary, saves and, in Mortal mode,
    //    ends the world) is stopped at its very first step; the player wakes up at the old graveyard in Perajarvi
    //    instead, with hunger, thirst and the rest set back the way the game itself does after a death.
    //  - Peeing: the others see the stream.
    public class PlayerEvents : MonoBehaviour
    {
        Core core;
        float setupAt = -1f;
        GameObject deathGo; PlayMakerFSM deathFsm; FsmState deathStart; FsmUtil.Hook deathHook;
        bool respawnPending;
        GameObject localFluid; bool lastPee;
        readonly Dictionary<ulong, GameObject> remoteFluid = new Dictionary<ulong, GameObject>();

        void Start()
        {
            core = Core.I;
            core.net.On(Msg.PlayerPee, OnPee);
            core.net.On(Msg.PlayerDied, OnDied);
        }

        public void OnScene(bool inGame)
        {
            deathGo = null; deathFsm = null; deathStart = null; respawnPending = false; localFluid = null; lastPee = false;
            foreach (var g in remoteFluid.Values) if (g != null) Destroy(g);
            remoteFluid.Clear();
            setupAt = inGame ? Time.realtimeSinceStartup + 6f : -1f;
        }

        public void OnMemberLeft(ulong id) { GameObject g; if (remoteFluid.TryGetValue(id, out g)) { if (g != null) Destroy(g); remoteFluid.Remove(id); } }

        static string PathOf(Transform t) { var s = t.name; while (t.parent != null) { t = t.parent; s = t.name + "/" + s; } return s; }

        void Setup()
        {
            deathFsm = Resources.FindObjectsOfTypeAll<PlayMakerFSM>().FirstOrDefault(f => f.gameObject.hideFlags == HideFlags.None && f.FsmName == "Activate Dead Body" && f.name == "Death" && f.transform.parent != null && f.transform.parent.name == "Systems");
            if (deathFsm != null)
            {
                deathGo = deathFsm.gameObject;
                deathFsm.Fsm.InitData();
                deathStart = deathFsm.FsmStates.FirstOrDefault(s => s.Name == deathFsm.Fsm.StartState);
                if (deathStart != null)
                {
                    deathHook = new FsmUtil.Hook { action = OnDeathStart };
                    var list = deathStart.Actions.ToList(); list.Insert(0, deathHook); deathStart.Actions = list.ToArray();
                    Log.Info("death: caught at '" + deathStart.Name + "' (co-op respawns at the graveyard)");
                }
            }
            else Log.Info("death: Systems/Death not found");
            localFluid = Resources.FindObjectsOfTypeAll<Transform>().Where(t => t.name == "Fluid" && t.parent != null && t.parent.name == "Piss" && t.root.name == "PLAYER").Select(t => t.gameObject).FirstOrDefault();
            if (localFluid == null) Log.Info("pee: no Fluid object found");
        }

        // first action of the death sequence: in co-op, switch off everything after it (they are skipped in this same pass)
        void OnDeathStart()
        {
            bool coop = core.net.InLobby;
            foreach (var a in deathStart.Actions) if (a != deathHook) a.Enabled = !coop;
            if (coop) respawnPending = true;
        }

        void Update()
        {
            if (setupAt > 0f && Time.realtimeSinceStartup > setupAt) { setupAt = -1f; try { Setup(); } catch (Exception e) { Log.Error("PlayerEvents.Setup", e); } }
            if (core == null || !core.InGame) return;
            if (respawnPending) { respawnPending = false; try { Respawn(); } catch (Exception e) { Log.Error("PlayerEvents.Respawn", e); } }

            if (localFluid != null && core.net.InLobby)
            {
                bool on = localFluid.activeInHierarchy;
                if (on != lastPee) { lastPee = on; var w = core.net.Writer(Msg.PlayerPee); w.Write(on); core.net.SendAll(w, true); }
            }
        }

        void Respawn()
        {
            string cause = "";
            if (deathFsm != null)
                foreach (var b in deathFsm.FsmVariables.BoolVariables) if (b.Value) { cause += (cause == "" ? "" : ", ") + b.Name; b.Value = false; }
            if (deathGo != null) deathGo.SetActive(false);
            foreach (var a in deathStart.Actions) a.Enabled = true; // as the game had them, for a death outside co-op

            // as the game itself sets them after a death
            var g = FsmVariables.GlobalVariables;
            Set(g, "PlayerFatigue", 10f); Set(g, "PlayerHunger", 12f); Set(g, "PlayerThirst", 8f); Set(g, "PlayerDrunkAdjusted", 0f);
            Set(g, "PlayerStress", 0f); Set(g, "PlayerUrine", 0f);

            var spot = GraveyardSpot();
            var player = core.PlayerRoot;
            if (player != null)
            {
                if (player.parent != null) player.parent = null;
                player.position = spot;
                var motor = player.GetComponent<CharacterController>();
                if (motor != null) { motor.enabled = false; motor.enabled = true; }
            }
            Log.Info("died (" + (cause == "" ? "?" : cause) + "): woke up at the graveyard " + spot);
            core.Toast("You died. You woke up at the graveyard.");
            var w = core.net.Writer(Msg.PlayerDied); w.Write(cause); core.net.SendAll(w, true);
        }

        static void Set(FsmVariables g, string name, float v) { var f = g.FindFsmFloat(name); if (f != null) f.Value = v; }

        static Vector3 GraveyardSpot()
        {
            var yard = Resources.FindObjectsOfTypeAll<Transform>().FirstOrDefault(t => t.name == "OldGraveyard" && t.gameObject.hideFlags == HideFlags.None && t.parent != null && t.parent.name == "CHURCH");
            Vector3 p = yard != null ? yard.position : new Vector3(-1470f, 0f, 1160f);
            p += new Vector3(3f, 0f, 3f);
            RaycastHit hit;
            if (Physics.Raycast(p + Vector3.up * 80f, Vector3.down, out hit, 200f)) return hit.point + Vector3.up * 1.0f;
            return p + Vector3.up * 2f;
        }

        void OnDied(Member m, BinaryReader r)
        {
            r.ReadString();
            core.Toast(m.Name + " died and woke up at the graveyard.");
        }

        // ---------------- peeing ----------------
        void OnPee(Member m, BinaryReader r)
        {
            bool on = r.ReadBoolean();
            if (!core.InGame) return;
            var root = core.players.RootOf(m.Id.m_SteamID);
            if (root == null) return;
            GameObject fx;
            if (!remoteFluid.TryGetValue(m.Id.m_SteamID, out fx) || fx == null)
            {
                if (localFluid == null) return;
                fx = Instantiate(localFluid);
                fx.name = "MSCCoop_Pee";
                // only the look: none of the game's logic (what it hits, the player it belongs to)
                foreach (var f in fx.GetComponentsInChildren<PlayMakerFSM>(true)) Destroy(f);
                foreach (var c in fx.GetComponentsInChildren<Collider>(true)) Destroy(c);
                foreach (var t in fx.GetComponentsInChildren<Transform>(true).Where(t => t.name.Contains("Trigger")).ToList()) if (t != null && t.gameObject != fx) Destroy(t.gameObject);
                fx.transform.parent = root;
                // at the hips, the stream (it flies along the emitter's -Y) going forward and down
                fx.transform.localPosition = new Vector3(0f, 0.86f, 0.16f);
                fx.transform.localRotation = Quaternion.FromToRotation(Vector3.down, new Vector3(0f, -0.35f, 1f).normalized);
                remoteFluid[m.Id.m_SteamID] = fx;
            }
            fx.SetActive(on);
            foreach (var ps in fx.GetComponentsInChildren<ParticleSystem>(true)) { if (on) { ps.emissionRate = Mathf.Max(ps.emissionRate, 300f); ps.Play(); } else ps.Stop(); }
            foreach (var pe in fx.GetComponentsInChildren<ParticleEmitter>(true))
            {
                // the game drives the stream's strength from its own logic; the copy gets a steady full stream
                if (on) { pe.minEmission = 300f; pe.maxEmission = 400f; }
                pe.emit = on;
            }
        }
    }
}
