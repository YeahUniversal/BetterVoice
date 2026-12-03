using System;
using System.Collections.Generic;
using System.Reflection;
using Dissonance.Integrations.Unity_NFGO;
using Dissonance.Networking;
using HarmonyLib;
using Steamworks;
using Steamworks.Data;
using UnityEngine;

namespace BetterVoice.Networking;

internal sealed class SteamP2PVoiceManager : MonoBehaviour
{
    private const byte PacketTypeHello = 0x01;
    private const byte PacketTypeDissonance = 0x02;
    private const float LobbyScanIntervalSeconds = 1.5f;
    private const float RetryBackoffSeconds = 6.0f;
    private const int MaxConnectRetriesPerPeer = 2;

    // Facepunch.Steamworks ConnectionInfo.Identity erroneously returns `address` instead of `identity`.
    private static readonly FieldInfo ConnectionInfoIdentityField =
        AccessTools.Field(typeof(ConnectionInfo), "identity");

    private static readonly FieldInfo ConnectionInfoEndDebugField =
        AccessTools.Field(typeof(ConnectionInfo), "endDebug");

    private static SteamId GetRealRemoteSteamId(in ConnectionInfo info)
    {
        if (ConnectionInfoIdentityField != null &&
            ConnectionInfoIdentityField.GetValue(info) is NetIdentity realIdentity)
        {
            if (realIdentity.SteamId.Value != 0)
            {
                return realIdentity.SteamId;
            }
        }
        return info.Identity.SteamId;
    }

    private static string GetEndDebug(in ConnectionInfo info)
    {
        try
        {
            return ConnectionInfoEndDebugField?.GetValue(info) as string ?? string.Empty;
        }
        catch
        {
            return string.Empty;
        }
    }

    internal static SteamP2PVoiceManager Instance { get; private set; }

    private sealed class OutgoingPeerState
    {
        public SteamId SteamId;
        public VoiceConnectionManager Manager;
        public int Attempts;
        public float NextAttemptTime;
        public bool IsConnected => Manager != null && Manager.Connected;
        public bool IsConnecting => Manager != null && Manager.Connecting && !Manager.Connected;
    }

    private struct HelloInfo
    {
        public SteamId SteamId;
        public uint SessionId;
        public ushort DissonanceId;
    }

    private sealed class VoiceSocketManager : SocketManager
    {
        public override void OnConnecting(Connection connection, ConnectionInfo info)
        {
            SteamId remoteId = GetRealRemoteSteamId(info);
            if (!IsSteamIdInCurrentLobby(remoteId))
            {
                if (Plugin.LogP2PEvents.Value)
                {
                    Plugin.Logger.LogWarning($"Rejected P2P voice connection from {remoteId} (not in current lobby).");
                }
                connection.Close(linger: false, 0, "Not in lobby");
                return;
            }

            connection.Accept();
            if (!Connecting.Contains(connection))
            {
                Connecting.Add(connection);
            }
        }

        public override void OnConnected(Connection connection, ConnectionInfo info)
        {
            base.OnConnected(connection, info);
            Instance?.OnIncomingConnected(connection, GetRealRemoteSteamId(info));
        }

        public override void OnDisconnected(Connection connection, ConnectionInfo info)
        {
            base.OnDisconnected(connection, info);
            Instance?.OnConnectionClosed(connection.Id, GetRealRemoteSteamId(info), isOutgoing: false, info.EndReason, GetEndDebug(info));
        }

        public override void OnMessage(Connection connection, NetIdentity identity, IntPtr data, int size, long messageNum, long recvTime, int channel)
        {
            Instance?.HandleRawMessage(connection, identity.SteamId, data, size);
        }
    }

    private sealed class VoiceConnectionManager : ConnectionManager
    {
        public SteamId TargetSteamId;
        private bool _disconnectNotified;

        public override void OnConnected(ConnectionInfo info)
        {
            base.OnConnected(info);
            _disconnectNotified = false;
            SteamId realId = GetRealRemoteSteamId(info);
            SteamId peerId = TargetSteamId.Value != 0 ? TargetSteamId : realId;
            Instance?.OnOutgoingConnected(Connection, peerId);
        }

        public override void OnDisconnected(ConnectionInfo info)
        {
            base.OnDisconnected(info);
            if (_disconnectNotified)
            {
                return;
            }
            _disconnectNotified = true;
            SteamId realId = GetRealRemoteSteamId(info);
            SteamId peerId = TargetSteamId.Value != 0 ? TargetSteamId : realId;
            Instance?.OnConnectionClosed(Connection.Id, peerId, isOutgoing: true, info.EndReason, GetEndDebug(info));
        }

        public override void OnMessage(IntPtr data, int size, long messageNum, long recvTime, int channel)
        {
            SteamId peerId = TargetSteamId.Value != 0 ? TargetSteamId : GetRealRemoteSteamId(ConnectionInfo);
            Instance?.HandleRawMessage(Connection, peerId, data, size);
        }
    }

    private VoiceSocketManager _listenSocket;
    private int _activePort = -1;
    private ulong _activeLobbyId;
    private float _nextLobbyScanTime;

    private NfgoClient _activeClient;
    private bool _hasDissonanceSession;
    private uint _currentSessionId;
    private ushort _currentLocalId;

    private readonly Dictionary<ulong, OutgoingPeerState> _outgoingBySteamId = new();
    private readonly Dictionary<ulong, Connection> _incomingBySteamId = new();
    private readonly Dictionary<uint, HelloInfo> _helloByConnId = new();
    private readonly Dictionary<ushort, Connection> _dissonanceIdToConn = new();
    private readonly List<ClientInfo<NfgoConn?>> _relayFallbackScratch = new();

    private byte[] _sendScratch = new byte[2048];
    private byte[] _recvScratch = new byte[2048];

    internal static void EnsureInitialized()
    {
        if (Instance != null)
        {
            return;
        }

        var go = new GameObject("BetterVoice_SteamP2PManager")
        {
            hideFlags = HideFlags.HideAndDontSave
        };
        DontDestroyOnLoad(go);
        Instance = go.AddComponent<SteamP2PVoiceManager>();
    }

    private void Awake()
    {
        if (Instance != null && Instance != this)
        {
            Destroy(gameObject);
            return;
        }
        Instance = this;
    }

    private void OnDestroy()
    {
        ShutdownP2P();
        if (Instance == this)
        {
            Instance = null;
        }
    }

    internal void OnConfigChanged()
    {
        if (!Plugin.EnableSteamP2PVoice.Value)
        {
            ShutdownP2P();
        }
        else
        {
            _nextLobbyScanTime = 0f;
        }
    }

    internal void OnPortChanged()
    {
        ShutdownP2P();
        _nextLobbyScanTime = 0f;
    }

    internal void ForceRefreshConnections()
    {
        ShutdownP2P();
        _nextLobbyScanTime = 0f;
        if (Plugin.LogP2PEvents.Value)
        {
            Plugin.Logger.LogInfo("P2P peer refresh requested.");
        }
    }

    internal void OnClientConnected(NfgoClient client)
    {
        _activeClient = client;
        _nextLobbyScanTime = 0f;
    }

    internal void OnClientDisconnected(NfgoClient client)
    {
        if (_activeClient == client)
        {
            ClearDissonanceSession();
            _activeClient = null;
        }
    }

    internal void SetDissonanceSession(NfgoClient client, uint sessionId, ushort localId)
    {
        _activeClient = client;
        _currentSessionId = sessionId;
        _currentLocalId = localId;
        _hasDissonanceSession = true;

        RebuildDissonanceBindingsFromHellos();
        BroadcastHelloToAllConnected();

        if (Plugin.LogP2PEvents.Value)
        {
            Plugin.Logger.LogInfo($"Dissonance session ready: Session={sessionId}, LocalId={localId}");
        }
    }

    internal void ClearDissonanceSession()
    {
        _hasDissonanceSession = false;
        _currentSessionId = 0;
        _currentLocalId = 0;
        _dissonanceIdToConn.Clear();
    }

    internal void OnLobbyLeftOrDisconnected()
    {
        ClearDissonanceSession();
        _activeClient = null;
        ShutdownP2P();
    }

    private void Update()
    {
        if (!Plugin.EnableSteamP2PVoice.Value || !IsSteamLobbyActive(out var lobby))
        {
            if (_listenSocket != null || _outgoingBySteamId.Count > 0)
            {
                ShutdownP2P();
            }
            return;
        }

        if (_activeLobbyId != lobby.Id.Value || _activePort != Plugin.P2PVirtualPort.Value)
        {
            ShutdownP2P();
            _activeLobbyId = lobby.Id.Value;
            StartListenSocket();
            _nextLobbyScanTime = 0f;
        }
        else if (_listenSocket == null)
        {
            StartListenSocket();
        }

        PollMessages();

        if (Time.unscaledTime >= _nextLobbyScanTime)
        {
            _nextLobbyScanTime = Time.unscaledTime + LobbyScanIntervalSeconds;
            SyncLobbyPeers(lobby);
        }
    }

    private void StartListenSocket()
    {
        if (!SteamClient.IsValid)
        {
            return;
        }

        int port = Plugin.P2PVirtualPort.Value;
        try
        {
            _listenSocket = SteamNetworkingSockets.CreateRelaySocket<VoiceSocketManager>(port);
            _activePort = port;
            if (Plugin.LogP2PEvents.Value)
            {
                Plugin.Logger.LogInfo($"Opened Steam SDR P2P voice socket on virtual port {port}.");
            }
        }
        catch (Exception ex)
        {
            Plugin.Logger.LogWarning($"Failed to open Steam SDR P2P voice socket on port {port}: {ex.Message}");
            _listenSocket = null;
            _activePort = -1;
        }
    }

    private void PollMessages()
    {
        try
        {
            _listenSocket?.Receive(64);
        }
        catch (Exception ex)
        {
            if (Plugin.LogP2PEvents.Value)
            {
                Plugin.Logger.LogWarning($"P2P listen socket Receive error: {ex.Message}");
            }
        }

        if (_outgoingBySteamId.Count == 0)
        {
            return;
        }

        foreach (var kvp in _outgoingBySteamId)
        {
            var mgr = kvp.Value.Manager;
            if (mgr == null || !mgr.Connected)
            {
                continue;
            }

            try
            {
                mgr.Receive(64);
            }
            catch (Exception ex)
            {
                if (Plugin.LogP2PEvents.Value)
                {
                    Plugin.Logger.LogWarning($"P2P outgoing Receive error ({kvp.Key}): {ex.Message}");
                }
            }
        }
    }

    private void SyncLobbyPeers(Lobby lobby)
    {
        if (!SteamClient.IsValid)
        {
            return;
        }

        ulong localSteamId = SteamClient.SteamId.Value;
        var currentMembers = new HashSet<ulong>();

        foreach (Friend member in lobby.Members)
        {
            ulong memberId = member.Id.Value;
            if (memberId == 0 || memberId == localSteamId)
            {
                continue;
            }

            currentMembers.Add(memberId);
			
            if (localSteamId < memberId)
            {
                EnsureOutgoingConnection(member.Id);
            }
        }

        // Clean up peers who left the Steam lobby
        var toRemoveOutgoing = new List<ulong>();
        foreach (var kvp in _outgoingBySteamId)
        {
            if (!currentMembers.Contains(kvp.Key))
            {
                toRemoveOutgoing.Add(kvp.Key);
            }
        }

        foreach (ulong id in toRemoveOutgoing)
        {
            CloseOutgoingPeer(id);
        }

        var toRemoveIncoming = new List<ulong>();
        foreach (var kvp in _incomingBySteamId)
        {
            if (!currentMembers.Contains(kvp.Key))
            {
                toRemoveIncoming.Add(kvp.Key);
            }
        }

        foreach (ulong id in toRemoveIncoming)
        {
            if (_incomingBySteamId.TryGetValue(id, out var conn))
            {
                RemoveConnectionMappings(conn.Id);
                TryCloseConnection(conn);
                _incomingBySteamId.Remove(id);
            }
        }
    }

    private void EnsureOutgoingConnection(SteamId peerId)
    {
        if (_incomingBySteamId.ContainsKey(peerId.Value))
        {
            return;
        }

        if (!_outgoingBySteamId.TryGetValue(peerId.Value, out var state))
        {
            state = new OutgoingPeerState { SteamId = peerId };
            _outgoingBySteamId[peerId.Value] = state;
        }

        if (state.IsConnected || state.IsConnecting)
        {
            return;
        }

        if (state.Attempts >= MaxConnectRetriesPerPeer || Time.unscaledTime < state.NextAttemptTime)
        {
            return;
        }

        try
        {
            state.Attempts++;
            state.NextAttemptTime = Time.unscaledTime + RetryBackoffSeconds;
            var mgr = SteamNetworkingSockets.ConnectRelay<VoiceConnectionManager>(peerId, _activePort);
            mgr.TargetSteamId = peerId;
            state.Manager = mgr;

            if (Plugin.LogP2PEvents.Value)
            {
                Plugin.Logger.LogInfo($"Connecting Steam SDR P2P voice to {peerId} (attempt {state.Attempts}/{MaxConnectRetriesPerPeer}).");
            }
        }
        catch (Exception ex)
        {
            if (Plugin.LogP2PEvents.Value)
            {
                Plugin.Logger.LogWarning($"ConnectRelay failed for {peerId}: {ex.Message}");
            }
            state.Manager = null;
        }
    }

    private void OnIncomingConnected(Connection conn, SteamId peerId)
    {
        if (peerId.Value != 0)
        {
            if (_incomingBySteamId.TryGetValue(peerId.Value, out var oldConn) && oldConn.Id != conn.Id)
            {
                RemoveConnectionMappings(oldConn.Id);
                TryCloseConnection(oldConn);
            }
            _incomingBySteamId[peerId.Value] = conn;
        }

        if (_hasDissonanceSession)
        {
            SendHello(conn);
        }

        if (Plugin.LogP2PEvents.Value)
        {
            Plugin.Logger.LogInfo($"Accepted incoming P2P voice connection from {peerId} (ConnId={conn.Id}).");
        }
    }

    private void OnOutgoingConnected(Connection conn, SteamId peerId)
    {
        if (_outgoingBySteamId.TryGetValue(peerId.Value, out var state))
        {
            state.Attempts = 0;
        }

        if (_hasDissonanceSession)
        {
            SendHello(conn);
        }

        if (Plugin.LogP2PEvents.Value)
        {
            Plugin.Logger.LogInfo($"Established outgoing P2P voice connection to {peerId} (ConnId={conn.Id}).");
        }
    }

    private void OnConnectionClosed(uint connId, SteamId peerId, bool isOutgoing, NetConnectionEnd endReason, string endDebug)
    {
        RemoveConnectionMappings(connId);

        bool closedTracked = false;
        if (isOutgoing)
        {
            if (_outgoingBySteamId.TryGetValue(peerId.Value, out var state) &&
                state.Manager != null &&
                state.Manager.Connection.Id == connId)
            {
                var connToClose = state.Manager.Connection;
                state.Manager = null;
                TryCloseConnection(connToClose);
                closedTracked = true;
            }
        }
        else if (peerId.Value != 0 &&
                 _incomingBySteamId.TryGetValue(peerId.Value, out var existing) &&
                 existing.Id == connId)
        {
            _incomingBySteamId.Remove(peerId.Value);
            closedTracked = true;
        }

        if (closedTracked && Plugin.LogP2PEvents.Value)
        {
            Plugin.Logger.LogInfo($"Closed P2P voice connection (SteamId={peerId}, ConnId={connId}, Reason={endReason} {endDebug}).");
        }
    }

    private void RemoveConnectionMappings(uint connId)
    {
        if (_helloByConnId.TryGetValue(connId, out var hello))
        {
            if (_dissonanceIdToConn.TryGetValue(hello.DissonanceId, out var mapped) && mapped.Id == connId)
            {
                _dissonanceIdToConn.Remove(hello.DissonanceId);
            }
            _helloByConnId.Remove(connId);
        }
    }

    private void BroadcastHelloToAllConnected()
    {
        if (!_hasDissonanceSession)
        {
            return;
        }

        foreach (var kvp in _incomingBySteamId)
        {
            SendHello(kvp.Value);
        }

        foreach (var kvp in _outgoingBySteamId)
        {
            if (kvp.Value.IsConnected)
            {
                SendHello(kvp.Value.Manager.Connection);
            }
        }
    }

    private void SendHello(Connection conn)
    {
        if (!SteamClient.IsValid || conn.Id == 0)
        {
            return;
        }

        byte[] msg = new byte[7];
        msg[0] = PacketTypeHello;
        uint session = _currentSessionId;
        msg[1] = (byte)(session & 0xFF);
        msg[2] = (byte)((session >> 8) & 0xFF);
        msg[3] = (byte)((session >> 16) & 0xFF);
        msg[4] = (byte)((session >> 24) & 0xFF);
        ushort localId = _currentLocalId;
        msg[5] = (byte)(localId & 0xFF);
        msg[6] = (byte)((localId >> 8) & 0xFF);

        try
        {
            conn.SendMessage(msg, SendType.Reliable);
        }
        catch (Exception ex)
        {
            if (Plugin.LogP2PEvents.Value)
            {
                Plugin.Logger.LogWarning($"Failed to send P2P Hello on ConnId={conn.Id}: {ex.Message}");
            }
        }
    }

    private unsafe void HandleRawMessage(Connection conn, SteamId senderId, IntPtr data, int size)
    {
        if (size <= 1 || data == IntPtr.Zero)
        {
            return;
        }

        byte* ptr = (byte*)data.ToPointer();
        byte packetType = ptr[0];

        if (packetType == PacketTypeHello)
        {
            if (size < 7)
            {
                return;
            }

            uint session = (uint)(ptr[1] | (ptr[2] << 8) | (ptr[3] << 16) | (ptr[4] << 24));
            ushort remoteDissonanceId = (ushort)(ptr[5] | (ptr[6] << 8));

            _helloByConnId[conn.Id] = new HelloInfo
            {
                SteamId = senderId,
                SessionId = session,
                DissonanceId = remoteDissonanceId
            };

            if (_hasDissonanceSession && session == _currentSessionId)
            {
                _dissonanceIdToConn[remoteDissonanceId] = conn;
                if (Plugin.LogP2PEvents.Value)
                {
                    Plugin.Logger.LogInfo($"Bound P2P voice peer: SteamId={senderId} <-> DissonanceId={remoteDissonanceId}");
                }
            }
            return;
        }

        if (packetType == PacketTypeDissonance)
        {
            if (_activeClient == null || !_hasDissonanceSession)
            {
                return;
            }

            int payloadSize = size - 1;
            if (_recvScratch.Length < payloadSize)
            {
                _recvScratch = new byte[Math.Max(_recvScratch.Length * 2, payloadSize)];
            }

            fixed (byte* dst = _recvScratch)
            {
                Buffer.MemoryCopy(ptr + 1, dst, _recvScratch.Length, payloadSize);
            }

            _activeClient.NetworkReceivedPacket(new ArraySegment<byte>(_recvScratch, 0, payloadSize));
        }
    }

    private void RebuildDissonanceBindingsFromHellos()
    {
        _dissonanceIdToConn.Clear();
        if (!_hasDissonanceSession)
        {
            return;
        }

        foreach (var kvp in _helloByConnId)
        {
            if (kvp.Value.SessionId != _currentSessionId)
            {
                continue;
            }

            if (TryFindActiveConnection(kvp.Key, out var conn))
            {
                _dissonanceIdToConn[kvp.Value.DissonanceId] = conn;
            }
        }
    }

    private bool TryFindActiveConnection(uint connId, out Connection conn)
    {
        foreach (var kvp in _incomingBySteamId)
        {
            if (kvp.Value.Id == connId)
            {
                conn = kvp.Value;
                return true;
            }
        }

        foreach (var kvp in _outgoingBySteamId)
        {
            if (kvp.Value.IsConnected && kvp.Value.Manager.Connection.Id == connId)
            {
                conn = kvp.Value.Manager.Connection;
                return true;
            }
        }

        conn = default;
        return false;
    }

    // Routes Dissonance P2P voice packets directly to peers with verified Steam SDR tunnels.
    // Returns true if all destinations were handled via P2P (caller should skip Netcode host relay).
    // Returns false if some or all destinations remain in <paramref name="destinations"/> for host relay fallback.
    internal bool TrySendP2P(NfgoClient client, List<ClientInfo<NfgoConn?>> destinations, ArraySegment<byte> packet, bool reliable)
    {
        if (!Plugin.EnableSteamP2PVoice.Value ||
            !SteamClient.IsValid ||
            client != _activeClient ||
            !_hasDissonanceSession ||
            destinations == null ||
            destinations.Count == 0 ||
            packet.Array == null ||
            packet.Count <= 0 ||
            _dissonanceIdToConn.Count == 0)
        {
            return false;
        }

        int totalLen = packet.Count + 1;
        if (_sendScratch.Length < totalLen)
        {
            _sendScratch = new byte[Math.Max(_sendScratch.Length * 2, totalLen)];
        }

        _sendScratch[0] = PacketTypeDissonance;
        Buffer.BlockCopy(packet.Array, packet.Offset, _sendScratch, 1, packet.Count);

        SendType sendType = reliable
            ? SendType.Reliable
            : (Plugin.P2PImmediateSend.Value
                ? (SendType.Unreliable | SendType.NoNagle | SendType.NoDelay)
                : (SendType.Unreliable | SendType.NoNagle));

        _relayFallbackScratch.Clear();
        int sentP2PCount = 0;

        for (int i = 0; i < destinations.Count; i++)
        {
            var dest = destinations[i];
            if (_dissonanceIdToConn.TryGetValue(dest.PlayerId, out var conn) && conn.Id != 0)
            {
                try
                {
                    Result res = conn.SendMessage(_sendScratch, 0, totalLen, sendType);
                    if (res == Result.OK)
                    {
                        sentP2PCount++;
                        continue;
                    }
                }
                catch
                {
                    // Fall back to Netcode host relay for this peer if send failed.
                }
            }

            _relayFallbackScratch.Add(dest);
        }

        if (sentP2PCount == 0)
        {
            return false;
        }

        if (_relayFallbackScratch.Count == 0)
        {
            return true;
        }

        destinations.Clear();
        destinations.AddRange(_relayFallbackScratch);
        _relayFallbackScratch.Clear();
        return false;
    }

    private void CloseOutgoingPeer(ulong steamId)
    {
        if (_outgoingBySteamId.TryGetValue(steamId, out var state))
        {
            if (state.Manager != null)
            {
                RemoveConnectionMappings(state.Manager.Connection.Id);
                TryCloseConnection(state.Manager.Connection);
                state.Manager = null;
            }
            _outgoingBySteamId.Remove(steamId);
        }
    }

    private void ShutdownP2P()
    {
        _dissonanceIdToConn.Clear();
        _helloByConnId.Clear();

        foreach (var kvp in _outgoingBySteamId)
        {
            if (kvp.Value.Manager != null)
            {
                TryCloseConnection(kvp.Value.Manager.Connection);
                kvp.Value.Manager = null;
            }
        }
        _outgoingBySteamId.Clear();

        foreach (var kvp in _incomingBySteamId)
        {
            TryCloseConnection(kvp.Value);
        }
        _incomingBySteamId.Clear();

        if (_listenSocket != null)
        {
            try
            {
                if (SteamClient.IsValid)
                {
                    _listenSocket.Close();
                }
            }
            catch
            {
                // Ignore during shutdown
            }
            _listenSocket = null;
        }

        _activePort = -1;
        _activeLobbyId = 0;
    }

    private static void TryCloseConnection(Connection conn)
    {
        if (!SteamClient.IsValid || conn.Id == 0)
        {
            return;
        }

        try
        {
            conn.Close(linger: false, 0, "BetterVoice closing");
        }
        catch
        {
            // Ignore during Steam teardown
        }
    }

    private static bool IsSteamLobbyActive(out Lobby lobby)
    {
        if (SteamClient.IsValid &&
            GameNetworkManager.Instance != null &&
            !GameNetworkManager.Instance.disableSteam &&
            GameNetworkManager.Instance.currentLobby.HasValue)
        {
            lobby = GameNetworkManager.Instance.currentLobby.Value;
            return true;
        }

        lobby = default;
        return false;
    }

    private static bool IsSteamIdInCurrentLobby(SteamId remoteId)
    {
        if (remoteId.Value == 0 || !IsSteamLobbyActive(out var lobby))
        {
            return false;
        }

        foreach (Friend member in lobby.Members)
        {
            if (member.Id.Value == remoteId.Value)
            {
                return true;
            }
        }

        return false;
    }
}
