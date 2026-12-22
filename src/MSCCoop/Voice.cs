using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using HutongGames.PlayMaker;
using HutongGames.PlayMaker.Actions;
using UnityEngine;

namespace MSCCoop
{
    // What the player says (Swear, Drunk talk, Yes, the finger's "Fuck", the punch sound): the game plays these through
    // MasterAudio actions in the player's Speech / PlayerFunctions FSMs. Each such state is hooked; the same sound
    // group and variation then plays from the other players' copy of you.
    public class Voice : MonoBehaviour
    {
        static readonly string[] Groups = { "Swearing", "Drunk", "Yes", "Fuck" };
        Core core;
        float setupAt = -1f;

        void Start()
        {
            core = Core.I;
            core.net.On(Msg.Voice, OnVoice);
        }

        public void OnScene(bool inGame) { setupAt = inGame ? Time.realtimeSinceStartup + 8f : -1f; }

        void Update()
        {
            if (setupAt > 0f && Time.realtimeSinceStartup > setupAt) { setupAt = -1f; try { Setup(); } catch (Exception e) { Log.Error("Voice.Setup", e); } }
        }

        void Setup()
        {
            int hooked = 0;
            foreach (var fsm in Resources.FindObjectsOfTypeAll<PlayMakerFSM>())
            {
                if (fsm == null || fsm.gameObject.hideFlags != HideFlags.None || fsm.transform.root.name != "PLAYER") continue;
                if (fsm.FsmName != "Speech" && fsm.FsmName != "PlayerFunctions") continue;
                fsm.Fsm.InitData();
                foreach (var st in fsm.FsmStates)
                {
                    var plays = st.Actions.OfType<MasterAudioPlaySound>().ToList();
                    var play = plays.FirstOrDefault(p => p.soundGroupName != null && (Groups.Contains(p.soundGroupName.Value) || p.variationName != null && p.variationName.Value == "fisthit"));
                    if (play == null) continue;
                    var a = play;
                    FsmUtil.Insert(fsm, st.Name, () => Said(a), -1); // after the game has picked and played the line
                    hooked++;
                }
            }
            Log.Info("voice: " + hooked + " speech states hooked");
        }

        void Said(MasterAudioPlaySound a)
        {
            if (!core.net.InLobby) return;
            var w = core.net.Writer(Msg.Voice);
            w.Write(a.soundGroupName.Value ?? ""); w.Write(a.variationName != null ? a.variationName.Value ?? "" : "");
            core.net.SendAll(w, true);
        }

        void OnVoice(Member m, BinaryReader r)
        {
            string group = r.ReadString(), variation = r.ReadString();
            var at = core.players.HeadOf(m.Id.m_SteamID);
            if (at == null || !core.InGame) return;
            try { MasterAudio.PlaySound3DAtTransformAndForget(group, at, 1f, null, 0f, string.IsNullOrEmpty(variation) ? null : variation); }
            catch (Exception e) { Log.Error("voice " + group + "/" + variation, e); }
        }
    }
}
