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
    public class Core : MonoBehaviour
    {
        public static readonly string Version = typeof(Core).Assembly.GetName().Version.ToString(3);
        public static Core I;

        public Net net;
        public Players players;
        public Vehicles vehicles;
        public bool InGame { get; private set; }

        // game handles (valid in the GAME scene)
        public Transform PlayerRoot, PlayerCamera;
        public FsmString PlayerCurrentVehicle;

        readonly List<string> chat = new List<string>();
        bool showUi;
        string joinCode = "", chatInput = "";
        Rect win = new Rect(40, 40, 420, 480);
        Vector2 chatScroll;
        readonly List<Behaviour> disabledLook = new List<Behaviour>();
        string lastScene;

        void Awake()
        {
            I = this;
            Log.Info("loaded");
            net = new Net(this);
            players = gameObject.AddComponent<Players>();
            vehicles = gameObject.AddComponent<Vehicles>();
        }

        public void Chat(string line)
        {
            chat.Add(line);
            if (chat.Count > 100) chat.RemoveAt(0);
            chatScroll.y = float.MaxValue;
        }

        void Update()
        {
            try
            {
                string scene = Application.loadedLevelName;
                if (scene != lastScene) { lastScene = scene; OnScene(scene); }
                net.Update();
                if (Input.GetKeyDown(KeyCode.F9)) SetUi(!showUi);
            }
            catch (Exception e) { Log.Error("Core.Update", e); }
        }

        void OnScene(string scene)
        {
            Log.Info("scene " + scene);
            InGame = scene == "GAME";
            PlayerRoot = PlayerCamera = null;
            if (InGame)
            {
                var p = GameObject.Find("PLAYER");
                if (p != null)
                {
                    PlayerRoot = p.transform;
                    PlayerCamera = p.transform.Find("Pivot/AnimPivot/Camera/FPSCamera/FPSCamera");
                }
                PlayerCurrentVehicle = PlayMakerGlobals.Instance.Variables.FindFsmString("PlayerCurrentVehicle");
                Log.Info("player " + (PlayerRoot != null) + " camera " + (PlayerCamera != null));
            }
            vehicles.OnScene(InGame);
            players.OnScene(InGame);
        }

        // ---------------- F9 window ----------------
        void SetUi(bool on)
        {
            showUi = on;
            if (on)
            {
                // stop mouse look while the window is open
                disabledLook.Clear();
                foreach (var b in FindObjectsOfType<Behaviour>())
                    if (b.enabled && b.GetType().Name == "MouseLook") { b.enabled = false; disabledLook.Add(b); }
                Cursor.visible = true;
                Cursor.lockState = CursorLockMode.None;
            }
            else
            {
                foreach (var b in disabledLook) if (b != null) b.enabled = true;
                disabledLook.Clear();
                if (InGame) { Cursor.visible = false; Cursor.lockState = CursorLockMode.Locked; }
            }
        }

        void OnGUI()
        {
            if (!showUi) { DrawHint(); return; }
            win = GUI.Window(0x3C00, win, DrawWindow, "MSC Co-op " + Version + "   (F9 closes)");
        }

        void DrawHint()
        {
            if (!InGame && Application.loadedLevelName != "MainMenu") return;
            string s = net.InLobby ? "Co-op: " + net.Members.Count + " in lobby  [F9]" : "Co-op: F9";
            GUI.Label(new Rect(10, Screen.height - 24, 400, 22), s);
        }

        void DrawWindow(int id)
        {
            GUILayout.Label(net.Status);
            if (!net.SteamReady) { GUILayout.Label("Waiting for Steam..."); GUI.DragWindow(); return; }

            if (!net.InLobby)
            {
                if (GUILayout.Button("Host a game")) net.Host();
                GUILayout.Space(6);
                GUILayout.BeginHorizontal();
                GUILayout.Label("Code:", GUILayout.Width(40));
                joinCode = GUILayout.TextField(joinCode, 20);
                if (GUILayout.Button("Join", GUILayout.Width(60))) net.Join(joinCode);
                GUILayout.EndHorizontal();
                GUILayout.Label("Or accept a Steam invite / use \"Join game\" in the Steam friends list.");
                GUILayout.Label("Both players load into the game the usual way (Continue).");
            }
            else
            {
                GUILayout.BeginHorizontal();
                GUILayout.Label("Code: " + net.LobbyCode);
                if (GUILayout.Button("Copy", GUILayout.Width(50))) GUIUtilityCopy(net.LobbyCode);
                if (GUILayout.Button("Invite", GUILayout.Width(60))) net.InviteOverlay();
                if (GUILayout.Button("Leave", GUILayout.Width(60))) net.Leave();
                GUILayout.EndHorizontal();
                foreach (var m in net.Members)
                    GUILayout.Label((m.IsHost ? "[host] " : "") + m.Name + (m.IsMe ? " (you)" : m.Version != null && m.Version != Version ? "  VERSION " + m.Version + " - update!" : ""));
            }

            GUILayout.Space(6);
            chatScroll = GUILayout.BeginScrollView(chatScroll, GUILayout.Height(200));
            foreach (var c in chat) GUILayout.Label(c);
            GUILayout.EndScrollView();
            GUILayout.BeginHorizontal();
            GUI.SetNextControlName("coopchat");
            chatInput = GUILayout.TextField(chatInput, 200);
            bool enter = Event.current.type == EventType.KeyDown && Event.current.keyCode == KeyCode.Return && GUI.GetNameOfFocusedControl() == "coopchat";
            if ((GUILayout.Button("Send", GUILayout.Width(60)) || enter) && chatInput.Trim().Length > 0)
            {
                net.SendChat(chatInput.Trim());
                chatInput = "";
            }
            GUILayout.EndHorizontal();
            GUI.DragWindow();
        }

        static void GUIUtilityCopy(string s)
        {
            // GUIUtility.systemCopyBuffer is internal in Unity 5.0
            try { typeof(GUIUtility).GetProperty("systemCopyBuffer", BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public).SetValue(null, s, null); } catch { }
        }
    }
}
