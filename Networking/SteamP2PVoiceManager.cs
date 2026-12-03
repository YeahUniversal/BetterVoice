using System;
using System.Collections.Generic;
using System.Reflection;
using Dissonance.Integrations.Unity_NFGO;
using Dissonance.Networking;
using GameNetcodeStuff;
using HarmonyLib;
using Steamworks;
using Steamworks.Data;
using Unity.Netcode;
using UnityEngine;

namespace BetterVoice.Networking;

internal struct P2PPeerDiagnostics
{
    public bool IsBound;
    public ulong SteamId;
    public uint ConnId;
    public int PingMs;
    public float QualityLocal;
    public float QualityRemote;
    public float OutPacketsPerSec;
    public float InPacketsPerSec;
    public int PendingUnreliableBytes;
    public long SentPackets;
    public long SendErrors;
    public long ReceivedPackets;
}

internal sealed class SteamP2PVoiceManager : MonoBehaviour
{
    private const byte PacketTypeHello = 0x01;
    private const byte PacketTypeDissonance = 0x02;
    private const float LobbyScanIntervalSeconds = 1.5f;
    private const float HelloHeartbeatIntervalSeconds = 10.0f;
    private const int MaxConsecutiveSendFailuresBeforeDrop = 10;

    private static readonly float[] RetryBackoffScheduleSeconds = { 6f, 15f, 30f, 60f, 60f };

    // Facepunch.Steamworks ConnectionInfo.Identity erroneously returns `address` instead of `identity`.
    private static readonly FieldInfo ConnectionInfoIdentityField =
        AccessTools.Field(typeof(ConnectionInfo), "identity");

    private static readonly FieldInfo ConnectionInfoEndDebugField =
        AccessTools.Field(typeof(ConnectionInfo), "endDebug");

    // Reflection helpers for SteamNetworkingSockets.Internal.GetQuickConnectionStatus
    private static readonly PropertyInfo SocketsInternalProp =
        AccessTools.Property(typeof(SteamNetworkingSockets), "Internal");

    private static readonly Type QuickStatusType =
        typeof(Connection).Assembly.GetType("Steamworks.Data.SteamNetworkingQuickConnectionStatus");

    private static readonly MethodInfo GetQuickStatusMethod =
        SocketsInternalProp != null && QuickStatusType != null
            ? AccessTools.Method(
                SocketsInternalProp.PropertyType,
                "GetQuickConnectionStatus",
                new[] { typeof(Connection), QuickStatusType.MakeByRefType() })
            : null;

    private static readonly FieldInfo QuickPingField = QuickStatusType != null ? AccessTools.Field(QuickStatusType, "Ping") : null;
    private static readonly FieldInfo QuickQualLocalField = QuickStatusType != null ? AccessTools.Field(QuickStatusType, "ConnectionQualityLocal") : null;
    private static readonly FieldInfo QuickQualRemoteField = QuickStatusType != null ? AccessTools.Field(QuickStatusType, "ConnectionQualityRemote") : null;
    private static readonly FieldInfo QuickOutPpsField = QuickStatusType != null ? AccessTools.Field(QuickStatusType, "OutPacketsPerSec") : null;
    private static readonly FieldInfo QuickInPpsField = QuickStatusType != null ? AccessTools.Field(QuickStatusType, "InPacketsPerSec") : null;
    private static readonly FieldInfo QuickPendingUnrelField = QuickStatusType != null ? AccessTools.Field(QuickStatusType, "CbPendingUnreliable") : null;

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

    private sealed class ConnCounters
    {
        public long SentPackets;
        public long SendErrors;
        public long ReceivedPackets;
        public int ConsecutiveSendFailures;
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
            if (!IsSteamIdInCurrentSession(remoteId))
            {
                if (Plugin.LogP2PEvents.Value)
                {
                    Plugin.Logger.LogWarning($"Rejected P2P voice connection from {remoteId} (not in current lobby/session).");
                }
                connection.Close(linger: false, 0, "Not in session");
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
    private float _nextHelloHeartbeatTime;

    private NfgoClient _activeClient;
    private bool _hasDissonanceSession;
    private uint _currentSessionId;
    private ushort _currentLocalId;

    private readonly Dictionary<ulong, OutgoingPeerState> _outgoingBySteamId = new();
    private readonly Dictionary<ulong, Connection> _incomingBySteamId = new();
    private readonly Dictionary<uint, HelloInfo> _helloByConnId = new();
    private readonly Dictionary<uint, ConnCounters> _countersByConnId = new();
    private readonly Dictionary<ushort, Connection> _dissonanceIdToConn = new();
    private readonly List<ClientInfo<NfgoConn?>> _relayFallbackScratch = new();

    private byte[] _sendScratch = new byte[2048];
    private byte[] _recvScratch = new byte[2048];

    internal bool HasDissonanceSession => _hasDissonanceSession;
    internal uint CurrentSessionId => _currentSessionId;
    internal ushort CurrentLocalId => _currentLocalId;
    internal int ActivePort => _activePort;
    internal int BoundPeerCount => _dissonanceIdToConn.Count;
    internal long TotalRelayFallbackPackets { get; private set; }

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

    internal void BroadcastHelloNow()
    {
        BroadcastHelloToAllConnected();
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
        _nextHelloHeartbeatTime = Time.unscaledTime + HelloHeartbeatIntervalSeconds;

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

    internal bool TryGetPeerDiagnosticsBySteamId(ulong steamId, out P2PPeerDiagnostics diag)
    {
        diag = default;
        Connection conn = default;
        bool found = false;

        if (_incomingBySteamId.TryGetValue(steamId, out var inConn) && inConn.Id != 0)
        {
            conn = inConn;
            found = true;
        }
        else if (_outgoingBySteamId.TryGetValue(steamId, out var outState) && outState.IsConnected)
        {
            conn = outState.Manager.Connection;
            found = true;
        }

        if (!found)
        {
            return false;
        }

        return PopulateDiagnostics(conn, steamId, out diag);
    }

    internal bool TryGetPeerDiagnosticsByDissonanceId(ushort dissonanceId, out P2PPeerDiagnostics diag)
    {
        diag = default;
        if (!_dissonanceIdToConn.TryGetValue(dissonanceId, out var conn) || conn.Id == 0)
        {
            return false;
        }

        ulong steamId = _helloByConnId.TryGetValue(conn.Id, out var hello) ? hello.SteamId.Value : 0;
        return PopulateDiagnostics(conn, steamId, out diag);
    }

    internal List<P2PPeerDiagnostics> GetAllConnectedPeerDiagnostics()
    {
        var list = new List<P2PPeerDiagnostics>();
        var seenConnIds = new HashSet<uint>();

        foreach (var kvp in _incomingBySteamId)
        {
            if (kvp.Value.Id != 0 && seenConnIds.Add(kvp.Value.Id) &&
                PopulateDiagnostics(kvp.Value, kvp.Key, out var diag))
            {
                list.Add(diag);
            }
        }

        foreach (var kvp in _outgoingBySteamId)
        {
            if (kvp.Value.IsConnected &&
                seenConnIds.Add(kvp.Value.Manager.Connection.Id) &&
                PopulateDiagnostics(kvp.Value.Manager.Connection, kvp.Key, out var diag))
            {
                list.Add(diag);
            }
        }

        return list;
    }

    private bool PopulateDiagnostics(Connection conn, ulong steamId, out P2PPeerDiagnostics diag)
    {
        diag = new P2PPeerDiagnostics
        {
            SteamId = steamId,
            ConnId = conn.Id,
            PingMs = -1,
            QualityLocal = -1f,
            QualityRemote = -1f
        };

        if (_helloByConnId.TryGetValue(conn.Id, out var hello) &&
            _hasDissonanceSession &&
            hello.SessionId == _currentSessionId &&
            _dissonanceIdToConn.TryGetValue(hello.DissonanceId, out var mapped) &&
            mapped.Id == conn.Id)
        {
            diag.IsBound = true;
        }

        if (_countersByConnId.TryGetValue(conn.Id, out var counters))
        {
            diag.SentPackets = counters.SentPackets;
            diag.SendErrors = counters.SendErrors;
            diag.ReceivedPackets = counters.ReceivedPackets;
        }

        TryReadQuickStatus(conn, ref diag);
        return true;
    }

    private static void TryReadQuickStatus(Connection conn, ref P2PPeerDiagnostics diag)
    {
        if (!SteamClient.IsValid || conn.Id == 0 || SocketsInternalProp == null || GetQuickStatusMethod == null || QuickStatusType == null)
        {
            return;
        }

        try
        {
            object internalSockets = SocketsInternalProp.GetValue(null);
            if (internalSockets == null)
            {
                return;
            }

            object stats = Activator.CreateInstance(QuickStatusType);
            object[] args = { conn, stats };
            if (GetQuickStatusMethod.Invoke(internalSockets, args) is bool ok && ok && args[1] != null)
            {
                object updated = args[1];
                if (QuickPingField?.GetValue(updated) is int ping) diag.PingMs = ping;
                if (QuickQualLocalField?.GetValue(updated) is float ql) diag.QualityLocal = ql;
                if (QuickQualRemoteField?.GetValue(updated) is float qr) diag.QualityRemote = qr;
                if (QuickOutPpsField?.GetValue(updated) is float outPps) diag.OutPacketsPerSec = outPps;
                if (QuickInPpsField?.GetValue(updated) is float inPps) diag.InPacketsPerSec = inPps;
                if (QuickPendingUnrelField?.GetValue(updated) is int pend) diag.PendingUnreliableBytes = pend;
            }
        }
        catch
        {
            // Ignore reflection/Steamworks status failures
        }
    }

    private void Update()
    {
        Diagnostics.VoiceDiagnostics.Tick();

        if (!Plugin.EnableSteamP2PVoice.Value || !IsMultiplayerSessionActive(out ulong currentLobbyId))
        {
            if (_listenSocket != null || _outgoingBySteamId.Count > 0 || _incomingBySteamId.Count > 0)
            {
                ShutdownP2P();
            }
            return;
        }

        // Only restart P2P if we joined a *different* Steam lobby or changed virtual port.
        // Do NOT tear down when Lethal Company calls LeaveLobbyAtGameStart() (currentLobbyId -> 0) on moon landing!
        bool joinedDifferentLobby = currentLobbyId != 0 && _activeLobbyId != 0 && _activeLobbyId != currentLobbyId;
        if (joinedDifferentLobby || (_activePort != -1 && _activePort != Plugin.P2PVirtualPort.Value))
        {
            ShutdownP2P();
            _activeLobbyId = currentLobbyId;
            StartListenSocket();
            _nextLobbyScanTime = 0f;
        }
        else
        {
            if (currentLobbyId != 0)
            {
                _activeLobbyId = currentLobbyId;
            }
            if (_listenSocket == null)
            {
                StartListenSocket();
            }
        }

        PollMessages();

        if (Time.unscaledTime >= _nextLobbyScanTime)
        {
            _nextLobbyScanTime = Time.unscaledTime + LobbyScanIntervalSeconds;
            SyncSessionPeers();
        }

        if (_hasDissonanceSession && Time.unscaledTime >= _nextHelloHeartbeatTime)
        {
            _nextHelloHeartbeatTime = Time.unscaledTime + HelloHeartbeatIntervalSeconds;
            BroadcastHelloToAllConnected();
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

    private void SyncSessionPeers()
    {
        if (!SteamClient.IsValid)
        {
            return;
        }

        ulong localSteamId = SteamClient.SteamId.Value;
        var currentMembers = new HashSet<ulong>();
        CollectActivePeerSteamIds(currentMembers, localSteamId);

        foreach (ulong memberId in currentMembers)
        {
            // Deterministic initiator: lower SteamId connects to higher SteamId to avoid duplicate sockets.
            if (localSteamId < memberId)
            {
                EnsureOutgoingConnection(memberId);
            }
        }

        // Clean up peers who left both the Steam lobby and the active game session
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

        if (state.Attempts >= RetryBackoffScheduleSeconds.Length || Time.unscaledTime < state.NextAttemptTime)
        {
            return;
        }

        try
        {
            int attemptIndex = state.Attempts;
            state.Attempts++;
            float backoff = RetryBackoffScheduleSeconds[Math.Min(attemptIndex, RetryBackoffScheduleSeconds.Length - 1)];
            state.NextAttemptTime = Time.unscaledTime + backoff;

            var mgr = SteamNetworkingSockets.ConnectRelay<VoiceConnectionManager>(peerId, _activePort);
            mgr.TargetSteamId = peerId;
            state.Manager = mgr;

            if (Plugin.LogP2PEvents.Value)
            {
                Plugin.Logger.LogInfo($"Connecting Steam SDR P2P voice to {peerId} (attempt {state.Attempts}/{RetryBackoffScheduleSeconds.Length}).");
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

        _countersByConnId[conn.Id] = new ConnCounters();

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

        _countersByConnId[conn.Id] = new ConnCounters();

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
        _countersByConnId.Remove(connId);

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

            // Remove old DissonanceId mapping if this connection previously belonged to a different ID.
            if (_helloByConnId.TryGetValue(conn.Id, out var prevHello) &&
                prevHello.DissonanceId != remoteDissonanceId &&
                _dissonanceIdToConn.TryGetValue(prevHello.DissonanceId, out var prevConn) &&
                prevConn.Id == conn.Id)
            {
                _dissonanceIdToConn.Remove(prevHello.DissonanceId);
            }

            bool isNewBinding = !_dissonanceIdToConn.TryGetValue(remoteDissonanceId, out var existingConn) ||
                                existingConn.Id != conn.Id;

            _helloByConnId[conn.Id] = new HelloInfo
            {
                SteamId = senderId,
                SessionId = session,
                DissonanceId = remoteDissonanceId
            };

            if (_hasDissonanceSession && session == _currentSessionId)
            {
                _dissonanceIdToConn[remoteDissonanceId] = conn;
                if (isNewBinding && Plugin.LogP2PEvents.Value)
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

            if (_countersByConnId.TryGetValue(conn.Id, out var counters))
            {
                counters.ReceivedPackets++;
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
                if (Plugin.LogP2PEvents.Value)
                {
                    Plugin.Logger.LogInfo($"Bound P2P voice peer (from cached Hello): SteamId={kvp.Value.SteamId} <-> DissonanceId={kvp.Value.DissonanceId}");
                }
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

    /// <summary>
    /// Routes Dissonance P2P voice packets directly to peers with verified Steam SDR tunnels.
    /// Returns true if all destinations were handled via P2P (caller should skip Netcode host relay).
    /// Returns false if some or all destinations remain in <paramref name="destinations"/> for host relay fallback.
    /// </summary>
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
            TotalRelayFallbackPackets++;
            return false;
        }

        int totalLen = packet.Count + 1;
        if (_sendScratch.Length < totalLen)
        {
            _sendScratch = new byte[Math.Max(_sendScratch.Length * 2, totalLen)];
        }

        _sendScratch[0] = PacketTypeDissonance;
        Buffer.BlockCopy(packet.Array, packet.Offset, _sendScratch, 1, packet.Count);

        // Prefer Unreliable | NoNagle by default (avoids NoDelay packet drops during Steam SDR handoffs).
        SendType sendType = reliable
            ? SendType.Reliable
            : (Plugin.P2PImmediateSend.Value
                ? (SendType.Unreliable | SendType.NoNagle | SendType.NoDelay)
                : (SendType.Unreliable | SendType.NoNagle));

        _relayFallbackScratch.Clear();
        int handledP2PCount = 0;

        for (int i = 0; i < destinations.Count; i++)
        {
            var dest = destinations[i];
            if (_dissonanceIdToConn.TryGetValue(dest.PlayerId, out var conn) && conn.Id != 0)
            {
                if (!_countersByConnId.TryGetValue(conn.Id, out var counters))
                {
                    counters = new ConnCounters();
                    _countersByConnId[conn.Id] = counters;
                }

                try
                {
                    Result res = conn.SendMessage(_sendScratch, 0, totalLen, sendType);
                    if (res == Result.OK)
                    {
                        counters.SentPackets++;
                        counters.ConsecutiveSendFailures = 0;
                        handledP2PCount++;
                        continue;
                    }

                    counters.SendErrors++;
                    counters.ConsecutiveSendFailures++;

                    bool fatal = res == Result.NoConnection ||
                                 res == Result.InvalidParam ||
                                 counters.ConsecutiveSendFailures >= MaxConsecutiveSendFailuresBeforeDrop;

                    if (fatal)
                    {
                        if (Plugin.LogP2PEvents.Value)
                        {
                            Plugin.Logger.LogWarning($"P2P send failed ({res}, consecutive={counters.ConsecutiveSendFailures}) for DissonanceId={dest.PlayerId}; dropping P2P binding and falling back to host relay.");
                        }
                        _dissonanceIdToConn.Remove(dest.PlayerId);
                        _relayFallbackScratch.Add(dest);
                    }
                    else
                    {
                        // Do NOT flip-flop a single transient unreliable packet onto Host Relay (causes out-of-order jitter/holes);
                        // let Opus In-Band FEC recover a single skipped frame instead.
                        handledP2PCount++;
                    }
                    continue;
                }
                catch
                {
                    counters.SendErrors++;
                    counters.ConsecutiveSendFailures++;
                    if (counters.ConsecutiveSendFailures >= MaxConsecutiveSendFailuresBeforeDrop)
                    {
                        _dissonanceIdToConn.Remove(dest.PlayerId);
                        _relayFallbackScratch.Add(dest);
                    }
                    else
                    {
                        handledP2PCount++;
                    }
                    continue;
                }
            }

            _relayFallbackScratch.Add(dest);
        }

        if (handledP2PCount == 0)
        {
            TotalRelayFallbackPackets++;
            return false;
        }

        if (_relayFallbackScratch.Count == 0)
        {
            return true;
        }

        TotalRelayFallbackPackets++;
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
        _countersByConnId.Clear();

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

    private static bool IsMultiplayerSessionActive(out ulong currentLobbyId)
    {
        currentLobbyId = 0;

        if (!SteamClient.IsValid ||
            GameNetworkManager.Instance == null ||
            GameNetworkManager.Instance.disableSteam)
        {
            return false;
        }

        bool hasLobby = GameNetworkManager.Instance.currentLobby.HasValue;
        if (hasLobby)
        {
            currentLobbyId = GameNetworkManager.Instance.currentLobby.Value.Id.Value;
        }

        var netMgr = NetworkManager.Singleton;
        bool netcodeActive = netMgr != null &&
                             netMgr.IsListening &&
                             !netMgr.ShutdownInProgress &&
                             (netMgr.IsServer || netMgr.IsConnectedClient);

        return hasLobby || netcodeActive;
    }

    private static void CollectActivePeerSteamIds(HashSet<ulong> target, ulong localSteamId)
    {
        if (GameNetworkManager.Instance != null && GameNetworkManager.Instance.currentLobby.HasValue)
        {
            try
            {
                foreach (Friend member in GameNetworkManager.Instance.currentLobby.Value.Members)
                {
                    ulong id = member.Id.Value;
                    if (id != 0 && id != localSteamId)
                    {
                        target.Add(id);
                    }
                }
            }
            catch
            {
                // Ignore transient Steam lobby query errors
            }
        }

        var sor = StartOfRound.Instance;
        if (sor != null && sor.allPlayerScripts != null)
        {
            for (int i = 0; i < sor.allPlayerScripts.Length; i++)
            {
                PlayerControllerB player = sor.allPlayerScripts[i];
                if (player == null || (!player.isPlayerControlled && !player.isPlayerDead))
                {
                    continue;
                }

                ulong id = player.playerSteamId;
                if (id != 0 && id != localSteamId)
                {
                    target.Add(id);
                }
            }
        }
    }

    private static bool IsSteamIdInCurrentSession(SteamId remoteId)
    {
        if (remoteId.Value == 0 || !IsMultiplayerSessionActive(out _))
        {
            return false;
        }

        ulong localId = SteamClient.IsValid ? SteamClient.SteamId.Value : 0;
        var peers = new HashSet<ulong>();
        CollectActivePeerSteamIds(peers, localId);
        return peers.Contains(remoteId.Value);
    }
}
