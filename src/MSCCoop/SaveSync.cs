using System;
using System.Collections.Generic;
using System.IO;
using Steamworks;
using UnityEngine;

namespace MSCCoop
{
    // Joining = playing in the host's world: the host sends its save files, the joining player's own save is
    // backed up, replaced for the session and put back afterwards (on leaving, on quitting, or at the next start
    // if the game crashed).
    public class SaveSync
    {
        static readonly string[] Files = { "defaultES2File.txt", "items.txt", "notepad.txt" };
        const int Chunk = 200 * 1024;
        readonly Core core;
        string Dir { get { return Application.persistentDataPath; } }
        string BackupDir { get { return Path.Combine(Dir, "MSCCoop_own_save"); } }
        string Marker { get { return Path.Combine(BackupDir, "IN_SESSION"); } }

        // host side: queued outgoing chunks, one per frame
        readonly Queue<KeyValuePair<CSteamID, byte[]>> outbox = new Queue<KeyValuePair<CSteamID, byte[]>>();
        // joiner side
        readonly Dictionary<string, byte[]> incoming = new Dictionary<string, byte[]>();
        int expectFiles = -1, gotFiles;
        float requestedAt = -1f;
        CSteamID requestedFrom;
        public string Progress = "";

        public SaveSync(Core core)
        {
            this.core = core;
            core.net.On(Msg.SaveRequest, (m, r) => { if (core.net.IsHost) core.StartCoroutine(SaveThenSend(m)); });
            core.net.On(Msg.SaveChunk, OnChunk);
        }

        public bool Waiting { get { return requestedAt >= 0f; } }

        // ---------------- joiner ----------------
        public void Request(CSteamID host)
        {
            incoming.Clear(); expectFiles = -1; gotFiles = 0;
            requestedAt = Time.realtimeSinceStartup; requestedFrom = host;
            Progress = "Asking the host for their save...";
            core.net.SendTo(host, core.net.Writer(Msg.SaveRequest), true);
            Log.Info("save requested from " + host.m_SteamID);
        }

        void OnChunk(Member m, BinaryReader r)
        {
            if (!Waiting || m.Id != requestedFrom) return;
            int fileCount = r.ReadInt32();
            string name = r.ReadString();
            int total = r.ReadInt32(), offset = r.ReadInt32(), len = r.ReadInt32();
            var data = r.ReadBytes(len);
            expectFiles = fileCount;
            if (Array.IndexOf(Files, name) < 0) return; // only the files we asked for
            byte[] file;
            if (!incoming.TryGetValue(name, out file) || file.Length != total) incoming[name] = file = new byte[total];
            Buffer.BlockCopy(data, 0, file, offset, len);
            Progress = "Receiving the host's save: " + name + " " + (100 * (offset + len) / Math.Max(1, total)) + "%";
            if (offset + len >= total) gotFiles++;
            if (expectFiles >= 0 && gotFiles >= expectFiles) Apply();
        }

        void Apply()
        {
            requestedAt = -1f;
            try
            {
                BackupOwn();
                foreach (var f in Files)
                {
                    var p = Path.Combine(Dir, f);
                    byte[] d;
                    if (incoming.TryGetValue(f, out d)) File.WriteAllBytes(p, d);
                    else if (File.Exists(p)) File.Delete(p); // host has none: don't mix in our own
                }
                Log.Info("host save written (" + incoming.Count + " files)");
                incoming.Clear();
                Progress = "";
                core.LoadGame("Loading the host's world...");
            }
            catch (Exception e) { Log.Error("SaveSync.Apply", e); Progress = "Could not write the host's save: " + e.Message; RestoreOwn(); }
        }

        void BackupOwn()
        {
            if (File.Exists(Marker)) return; // already backed up this session; never overwrite the real save with a copy of the host's
            Directory.CreateDirectory(BackupDir);
            foreach (var f in Files)
            {
                var src = Path.Combine(Dir, f); var dst = Path.Combine(BackupDir, f);
                if (File.Exists(src)) File.Copy(src, dst, true); else if (File.Exists(dst)) File.Delete(dst);
            }
            File.WriteAllText(Marker, DateTime.Now.ToString("u"));
            Log.Info("own save backed up");
        }

        public void RestoreOwn()
        {
            try
            {
                if (!File.Exists(Marker)) return;
                // keep the shared world (as our game last saved it) before putting our own save back
                var keep = Path.Combine(Dir, "MSCCoop_last_coop_world");
                Directory.CreateDirectory(keep);
                foreach (var f in Files) { var p = Path.Combine(Dir, f); if (File.Exists(p)) File.Copy(p, Path.Combine(keep, f), true); }
                File.WriteAllText(Path.Combine(keep, "saved_at.txt"), DateTime.Now.ToString("u"));
                foreach (var f in Files)
                {
                    var src = Path.Combine(BackupDir, f); var dst = Path.Combine(Dir, f);
                    if (File.Exists(src)) File.Copy(src, dst, true); else if (File.Exists(dst)) File.Delete(dst);
                }
                File.Delete(Marker);
                Log.Info("own save restored");
            }
            catch (Exception e) { Log.Error("SaveSync.RestoreOwn", e); }
        }

        // ---------------- host ----------------
        float nextAutosave = -1f;
        public void SaveNow(string why)
        {
            if (!core.InGame) return;
            try
            {
                PlayMakerFSM.BroadcastEvent("SAVEGAME");
                core.Chat("* game saved (" + why + ")");
                Log.Info("saved: " + why);
            }
            catch (Exception e) { Log.Error("SaveNow", e); }
        }

        // while hosting, the shared world is saved every 10 minutes
        public void Tick()
        {
            if (!core.InGame || !core.net.InLobby || !core.net.IsHost) { nextAutosave = -1f; return; }
            if (nextAutosave < 0f) nextAutosave = Time.realtimeSinceStartup + 600f;
            else if (Time.realtimeSinceStartup > nextAutosave) { nextAutosave = Time.realtimeSinceStartup + 600f; SaveNow("autosave"); }
        }

        // in the game: save first (the same SAVEGAME event the game uses), so the joiner gets the world as it is now.
        // The previous save is kept in MSCCoop_host_save_before_join in case anything goes wrong.
        System.Collections.IEnumerator SaveThenSend(Member to)
        {
            if (core.InGame)
            {
                try
                {
                    var bak = Path.Combine(Dir, "MSCCoop_host_save_before_join");
                    Directory.CreateDirectory(bak);
                    foreach (var f in Files) { var p = Path.Combine(Dir, f); if (File.Exists(p)) File.Copy(p, Path.Combine(bak, f), true); }
                    PlayMakerFSM.BroadcastEvent("SAVEGAME");
                    Log.Info("saved the game before sending it to " + to.Name);
                    core.Chat("* saving the game for " + to.Name + "...");
                }
                catch (Exception e) { Log.Error("save before join", e); }
                yield return new WaitForSeconds(3f);
            }
            Send(to);
        }

        void Send(Member to)
        {
            var present = new List<string>();
            foreach (var f in Files) if (File.Exists(Path.Combine(Dir, f))) present.Add(f);
            foreach (var f in present)
            {
                var data = File.ReadAllBytes(Path.Combine(Dir, f));
                for (int off = 0; off < data.Length || off == 0; off += Chunk)
                {
                    int len = Math.Min(Chunk, data.Length - off);
                    var w = core.net.Writer(Msg.SaveChunk);
                    w.Write(present.Count); w.Write(f); w.Write(data.Length); w.Write(off); w.Write(len); w.Write(data, off, len);
                    outbox.Enqueue(new KeyValuePair<CSteamID, byte[]>(to.Id, ((MemoryStream)w.BaseStream).ToArray()));
                    if (data.Length == 0) break;
                }
            }
            Log.Info("sending save to " + to.Name + ": " + string.Join(", ", present.ToArray()));
            core.Chat("* sending your save to " + to.Name);
        }

        public void Update()
        {
            Tick();
            if (outbox.Count > 0)
            {
                var c = outbox.Dequeue();
                SteamNetworking.SendP2PPacket(c.Key, c.Value, (uint)c.Value.Length, EP2PSend.k_EP2PSendReliable, 0);
            }
            if (Waiting && Time.realtimeSinceStartup - requestedAt > 30f && gotFiles == 0)
            {
                requestedAt = Time.realtimeSinceStartup;
                Progress = "No answer from the host yet, asking again...";
                core.net.SendTo(requestedFrom, core.net.Writer(Msg.SaveRequest), true);
            }
        }

        public void Cancel() { requestedAt = -1f; incoming.Clear(); Progress = ""; }
    }
}
