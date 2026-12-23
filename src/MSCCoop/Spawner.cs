using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using HutongGames.PlayMaker;
using UnityEngine;

namespace MSCCoop
{
    // Item spawner for testing: the host switches it on (Settings), then everyone in the session gets the Spawner tab in F9.
    // A spawned item is a copy of one the game already has (lying around, in stock or a template); every game makes the
    // same copy with the same id, so it syncs like any other item from then on. Spawned items are not part of the save.
    public class Spawner : MonoBehaviour
    {
        public bool Allowed;                 // the host's switch, as everyone has it
        Core core;
        class Entry { public string name, key; public GameObject tmpl; }
        List<Entry> catalog;
        Dictionary<string, Entry> byKey;
        static int counter;

        void Start()
        {
            core = Core.I;
            core.net.On(Msg.SpawnerAllowed, (m, r) => { bool on = r.ReadBoolean(); if (m.IsHost) { if (on != Allowed) core.Toast(on ? "The host switched the item spawner on (F9)." : "The host switched the item spawner off."); Allowed = on; } });
            core.net.On(Msg.DevSpawn, OnDevSpawn);
        }

        public void OnScene(bool inGame) { catalog = null; byKey = null; }
        public void OnLeft() { Allowed = false; }

        public void SetAllowed(bool on)
        {
            if (!core.net.IsHost) return;
            Allowed = on;
            var w = core.net.Writer(Msg.SpawnerAllowed); w.Write(on); core.net.SendAll(w, true);
        }

        // a player joined: tell them how the switch is
        public void SendState(Steamworks.CSteamID to)
        {
            if (!core.net.IsHost || !Allowed) return;
            var w = core.net.Writer(Msg.SpawnerAllowed); w.Write(true); core.net.SendTo(to, w, true);
        }

        static string BaseName(string n)
        {
            n = n.Replace("(Clone)", "").Replace("(itemx)", "").Replace("(xxxxx)", "");
            return Regex.Replace(n, @"[\s_]*\d+$", "").Trim();
        }

        public List<KeyValuePair<string, string>> Catalog()
        {
            if (catalog != null) return catalog.Select(e => new KeyValuePair<string, string>(e.name, e.key)).ToList();
            catalog = new List<Entry>(); byKey = new Dictionary<string, Entry>();
            int parts = LayerMask.NameToLayer("Parts");
            var seen = new Dictionary<string, Entry>();
            foreach (var g in Resources.FindObjectsOfTypeAll<GameObject>())
            {
                if (g == null || g.hideFlags != HideFlags.None || g.GetComponent<Rigidbody>() == null) continue;
                var root = g.transform.root;
                if (root.name == "PLAYER" || core.vehicles.IsVehicleRoot(root) || g.name.StartsWith("MSCCoop")) continue;
                bool item = g.name.Contains("(itemx)") || g.tag == "ITEM" || (g.tag == "PART" && g.layer == parts);
                if (!item) continue;
                var name = BaseName(g.name);
                if (name.Length == 0 || seen.ContainsKey(name.ToLower())) continue;
                var e = new Entry { name = name, key = name.ToLower(), tmpl = g };
                seen[e.key] = e; catalog.Add(e); byKey[e.key] = e;
            }
            catalog.Sort((a, b) => string.Compare(a.name, b.name, StringComparison.OrdinalIgnoreCase));
            Log.Info("spawner: " + catalog.Count + " kinds of items");
            return Catalog();
        }

        public void Spawn(string key)
        {
            if (!Allowed || !core.InGame || core.PlayerRoot == null) return;
            Catalog();
            Entry e; if (!byKey.TryGetValue(key, out e) || e.tmpl == null) { core.Toast("Can't spawn that here."); return; }
            var cam = Camera.main != null ? Camera.main.transform : core.PlayerRoot;
            var fwd = cam.forward; fwd.y = 0f; if (fwd.sqrMagnitude < 0.01f) fwd = Vector3.forward; fwd.Normalize();
            var pos = core.PlayerRoot.position + fwd * 1.4f + Vector3.up * 1.2f;
            var rot = Quaternion.LookRotation(fwd);
            string gameId = "coopspawn" + core.net.Me.m_SteamID % 100000 + "_" + (++counter) + "_" + UnityEngine.Random.Range(0, 99999);
            var go = Make(e, pos, rot, gameId);
            int itemId = core.items.Register(go, Ids.Fnv("spawned:" + gameId), core.net.Me.m_SteamID);
            if (core.net.InLobby)
            {
                var w = core.net.Writer(Msg.DevSpawn);
                w.Write(key); w.Write(gameId); w.Write(itemId); Players.W(w, pos); w.Write(rot.x); w.Write(rot.y); w.Write(rot.z); w.Write(rot.w);
                core.net.SendAll(w, true);
            }
            Log.Info("spawned " + e.name + " (" + gameId + ")");
        }

        GameObject Make(Entry e, Vector3 pos, Quaternion rot, string gameId)
        {
            var go = (GameObject)Instantiate(e.tmpl, pos, rot);
            go.name = e.tmpl.name.Replace("(Clone)", "") + "(Clone)";
            go.transform.parent = null;
            if (!go.activeSelf) go.SetActive(true);
            // its own game ID, so it is not mistaken for the original
            foreach (var f in go.GetComponents<PlayMakerFSM>())
            {
                var v = f.FsmVariables.StringVariables.FirstOrDefault(x => x.Name == "ID");
                if (v != null) v.Value = gameId;
            }
            var rb = go.GetComponent<Rigidbody>();
            if (rb != null) { rb.isKinematic = false; rb.velocity = Vector3.zero; rb.angularVelocity = Vector3.zero; }
            return go;
        }

        void OnDevSpawn(Member m, BinaryReader r)
        {
            string key = r.ReadString(), gameId = r.ReadString(); int itemId = r.ReadInt32();
            var pos = Players.R(r); var rot = new Quaternion(r.ReadSingle(), r.ReadSingle(), r.ReadSingle(), r.ReadSingle());
            if (!core.InGame) return;
            Catalog();
            Entry e; if (!byKey.TryGetValue(key, out e) || e.tmpl == null) { Log.Info(m.Name + " spawned " + key + ", which this game doesn't have"); return; }
            var go = Make(e, pos, rot, gameId);
            core.items.Register(go, itemId, m.Id.m_SteamID);
            Log.Info(m.Name + " spawned " + e.name);
        }
    }
}
