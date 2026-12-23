using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using HutongGames.PlayMaker;
using UnityEngine;

namespace MSCCoop
{
    public static class Entry
    {
        static Core core;
        public static void Start()
        {
            if (core != null) return;
            var go = new GameObject("MSCCoop");
            UnityEngine.Object.DontDestroyOnLoad(go);
            core = go.AddComponent<Core>();
        }
    }

    public static class Log
    {
        const string File_ = "_MSCCoop_log.txt";
        static bool started;
        public static void Info(string s)
        {
            try
            {
                if (!started) { started = true; File.WriteAllText(File_, "MSC Co-op " + Core.Version + " " + DateTime.Now.ToString("u") + Environment.NewLine); }
                File.AppendAllText(File_, "[" + DateTime.Now.ToString("HH:mm:ss") + "] " + s + Environment.NewLine);
            }
            catch { }
        }
        public static void Error(string where, Exception e) { Info("ERROR " + where + ": " + e); }
    }

    // Root component: owns networking, players, vehicles and the F9 window.
    public partial class Core : MonoBehaviour
    {
        public static readonly string Version = typeof(Core).Assembly.GetName().Version.ToString(3);
        public static Core I;
        public static readonly bool GhostTest = Array.IndexOf(Environment.GetCommandLineArgs(), "-coop-ghost") >= 0;

        public Net net;
        public SaveSync save;
        public Players players;
        public Vehicles vehicles;
        public Items items;
        public Parts parts;
        public World world;
        public Voice voice;
        public Interact interact;
        public VoiceChat voiceChat;
        public Npcs npcs;
        public Spawns spawns;
        public Doors doors;
        public PlayerEvents playerEvents;
        public Spawner spawner;
        public Seats seats;
        public Fuel fuel;
        public bool Log_Died; // set once a co-op death was caught (dev probes)
        public bool InGame { get; private set; }

        // game handles (valid in the GAME scene)
        public Transform PlayerRoot, PlayerCamera;
        public FsmString PlayerCurrentVehicle;

        readonly List<Behaviour> disabledLook = new List<Behaviour>();
        string lastScene;
        bool autoHost = Array.IndexOf(Environment.GetCommandLineArgs(), "-coop-autohost") >= 0; // for testing

        void Awake()
        {
            I = this;
            Log.Info("loaded");
            net = new Net(this);
            save = new SaveSync(this);
            players = gameObject.AddComponent<Players>();
            vehicles = gameObject.AddComponent<Vehicles>();
            items = gameObject.AddComponent<Items>();
            parts = gameObject.AddComponent<Parts>();
            world = gameObject.AddComponent<World>();
            voice = gameObject.AddComponent<Voice>();
            interact = gameObject.AddComponent<Interact>();
            voiceChat = gameObject.AddComponent<VoiceChat>();
            npcs = gameObject.AddComponent<Npcs>();
            spawns = gameObject.AddComponent<Spawns>();
            doors = gameObject.AddComponent<Doors>();
            playerEvents = gameObject.AddComponent<PlayerEvents>();
            spawner = gameObject.AddComponent<Spawner>();
            seats = gameObject.AddComponent<Seats>();
            fuel = gameObject.AddComponent<Fuel>();
            net.On(Msg.HostEnded, (mm, r) => { if (mm.IsHost) HostGone(mm.Name); });
            gameObject.AddComponent<Dev>();
        }

        public void Chat(string line) { AddChat(line); }

        void Update()
        {
            try
            {
                string scene = Application.loadedLevelName;
                if (scene != lastScene) { lastScene = scene; OnScene(scene); }
                net.Update();
                save.Update();
                if (InGame && PlayerRoot == null && Time.frameCount % 60 == 0) FindPlayer();
                if (autoHost && Application.loadedLevelName == "MainMenu" && net.SteamReady && !net.InLobby) { autoHost = false; net.Host(); }
                UiKeys();
            }
            catch (Exception e) { Log.Error("Core.Update", e); }
        }

        void OnScene(string scene)
        {
            Log.Info("scene " + scene);
            InGame = scene == "GAME";
            PlayerRoot = PlayerCamera = null;
            if (InGame) FindPlayer();
            if (scene == "MainMenu")
            {
                if (net.InLobby && net.IsHost && net.Members.Count > 1) EndSession(); // the host left the world: the session ends
                if (!save.Waiting) save.RestoreOwn(); // back from someone's world (or after a crash)
                net.OnMainMenu();
                if (autoHost && net.SteamReady && !net.InLobby) { autoHost = false; net.Host(); }
            }
            vehicles.OnScene(InGame);
            Ids.Clear();
            items.OnScene(InGame);
            parts.OnScene(InGame);
            world.OnScene(InGame);
            voice.OnScene(InGame);
            interact.OnScene(InGame);
            npcs.OnScene(InGame);
            spawns.OnScene(InGame);
            doors.OnScene(InGame);
            playerEvents.OnScene(InGame);
            spawner.OnScene(InGame);
            seats.OnScene(InGame);
            fuel.OnScene(InGame);
            players.OnScene(InGame);
        }

        float nextPlayerLog;

        void FindPlayer()
        {
            var p = GameObject.Find("PLAYER");
            if (p == null)
                foreach (var g in Resources.FindObjectsOfTypeAll<GameObject>())
                    if (g.name == "PLAYER" && g.transform.parent == null && g.activeInHierarchy) { p = g; break; }
            if (p == null)
            {
                if (Time.realtimeSinceStartup > nextPlayerLog) { nextPlayerLog = Time.realtimeSinceStartup + 10f; Log.Info("player object not found yet"); }
                PlayerCurrentVehicle = PlayMakerGlobals.Instance.Variables.FindFsmString("PlayerCurrentVehicle");
                return;
            }
            if (p != null)
            {
                PlayerRoot = p.transform;
                PlayerCamera = p.transform.Find("Pivot/AnimPivot/Camera/FPSCamera/FPSCamera");
            }
            PlayerCurrentVehicle = PlayMakerGlobals.Instance.Variables.FindFsmString("PlayerCurrentVehicle");
            Log.Info("player " + (PlayerRoot != null) + " camera " + (PlayerCamera != null) + (PlayerRoot != null ? " at " + PlayerRoot.position : ""));
            if (Dump.Enabled) { Dump.Enabled = false; StartCoroutine(DumpLater()); }
        }

        public void LoadGame(string message)
        {
            Chat("* " + message);
            Log.Info("loading GAME: " + message);
            StartCoroutine(LoadSoon());
        }

        System.Collections.IEnumerator LoadSoon()
        {
            yield return new WaitForSeconds(0.5f);
            if (showUi) SetUi(false);
            Application.LoadLevel("GAME");
        }

        System.Collections.IEnumerator DumpLater() { yield return new WaitForSeconds(15f); Dump.Run(); }

        void OnApplicationQuit() { if (net.InLobby && net.IsHost) EndSession(); save.RestoreOwn(); }

        // the host is leaving: tell everyone, then close the lobby
        void EndSession()
        {
            var w = net.Writer(Msg.HostEnded); net.SendAll(w, true);
            Log.Info("host left the world: session ended");
            StartCoroutine(LeaveSoon());
        }
        System.Collections.IEnumerator LeaveSoon() { yield return new WaitForSeconds(0.5f); net.Leave(); }

        // the host ended the session or vanished: back to the main menu, where this player's own save comes back
        public void HostGone(string hostName)
        {
            if (net.InLobby) net.Leave();
            Chat("* " + hostName + " (the host) left. Disconnected.");
            Toast(hostName + " (the host) left the game. Disconnected.");
            Log.Info("host gone: back to the main menu");
            if (InGame) Application.LoadLevel("MainMenu");
        }

        static void GUIUtilityCopy(string s)
        {
            // GUIUtility.systemCopyBuffer is internal in Unity 5.0
            try { typeof(GUIUtility).GetProperty("systemCopyBuffer", BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public).SetValue(null, s, null); } catch { }
        }
    }
}
