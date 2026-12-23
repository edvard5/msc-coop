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
            core.net.On(Msg.ChargerAttach, OnCharger);
            core.net.On(Msg.PlayerHelmet, OnHelmet);
        }

        public void OnScene(bool inGame)
        {
            deathGo = null; deathFsm = null; deathStart = null; respawnPending = false; localFluid = null; lastPee = false;
            foreach (var g in remoteFluid.Values) if (g != null) Destroy(g);
            remoteFluid.Clear();
            setupAt = inGame ? Time.realtimeSinceStartup + 6f : -1f;
            charger = null; chargerReplay = false; helmetPivot = null; lastHelmet = false; helmetItem = null;
            foreach (var g in remoteHelmet.Values) if (g != null) Destroy(g);
            remoteHelmet.Clear();
        }

        public void OnMemberLeft(ulong id)
        {
            GameObject g;
            if (remoteFluid.TryGetValue(id, out g)) { if (g != null) Destroy(g); remoteFluid.Remove(id); }
            if (remoteHelmet.TryGetValue(id, out g)) { if (g != null) Destroy(g); remoteHelmet.Remove(id); }
        }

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
            SetupCharger();
            helmetPivot = Resources.FindObjectsOfTypeAll<Transform>().Where(t => t.name == "HelmetPivot" && t.root.name == "PLAYER").Select(t => t.gameObject).FirstOrDefault();
            helmetItem = Resources.FindObjectsOfTypeAll<Transform>().Where(t => t.name == "helmet(itemx)" && t.gameObject.hideFlags == HideFlags.None).Select(t => t.gameObject).FirstOrDefault();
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

            if (helmetPivot != null && core.net.InLobby)
            {
                bool on = helmetPivot.activeInHierarchy;
                if (on != lastHelmet) { lastHelmet = on; var w = core.net.Writer(Msg.PlayerHelmet); w.Write(on); core.net.SendAll(w, true); }
            }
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
            // what killed you doesn't come along: stings (allergy swelling), burns, drink, the bee in your face
            Set(g, "PlayerAllergy", 0f); Set(g, "PlayerBurns", 0f); Set(g, "PlayerDrunk", 0f);
            var gb = g.FindFsmBool("PlayerStop"); if (gb != null) gb.Value = false;
            gb = g.FindFsmBool("PlayerInMenu"); if (gb != null) gb.Value = false;
            foreach (var t in Resources.FindObjectsOfTypeAll<Transform>())
                if (t.root.name == "PLAYER" && (t.name == "DeathBee" || t.name == "FatigueEyes" || t.name == "SleepEyes") && t.gameObject.activeSelf) t.gameObject.SetActive(false);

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
            core.Log_Died = true;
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

        // ---------------- the battery charger's clamps ----------------
        // Its logic looks for the battery in the hand of whoever places it, so on the other games it never finds one:
        // they get told which battery and clamp it on themselves. Taking the clamps off happens by itself everywhere
        // (the battery moves away from the charger).
        PlayMakerFSM charger; bool chargerReplay;
        void SetupCharger()
        {
            charger = Resources.FindObjectsOfTypeAll<PlayMakerFSM>().FirstOrDefault(f => f.gameObject.hideFlags == HideFlags.None && f.name == "TriggerCharger" && f.FsmName == "Assembly");
            if (charger == null) return;
            charger.Fsm.InitData();
            FsmUtil.AddGlobalTransition(charger, FsmUtil.AddEvent(charger, "MSCCOOP_CHARGE"), "Init");
            FsmUtil.Insert(charger, "Init", () =>
            {
                if (chargerReplay) { chargerReplay = false; return; }
                if (!core.net.InLobby) return;
                var bat = charger.FsmVariables.FindFsmGameObject("Battery");
                int id = core.items.IdOf(bat != null ? bat.Value : null);
                if (id == 0) return;
                var w = core.net.Writer(Msg.ChargerAttach); w.Write(id); core.net.SendAll(w, true);
            }, 0);
        }

        void OnCharger(Member m, BinaryReader r)
        {
            int id = r.ReadInt32();
            if (charger == null || !core.InGame) return;
            var go = core.items.ObjectOf(id);
            if (go == null) { Log.Info(m.Name + " charges a battery this game doesn't have (" + id + ")"); return; }
            var bat = charger.FsmVariables.FindFsmGameObject("Battery");
            if (bat == null) return;
            bat.Value = go;
            chargerReplay = true;
            if (!charger.enabled) charger.enabled = true;
            FsmUtil.Fire(charger, "MSCCOOP_CHARGE");
            Log.Info(m.Name + " put the charger on " + go.name);
        }

        // ---------------- helmet on the head ----------------
        GameObject helmetPivot, helmetItem; bool lastHelmet;
        readonly Dictionary<ulong, GameObject> remoteHelmet = new Dictionary<ulong, GameObject>();

        void OnHelmet(Member m, BinaryReader r)
        {
            bool on = r.ReadBoolean();
            if (!core.InGame) return;
            GameObject h;
            if (!remoteHelmet.TryGetValue(m.Id.m_SteamID, out h) || h == null)
            {
                if (!on) return;
                var head = core.players.HeadOf(m.Id.m_SteamID);
                if (head == null || helmetItem == null) return;
                h = LookCopy(helmetItem);
                if (h == null) return;
                h.name = "MSCCoop_Helmet";
                h.transform.parent = head;
                // the head bone's axes differ from the item's: sit it upright on top of the head, facing the way he looks
                var root = core.players.RootOf(m.Id.m_SteamID);
                h.transform.position = head.position + (root != null ? root.up : Vector3.up) * 0.07f;
                h.transform.rotation = root != null ? root.rotation : head.rotation;
                remoteHelmet[m.Id.m_SteamID] = h;
            }
            h.SetActive(on);
        }

        // meshes and materials only: something to look at, with none of the original's logic
        public static GameObject LookCopy(GameObject src)
        {
            var root = new GameObject("look");
            var inv = src.transform.worldToLocalMatrix;
            bool any = false;
            foreach (var rr in src.GetComponentsInChildren<Renderer>(true))
            {
                Mesh mesh = null;
                if (rr is MeshRenderer) { var mf = rr.GetComponent<MeshFilter>(); if (mf != null) mesh = mf.sharedMesh; }
                else if (rr is SkinnedMeshRenderer) mesh = ((SkinnedMeshRenderer)rr).sharedMesh;
                if (mesh == null) continue;
                var part = new GameObject("p"); part.transform.parent = root.transform;
                var mx = inv * rr.transform.localToWorldMatrix;
                part.transform.localPosition = mx.MultiplyPoint(Vector3.zero);
                part.transform.localRotation = Quaternion.LookRotation(mx.GetColumn(2), mx.GetColumn(1));
                part.transform.localScale = new Vector3(mx.GetColumn(0).magnitude, mx.GetColumn(1).magnitude, mx.GetColumn(2).magnitude);
                part.AddComponent<MeshFilter>().sharedMesh = mesh;
                part.AddComponent<MeshRenderer>().sharedMaterials = rr.sharedMaterials;
                any = true;
            }
            if (!any) { Destroy(root); return null; }
            return root;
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
