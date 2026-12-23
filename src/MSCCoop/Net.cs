using System;
using System.Collections.Generic;
using System.IO;
using Steamworks;
using UnityEngine;

namespace MSCCoop
{
    public enum Msg : byte { Hello = 1, PlayerState = 2, Chat = 3, VehicleState = 4, VehicleRelease = 5, SaveRequest = 6, SaveChunk = 7, ItemState = 8, ItemRest = 9, ItemClaim = 10, ItemSnapRequest = 11, ItemSnap = 12, WorldState = 13, PartAssemble = 14, PartRemove = 15, VehicleSnap = 16, Appearance = 17, BoltStep = 18, Voice = 19, Interact = 20, VoiceData = 21, Money = 22, ItemGone = 23, HostState = 24, TimeSkip = 25, NpcState = 26, ItemVar = 27, ItemActive = 28, Spawn = 29, Ping = 30, Pong = 31, Kick = 32, ItemReconcile = 33, DoorState = 34, DoorSnap = 35, ItemJoint = 36, PlayerPee = 37, PlayerDied = 38, SpawnerAllowed = 39, DevSpawn = 40, HostEnded = 41, ChargerAttach = 42, PlayerHelmet = 43, VehicleSpawn = 44, VehicleSpawnAsk = 45, Seat = 46, FluidLevel = 47, PumpUse = 48, PumpCounter = 49 }

    public class Member
    {
        public CSteamID Id;
        public string Name = "?";
        public string Version;
        public bool IsHost, IsMe;
        public int sent, recv; // traffic counters for the log
        public int PingMs = -1;
    }

    // Steam lobby + P2P transport. Everyone sends to everyone (small groups), host = lobby owner.
    public class Net
    {
        public const int MaxPlayers = 8;
        public const int MaxUnreliable = 1150;
        const int Channel = 0;
        readonly Core core;
        public bool SteamReady { get; private set; }
        public bool InLobby { get { return lobby.IsValid() && lobby.m_SteamID != 0; } }
        public CSteamID Me { get; private set; }
        public string Status = "Not connected";
        public string LobbyCode { get { return InLobby ? Code.Encode(lobby.m_SteamID) : ""; } }
        public readonly List<Member> Members = new List<Member>();
        public bool IsHost { get { return InLobby && SteamMatchmaking.GetLobbyOwner(lobby) == Me; } }

        CSteamID lobby = CSteamID.Nil;
        public CSteamID Lobby { get { return lobby; } }
        public CSteamID HostId { get { return InLobby ? SteamMatchmaking.GetLobbyOwner(lobby) : Me; } }
        Callback<LobbyCreated_t> cbCreated;
        Callback<LobbyEnter_t> cbEnter;
        Callback<LobbyChatUpdate_t> cbChat;
        Callback<GameLobbyJoinRequested_t> cbJoinReq;
        Callback<P2PSessionRequest_t> cbP2P;
        Callback<LobbyDataUpdate_t> cbData;
        byte[] buf = new byte[64 * 1024];
        float nextStats, nextPing;
        float nextHello, nextMemberRefresh;
        readonly Dictionary<Msg, Action<Member, BinaryReader>> handlers = new Dictionary<Msg, Action<Member, BinaryReader>>();
        string pendingJoin;
        CSteamID pendingJoinId = CSteamID.Nil;

        public void OnMainMenu()
        {
            if (pendingJoinId.m_SteamID != 0) { var id = pendingJoinId; pendingJoinId = CSteamID.Nil; JoinId(id); }
        }

        public Net(Core core)
        {
            this.core = core;
            var args = Environment.GetCommandLineArgs();
            int i = Array.IndexOf(args, "+connect_lobby");
            if (i >= 0 && i + 1 < args.Length) pendingJoin = args[i + 1];
            On(Msg.Hello, (m, r) =>
            {
                m.Version = r.ReadString(); r.ReadString();
                if (m.Version != Core.Version) core.Chat("* " + m.Name + " has MSC Co-op " + m.Version + " (you: " + Core.Version + "). Update both through the launcher.");
            });
            On(Msg.Chat, (m, r) => core.Chat(m.Name + ": " + r.ReadString()));
            // round trip time, shown in the F9 player list
            On(Msg.Ping, (m, r) => { float t = r.ReadSingle(); var w = Writer(Msg.Pong); w.Write(t); SendTo(m.Id, w, false); });
            On(Msg.Pong, (m, r) => { float t = r.ReadSingle(); int ms = (int)((Time.realtimeSinceStartup - t) * 1000f); m.PingMs = m.PingMs < 0 ? ms : (m.PingMs * 3 + ms) / 4; });
            // the host removed us from the lobby
            On(Msg.Kick, (m, r) => { if (!m.IsHost) return; core.Chat("* " + m.Name + " removed you from the lobby"); Leave(); });
        }

        public void On(Msg type, Action<Member, BinaryReader> h) { handlers[type] = h; }

        bool TryInitSteam()
        {
            try
            {
                Me = SteamUser.GetSteamID();
                if (Me.m_SteamID == 0) return false;
            }
            catch { return false; }
            cbCreated = Callback<LobbyCreated_t>.Create(OnCreated);
            cbEnter = Callback<LobbyEnter_t>.Create(OnEnter);
            cbChat = Callback<LobbyChatUpdate_t>.Create(p => RefreshMembers());
            cbData = Callback<LobbyDataUpdate_t>.Create(p => RefreshMembers());
            cbJoinReq = Callback<GameLobbyJoinRequested_t>.Create(p => JoinId(p.m_steamIDLobby));
            cbP2P = Callback<P2PSessionRequest_t>.Create(p =>
            {
                // check the lobby itself: our member list may not have caught up with a new player yet
                bool ok = InLobbyNow(p.m_steamIDRemote);
                Log.Info("p2p request from " + p.m_steamIDRemote.m_SteamID + (ok ? " accepted" : " ignored (not in our lobby)"));
                if (ok) SteamNetworking.AcceptP2PSessionWithUser(p.m_steamIDRemote);
            });
            SteamReady = true;
            Log.Info("steam ready, me=" + Me.m_SteamID);
            if (pendingJoin != null) { Join(pendingJoin); pendingJoin = null; }
            return true;
        }

        // ---------------- lobby ----------------
        public void Host()
        {
            Status = "Creating lobby...";
            SteamMatchmaking.CreateLobby(ELobbyType.k_ELobbyTypeFriendsOnly, MaxPlayers);
        }

        public void Join(string code)
        {
            ulong id;
            code = (code ?? "").Trim();
            if (!Code.TryDecode(code, out id) && !ulong.TryParse(code, out id)) { Status = "That code is not valid"; return; }
            JoinId(new CSteamID(id));
        }

        // the joiner's world got out of step (a car half assembled differently): load the host's world again, fresh.
        // Leave, back to the main menu, and join the same lobby again: the host saves and sends its world as on any join.
        public void Resync()
        {
            if (!InLobby || IsHost || !core.InGame) return;
            var id = lobby;
            Leave();
            pendingJoinId = id;
            core.Toast("Loading the host's world again...");
            Log.Info("resync: rejoining " + id.m_SteamID);
            Application.LoadLevel("MainMenu");
        }

        void JoinId(CSteamID id)
        {
            if (core.InGame)
            {
                // joining loads the host's save, so it has to start from the main menu
                pendingJoinId = id;
                core.Chat("* to join, quit to the main menu; you will join automatically there");
                Status = "Quit to the main menu to join";
                return;
            }
            if (InLobby) Leave();
            Status = "Joining...";
            SteamMatchmaking.JoinLobby(id);
        }

        public void Leave()
        {
            if (InLobby) SteamMatchmaking.LeaveLobby(lobby);
            if (core != null && core.spawner != null) core.spawner.OnLeft();
            foreach (var m in Members) if (!m.IsMe) SteamNetworking.CloseP2PSessionWithUser(m.Id);
            lobby = CSteamID.Nil; hostAtJoin = CSteamID.Nil;
            Members.Clear();
            try { SteamFriends.ClearRichPresence(); } catch { }
            Status = "Not connected";
            core.save.Cancel();
            if (!core.InGame) core.save.RestoreOwn(); // in the game it is restored when the game quits
            core.Chat("* left the lobby");
            core.players.Clear();
            core.vehicles.Clear();
            core.items.Clear();
        }

        public void Kick(Member m)
        {
            if (!IsHost || m.IsMe) return;
            var w = Writer(Msg.Kick); SendTo(m.Id, w, true);
            core.Chat("* removed " + m.Name + " from the lobby");
        }

        public void InviteOverlay() { if (InLobby) SteamFriends.ActivateGameOverlayInviteDialog(lobby); }

        void OnCreated(LobbyCreated_t p)
        {
            if (p.m_eResult != EResult.k_EResultOK) { Status = "Could not create lobby: " + p.m_eResult; return; }
            var id = new CSteamID(p.m_ulSteamIDLobby);
            SteamMatchmaking.SetLobbyData(id, "msccoop", Core.Version);
            SteamMatchmaking.SetLobbyData(id, "name", SteamFriends.GetPersonaName());
            core.Chat("* lobby created, code " + Code.Encode(id.m_SteamID) + " (copied)");
            CopyCode(id);
            Log.Info("lobby created " + id.m_SteamID);
            if (!core.InGame) core.LoadGame("Loading your save..."); // host plays from their own save
        }

        static void CopyCode(CSteamID id)
        {
            try { typeof(GUIUtility).GetProperty("systemCopyBuffer", System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Public).SetValue(null, Code.Encode(id.m_SteamID), null); } catch { }
        }

        void OnEnter(LobbyEnter_t p)
        {
            if (p.m_EChatRoomEnterResponse != (uint)EChatRoomEnterResponse.k_EChatRoomEnterResponseSuccess)
            {
                Status = "Could not join (" + (EChatRoomEnterResponse)p.m_EChatRoomEnterResponse + ")";
                return;
            }
            lobby = new CSteamID(p.m_ulSteamIDLobby);
            string ver = SteamMatchmaking.GetLobbyData(lobby, "msccoop");
            if (ver != "" && ver != Core.Version && SteamMatchmaking.GetLobbyOwner(lobby) != Me)
            {
                // even small differences change what is sent: only the exact same version joins
                core.Chat("* the host has MSC Co-op " + ver + " and you have " + Core.Version + ": both need the same version. Restart the launcher to update.");
                core.Toast("Can't join: the host has " + ver + ", you have " + Core.Version + ". Restart the launcher (it updates), and ask the host to do the same.");
                Leave();
                Status = "Version mismatch (host " + ver + ")";
                return;
            }
            try { SteamFriends.SetRichPresence("connect", "+connect_lobby " + lobby.m_SteamID); } catch { }
            Status = IsHost ? "Hosting" : "Connected";
            hostAtJoin = SteamMatchmaking.GetLobbyOwner(lobby);
            RefreshMembers();
            nextHello = 0;
            core.Chat("* joined lobby " + LobbyCode);
            Log.Info("entered lobby " + lobby.m_SteamID + " host=" + IsHost);
            if (!IsHost) core.save.Request(SteamMatchmaking.GetLobbyOwner(lobby));
        }

        CSteamID hostAtJoin = CSteamID.Nil;

        static bool SameMinor(string a, string b)
        {
            var x = a.Split('.'); var y = b.Split('.');
            return x.Length >= 2 && y.Length >= 2 && x[0] == y[0] && x[1] == y[1];
        }

        void RefreshMembers()
        {
            if (!InLobby) return;
            var owner = SteamMatchmaking.GetLobbyOwner(lobby);
            // the host left: Steam would make us the owner of a world that isn't ours. Leave instead.
            if (hostAtJoin.m_SteamID != 0 && hostAtJoin != Me && owner != hostAtJoin)
            {
                var hostName = SteamFriends.GetFriendPersonaName(hostAtJoin);
                Leave();
                Status = "Host left";
                core.HostGone(hostName);
                return;
            }
            int n = SteamMatchmaking.GetNumLobbyMembers(lobby);
            var now = new List<Member>();
            for (int i = 0; i < n; i++)
            {
                var id = SteamMatchmaking.GetLobbyMemberByIndex(lobby, i);
                var m = Members.Find(x => x.Id == id) ?? new Member { Id = id };
                m.Name = SteamFriends.GetFriendPersonaName(id);
                m.IsMe = id == Me;
                m.IsHost = id == owner;
                if (m.IsMe) m.Version = Core.Version;
                if (!Members.Contains(m) && !m.IsMe) { core.Chat("* " + m.Name + " joined"); nextHello = 0; }
                now.Add(m);
            }
            foreach (var old in Members)
                if (!now.Contains(old)) { core.Chat("* " + old.Name + " left"); core.players.Remove(old.Id); core.vehicles.OnMemberLeft(old.Id); core.items.OnMemberLeft(old.Id); core.playerEvents.OnMemberLeft(old.Id.m_SteamID); core.fuel.OnMemberLeft(old.Id.m_SteamID); SteamNetworking.CloseP2PSessionWithUser(old.Id); }
            Members.Clear(); Members.AddRange(now);
            if (InLobby) Status = IsHost ? "Hosting" : "Connected";
        }

        bool InLobbyNow(CSteamID id)
        {
            if (!InLobby) return false;
            int n = SteamMatchmaking.GetNumLobbyMembers(lobby);
            for (int i = 0; i < n; i++) if (SteamMatchmaking.GetLobbyMemberByIndex(lobby, i) == id) return true;
            return false;
        }
        public Member Find(CSteamID id) { return Members.Find(m => m.Id == id); }

        // ---------------- traffic ----------------
        public void Update()
        {
            if (!SteamReady) { if (Time.frameCount % 30 == 0) TryInitSteam(); return; }
            if (!InLobby) return;
            if (Time.realtimeSinceStartup > nextMemberRefresh) { nextMemberRefresh = Time.realtimeSinceStartup + 2f; RefreshMembers(); }
            if (Time.realtimeSinceStartup > nextStats) { nextStats = Time.realtimeSinceStartup + 10f; LogStats(); }
            if (Time.realtimeSinceStartup > nextPing) { nextPing = Time.realtimeSinceStartup + 2f; var w = Writer(Msg.Ping); w.Write(Time.realtimeSinceStartup); SendAll(w, false); }
            if (Time.realtimeSinceStartup > nextHello)
            {
                nextHello = Time.realtimeSinceStartup + 5f;
                var w = Writer(Msg.Hello); w.Write(Core.Version); w.Write(SteamFriends.GetPersonaName()); SendAll(w, true);
            }
            uint size;
            while (SteamNetworking.IsP2PPacketAvailable(out size, Channel))
            {
                uint read; CSteamID from;
                if (size > buf.Length) buf = new byte[size];
                if (!SteamNetworking.ReadP2PPacket(buf, (uint)buf.Length, out read, out from, Channel)) break;
                var m = Find(from);
                if (m == null && InLobbyNow(from)) { RefreshMembers(); m = Find(from); }
                if (m == null || m.IsMe || read == 0) continue;
                m.recv++;
                Dev.Packet(false, m.Name, buf, (int)read);
                Dispatch(m, buf, (int)read);
            }
        }

        public void Dispatch(Member m, byte[] data, int len)
        {
            try
            {
                using (var r = new BinaryReader(new MemoryStream(data, 0, len)))
                {
                    var type = (Msg)r.ReadByte();
                    Action<Member, BinaryReader> h;
                    if (handlers.TryGetValue(type, out h)) h(m, r);
                }
            }
            catch (Exception e) { Log.Error("packet from " + m.Name, e); }
        }

        public BinaryWriter Writer(Msg type)
        {
            var w = new BinaryWriter(new MemoryStream(256));
            w.Write((byte)type);
            return w;
        }

        public void SendAll(BinaryWriter w, bool reliable)
        {
            if (!InLobby) return;
            var ms = (MemoryStream)w.BaseStream;
            var data = ms.GetBuffer(); uint len = (uint)ms.Length;
            // Steam drops unreliable messages over 1200 bytes without a word: send those reliably instead
            var mode = reliable || len > MaxUnreliable ? EP2PSend.k_EP2PSendReliable : EP2PSend.k_EP2PSendUnreliableNoDelay;
            Dev.Packet(true, "all", data, (int)len);
            foreach (var m in Members)
                if (!m.IsMe && SteamNetworking.SendP2PPacket(m.Id, data, len, mode, Channel)) m.sent++;
        }

        public void SendTo(CSteamID to, BinaryWriter w, bool reliable)
        {
            var ms = (MemoryStream)w.BaseStream;
            Dev.Packet(true, to.m_SteamID.ToString(), ms.GetBuffer(), (int)ms.Length);
            SteamNetworking.SendP2PPacket(to, ms.GetBuffer(), (uint)ms.Length, reliable || ms.Length > MaxUnreliable ? EP2PSend.k_EP2PSendReliable : EP2PSend.k_EP2PSendUnreliableNoDelay, Channel);
        }

        void LogStats()
        {
            foreach (var m in Members)
            {
                if (m.IsMe) continue;
                P2PSessionState_t st; bool has = SteamNetworking.GetP2PSessionState(m.Id, out st);
                Log.Info("peer " + m.Name + ": sent " + m.sent + " recv " + m.recv + " in 10 s, session " + (has ? "active=" + st.m_bConnectionActive + " relay=" + st.m_bUsingRelay + " err=" + st.m_eP2PSessionError : "none"));
                m.sent = m.recv = 0;
            }
        }

        public void SendChat(string text)
        {
            if (!InLobby) { core.Chat("* not in a lobby"); return; }
            var w = Writer(Msg.Chat); w.Write(text); SendAll(w, true);
            core.Chat(SteamFriends.GetPersonaName() + ": " + text);
        }
    }

    // Lobby id <-> short code (Crockford base32 of the 64-bit id, without 0/O/1/I/L confusion)
    public static class Code
    {
        const string A = "0123456789abcdefghjkmnpqrstvwxyz";
        public static string Encode(ulong v)
        {
            var s = "";
            do { s = A[(int)(v & 31)] + s; v >>= 5; } while (v != 0);
            return s;
        }
        public static bool TryDecode(string s, out ulong v)
        {
            v = 0;
            s = s.ToLowerInvariant().Replace("o", "0").Replace("i", "1").Replace("l", "1").Replace("-", "").Replace(" ", "");
            if (s.Length == 0 || s.Length > 13) return false;
            foreach (char c in s)
            {
                int d = A.IndexOf(c);
                if (d < 0) return false;
                v = (v << 5) | (uint)d;
            }
            return v != 0;
        }
    }
}
