using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using HutongGames.PlayMaker;
using UnityEngine;

namespace MSCCoop
{
    // New items (bought in the shop, unpacked from a grocery bag, moose meat, spray cans...) are made by the game's
    // creator FSMs under the "Spawner" object. Each creation is hooked: the other games run their own copy of the same
    // creator, then give the new object the same ID (the game's own item ID, e.g. "beercase3") and position, so item sync
    // treats it as the same item from then on. A creation whose ID already exists here (both games made it, e.g. both
    // ran the purchase) is not made twice.
    public class Spawns : MonoBehaviour
    {
        static readonly string[] CreatorRoots = { "CreateItems", "CreateSpraycans", "CreateMooseMeat", "CreateShoppingbag" };
        static readonly string[] SpawnStates = { "Spawn", "Create product", "Create product 2", "Create", "Add ID" };
        class Creator { public int id; public PlayMakerFSM fsm; public FsmGameObject newObj; public string replayState; public FsmGameObject template; public bool generic; }
        readonly Dictionary<int, Creator> creators = new Dictionary<int, Creator>();
        readonly Dictionary<PlayMakerFSM, Creator> byFsm = new Dictionary<PlayMakerFSM, Creator>();
        readonly HashSet<GameObject> handled = new HashSet<GameObject>();
        class Pending { public Creator c; public GameObject go; public float at; public bool replay; public string id; public Vector3 pos; public Quaternion rot; }
        readonly List<Pending> pending = new List<Pending>();
        Creator replaying; string replayId; Vector3 replayPos; Quaternion replayRot;
        Core core;
        float setupAt = -1f, nextGeneric = float.MaxValue;
        readonly HashSet<PlayMakerFSM> genericSeen = new HashSet<PlayMakerFSM>();
        // made by an interaction replay here: waits for the maker's Spawn message to get its id
        class Copy { public Creator c; public GameObject go; public float at; public bool sent, matched; }
        readonly List<Copy> copies = new List<Copy>();
        static readonly string[] CreateActions = { "CreateObject", "CreateObjectAtPosition", "SpawnObject" };
        static readonly HashSet<string> SkipFsmNames = new HashSet<string> { "Removal", "Assembly", "Assemble", "Randomize", "CreatePath" };

        void Start()
        {
            core = Core.I;
            core.net.On(Msg.Spawn, OnSpawn);
        }

        public void OnScene(bool inGame)
        {
            creators.Clear(); byFsm.Clear(); handled.Clear(); pending.Clear(); replaying = null; genericSeen.Clear(); copies.Clear();
            setupAt = inGame ? Time.realtimeSinceStartup + 7f : -1f;
            nextGeneric = inGame ? Time.realtimeSinceStartup + 9f : float.MaxValue;
        }

        void Setup()
        {
            var spawner = Resources.FindObjectsOfTypeAll<GameObject>().FirstOrDefault(g => g.name == "Spawner" && g.transform.parent == null && g.hideFlags == HideFlags.None);
            if (spawner == null) { Log.Info("spawns: no Spawner object"); return; }
            int hooked = 0;
            foreach (var rootName in CreatorRoots)
            {
                var t = spawner.transform.Find(rootName);
                if (t == null) continue;
                foreach (var fsm in t.GetComponents<PlayMakerFSM>())
                {
                    fsm.Fsm.InitData();
                    var newObj = fsm.FsmVariables.FindFsmGameObject("New");
                    var states = SpawnStates.Where(s => fsm.FsmStates.Any(x => x.Name == s)).ToList();
                    if (newObj == null || states.Count == 0) continue;
                    var c = new Creator { id = Ids.Of(fsm.transform, "creator:" + fsm.FsmName), fsm = fsm, newObj = newObj, replayState = fsm.FsmStates.Any(x => x.Name == "Spawn") ? "Spawn" : states[0] };
                    creators[c.id] = c; byFsm[fsm] = c;
                    FsmUtil.AddGlobalTransition(fsm, FsmUtil.AddEvent(fsm, "MSCCOOP_SPAWN"), c.replayState);
                    foreach (var s in states) { var cc = c; FsmUtil.Insert(fsm, s, () => Created(cc), -1); }
                    hooked++;
                }
            }
            Log.Info("spawns: " + hooked + " item creators hooked");
        }

        // Every other state in the world that makes an item (firewood from the wood carrier, the pub's orders, the fish
        // trap's catch, cooked sausages, tires out of wheelset boxes, booze, trophies, logs from the wall, rockets from the
        // fireworks bag...). The other games make an exact copy of the template with the same id and place; they don't run
        // the state itself, so nothing else in it (payment, sounds) happens twice.
        void SetupGeneric()
        {
            int hooked = 0;
            foreach (var fsm in Resources.FindObjectsOfTypeAll<PlayMakerFSM>())
            {
                if (fsm == null || fsm.gameObject.hideFlags != HideFlags.None || byFsm.ContainsKey(fsm) || !genericSeen.Add(fsm)) continue;
                if (SkipFsmNames.Contains(fsm.FsmName)) continue;
                var root = fsm.transform.root.name;
                if (root == "PLAYER" && fsm.FsmName != "Drink" || root == "RALLY" || root == "Spawner" && CreatorRoots.Any(n => fsm.transform.name == n)) continue;
                if (Ids.KeyOf(fsm.transform).Contains("COMPUTER/SYSTEM") || root == "PERAJARVI" && fsm.FsmName == "Data" && fsm.name == "Graveyard") continue;
                try
                {
                    fsm.Fsm.InitData();
                    foreach (var st in fsm.FsmStates)
                    {
                        var acts = st.Actions;
                        for (int i = 0; i < acts.Length; i++)
                        {
                            var a = acts[i];
                            if (a == null || !CreateActions.Contains(a.GetType().Name)) continue;
                            var tf = a.GetType().GetField("gameObject"); var sf = a.GetType().GetField("storeObject");
                            var tmpl = tf != null ? tf.GetValue(a) as FsmGameObject : null;
                            var store = sf != null ? sf.GetValue(a) as FsmGameObject : null;
                            if (tmpl == null || store == null || string.IsNullOrEmpty(store.Name)) continue;
                            if (tmpl.Value != null && tmpl.Value.GetComponent<Rigidbody>() == null) continue; // effects, stains: not items
                            var c = new Creator { id = Ids.Of(fsm.transform, "gcreator:" + fsm.FsmName + ":" + st.Name + ":" + i), fsm = fsm, newObj = store, template = tmpl, generic = true, replayState = st.Name };
                            if (creators.ContainsKey(c.id)) continue;
                            creators[c.id] = c;
                            var cc = c;
                            var list = st.Actions.ToList();
                            list.Insert(list.IndexOf(a) + 1, new FsmUtil.Hook { action = () => Created(cc) });
                            st.Actions = list.ToArray();
                            acts = st.Actions; i++;
                            hooked++;
                        }
                    }
                }
                catch (Exception e) { Log.Info("spawns: " + fsm.name + "/" + fsm.FsmName + ": " + e.Message); }
            }
            if (hooked > 0) Log.Info("spawns: " + hooked + " more item makers hooked (" + creators.Count + " in all)");
        }

        // the creator made (or is still finishing) an object: read it a moment later, when its ID is set
        void Created(Creator c)
        {
            var go = c.newObj.Value;
            if (go == null || handled.Contains(go)) return;
            handled.Add(go);
            if (c.generic)
            {
                // right after one of their clicks was replayed here: most likely a copy of what they made, so wait for
                // their message instead of announcing it (announced after all if nothing comes)
                bool fromReplay = Time.realtimeSinceStartup - core.interact.LastReplay < 1.5f;
                var cp = new Copy { c = c, go = go, at = Time.realtimeSinceStartup, sent = !fromReplay };
                copies.Add(cp);
                if (!fromReplay) pending.Add(new Pending { c = c, go = go, at = Time.realtimeSinceStartup + 0.5f });
                return;
            }
            // the creator gives the object its ID a little after making it: deal with it half a second later
            if (replaying == c) { replaying = null; Place(go, replayPos, replayRot); pending.Add(new Pending { c = c, go = go, at = Time.realtimeSinceStartup + 0.5f, replay = true, id = replayId, pos = replayPos, rot = replayRot }); return; }
            pending.Add(new Pending { c = c, go = go, at = Time.realtimeSinceStartup + 0.5f });
        }

        void Update()
        {
            if (setupAt > 0f && Time.realtimeSinceStartup > setupAt) { setupAt = -1f; try { Setup(); } catch (Exception e) { Log.Error("Spawns.Setup", e); } }
            if (Time.realtimeSinceStartup > nextGeneric) { nextGeneric = Time.realtimeSinceStartup + 20f; try { SetupGeneric(); } catch (Exception e) { Log.Error("Spawns.SetupGeneric", e); } }
            foreach (var cp in copies)
                if (!cp.sent && !cp.matched && cp.go != null && Time.realtimeSinceStartup - cp.at > 6f)
                { cp.sent = true; pending.Add(new Pending { c = cp.c, go = cp.go, at = 0f }); } // nobody claimed it: it's ours
            copies.RemoveAll(cp => cp.go == null || Time.realtimeSinceStartup - cp.at > 12f);
            if (pending.Count == 0) return;
            float now = Time.realtimeSinceStartup;
            var due = pending.Where(p => now >= p.at).ToList();
            foreach (var p in due)
            {
                pending.Remove(p);
                var go = p.go;
                if (go == null) continue;
                if (p.replay)
                {
                    if (!string.IsNullOrEmpty(p.id)) SetItemId(go, p.id);
                    Place(go, p.pos, p.rot);
                    core.items.Register(go);
                    Log.Info("spawned for the other player: " + go.name + " (" + p.id + ")");
                    continue;
                }
                string id = ItemId(go);
                int itemId = core.items.Register(go);
                if (p.c.generic && itemId != 0) Ids.Set(go, itemId); // its bolts and mounts named from it, as in the other games
                if (!core.net.InLobby) continue;
                var w = core.net.Writer(Msg.Spawn);
                w.Write(p.c.id); w.Write(id ?? ""); Players.W(w, go.transform.position);
                var q = go.transform.rotation; w.Write(q.x); w.Write(q.y); w.Write(q.z); w.Write(q.w);
                w.Write(itemId);
                core.net.SendAll(w, true);
                Log.Info("spawned " + go.name + (id != null ? " (" + id + ")" : " (no id)"));
            }
        }

        void OnSpawn(Member m, BinaryReader r)
        {
            int cid = r.ReadInt32(); string id = r.ReadString(); var pos = Players.R(r); var rot = new Quaternion(r.ReadSingle(), r.ReadSingle(), r.ReadSingle(), r.ReadSingle());
            int itemId = r.ReadInt32();
            if (!core.InGame) return;
            Creator c;
            if (!creators.TryGetValue(cid, out c) || c.fsm == null) { Log.Info(m.Name + " spawned something from an unknown creator " + cid); return; }
            if (c.generic) { MakeCopy(m, c, id, itemId, pos, rot); return; }
            // already made here (both games ran the same purchase): just put it where theirs is
            if (!string.IsNullOrEmpty(id) && pending.Any(p => p.replay && p.id == id)) return; // being made right now
            var existing = string.IsNullOrEmpty(id) ? null : FindById(id);
            if (existing != null) { Place(existing, pos, rot); return; }
            replaying = c; replayId = id; replayPos = pos; replayRot = rot;
            FsmUtil.Fire(c.fsm, "MSCCOOP_SPAWN");
            if (replaying == c) { replaying = null; Log.Info("spawn from " + m.Name + " did not create anything here (" + id + ")"); }
        }

        void MakeCopy(Member m, Creator c, string id, int itemId, Vector3 pos, Quaternion rot)
        {
            // the same thing was made here too (their click replayed here, or the same cooking/catch ran in both games):
            // one copy, one id. A replay copy always takes theirs; two real ones: the lower Steam ID's wins.
            var cp = copies.FirstOrDefault(x => x.c == c && x.go != null && !x.matched && (!x.sent || (x.go.transform.position - pos).magnitude < 4f));
            if (cp != null && cp.sent && m.Id.m_SteamID > core.net.Me.m_SteamID) { cp.matched = true; return; } // ours stays; they take ours
            GameObject go;
            if (cp != null) { cp.matched = true; go = cp.go; }
            else
            {
                var tmpl = c.template.Value;
                if (tmpl == null) { Log.Info("spawn from " + m.Name + ": no template here for " + c.fsm.name + "/" + c.replayState); return; }
                go = (GameObject)Instantiate(tmpl, pos, rot);
                if (!go.activeSelf) go.SetActive(true);
            }
            handled.Add(go);
            if (!string.IsNullOrEmpty(id)) SetItemId(go, id);
            Place(go, pos, rot);
            core.items.Register(go, itemId, m.Id.m_SteamID);
            Log.Info((cp != null ? "matched " : "made ") + go.name + " for " + m.Name + " (" + c.fsm.name + "/" + c.replayState + ")");
        }

        static void Place(GameObject go, Vector3 pos, Quaternion rot)
        {
            go.transform.position = pos; go.transform.rotation = rot;
            var rb = go.GetComponent<Rigidbody>();
            if (rb != null && !rb.isKinematic) { rb.velocity = Vector3.zero; rb.angularVelocity = Vector3.zero; }
        }

        static PlayMakerFSM UseFsm(GameObject go) { return go.GetComponents<PlayMakerFSM>().FirstOrDefault(f => f.FsmName == "Use"); }

        static string ItemId(GameObject go)
        {
            var use = UseFsm(go);
            var v = use != null ? use.FsmVariables.StringVariables.FirstOrDefault(x => x.Name == "ID") : null;
            return v != null && !string.IsNullOrEmpty(v.Value) ? v.Value : null;
        }

        static void SetItemId(GameObject go, string id)
        {
            var use = UseFsm(go);
            var v = use != null ? use.FsmVariables.StringVariables.FirstOrDefault(x => x.Name == "ID") : null;
            if (v != null) v.Value = id;
        }

        static GameObject FindById(string id)
        {
            foreach (var f in UnityEngine.Object.FindObjectsOfType<PlayMakerFSM>())
                if (f.FsmName == "Use")
                {
                    var v = f.FsmVariables.StringVariables.FirstOrDefault(x => x.Name == "ID");
                    if (v != null && v.Value == id) return f.gameObject;
                }
            return null;
        }
    }
}
