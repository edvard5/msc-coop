using System;
using System.IO;
using HutongGames.PlayMaker;
using UnityEngine;

namespace MSCCoop
{
    // Time of day and weather come from the host.
    public class World : MonoBehaviour
    {
        Core core;
        PlayMakerFSM sun, weather;
        FsmInt day, hour, cloudId, weatherType; FsmFloat minutes, offset, posX, posZ, rotation, wx, wz;
        FsmEvent setCloud;
        float nextSend, nextFind;
        int lastCloud = int.MinValue, lastType = int.MinValue;
        int lastClock = -1; bool syncing;

        FsmFloat money; float lastMoney = float.NaN;

        void Start()
        {
            core = Core.I;
            core.net.On(Msg.WorldState, OnState);
            // a joining player slept: the host adopts their clock, everyone follows
            core.net.On(Msg.TimeSkip, (m, r) =>
            {
                int d = r.ReadInt32(), h = r.ReadInt32(); float min = r.ReadSingle();
                if (!core.net.IsHost || !Find()) return;
                if (day != null) day.Value = d;
                hour.Value = h; minutes.Value = min; syncing = true;
                sun.SendEvent("WAKEUP");
                Log.Info(m.Name + " slept: time now day " + d + " " + h + ":" + ((int)min).ToString("00"));
                nextSend = 0f;
            });
            // money is shared: every change goes out as the new amount (buying the same thing twice in sync stays consistent)
            core.net.On(Msg.Money, (m, r) =>
            {
                float v = r.ReadSingle();
                if (!core.InGame || money == null) return;
                money.Value = v; lastMoney = v;
            });
        }

        void LateUpdate()
        {
            if (core == null || !core.InGame) return;
            if (money == null) { money = FsmVariables.GlobalVariables.FindFsmFloat("PlayerMoney"); if (money == null) return; lastMoney = money.Value; }
            if (money.Value != lastMoney)
            {
                lastMoney = money.Value;
                if (core.net.InLobby) { var w = core.net.Writer(Msg.Money); w.Write(lastMoney); core.net.SendAll(w, true); }
            }
        }

        public void OnScene(bool inGame) { money = null; lastMoney = float.NaN; sun = weather = null; nextFind = 0f; lastCloud = lastType = int.MinValue; }

        bool Find()
        {
            if (sun != null && weather != null) return true;
            if (Time.realtimeSinceStartup < nextFind) return false;
            nextFind = Time.realtimeSinceStartup + 3f;
            var s = GameObject.Find("MAP/SUN/Pivot/SUN");
            var c = GameObject.Find("MAP/CloudSystem/Clouds");
            if (s == null || c == null) return false;
            sun = Fsm(s, "Color"); weather = Fsm(c, "Weather");
            if (sun == null || weather == null) return false;
            day = FsmVariables.GlobalVariables.FindFsmInt("GlobalDay");
            hour = sun.FsmVariables.FindFsmInt("Time"); minutes = sun.FsmVariables.FindFsmFloat("Minutes");
            var v = weather.FsmVariables;
            offset = v.FindFsmFloat("Offset"); posX = v.FindFsmFloat("PosX"); posZ = v.FindFsmFloat("PosZ"); rotation = v.FindFsmFloat("Rotation");
            wx = v.FindFsmFloat("X"); wz = v.FindFsmFloat("Z"); cloudId = v.FindFsmInt("WeatherCloudID"); weatherType = v.FindFsmInt("WeatherType");
            setCloud = FsmUtil.AddEvent(weather, "MSCCOOP_SETCLOUD");
            FsmUtil.AddGlobalTransition(weather, setCloud, "Set cloud");
            Log.Info("world: sun and weather found");
            return true;
        }

        static PlayMakerFSM Fsm(GameObject g, string name) { foreach (var f in g.GetComponents<PlayMakerFSM>()) if (f.FsmName == name) return f; return null; }

        void Update()
        {
            if (core == null || !core.InGame || !core.net.InLobby) return;
            if (!core.net.IsHost) { WatchSleep(); return; }
            if (Time.realtimeSinceStartup < nextSend || !Find()) return;
            nextSend = Time.realtimeSinceStartup + 5f;
            try
            {
                var w = core.net.Writer(Msg.WorldState);
                w.Write(day != null ? day.Value : 0); w.Write(hour.Value); w.Write(minutes.Value);
                w.Write(offset.Value); w.Write(posX.Value); w.Write(posZ.Value); w.Write(rotation.Value); w.Write(wx.Value); w.Write(wz.Value);
                w.Write(cloudId.Value); w.Write(weatherType.Value);
                core.net.SendAll(w, true);
            }
            catch (Exception e) { Log.Error("World.send", e); }
        }

        // our clock jumping forward by more than an hour on its own = we slept
        void WatchSleep()
        {
            if (!Find()) return;
            int clock = (day != null ? day.Value : 0) * 1440 + hour.Value * 60 + (int)minutes.Value;
            if (lastClock >= 0 && !syncing && clock - lastClock > 60)
            {
                var w = core.net.Writer(Msg.TimeSkip);
                w.Write(day != null ? day.Value : 0); w.Write(hour.Value); w.Write(minutes.Value);
                core.net.SendAll(w, true);
                Log.Info("slept: asking the host to move the time to " + hour.Value + ":" + ((int)minutes.Value).ToString("00"));
            }
            syncing = false;
            lastClock = clock;
        }

        float lastJump = -100f;

        void OnState(Member m, BinaryReader r)
        {
            if (!core.InGame || !m.IsHost || !Find()) return;
            int d = r.ReadInt32(), h = r.ReadInt32(); float min = r.ReadSingle();
            float off = r.ReadSingle(), px = r.ReadSingle(), pz = r.ReadSingle(), rot = r.ReadSingle(), x = r.ReadSingle(), z = r.ReadSingle();
            int cid = r.ReadInt32(), type = r.ReadInt32();
            try
            {
                // time: only step in when we are more than a game minute apart (sleeping, joining late)
                int mine = (day != null ? day.Value : 0) * 24 * 60 + hour.Value * 60 + (int)minutes.Value;
                int theirs = d * 24 * 60 + h * 60 + (int)min;
                int diff = Math.Abs(mine - theirs);
                // (the game's clock: even hours and minutes up to 120, so 16:115 is 17:55; compared as total minutes)
                if (diff > 30 && Time.realtimeSinceStartup - lastJump > 60f)
                {
                    // a big jump (the host slept): let the sun FSM re-read the clock, as it does after sleeping. Once a
                    // minute at most: the game puts the clock its own way after it, which must not start a loop of jumps
                    if (day != null) day.Value = d;
                    hour.Value = h; minutes.Value = min;
                    sun.SendEvent("WAKEUP"); syncing = true; lastJump = Time.realtimeSinceStartup;
                    Log.Info("time jumped to the host's: day " + d + " " + h + ":" + ((int)min).ToString("00"));
                }
                else if (diff > 1)
                {
                    // drift, or what's left after a jump: the host's clock as it is, no wake-up (no stutter)
                    if (day != null && day.Value != d) day.Value = d;
                    hour.Value = h; minutes.Value = min;
                    syncing = true; // not our own sleep
                }
                // weather: same cloud and type, then the clouds' position and drift
                if (cid != lastCloud || type != lastType || cloudId.Value != cid || weatherType.Value != type)
                {
                    cloudId.Value = cid; weatherType.Value = type;
                    weather.Fsm.Event(setCloud);
                    lastCloud = cid; lastType = type;
                    Log.Info("weather set from host: cloud " + cid + " type " + type);
                }
                offset.Value = off; posX.Value = px; posZ.Value = pz; rotation.Value = rot; wx.Value = x; wz.Value = z;
                weather.transform.eulerAngles = Vector3.up * rot;
            }
            catch (Exception e) { Log.Error("World.apply", e); }
        }
    }
}
