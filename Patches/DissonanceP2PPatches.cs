using System;
using System.Collections.Generic;
using BetterVoice.Networking;
using Dissonance.Integrations.Unity_NFGO;
using Dissonance.Networking;
using HarmonyLib;

namespace BetterVoice.Patches;

[HarmonyPatch]
internal static class DissonanceP2PPatches
{
    [HarmonyPatch(typeof(NfgoClient), nameof(NfgoClient.Connect))]
    [HarmonyPostfix]
    private static void NfgoClientConnectPostfix(NfgoClient __instance)
    {
        SteamP2PVoiceManager.EnsureInitialized();
        SteamP2PVoiceManager.Instance.OnClientConnected(__instance);
    }

    [HarmonyPatch(typeof(NfgoClient), nameof(NfgoClient.Disconnect))]
    [HarmonyPrefix]
    private static void NfgoClientDisconnectPrefix(NfgoClient __instance)
    {
        SteamP2PVoiceManager.Instance?.OnClientDisconnected(__instance);
    }

    [HarmonyPatch(
        typeof(BaseClient<NfgoServer, NfgoClient, NfgoConn>),
        nameof(BaseClient<NfgoServer, NfgoClient, NfgoConn>.OnServerAssignedSessionId),
        typeof(uint),
        typeof(ushort))]
    [HarmonyPostfix]
    private static void OnServerAssignedSessionIdPostfix(object __instance, uint session, ushort id)
    {
        if (__instance is NfgoClient nfgoClient)
        {
            SteamP2PVoiceManager.EnsureInitialized();
            SteamP2PVoiceManager.Instance.SetDissonanceSession(nfgoClient, session, id);
        }
    }

    [HarmonyPatch(
        typeof(BaseClient<NfgoServer, NfgoClient, NfgoConn>),
        nameof(BaseClient<NfgoServer, NfgoClient, NfgoConn>.SendUnreliableP2P),
        typeof(List<ClientInfo<NfgoConn?>>),
        typeof(ArraySegment<byte>))]
    [HarmonyPrefix]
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

    [HarmonyPatch(
        typeof(BaseClient<NfgoServer, NfgoClient, NfgoConn>),
        nameof(BaseClient<NfgoServer, NfgoClient, NfgoConn>.SendReliableP2P),
        typeof(List<ClientInfo<NfgoConn?>>),
        typeof(ArraySegment<byte>))]
    [HarmonyPrefix]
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

    [HarmonyPatch(typeof(GameNetworkManager), nameof(GameNetworkManager.StartDisconnect))]
    [HarmonyPostfix]
    private static void StartDisconnectPostfix()
    {
        SteamP2PVoiceManager.Instance?.OnLobbyLeftOrDisconnected();
    }

    [HarmonyPatch(typeof(GameNetworkManager), nameof(GameNetworkManager.Disconnect))]
    [HarmonyPostfix]
    private static void DisconnectPostfix()
    {
        SteamP2PVoiceManager.Instance?.OnLobbyLeftOrDisconnected();
    }
}
