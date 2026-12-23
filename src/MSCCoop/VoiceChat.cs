using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using Steamworks;
using UnityEngine;

namespace MSCCoop
{
    public enum MicMode { Hold, Toggle, Activation, Always, Off }

    // Voice settings, saved in MSCCoop_voice.txt (key=value)
    public static class VoiceSettings
    {
        public static MicMode Mode = MicMode.Activation;
        public static KeyCode Key = KeyCode.V;
        public static float Activation = 0.35f;     // 0..1 on the meter (about -39 dB)
        public static bool NoiseSuppression = true;
        public static int Bitrate = 128;            // kbit/s
        public static float MicVolume = 1f, OthersVolume = 1f;
        public static bool Proximity = true;        // quieter with distance
        public static string Device = "";
        public static bool Loopback;                // hear yourself (testing), not saved

        static string FilePath { get { return Path.Combine(Application.persistentDataPath, "MSCCoop_voice.txt"); } }

        public static void Load()
        {
            try
            {
                if (!File.Exists(FilePath)) return;
                foreach (var line in File.ReadAllLines(FilePath))
                {
                    int i = line.IndexOf('='); if (i < 0) continue;
                    string k = line.Substring(0, i).Trim(), v = line.Substring(i + 1).Trim();
                    float f; int n;
                    switch (k)
                    {
                        case "mode": try { Mode = (MicMode)Enum.Parse(typeof(MicMode), v); } catch { } break;
                        case "key": try { Key = (KeyCode)Enum.Parse(typeof(KeyCode), v); } catch { } break;
                        case "activation": if (float.TryParse(v, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out f)) Activation = f; break;
                        case "noise_suppression": NoiseSuppression = v == "1"; break;
                        case "bitrate": if (int.TryParse(v, out n)) Bitrate = Mathf.Clamp(n, 16, 128); break;
                        case "mic_volume": if (float.TryParse(v, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out f)) MicVolume = f; break;
                        case "others_volume": if (float.TryParse(v, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out f)) OthersVolume = f; break;
                        case "proximity": Proximity = v == "1"; break;
                        case "device": Device = v; break;
                    }
                }
            }
            catch { }
        }

        public static void Save()
        {
            var c = System.Globalization.CultureInfo.InvariantCulture;
            try
            {
                File.WriteAllText(FilePath, "mode=" + Mode + "\nkey=" + Key + "\nactivation=" + Activation.ToString(c) + "\nnoise_suppression=" + (NoiseSuppression ? 1 : 0) +
                    "\nbitrate=" + Bitrate + "\nmic_volume=" + MicVolume.ToString(c) + "\nothers_volume=" + OthersVolume.ToString(c) + "\nproximity=" + (Proximity ? 1 : 0) + "\ndevice=" + Device + "\n");
            }
            catch { }
        }
    }

    // Opus + RNNoise (native/msccoop_voice.dll in mysummercar_Data\Plugins)
    static class Native
    {
        const string Dll = "msccoop_voice";
        [DllImport(Dll)] public static extern IntPtr mv_enc_create(int bitrate);
        [DllImport(Dll)] public static extern void mv_enc_bitrate(IntPtr e, int bitrate);
        [DllImport(Dll)] public static extern int mv_encode(IntPtr e, float[] pcm, int frame, byte[] output, int max);
        [DllImport(Dll)] public static extern void mv_enc_free(IntPtr e);
        [DllImport(Dll)] public static extern IntPtr mv_dec_create();
        [DllImport(Dll)] public static extern int mv_decode(IntPtr d, byte[] data, int len, float[] pcm, int frame);
        [DllImport(Dll)] public static extern void mv_dec_free(IntPtr d);
        [DllImport(Dll)] public static extern IntPtr mv_dn_create();
        [DllImport(Dll)] public static extern float mv_denoise(IntPtr st, float[] frame480);
        [DllImport(Dll)] public static extern void mv_dn_free(IntPtr st);
    }

    // Proximity voice chat: microphone (Unity) -> gain -> RNNoise -> voice activation / key -> Opus (20 ms frames, up
    // to 128 kbit/s) -> Steam P2P -> Opus decoder with loss concealment -> 3D sound at the speaker's head.
    public class VoiceChat : MonoBehaviour
    {
        public static bool Enabled { get { return VoiceSettings.Mode != MicMode.Off; } }
        const int Rate = 48000, Frame = 960; // 20 ms
        Core core;
        bool available = true, toggled;
        AudioClip mic; string micDevice; int readPos;
        readonly List<float> pending = new List<float>();
        readonly float[] frame = new float[Frame], half = new float[480], tmp = new float[Rate];
        readonly byte[] packet = new byte[1500];
        IntPtr enc = IntPtr.Zero, dn = IntPtr.Zero; int encBitrate;
        ushort seq; float hangover;
        readonly Dictionary<ulong, Speaker> speakers = new Dictionary<ulong, Speaker>();
        public bool Talking { get; private set; }
        public float MicLevel { get; private set; }  // 0..1, shown in Settings
        public string Problem { get; private set; }

        void Start()
        {
            core = Core.I;
            VoiceSettings.Load();
            core.net.On(Msg.VoiceData, OnData);
        }

        bool Wanted { get { return available && Enabled && (core.InGame || VoiceSettings.Loopback) && (core.net.InLobby || VoiceSettings.Loopback); } }

        void Update()
        {
            if (core == null) return;
            try
            {
                if (Wanted) Capture(); else StopMic();
                if (VoiceSettings.Mode == MicMode.Toggle && Input.GetKeyDown(VoiceSettings.Key)) toggled = !toggled;
            }
            catch (DllNotFoundException) { available = false; Problem = "voice codec (msccoop_voice.dll) missing: reinstall with the launcher"; Log.Info(Problem); StopMic(); }
            catch (Exception e) { Log.Error("VoiceChat", e); available = false; Problem = e.Message; StopMic(); }
        }

        void StartMic()
        {
            var devs = Microphone.devices;
            if (devs.Length == 0) { Problem = "no microphone found"; MicLevel = 0f; return; }
            micDevice = Array.IndexOf(devs, VoiceSettings.Device) >= 0 ? VoiceSettings.Device : devs[0];
            mic = Microphone.Start(micDevice, true, 1, Rate);
            readPos = 0; pending.Clear(); Problem = null;
            if (enc == IntPtr.Zero) { enc = Native.mv_enc_create(VoiceSettings.Bitrate * 1000); encBitrate = VoiceSettings.Bitrate; }
            if (dn == IntPtr.Zero) dn = Native.mv_dn_create();
            Log.Info("microphone on: " + micDevice + ", " + VoiceSettings.Bitrate + " kbit/s, mode " + VoiceSettings.Mode);
        }

        public void StopMic()
        {
            if (mic != null) { Microphone.End(micDevice); mic = null; Log.Info("microphone off"); }
            Talking = false; MicLevel = 0f;
        }

        public void Restart() { StopMic(); }

        void Capture()
        {
            if (mic == null || (micDevice != VoiceSettings.Device && VoiceSettings.Device != "" && Array.IndexOf(Microphone.devices, VoiceSettings.Device) >= 0)) { StopMic(); StartMic(); if (mic == null) return; }
            if (encBitrate != VoiceSettings.Bitrate) { Native.mv_enc_bitrate(enc, VoiceSettings.Bitrate * 1000); encBitrate = VoiceSettings.Bitrate; }
            int pos = Microphone.GetPosition(micDevice);
            if (pos < 0 || pos == readPos) return;
            int count = pos > readPos ? pos - readPos : mic.samples - readPos + pos;
            if (count > tmp.Length) count = tmp.Length;
            // read the new samples (the clip is a ring)
            var a = new float[Math.Min(count, mic.samples - readPos)];
            mic.GetData(a, readPos); pending.AddRange(a);
            if (a.Length < count) { var b = new float[count - a.Length]; mic.GetData(b, 0); pending.AddRange(b); }
            readPos = pos;
            while (pending.Count >= Frame)
            {
                pending.CopyTo(0, frame, 0, Frame); pending.RemoveRange(0, Frame);
                Process();
            }
        }

        void Process()
        {
            float gain = VoiceSettings.MicVolume;
            for (int i = 0; i < Frame; i++) frame[i] *= gain;
            if (VoiceSettings.NoiseSuppression && dn != IntPtr.Zero)
                for (int h = 0; h < 2; h++)
                {
                    for (int i = 0; i < 480; i++) half[i] = frame[h * 480 + i] * 32768f;
                    Native.mv_denoise(dn, half);
                    for (int i = 0; i < 480; i++) frame[h * 480 + i] = half[i] / 32768f;
                }
            float sum = 0f; for (int i = 0; i < Frame; i++) sum += frame[i] * frame[i];
            float rms = Mathf.Sqrt(sum / Frame);
            float level = Mathf.Clamp01((20f * Mathf.Log10(rms + 1e-6f) + 60f) / 60f); // -60 dB .. 0 dB
            MicLevel = Mathf.Max(level, MicLevel * 0.85f);

            bool send;
            switch (VoiceSettings.Mode)
            {
                case MicMode.Hold: send = Input.GetKey(VoiceSettings.Key); break;
                case MicMode.Toggle: send = toggled; break;
                case MicMode.Always: send = true; break;
                case MicMode.Activation:
                    if (level >= VoiceSettings.Activation) hangover = 0.35f; else hangover -= 0.02f;
                    send = hangover > 0f; break;
                default: send = false; break;
            }
            Talking = send;
            if (!send) return;
            for (int i = 0; i < Frame; i++) frame[i] = Mathf.Clamp(frame[i], -1f, 1f);
            int n = Native.mv_encode(enc, frame, Frame, packet, packet.Length);
            if (n <= 0) return;
            seq++;
            if (VoiceSettings.Loopback) PlayFrom(core.net.Me.m_SteamID, seq, packet, n, core.PlayerCamera != null ? core.PlayerCamera : core.transform);
            if (!core.net.InLobby) return;
            var w = core.net.Writer(Msg.VoiceData);
            w.Write(seq); w.Write((ushort)n); w.Write(packet, 0, n);
            core.net.SendAll(w, false);
        }

        void OnData(Member m, BinaryReader r)
        {
            ushort s = r.ReadUInt16(); int n = r.ReadUInt16(); var data = r.ReadBytes(n);
            if (!available || !core.InGame) return;
            var head = core.players.HeadOf(m.Id.m_SteamID);
            if (head == null) return;
            try { PlayFrom(m.Id.m_SteamID, s, data, n, head); }
            catch (DllNotFoundException) { available = false; Problem = "voice codec (msccoop_voice.dll) missing"; }
        }

        void PlayFrom(ulong id, ushort s, byte[] data, int n, Transform at)
        {
            Speaker sp;
            if (!speakers.TryGetValue(id, out sp) || sp == null || sp.transform.parent != at)
            {
                if (sp != null) Destroy(sp.gameObject);
                var go = new GameObject("MSCCoop_Voice_" + id);
                go.transform.parent = at; go.transform.localPosition = Vector3.zero;
                sp = go.AddComponent<Speaker>();
                speakers[id] = sp;
            }
            sp.Receive(s, data, n);
        }

        // someone's voice arrived in the last moment: green dot in F9, green name tag
        public bool IsTalking(ulong id) { Speaker sp; return speakers.TryGetValue(id, out sp) && sp != null && Time.realtimeSinceStartup - sp.LastPush < 0.35f; }

        void OnDestroy()
        {
            StopMic();
            if (enc != IntPtr.Zero) Native.mv_enc_free(enc);
            if (dn != IntPtr.Zero) Native.mv_dn_free(dn);
        }

        public static void Save() { VoiceSettings.Save(); }
    }

    // one player's voice: Opus decoder (+ concealment of lost frames), a ring buffer and a 3D AudioSource at their head
    public class Speaker : MonoBehaviour
    {
        const int Rate = 48000, Frame = 960;
        readonly float[] ring = new float[Rate];
        int write, read, count;
        readonly object gate = new object();
        readonly float[] pcm = new float[Frame * 3];
        IntPtr dec = IntPtr.Zero;
        int lastSeq = -1;
        AudioSource src;
        public float LastPush;

        void Awake()
        {
            dec = Native.mv_dec_create();
            src = gameObject.AddComponent<AudioSource>();
            src.clip = AudioClip.Create("voice", Rate, 1, Rate, true, OnRead);
            src.loop = true; src.minDistance = 2f; src.maxDistance = 45f; src.rolloffMode = AudioRolloffMode.Linear;
            src.Play();
        }

        public void Receive(ushort s, byte[] data, int n)
        {
            src.spatialBlend = VoiceSettings.Proximity ? 1f : 0f;
            src.volume = Mathf.Clamp(VoiceSettings.OthersVolume, 0f, 2f);
            LastPush = Time.realtimeSinceStartup;
            if (lastSeq >= 0)
            {
                int gap = (ushort)(s - lastSeq) - 1;
                if (gap < 0 || gap > 1000) return; // old or duplicate
                for (int i = 0; i < Math.Min(gap, 3); i++) { int k = Native.mv_decode(dec, null, 0, pcm, Frame); Push(k); } // conceal lost frames
            }
            lastSeq = s;
            int got = Native.mv_decode(dec, data, n, pcm, Frame * 3);
            Push(got);
        }

        void Push(int samples)
        {
            if (samples <= 0) return;
            float vol = Mathf.Max(1f, VoiceSettings.OthersVolume); // above 100 %: amplify the samples, the source tops out at 1
            lock (gate)
                for (int i = 0; i < samples; i++)
                {
                    if (count >= ring.Length) { read = (read + 1) % ring.Length; count--; }
                    ring[write] = Mathf.Clamp(pcm[i] * vol, -1f, 1f);
                    write = (write + 1) % ring.Length; count++;
                }
        }

        void OnRead(float[] data)
        {
            lock (gate)
                for (int i = 0; i < data.Length; i++)
                {
                    if (count > 0) { data[i] = ring[read]; read = (read + 1) % ring.Length; count--; }
                    else data[i] = 0f;
                }
        }

        void OnDestroy() { if (dec != IntPtr.Zero) Native.mv_dec_free(dec); }
    }
}
