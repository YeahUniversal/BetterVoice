using System;
using System.Collections.Generic;
using BetterVoice.Networking;
using Dissonance.Integrations.Unity_NFGO;
using Dissonance.Networking;
using HarmonyLib;

namespace BetterVoice.Patches;

internal static class DissonanceP2PPatches
{
    private static readonly Type BaseClientType = typeof(BaseClient<NfgoServer, NfgoClient, NfgoConn>);

    internal static void ApplyPatches(Harmony harmony)
    {
        var connectMethod = AccessTools.Method(typeof(NfgoClient), nameof(NfgoClient.Connect));
        if (connectMethod != null)
        {
            harmony.Patch(
                connectMethod,
                postfix: new HarmonyMethod(typeof(DissonanceP2PPatches), nameof(NfgoClientConnectPostfix)));
        }

        var disconnectMethod = AccessTools.Method(typeof(NfgoClient), nameof(NfgoClient.Disconnect));
        if (disconnectMethod != null)
        {
            harmony.Patch(
                disconnectMethod,
                prefix: new HarmonyMethod(typeof(DissonanceP2PPatches), nameof(NfgoClientDisconnectPrefix)));
        }

        var onAssignedSession = AccessTools.Method(
            BaseClientType,
            "OnServerAssignedSessionId",
            new[] { typeof(uint), typeof(ushort) });
        if (onAssignedSession != null)
        {
            harmony.Patch(
                onAssignedSession,
                postfix: new HarmonyMethod(typeof(DissonanceP2PPatches), nameof(OnServerAssignedSessionIdPostfix)));
        }

        var sendUnreliableP2P = AccessTools.Method(
            BaseClientType,
            "SendUnreliableP2P",
            new[] { typeof(List<ClientInfo<NfgoConn?>>), typeof(ArraySegment<byte>) });
        if (sendUnreliableP2P != null)
        {
            harmony.Patch(
                sendUnreliableP2P,
                prefix: new HarmonyMethod(typeof(DissonanceP2PPatches), nameof(SendUnreliableP2PPrefix)));
        }

        var sendReliableP2P = AccessTools.Method(
            BaseClientType,
            "SendReliableP2P",
            new[] { typeof(List<ClientInfo<NfgoConn?>>), typeof(ArraySegment<byte>) });
        if (sendReliableP2P != null)
        {
            harmony.Patch(
                sendReliableP2P,
                prefix: new HarmonyMethod(typeof(DissonanceP2PPatches), nameof(SendReliableP2PPrefix)));
        }

        var leaveLobbyMethod = AccessTools.Method(typeof(GameNetworkManager), nameof(GameNetworkManager.LeaveCurrentSteamLobby));
        if (leaveLobbyMethod != null)
        {
            harmony.Patch(
                leaveLobbyMethod,
                prefix: new HarmonyMethod(typeof(DissonanceP2PPatches), nameof(LeaveLobbyPrefix)));
        }

        var startDisconnectMethod = AccessTools.Method(typeof(GameNetworkManager), "StartDisconnect");
        if (startDisconnectMethod != null)
        {
            harmony.Patch(
                startDisconnectMethod,
                postfix: new HarmonyMethod(typeof(DissonanceP2PPatches), nameof(StartDisconnectPostfix)));
        }

        var disconnectGnmMethod = AccessTools.Method(typeof(GameNetworkManager), nameof(GameNetworkManager.Disconnect));
        if (disconnectGnmMethod != null)
        {
            harmony.Patch(
                disconnectGnmMethod,
                postfix: new HarmonyMethod(typeof(DissonanceP2PPatches), nameof(StartDisconnectPostfix)));
        }
    }

    private static void NfgoClientConnectPostfix(NfgoClient __instance)
    {
        SteamP2PVoiceManager.EnsureInitialized();
        SteamP2PVoiceManager.Instance?.OnClientConnected(__instance);
    }

    private static void NfgoClientDisconnectPrefix(NfgoClient __instance)
    {
        SteamP2PVoiceManager.Instance?.OnClientDisconnected(__instance);
    }

    private static void OnServerAssignedSessionIdPostfix(object __instance, uint session, ushort id)
    {
        if (__instance is NfgoClient nfgoClient)
        {
            SteamP2PVoiceManager.EnsureInitialized();
            SteamP2PVoiceManager.Instance?.SetDissonanceSession(nfgoClient, session, id);
        }
    }

    private static bool SendUnreliableP2PPrefix(
        object __instance,
        List<ClientInfo<NfgoConn?>> destinations,
        ArraySegment<byte> packet)
    {
        if (__instance is NfgoClient nfgoClient && SteamP2PVoiceManager.Instance != null)
        {
            return !SteamP2PVoiceManager.Instance.TrySendP2P(nfgoClient, destinations, packet, reliable: false);
        }
        return true;
    }

    private static bool SendReliableP2PPrefix(
        object __instance,
        List<ClientInfo<NfgoConn?>> destinations,
        ArraySegment<byte> packet)
    {
        if (__instance is NfgoClient nfgoClient && SteamP2PVoiceManager.Instance != null)
        {
            return !SteamP2PVoiceManager.Instance.TrySendP2P(nfgoClient, destinations, packet, reliable: true);
        }
        return true;
    }

    private static void LeaveLobbyPrefix()
    {
        SteamP2PVoiceManager.Instance?.OnLobbyLeftOrDisconnected();
    }

    private static void StartDisconnectPostfix()
    {
        SteamP2PVoiceManager.Instance?.OnLobbyLeftOrDisconnected();
    }
}
