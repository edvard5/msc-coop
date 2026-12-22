using System;
using System.Collections.Generic;
using System.IO;
using Steamworks;
using UnityEngine;

namespace MSCCoop
{
    public enum Msg : byte { Hello = 1, PlayerState = 2, Chat = 3, VehicleState = 4, VehicleRelease = 5 }

    public class Member
    {
        public CSteamID Id;
        public string Name = "?";
        public string Version;
        public bool IsHost, IsMe;
    }

    // Steam lobby + P2P transport. Everyone sends to everyone (small groups), host = lobby owner.
    public class Net
    {
        public const int MaxPlayers = 8;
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
        Callback<LobbyCreated_t> cbCreated;
        Callback<LobbyEnter_t> cbEnter;
        Callback<LobbyChatUpdate_t> cbChat;
        Callback<GameLobbyJoinRequested_t> cbJoinReq;
        Callback<P2PSessionRequest_t> cbP2P;
        Callback<LobbyDataUpdate_t> cbData;
        readonly byte[] buf = new byte[64 * 1024];
        float nextHello, nextMemberRefresh;
        readonly Dictionary<Msg, Action<Member, BinaryReader>> handlers = new Dictionary<Msg, Action<Member, BinaryReader>>();
        string pendingJoin;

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
                if (IsMember(p.m_steamIDRemote)) SteamNetworking.AcceptP2PSessionWithUser(p.m_steamIDRemote);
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

        void JoinId(CSteamID id)
        {
            if (InLobby) Leave();
            Status = "Joining...";
            SteamMatchmaking.JoinLobby(id);
        }

        public void Leave()
        {
            if (InLobby) SteamMatchmaking.LeaveLobby(lobby);
            foreach (var m in Members) if (!m.IsMe) SteamNetworking.CloseP2PSessionWithUser(m.Id);
            lobby = CSteamID.Nil;
            Members.Clear();
            try { SteamFriends.ClearRichPresence(); } catch { }
            Status = "Not connected";
            core.Chat("* left the lobby");
            core.players.Clear();
            core.vehicles.Clear();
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
            if (ver != "" && ver != Core.Version) core.Chat("* the host has MSC Co-op " + ver + ", you have " + Core.Version + ". Update both through the launcher.");
            try { SteamFriends.SetRichPresence("connect", "+connect_lobby " + lobby.m_SteamID); } catch { }
            Status = IsHost ? "Hosting" : "Connected";
            RefreshMembers();
            nextHello = 0;
            core.Chat("* joined lobby " + LobbyCode);
            Log.Info("entered lobby " + lobby.m_SteamID + " host=" + IsHost);
        }

        void RefreshMembers()
        {
            if (!InLobby) return;
            var owner = SteamMatchmaking.GetLobbyOwner(lobby);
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
                if (!now.Contains(old)) { core.Chat("* " + old.Name + " left"); core.players.Remove(old.Id); core.vehicles.OnMemberLeft(old.Id); SteamNetworking.CloseP2PSessionWithUser(old.Id); }
            Members.Clear(); Members.AddRange(now);
            if (InLobby) Status = IsHost ? "Hosting" : "Connected";
        }

        bool IsMember(CSteamID id) { return Members.Exists(m => m.Id == id); }
        public Member Find(CSteamID id) { return Members.Find(m => m.Id == id); }

        // ---------------- traffic ----------------
        public void Update()
        {
            if (!SteamReady) { if (Time.frameCount % 30 == 0) TryInitSteam(); return; }
            if (!InLobby) return;
            if (Time.realtimeSinceStartup > nextMemberRefresh) { nextMemberRefresh = Time.realtimeSinceStartup + 2f; RefreshMembers(); }
            if (Time.realtimeSinceStartup > nextHello)
            {
                nextHello = Time.realtimeSinceStartup + 5f;
                var w = Writer(Msg.Hello); w.Write(Core.Version); w.Write(SteamFriends.GetPersonaName()); SendAll(w, true);
            }
            uint size;
            while (SteamNetworking.IsP2PPacketAvailable(out size, Channel))
            {
                uint read; CSteamID from;
                if (!SteamNetworking.ReadP2PPacket(buf, (uint)buf.Length, out read, out from, Channel)) break;
                var m = Find(from);
                if (m == null || m.IsMe || read == 0) continue;
                try
                {
                    using (var r = new BinaryReader(new MemoryStream(buf, 0, (int)read)))
                    {
                        var type = (Msg)r.ReadByte();
                        Action<Member, BinaryReader> h;
                        if (handlers.TryGetValue(type, out h)) h(m, r);
                    }
                }
                catch (Exception e) { Log.Error("packet from " + m.Name, e); }
            }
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
            var mode = reliable ? EP2PSend.k_EP2PSendReliable : EP2PSend.k_EP2PSendUnreliableNoDelay;
            foreach (var m in Members)
                if (!m.IsMe) SteamNetworking.SendP2PPacket(m.Id, data, len, mode, Channel);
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
