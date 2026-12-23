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

        public void OnScene(bool inGame)
        {
            catalog = null; byKey = null;
            foreach (var t in thumbs.Values) if (t != null) Destroy(t);
            thumbs.Clear(); thumbQueue.Clear(); thumbQueued.Clear();
        }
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

        // parts keep their numbers (main bearing1, 2 and 3 go in different places); consumables don't (beer12 is a beer)
        static string BaseName(GameObject g)
        {
            var n = g.name.Replace("(Clone)", "").Replace("(itemx)", "").Replace("(xxxxx)", "").Trim();
            if (g.tag == "PART") return n;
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
                var name = BaseName(g);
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

        // ---------------- pictures ----------------
        // A look-only copy (meshes and materials, nothing that runs) is put far below the world and photographed by a
        // camera that sees only it. A few per frame, while the Spawner tab is open.
        readonly Dictionary<string, Texture2D> thumbs = new Dictionary<string, Texture2D>();
        readonly Queue<string> thumbQueue = new Queue<string>();
        readonly HashSet<string> thumbQueued = new HashSet<string>();
        Camera thumbCam; Light thumbLight; RenderTexture thumbRt;
        const int ThumbLayer = 31, ThumbSize = 112;
        static readonly Vector3 ThumbSpot = new Vector3(0f, -900f, 0f);

        public Texture2D Thumb(string key)
        {
            Texture2D t;
            if (thumbs.TryGetValue(key, out t)) return t;
            if (thumbQueued.Add(key)) thumbQueue.Enqueue(key);
            return null;
        }

        void Update()
        {
            if (thumbQueue.Count == 0 || catalog == null) return;
            for (int n = 0; n < 3 && thumbQueue.Count > 0; n++)
            {
                var key = thumbQueue.Dequeue();
                Entry e;
                if (!byKey.TryGetValue(key, out e) || e.tmpl == null) { thumbs[key] = null; continue; }
                try { thumbs[key] = Render(e.tmpl); } catch (Exception ex) { thumbs[key] = null; Log.Info("thumb " + key + ": " + ex.Message); }
            }
        }

        Texture2D Render(GameObject tmpl)
        {
            if (thumbCam == null)
            {
                var cg = new GameObject("MSCCoop_ThumbCam"); DontDestroyOnLoad(cg);
                thumbCam = cg.AddComponent<Camera>(); thumbCam.enabled = false;
                thumbCam.clearFlags = CameraClearFlags.SolidColor; thumbCam.backgroundColor = new Color(0.16f, 0.165f, 0.19f, 1f);
                thumbCam.cullingMask = 1 << ThumbLayer; thumbCam.fieldOfView = 30f; thumbCam.nearClipPlane = 0.01f; thumbCam.farClipPlane = 50f;
                var lg = new GameObject("MSCCoop_ThumbLight"); DontDestroyOnLoad(lg);
                thumbLight = lg.AddComponent<Light>(); thumbLight.type = LightType.Directional; thumbLight.intensity = 1.1f; thumbLight.cullingMask = 1 << ThumbLayer;
                thumbLight.transform.rotation = Quaternion.Euler(40f, -30f, 0f);
                thumbRt = new RenderTexture(ThumbSize, ThumbSize, 16);
            }
            var root = new GameObject("MSCCoop_ThumbModel");
            root.transform.position = ThumbSpot;
            bool any = false; var bounds = new Bounds(ThumbSpot, Vector3.zero);
            var inv = tmpl.transform.worldToLocalMatrix;
            foreach (var r in tmpl.GetComponentsInChildren<Renderer>(true))
            {
                Mesh mesh = null;
                if (r is MeshRenderer) { var mf = r.GetComponent<MeshFilter>(); if (mf != null) mesh = mf.sharedMesh; }
                else if (r is SkinnedMeshRenderer) mesh = ((SkinnedMeshRenderer)r).sharedMesh;
                if (mesh == null || !r.enabled && r.gameObject == tmpl) continue;
                var part = new GameObject("p"); part.layer = ThumbLayer;
                part.transform.parent = root.transform;
                // where it sits relative to the item
                var m = inv * r.transform.localToWorldMatrix;
                part.transform.localPosition = m.MultiplyPoint(Vector3.zero);
                part.transform.localRotation = Quaternion.LookRotation(m.GetColumn(2), m.GetColumn(1));
                part.transform.localScale = new Vector3(m.GetColumn(0).magnitude, m.GetColumn(1).magnitude, m.GetColumn(2).magnitude);
                part.AddComponent<MeshFilter>().sharedMesh = mesh;
                part.AddComponent<MeshRenderer>().sharedMaterials = r.sharedMaterials;
                var b = part.GetComponent<MeshRenderer>().bounds;
                if (!any) { bounds = b; any = true; } else bounds.Encapsulate(b);
            }
            Texture2D tex = null;
            if (any)
            {
                float size = Mathf.Max(0.05f, bounds.extents.magnitude);
                var dir = new Vector3(-0.6f, 0.5f, -1f).normalized;
                thumbCam.transform.position = bounds.center - dir * (size / Mathf.Tan(15f * Mathf.Deg2Rad)) * 1.05f;
                thumbCam.transform.LookAt(bounds.center);
                var prevRt = RenderTexture.active;
                thumbCam.targetTexture = thumbRt;
                thumbCam.Render();
                RenderTexture.active = thumbRt;
                tex = new Texture2D(ThumbSize, ThumbSize, TextureFormat.RGB24, false);
                tex.ReadPixels(new Rect(0, 0, ThumbSize, ThumbSize), 0, 0); tex.Apply();
                RenderTexture.active = prevRt;
            }
            DestroyImmediate(root);
            return tex;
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
