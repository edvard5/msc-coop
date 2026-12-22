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
            gameObject.AddComponent<Dev>();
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
                save.Update();
                if (InGame && PlayerRoot == null && Time.frameCount % 60 == 0) FindPlayer();
                if (autoHost && Application.loadedLevelName == "MainMenu" && net.SteamReady && !net.InLobby) { autoHost = false; net.Host(); }
                if (Input.GetKeyDown(KeyCode.F9)) SetUi(!showUi);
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

        void OnApplicationQuit() { save.RestoreOwn(); }

        // ---------------- F9 window ----------------
        void SetUi(bool on)
        {
            showUi = on;
            if (!on) { charPanel = false; players.Preview = false; }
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
            string s = save.Progress != "" ? "Co-op: " + save.Progress : net.InLobby ? "Co-op: " + net.Members.Count + " in lobby  [F9]" : "Co-op: F9";
            GUI.Label(new Rect(10, Screen.height - 24, 400, 22), s);
        }

        bool charPanel;

        void DrawCharacter()
        {
            if (!InGame) { GUILayout.Label("Load into the game to change your character (it uses the game's own clothes)."); if (GUILayout.Button("Back")) charPanel = false; return; }
            players.Preview = true;
            GUILayout.Label("Your character (others see it right away; you see the copy in front of you).");
            GUILayout.Label("The game has one human body; the bodies differ in little more than clothes and face.");
            var a = Character.Local;
            Row("Body", a.Body); Row("Shirt", a.Shirt); Row("Pants", a.Pants); Row("Face", a.Face);
            GUILayout.BeginHorizontal();
            if (GUILayout.Button("Random")) Character.Randomize();
            if (GUILayout.Button("Default")) { a.Body = a.Shirt = a.Pants = a.Face = ""; Character.Save(); }
            if (GUILayout.Button("Back")) { charPanel = false; players.Preview = false; }
            GUILayout.EndHorizontal();
        }

        void Row(string slot, string value)
        {
            GUILayout.BeginHorizontal();
            GUILayout.Label(slot, GUILayout.Width(50));
            if (GUILayout.Button("<", GUILayout.Width(30))) Character.Step(slot, -1);
            GUILayout.Label(Character.Show(value), GUILayout.Width(220));
            if (GUILayout.Button(">", GUILayout.Width(30))) Character.Step(slot, 1);
            GUILayout.EndHorizontal();
        }

        void DrawWindow(int id)
        {
            if (charPanel) { DrawCharacter(); GUI.DragWindow(); return; }
            GUILayout.Label(net.Status);
            if (InGame && (!net.InLobby || net.IsHost) && GUILayout.Button("Save now" + (net.InLobby ? " (the shared world; autosaves every 10 min)" : ""))) save.SaveNow("saved from F9");
            GUILayout.BeginHorizontal();
            if (GUILayout.Button("Character...")) charPanel = true;
            bool vc = GUILayout.Toggle(VoiceChat.Enabled, " Voice chat"), ptt = GUILayout.Toggle(VoiceChat.PushToTalk, " Push to talk (V)");
            if (vc != VoiceChat.Enabled || ptt != VoiceChat.PushToTalk) { VoiceChat.Enabled = vc; VoiceChat.PushToTalk = ptt; VoiceChat.Save(); }
            GUILayout.EndHorizontal();
            if (save.Progress != "") GUILayout.Label(save.Progress);
            if (!net.SteamReady) { GUILayout.Label("Waiting for Steam..."); GUI.DragWindow(); return; }

            if (!net.InLobby)
            {
                if (GUILayout.Button(InGame ? "Host a game (friends get your last saved game)" : "Host a game (loads your save)")) net.Host();
                GUILayout.Space(6);
                if (InGame) GUILayout.Label("To join someone, quit to the main menu first.");
                else
                {
                    GUILayout.BeginHorizontal();
                    GUILayout.Label("Code:", GUILayout.Width(40));
                    joinCode = GUILayout.TextField(joinCode, 20);
                    if (GUILayout.Button("Join", GUILayout.Width(60))) net.Join(joinCode);
                    GUILayout.EndHorizontal();
                    GUILayout.Label("Or accept a Steam invite / \"Join game\" in the Steam friends list.");
                    GUILayout.Label("Joining loads the host's world; your own save is kept aside and comes back afterwards.");
                }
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
