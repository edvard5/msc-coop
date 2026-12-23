using System;
using System.Collections.Generic;
using System.IO;
using Steamworks;
using UnityEngine;

namespace MSCCoop
{
    // Proximity voice chat over Steam voice: your microphone (Steam's voice detection decides when you talk) is
    // played from your character's head as a 3D sound, so it gets quieter with distance.
    // F9 window: on/off, push-to-talk (hold V) or open mic.
    public class VoiceChat : MonoBehaviour
    {
        public static bool Enabled = true, PushToTalk = false;
        public const KeyCode TalkKey = KeyCode.V;
        const int Rate = 24000;
        Core core;
        bool recording;
        readonly byte[] compressed = new byte[8 * 1024];
        readonly byte[] pcm = new byte[64 * 1024];
        readonly Dictionary<ulong, Speaker> speakers = new Dictionary<ulong, Speaker>();
        public bool Talking { get; private set; }

        void Start()
        {
            core = Core.I;
            core.net.On(Msg.VoiceData, OnData);
            try
            {
                var f = Path.Combine(Application.persistentDataPath, "MSCCoop_voice.txt");
                if (File.Exists(f)) { var p = File.ReadAllText(f).Split('|'); Enabled = p[0] == "1"; PushToTalk = p.Length > 1 && p[1] == "1"; }
            }
            catch { }
        }

        public static void Save()
        {
            try { File.WriteAllText(Path.Combine(Application.persistentDataPath, "MSCCoop_voice.txt"), (Enabled ? "1" : "0") + "|" + (PushToTalk ? "1" : "0")); } catch { }
        }

        void Update()
        {
            if (core == null || !core.net.SteamReady) return;
            bool want = Enabled && core.net.InLobby && core.InGame && (!PushToTalk || Input.GetKey(TalkKey));
            try
            {
                if (want != recording)
                {
                    recording = want;
                    if (want) SteamUser.StartVoiceRecording(); else SteamUser.StopVoiceRecording();
                    SteamFriends.SetInGameVoiceSpeaking(core.net.Me, want);
                }
                Talking = false;
                if (!recording) return;
                uint avail, unused;
                if (SteamUser.GetAvailableVoice(out avail, out unused, 0) != EVoiceResult.k_EVoiceResultOK || avail == 0) return;
                uint written, written2;
                if (SteamUser.GetVoice(true, compressed, (uint)compressed.Length, out written, false, null, 0, out written2, 0) != EVoiceResult.k_EVoiceResultOK || written == 0) return;
                Talking = true;
                var w = core.net.Writer(Msg.VoiceData);
                w.Write((ushort)written); w.Write(compressed, 0, (int)written);
                core.net.SendAll(w, false);
            }
            catch (Exception e) { Log.Error("VoiceChat", e); enabled = false; }
        }

        void OnData(Member m, BinaryReader r)
        {
            int n = r.ReadUInt16();
            var data = r.ReadBytes(n);
            if (!Enabled || !core.InGame) return;
            uint written;
            if (SteamUser.DecompressVoice(data, (uint)n, pcm, (uint)pcm.Length, out written, Rate) != EVoiceResult.k_EVoiceResultOK || written == 0) return;
            var head = core.players.HeadOf(m.Id.m_SteamID);
            if (head == null) return;
            Speaker sp;
            if (!speakers.TryGetValue(m.Id.m_SteamID, out sp) || sp == null || sp.transform.parent != head)
            {
                if (sp != null) Destroy(sp.gameObject);
                var go = new GameObject("MSCCoop_Voice_" + m.Name);
                go.transform.parent = head; go.transform.localPosition = Vector3.zero;
                sp = go.AddComponent<Speaker>();
                speakers[m.Id.m_SteamID] = sp;
            }
            sp.Push(pcm, (int)written);
        }

        // someone's voice arrived in the last moment: shown as a green dot in F9 and a green name tag
        public bool IsTalking(ulong id) { Speaker sp; return speakers.TryGetValue(id, out sp) && sp != null && Time.realtimeSinceStartup - sp.LastPush < 0.35f; }

        void OnDisable() { if (recording) { try { SteamUser.StopVoiceRecording(); } catch { } recording = false; } }
    }

    // plays a stream of 16-bit mono PCM from a ring buffer through a 3D AudioSource
    public class Speaker : MonoBehaviour
    {
        const int Rate = 24000;
        readonly float[] ring = new float[Rate * 2];
        int write, read, count;
        readonly object gate = new object();
        AudioSource src;

        void Awake()
        {
            src = gameObject.AddComponent<AudioSource>();
            src.clip = AudioClip.Create("voice", Rate, 1, Rate, true, OnRead);
            src.loop = true; src.spatialBlend = 1f; src.minDistance = 2f; src.maxDistance = 40f; src.rolloffMode = AudioRolloffMode.Linear; src.volume = 1f;
            src.Play();
        }

        public float LastPush;

        public void Push(byte[] pcm16, int bytes)
        {
            LastPush = Time.realtimeSinceStartup;
            lock (gate)
            {
                for (int i = 0; i + 1 < bytes; i += 2)
                {
                    if (count >= ring.Length) { read = (read + 1) % ring.Length; count--; } // drop oldest if far behind
                    ring[write] = (short)(pcm16[i] | (pcm16[i + 1] << 8)) / 32768f;
                    write = (write + 1) % ring.Length; count++;
                }
            }
        }

        void OnRead(float[] data)
        {
            lock (gate)
            {
                for (int i = 0; i < data.Length; i++)
                {
                    if (count > 0) { data[i] = ring[read]; read = (read + 1) % ring.Length; count--; }
                    else data[i] = 0f;
                }
            }
        }
    }
}
