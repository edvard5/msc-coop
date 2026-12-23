using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEngine;

namespace MSCCoop
{
    // The mod's interface: the F9 window (sidebar with Play / Character / Chat / Settings), notifications,
    // a chat overlay with quick chat (F8) and a small status pill. Drawn with IMGUI and a skin generated at runtime
    // (rounded dark cards, amber accent), scaled to the screen height.
    public partial class Core
    {
        // ---------------- state ----------------
        readonly List<string> chat = new List<string>();
        readonly List<KeyValuePair<string, float>> chatTimes = new List<KeyValuePair<string, float>>();
        readonly List<KeyValuePair<string, float>> toasts = new List<KeyValuePair<string, float>>();
        bool showUi, quickChat;
        int tab; // 0 Play, 1 Character, 2 Chat, 3 Settings
        string joinCode = "", chatInput = "";
        Vector2 chatScroll, memberScroll;
        static readonly string[] Tabs = { "Play", "Character", "Chat", "Settings" };

        public static bool ShowNameTags = true, ShowChatOverlay = true, ShowToasts = true;

        void AddChat(string line)
        {
            chat.Add(line);
            if (chat.Count > 200) chat.RemoveAt(0);
            chatTimes.Add(new KeyValuePair<string, float>(line, Time.realtimeSinceStartup));
            if (chatTimes.Count > 6) chatTimes.RemoveAt(0);
            chatScroll.y = float.MaxValue;
            if (line.StartsWith("* ")) Toast(line.Substring(2));
        }

        public void Toast(string text)
        {
            toasts.Add(new KeyValuePair<string, float>(text, Time.realtimeSinceStartup));
            if (toasts.Count > 4) toasts.RemoveAt(0);
        }

        void UiKeys()
        {
            if (Input.GetKeyDown(KeyCode.F9)) { quickChat = false; SetUi(!showUi); }
            else if (Input.GetKeyDown(KeyCode.F8) && !showUi && net.InLobby) { quickChat = !quickChat; SetMouse(quickChat); }
        }

        void SetUi(bool on)
        {
            showUi = on;
            if (!on) players.Preview = false;
            SetMouse(on);
        }

        // free the mouse (and stop the game's mouse look) while a window is open
        void SetMouse(bool free)
        {
            if (free)
            {
                if (disabledLook.Count == 0)
                    foreach (var b in FindObjectsOfType<Behaviour>())
                        if (b.enabled && b.GetType().Name == "MouseLook") { b.enabled = false; disabledLook.Add(b); }
                Cursor.visible = true; Cursor.lockState = CursorLockMode.None;
            }
            else if (!showUi && !quickChat)
            {
                foreach (var b in disabledLook) if (b != null) b.enabled = true;
                disabledLook.Clear();
                if (InGame) { Cursor.visible = false; Cursor.lockState = CursorLockMode.Locked; }
            }
        }

        // ---------------- skin ----------------
        static readonly Color Bg = new Color(0.075f, 0.078f, 0.09f, 0.96f), Card = new Color(0.13f, 0.135f, 0.155f, 1f), CardHi = new Color(0.17f, 0.175f, 0.2f, 1f),
            Accent = new Color(1f, 0.71f, 0.22f, 1f), AccentHi = new Color(1f, 0.79f, 0.38f, 1f), Text = new Color(0.93f, 0.93f, 0.95f, 1f), Muted = new Color(0.6f, 0.62f, 0.67f, 1f),
            Danger = new Color(0.9f, 0.32f, 0.3f, 1f), Good = new Color(0.36f, 0.82f, 0.47f, 1f), Field = new Color(0.07f, 0.07f, 0.085f, 1f);
        GUIStyle sName, sPanel, sCard, sTitle, sH2, sBody, sMuted, sSmall, sBtn, sBtnAccent, sBtnDanger, sTab, sTabOn, sField, sCode, sPill, sChatLine, sToast;
        float uiScale = 1f;

        static Texture2D Round(Color c, int r)
        {
            int n = r * 2 + 2;
            var t = new Texture2D(n, n, TextureFormat.ARGB32, false) { wrapMode = TextureWrapMode.Clamp, filterMode = FilterMode.Bilinear };
            for (int y = 0; y < n; y++)
                for (int x = 0; x < n; x++)
                {
                    float dx = Mathf.Max(0f, Mathf.Max(r - x - 0.5f, x + 0.5f - (n - r))), dy = Mathf.Max(0f, Mathf.Max(r - y - 0.5f, y + 0.5f - (n - r)));
                    float d = Mathf.Sqrt(dx * dx + dy * dy);
                    var col = c; col.a *= Mathf.Clamp01(r - d + 0.5f);
                    t.SetPixel(x, y, col);
                }
            t.Apply();
            return t;
        }

        GUIStyle Box(Color c, int r, int pad)
        {
            var s = new GUIStyle { normal = { background = Round(c, r) }, border = new RectOffset(r, r, r, r), padding = new RectOffset(pad, pad, pad, pad) };
            return s;
        }

        GUIStyle Label(int size, Color c, FontStyle fs = FontStyle.Normal, TextAnchor a = TextAnchor.MiddleLeft)
        {
            return new GUIStyle(GUI.skin.label) { fontSize = size, fontStyle = fs, alignment = a, wordWrap = true, normal = { textColor = c }, padding = new RectOffset(0, 0, 2, 2) };
        }

        GUIStyle Button(Color c, Color hi, Color text, int size)
        {
            var s = new GUIStyle(GUI.skin.button)
            {
                fontSize = size, fontStyle = FontStyle.Bold, alignment = TextAnchor.MiddleCenter, border = new RectOffset(8, 8, 8, 8), padding = new RectOffset(14, 14, 8, 8),
                normal = { background = Round(c, 8), textColor = text }, hover = { background = Round(hi, 8), textColor = text },
                active = { background = Round(hi * 0.85f, 8), textColor = text }, focused = { background = Round(c, 8), textColor = text }
            };
            return s;
        }

        void EnsureSkin()
        {
            uiScale = Mathf.Clamp(Screen.height / 1080f, 0.7f, 2f);
            if (sPanel != null) return;
            sPanel = Box(Bg, 14, 0);
            sCard = Box(Card, 10, 16);
            sTitle = Label(26, Accent, FontStyle.Bold);
            sH2 = Label(18, Text, FontStyle.Bold);
            sBody = Label(15, Text);
            sMuted = Label(14, Muted);
            sSmall = Label(12, Muted);
            sBtn = Button(CardHi, new Color(0.24f, 0.245f, 0.28f, 1f), Text, 15);
            sBtnAccent = Button(Accent, AccentHi, new Color(0.12f, 0.08f, 0.02f, 1f), 16);
            sBtnDanger = Button(new Color(0.35f, 0.14f, 0.14f, 1f), Danger, Text, 15);
            sTab = new GUIStyle(sBtn) { alignment = TextAnchor.MiddleLeft, fontSize = 16, padding = new RectOffset(18, 10, 10, 10), normal = { background = null, textColor = Muted }, hover = { background = Round(Card, 8), textColor = Text } };
            sTabOn = new GUIStyle(sTab) { normal = { background = Round(CardHi, 8), textColor = Accent }, hover = { background = Round(CardHi, 8), textColor = Accent } };
            sField = new GUIStyle(GUI.skin.textField) { fontSize = 16, padding = new RectOffset(12, 12, 9, 9), border = new RectOffset(8, 8, 8, 8), normal = { background = Round(Field, 8), textColor = Text }, focused = { background = Round(new Color(0.1f, 0.1f, 0.12f, 1f), 8), textColor = Text }, hover = { background = Round(Field, 8), textColor = Text } };
            sCode = Label(30, Accent, FontStyle.Bold); sCode.wordWrap = false;
            sPill = Box(new Color(0.07f, 0.075f, 0.085f, 0.85f), 12, 8); sPill.padding.left = 26;
            sPill.normal.textColor = Text; sPill.fontSize = 13; sPill.alignment = TextAnchor.MiddleLeft;
            sChatLine = Label(15, Text); sChatLine.wordWrap = false;
            sName = Label(16, Text, FontStyle.Bold); sName.wordWrap = false;
            sToast = Box(new Color(0.11f, 0.115f, 0.13f, 0.95f), 10, 12);
            sToast.normal.textColor = Text; sToast.fontSize = 14; sToast.wordWrap = true;
        }

        // ---------------- drawing ----------------
        void OnGUI()
        {
            if (Application.loadedLevelName != "MainMenu" && !InGame) return;
            EnsureSkin();
            var old = GUI.matrix;
            GUI.matrix = Matrix4x4.TRS(Vector3.zero, Quaternion.identity, new Vector3(uiScale, uiScale, 1f));
            float W = Screen.width / uiScale, H = Screen.height / uiScale;
            try
            {
                DrawToasts(W);
                if (showUi) DrawWindow(W, H);
                else { DrawChatOverlay(H); DrawPill(H); }
            }
            catch (Exception e) { Log.Error("UI", e); }
            GUI.matrix = old;
        }

        void DrawPill(float H)
        {
            string state = save.Progress != "" ? save.Progress : net.InLobby ? (net.IsHost ? "Hosting" : "Connected") + "  ·  " + net.Members.Count + " player" + (net.Members.Count == 1 ? "" : "s") : "Co-op";
            string text = state + "   ·   F9" + (voiceChat.Talking ? "   ·   mic on" : "");
            var size = sPill.CalcSize(new GUIContent(text));
            var r = new Rect(14, H - size.y - 14, size.x + 8, size.y);
            GUI.Box(r, text, sPill);
            Dot(new Rect(r.x + 10, r.y + r.height / 2 - 4, 8, 8), net.InLobby ? Good : Muted);
        }

        static readonly Dictionary<Color, Texture2D> dots = new Dictionary<Color, Texture2D>();
        static void Dot(Rect r, Color c)
        {
            Texture2D t; if (!dots.TryGetValue(c, out t)) dots[c] = t = Round(c, 6);
            GUI.DrawTexture(r, t);
        }

        void DrawToasts(float W)
        {
            if (!ShowToasts) { toasts.Clear(); return; }
            float now = Time.realtimeSinceStartup, y = 16f;
            toasts.RemoveAll(t => now - t.Value > 5f);
            foreach (var t in toasts)
            {
                float age = now - t.Value, a = Mathf.Clamp01(Mathf.Min(age * 4f, (5f - age) * 2f));
                var h = sToast.CalcHeight(new GUIContent(t.Key), 300f);
                var c = GUI.color; GUI.color = new Color(1, 1, 1, a);
                var r = new Rect(W - 336f + (1f - a) * 40f, y, 320f, h);
                GUI.Box(r, t.Key, sToast);
                GUI.DrawTexture(new Rect(r.x, r.y + 8, 3, r.height - 16), Tex1(Accent));
                GUI.color = c;
                y += h + 8f;
            }
        }

        static Texture2D tex1; static Color tex1c;
        static Texture2D Tex1(Color c) { if (tex1 == null || tex1c != c) { tex1 = new Texture2D(1, 1); tex1.SetPixel(0, 0, c); tex1.Apply(); tex1c = c; } return tex1; }

        void DrawChatOverlay(float H)
        {
            float now = Time.realtimeSinceStartup, y = H - 60f;
            if (quickChat)
            {
                GUI.Box(new Rect(14, y - 44, 520, 40), "", sPill);
                GUI.SetNextControlName("quickchat");
                chatInput = GUI.TextField(new Rect(20, y - 40, 508, 32), chatInput, 200, sField);
                GUI.FocusControl("quickchat");
                var e = Event.current;
                if (e.type == EventType.KeyDown && (e.keyCode == KeyCode.Return || e.keyCode == KeyCode.KeypadEnter))
                {
                    if (chatInput.Trim().Length > 0) net.SendChat(chatInput.Trim());
                    chatInput = ""; quickChat = false; SetMouse(false); e.Use();
                }
                else if (e.type == EventType.KeyDown && e.keyCode == KeyCode.Escape) { quickChat = false; SetMouse(false); e.Use(); }
                y -= 52f;
            }
            if (!ShowChatOverlay) return;
            for (int i = chatTimes.Count - 1; i >= 0; i--)
            {
                float age = now - chatTimes[i].Value;
                if (age > 12f && !quickChat) continue;
                float a = quickChat ? 1f : Mathf.Clamp01((12f - age) / 2f);
                var c = GUI.color; GUI.color = new Color(0, 0, 0, 0.6f * a);
                GUI.Label(new Rect(17, y - 21, 700, 24), chatTimes[i].Key, sChatLine);
                GUI.color = new Color(1, 1, 1, a);
                GUI.Label(new Rect(16, y - 22, 700, 24), chatTimes[i].Key, sChatLine);
                GUI.color = c;
                y -= 24f;
            }
        }

        void DrawWindow(float W, float H)
        {
            float w = 860f, h = 560f;
            var win = new Rect((W - w) / 2f, (H - h) / 2f, w, h);
            GUI.Box(win, "", sPanel);
            // sidebar
            var side = new Rect(win.x, win.y, 210f, h);
            GUI.DrawTexture(new Rect(side.xMax, side.y + 16, 1, h - 32), Tex1(new Color(1, 1, 1, 0.06f)));
            GUI.Label(new Rect(side.x + 22, side.y + 22, 180, 34), "MSC CO-OP", sTitle);
            GUI.Label(new Rect(side.x + 24, side.y + 56, 180, 20), "version " + Version, sSmall);
            for (int i = 0; i < Tabs.Length; i++)
                if (GUI.Button(new Rect(side.x + 12, side.y + 96 + i * 50, 186, 44), Tabs[i], tab == i ? sTabOn : sTab)) { tab = i; players.Preview = i == 1 && InGame; }
            // status at the bottom of the sidebar
            string status = !net.SteamReady ? "Waiting for Steam" : net.InLobby ? (net.IsHost ? "Hosting" : "Connected") : "Not connected";
            Dot(new Rect(side.x + 24, side.yMax - 38, 10, 10), net.InLobby ? Good : net.SteamReady ? Muted : Danger);
            GUI.Label(new Rect(side.x + 42, side.yMax - 46, 160, 26), status, sMuted);
            if (GUI.Button(new Rect(win.xMax - 44, win.y + 12, 32, 32), "x", sBtn)) { SetUi(false); return; }

            players.Preview = tab == 1 && InGame; // the copy of you only while choosing clothes
            var content = new Rect(side.xMax + 24, win.y + 24, w - 210f - 48f, h - 48f);
            GUILayout.BeginArea(content);
            switch (tab)
            {
                case 0: TabPlay(); break;
                case 1: TabCharacter(); break;
                case 2: TabChat(content.height); break;
                default: TabSettings(); break;
            }
            GUILayout.EndArea();
        }

        void TabPlay()
        {
            if (save.Progress != "") { GUILayout.Label(save.Progress, sH2); GUILayout.Space(10); }
            if (!net.SteamReady) { GUILayout.Label("Waiting for Steam...", sH2); return; }
            if (!net.InLobby)
            {
                GUILayout.BeginVertical(sCard);
                GUILayout.Label("Host a game", sH2);
                GUILayout.Label(InGame ? "Friends join this world. Your game saves first, so they get it as it is now." : "Your save loads and friends join your world.", sMuted);
                GUILayout.Space(8);
                if (GUILayout.Button("HOST GAME", sBtnAccent, GUILayout.Height(46))) net.Host();
                GUILayout.EndVertical();
                GUILayout.Space(14);
                GUILayout.BeginVertical(sCard);
                GUILayout.Label("Join a game", sH2);
                if (InGame) GUILayout.Label("Joining loads the host's world: quit to the main menu first. A Steam invite accepted now joins you there automatically.", sMuted);
                else
                {
                    GUILayout.Label("Accept a Steam invite, use \"Join game\" in the Steam friends list, or enter the lobby code:", sMuted);
                    GUILayout.Space(6);
                    GUILayout.BeginHorizontal();
                    joinCode = GUILayout.TextField(joinCode, 20, sField, GUILayout.Height(42));
                    if (GUILayout.Button("JOIN", sBtnAccent, GUILayout.Width(110), GUILayout.Height(42))) net.Join(joinCode);
                    GUILayout.EndHorizontal();
                    GUILayout.Label("Your own save is kept aside and comes back when you leave.", sSmall);
                }
                GUILayout.EndVertical();
                if (InGame && GUILayout.Button("Save now", sBtn, GUILayout.Height(38))) save.SaveNow("saved from F9");
                return;
            }

            GUILayout.BeginVertical(sCard);
            GUILayout.Label("LOBBY CODE", sSmall);
            GUILayout.BeginHorizontal();
            GUILayout.Label(net.LobbyCode, sCode, GUILayout.Height(44));
            GUILayout.FlexibleSpace();
            if (GUILayout.Button("Copy", sBtn, GUILayout.Width(80), GUILayout.Height(40))) { GUIUtilityCopy(net.LobbyCode); Toast("Lobby code copied"); }
            if (GUILayout.Button("Invite friends", sBtnAccent, GUILayout.Width(150), GUILayout.Height(40))) net.InviteOverlay();
            GUILayout.EndHorizontal();
            GUILayout.EndVertical();
            GUILayout.Space(12);
            GUILayout.Label("Players (" + net.Members.Count + "/" + Net.MaxPlayers + ")", sH2);
            memberScroll = GUILayout.BeginScrollView(memberScroll, GUILayout.Height(200));
            foreach (var m in net.Members)
            {
                GUILayout.BeginHorizontal(sCard, GUILayout.Height(48));
                bool talking = m.IsMe ? voiceChat.Talking : voiceChat.IsTalking(m.Id.m_SteamID);
                var r = GUILayoutUtility.GetRect(14, 14, GUILayout.Width(14));
                Dot(new Rect(r.x, r.y + r.height / 2 - 6, 12, 12), talking ? Good : m.IsHost ? Accent : Muted);
                GUILayout.Space(8);
                GUILayout.Label(m.Name, sName, GUILayout.ExpandWidth(true));
                GUILayout.FlexibleSpace();
                if (m.Version != null && m.Version != Version) GUILayout.Label("version " + m.Version + " - update", Label(13, Danger, FontStyle.Bold), GUILayout.ExpandWidth(false));
                if (!m.IsMe && m.PingMs >= 0) GUILayout.Label(m.PingMs + " ms   ", Label(13, m.PingMs < 80 ? Good : m.PingMs < 180 ? Accent : Danger), GUILayout.ExpandWidth(false));
                if (m.IsHost) GUILayout.Label("HOST", Label(12, Accent, FontStyle.Bold), GUILayout.ExpandWidth(false));
                if (m.IsMe) GUILayout.Label("  YOU", Label(12, Muted, FontStyle.Bold), GUILayout.ExpandWidth(false));
                if (net.IsHost && !m.IsMe && GUILayout.Button("Kick", sBtnDanger, GUILayout.Width(64), GUILayout.Height(30))) net.Kick(m);
                GUILayout.EndHorizontal();
                GUILayout.Space(6);
            }
            GUILayout.EndScrollView();
            GUILayout.FlexibleSpace();
            GUILayout.BeginHorizontal();
            if (InGame && net.IsHost && GUILayout.Button("Save now", sBtn, GUILayout.Height(40))) save.SaveNow("saved from F9");
            GUILayout.FlexibleSpace();
            if (GUILayout.Button("Leave lobby", sBtnDanger, GUILayout.Width(150), GUILayout.Height(40))) net.Leave();
            GUILayout.EndHorizontal();
        }

        void TabCharacter()
        {
            GUILayout.Label("Character", sH2);
            if (!InGame) { GUILayout.Label("Load into the game to change your character: it uses the game's own clothes and faces.", sMuted); return; }
            players.Preview = true;
            GUILayout.Label("The copy of you in front of the camera shows the result. Others see changes right away.", sMuted);
            GUILayout.Space(10);
            var a = Character.Local;
            GUILayout.BeginVertical(sCard);
            Row("Body", a.Body); Row("Shirt", a.Shirt); Row("Pants", a.Pants); Row("Face", a.Face);
            GUILayout.EndVertical();
            GUILayout.Space(12);
            GUILayout.BeginHorizontal();
            if (GUILayout.Button("Randomize", sBtnAccent, GUILayout.Height(42))) Character.Randomize();
            if (GUILayout.Button("Default", sBtn, GUILayout.Height(42))) { a.Body = a.Shirt = a.Pants = a.Face = ""; Character.Save(); }
            GUILayout.EndHorizontal();
            GUILayout.Space(8);
            GUILayout.Label("Every body in the game shares one shape: they differ mostly by clothes and face.", sSmall);
        }

        void Row(string slot, string value)
        {
            GUILayout.BeginHorizontal(GUILayout.Height(44));
            GUILayout.Label(slot, sMuted, GUILayout.Width(70));
            if (GUILayout.Button("<", sBtn, GUILayout.Width(44), GUILayout.Height(38))) Character.Step(slot, -1);
            GUILayout.Label(Character.Show(value), Label(16, Text, FontStyle.Bold, TextAnchor.MiddleCenter), GUILayout.Height(38));
            if (GUILayout.Button(">", sBtn, GUILayout.Width(44), GUILayout.Height(38))) Character.Step(slot, 1);
            GUILayout.EndHorizontal();
        }

        void TabChat(float height)
        {
            GUILayout.Label("Chat", sH2);
            GUILayout.BeginVertical(sCard);
            chatScroll = GUILayout.BeginScrollView(chatScroll, GUILayout.Height(height - 150));
            foreach (var c in chat) GUILayout.Label(c, c.StartsWith("* ") ? sMuted : sBody);
            GUILayout.EndScrollView();
            GUILayout.EndVertical();
            GUILayout.Space(10);
            GUILayout.BeginHorizontal();
            GUI.SetNextControlName("coopchat");
            chatInput = GUILayout.TextField(chatInput, 200, sField, GUILayout.Height(42));
            var e = Event.current;
            bool enter = e.type == EventType.KeyDown && (e.keyCode == KeyCode.Return || e.keyCode == KeyCode.KeypadEnter) && GUI.GetNameOfFocusedControl() == "coopchat";
            if ((GUILayout.Button("Send", sBtnAccent, GUILayout.Width(100), GUILayout.Height(42)) || enter) && chatInput.Trim().Length > 0)
            {
                net.SendChat(chatInput.Trim());
                chatInput = "";
            }
            GUILayout.EndHorizontal();
            GUILayout.Label("Quick chat in game: F8", sSmall);
        }

        void TabSettings()
        {
            GUILayout.Label("Settings", sH2);
            GUILayout.Space(6);
            GUILayout.BeginVertical(sCard);
            bool vc = Switch("Voice chat", "Talk to players near you (Steam voice).", VoiceChat.Enabled);
            bool ptt = Switch("Push to talk", "Hold V to talk instead of an open microphone.", VoiceChat.PushToTalk);
            if (vc != VoiceChat.Enabled || ptt != VoiceChat.PushToTalk) { VoiceChat.Enabled = vc; VoiceChat.PushToTalk = ptt; VoiceChat.Save(); }
            bool tags = Switch("Name tags", "Names above the other players.", ShowNameTags);
            bool ov = Switch("Chat on screen", "Recent messages bottom left.", ShowChatOverlay);
            bool to = Switch("Notifications", "Joins, leaves, saves top right.", ShowToasts);
            if (tags != ShowNameTags || ov != ShowChatOverlay || to != ShowToasts) { ShowNameTags = tags; ShowChatOverlay = ov; ShowToasts = to; SaveUiSettings(); }
            GUILayout.EndVertical();
            GUILayout.Space(12);
            GUILayout.BeginVertical(sCard);
            GUILayout.Label("Keys", sH2);
            GUILayout.Label("F9  this window      F8  quick chat      V  push to talk", sMuted);
            GUILayout.EndVertical();
        }

        bool Switch(string title, string desc, bool on)
        {
            GUILayout.BeginHorizontal(GUILayout.Height(46));
            GUILayout.BeginVertical();
            GUILayout.Label(title, sBody);
            GUILayout.Label(desc, sSmall);
            GUILayout.EndVertical();
            GUILayout.FlexibleSpace();
            var r = GUILayoutUtility.GetRect(56, 28, GUILayout.Width(56), GUILayout.Height(28));
            var tc = on ? Accent : new Color(0.28f, 0.29f, 0.32f, 1f);
            GUI.DrawTexture(new Rect(r.x, r.y + 4, 56, 24), Round14(tc));
            Dot(new Rect(on ? r.x + 34 : r.x + 4, r.y + 7, 18, 18), Color.white);
            if (GUI.Button(r, "", GUIStyle.none)) on = !on;
            GUILayout.EndHorizontal();
            GUILayout.Space(4);
            return on;
        }

        static readonly Dictionary<Color, Texture2D> pills = new Dictionary<Color, Texture2D>();
        static Texture2D Round14(Color c) { Texture2D t; if (!pills.TryGetValue(c, out t)) pills[c] = t = Round(c, 12); return t; }

        static string UiFile { get { return Path.Combine(Application.persistentDataPath, "MSCCoop_ui.txt"); } }
        static void SaveUiSettings() { try { File.WriteAllText(UiFile, (ShowNameTags ? "1" : "0") + (ShowChatOverlay ? "1" : "0") + (ShowToasts ? "1" : "0")); } catch { } }
        static void LoadUiSettings()
        {
            try { if (!File.Exists(UiFile)) return; var s = File.ReadAllText(UiFile); ShowNameTags = s[0] == '1'; ShowChatOverlay = s[1] == '1'; ShowToasts = s[2] == '1'; } catch { }
        }
        void Start() { LoadUiSettings(); }

        // developer probes: open the window on a tab
        public void DevShow(int t) { tab = t; SetUi(true); }
        public void DevHide() { SetUi(false); }
    }
}
