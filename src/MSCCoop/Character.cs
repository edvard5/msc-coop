using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEngine;

namespace MSCCoop
{
    // What a player looks like: which of the game's pedestrians the body comes from, and the shirt, pants and face
    // textures (all taken from the game itself). Empty = that pedestrian's own.
    public class Appearance
    {
        public string Body = "", Shirt = "", Pants = "", Face = "";
        public string Serialize() { return Body + "|" + Shirt + "|" + Pants + "|" + Face; }
        public static Appearance Parse(string s)
        {
            var p = (s ?? "").Split('|');
            return new Appearance { Body = p.Length > 0 ? p[0] : "", Shirt = p.Length > 1 ? p[1] : "", Pants = p.Length > 2 ? p[2] : "", Face = p.Length > 3 ? p[3] : "" };
        }
        public bool SameBody(Appearance o) { return o != null && o.Body == Body; }
    }

    public static class Character
    {
        static string FilePath { get { return Path.Combine(Application.persistentDataPath, "MSCCoop_character.txt"); } }
        static Appearance local;
        public static Appearance Local
        {
            get { if (local == null) { try { local = Appearance.Parse(File.Exists(FilePath) ? File.ReadAllText(FilePath).Trim() : ""); } catch { local = new Appearance(); } } return local; }
        }
        public static event Action Changed;

        public static void Save()
        {
            try { File.WriteAllText(FilePath, Local.Serialize()); } catch { }
            if (Changed != null) Changed();
        }

        // ---------------- catalog (GAME scene) ----------------
        static List<Transform> bodies;
        static Dictionary<string, Texture2D> textures;
        public static List<string> Shirts = new List<string>(), Pants = new List<string>(), Faces = new List<string>();

        public static void ResetCatalog() { bodies = null; textures = null; clips = null; seatPose = null; seatSearched = false; }

        // the game's animation clips by name (NPC gestures etc.)
        static Dictionary<string, AnimationClip> clips;
        public static AnimationClip Clip(string name)
        {
            if (clips == null)
            {
                clips = new Dictionary<string, AnimationClip>();
                foreach (var c in Resources.FindObjectsOfTypeAll<AnimationClip>()) if (c != null && !clips.ContainsKey(c.name)) clips[c.name] = c;
            }
            AnimationClip r; return clips.TryGetValue(name, out r) ? r : null;
        }

        // the sitting pose of an NPC driver: bone name -> local rotation
        static Dictionary<string, Quaternion> seatPose; static bool seatSearched;
        public static Dictionary<string, Quaternion> SeatPose
        {
            get
            {
                if (seatSearched) return seatPose;
                seatSearched = true;
                foreach (var t in Resources.FindObjectsOfTypeAll<Transform>())
                {
                    if (t == null || t.name != "Driver" || t.gameObject.hideFlags != HideFlags.None) continue;
                    var sk = t.Find("skeleton");
                    if (sk == null || sk.Find("pelvis") == null || t.Find("bodymesh") == null) continue;
                    seatPose = new Dictionary<string, Quaternion>();
                    foreach (var b in sk.GetComponentsInChildren<Transform>(true)) if (!seatPose.ContainsKey(b.name)) seatPose[b.name] = b.localRotation;
                    Log.Info("seated pose from " + t.parent.name + "/" + t.name + " (" + seatPose.Count + " bones)");
                    break;
                }
                if (seatPose == null) Log.Info("no NPC driver found for the seated pose");
                return seatPose;
            }
        }

        public static List<Transform> Bodies
        {
            get
            {
                if (bodies != null && bodies.All(b => b != null)) return bodies;
                // every distinct human body in the game: the walking pedestrians first (they have walk animations),
                // then everyone else with a different body mesh (women, cops, the fighter, the band...)
                bodies = new List<Transform>();
                var meshes = new HashSet<Mesh>();
                var humans = GameObject.Find("HUMANS");
                var walkers = humans != null ? humans.transform.Find("Randomizer/Walkers") : null;
                if (walkers != null)
                    for (int i = 0; i < walkers.childCount; i++) { var c = walkers.GetChild(i).Find("Pivot/Char"); if (c != null && c.Find("bodymesh") != null) { bodies.Add(c); var smr = c.Find("bodymesh").GetComponent<SkinnedMeshRenderer>(); if (smr != null) meshes.Add(smr.sharedMesh); } }
                var names = new HashSet<string>(bodies.Select(BodyName));
                foreach (var smr in Resources.FindObjectsOfTypeAll<SkinnedMeshRenderer>())
                {
                    if (smr == null || smr.gameObject.hideFlags != HideFlags.None || !smr.name.StartsWith("bodymesh") || smr.sharedMesh == null) continue;
                    var c = smr.transform.parent;
                    if (c == null || c.Find("skeleton") == null || c.name.Contains("RagDoll") || c.transform.root.name == "PLAYER") continue;
                    // not a character: the cabin's brick ghost ("Turn") and anything else drawn with the ghost material
                    if (BodyName(c) == "Turn" || smr.sharedMaterials.Any(m => m != null && m.name.Contains("ghost"))) continue;
                    if (!meshes.Add(smr.sharedMesh)) continue;
                    if (!names.Add(BodyName(c))) continue;
                    bodies.Add(c);
                }
                return bodies;
            }
        }

        // a readable name: the first ancestor that is not a generic container
        public static string BodyName(Transform src)
        {
            for (var x = src; x != null; x = x.parent)
                if (x.name != "Char" && x.name != "Pivot" && x.name != "LOD" && x.name != "Work" && !x.name.StartsWith("LOD")) return x.name;
            return src.name;
        }

        static void LoadTextures()
        {
            if (textures != null) return;
            textures = new Dictionary<string, Texture2D>();
            foreach (var t in Resources.FindObjectsOfTypeAll<Texture2D>())
                if (t != null && !textures.ContainsKey(t.name)) textures[t.name] = t;
            Func<string[], List<string>> pick = pre => textures.Keys.Where(n => pre.Any(p => n.StartsWith(p))).OrderBy(n => n).ToList();
            Shirts = pick(new[] { "char_shirt", "cop_shirt", "rally_shirt" });
            Pants = pick(new[] { "char_pants", "cop_pants", "rally_pants" });
            Faces = pick(new[] { "char_face" });
            Log.Info("character textures: " + Shirts.Count + " shirts, " + Pants.Count + " pants, " + Faces.Count + " faces");
        }

        public static Texture2D Tex(string name)
        {
            LoadTextures();
            Texture2D t; return !string.IsNullOrEmpty(name) && textures.TryGetValue(name, out t) ? t : null;
        }

        public static List<string> List(string slot)
        {
            LoadTextures();
            return slot == "Shirt" ? Shirts : slot == "Pants" ? Pants : Faces;
        }

        // put the chosen textures on a copied body (materials are per-copy, so the pedestrians keep theirs)
        public static void Dress(GameObject body, Appearance a)
        {
            foreach (var smr in body.GetComponentsInChildren<SkinnedMeshRenderer>(true))
            {
                var mats = smr.materials;
                for (int i = 0; i < mats.Length; i++)
                {
                    var cur = mats[i].mainTexture != null ? mats[i].mainTexture.name : "";
                    string want = cur.Contains("shirt") || i == 0 ? a.Shirt : cur.Contains("face") || i == 2 ? a.Face : a.Pants;
                    var t = Tex(want);
                    if (t != null) mats[i].mainTexture = t;
                }
                smr.materials = mats;
            }
        }

        // step through the options of one slot
        public static void Step(string slot, int dir)
        {
            var a = Local;
            if (slot == "Body")
            {
                var names = Bodies.Select(BodyName).ToList();
                if (names.Count == 0) return;
                int i = names.IndexOf(a.Body);
                a.Body = names[((i < 0 ? 0 : i + dir) % names.Count + names.Count) % names.Count];
            }
            else
            {
                var list = List(slot);
                if (list.Count == 0) return;
                string cur = slot == "Shirt" ? a.Shirt : slot == "Pants" ? a.Pants : a.Face;
                int i = list.IndexOf(cur);
                string next = list[((i < 0 ? 0 : i + dir) % list.Count + list.Count) % list.Count];
                if (slot == "Shirt") a.Shirt = next; else if (slot == "Pants") a.Pants = next; else a.Face = next;
            }
            Save();
        }

        public static void Randomize()
        {
            var a = Local; var rnd = new System.Random();
            var names = Bodies.Select(BodyName).ToList();
            if (names.Count > 0) a.Body = names[rnd.Next(names.Count)];
            var sh = List("Shirt"); var pa = List("Pants"); var fa = List("Face");
            if (sh.Count > 0) a.Shirt = sh[rnd.Next(sh.Count)];
            if (pa.Count > 0) a.Pants = pa[rnd.Next(pa.Count)];
            if (fa.Count > 0) a.Face = fa[rnd.Next(fa.Count)];
            Save();
        }

        public static string Show(string v) { return string.IsNullOrEmpty(v) ? "(default)" : v.Replace("char_", "").Replace("_", " "); }
    }
}
