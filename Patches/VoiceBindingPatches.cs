using Dissonance;
using Dissonance.Audio.Playback;
using Dissonance.Integrations.Unity_NFGO;
using GameNetcodeStuff;
using HarmonyLib;
using UnityEngine;

namespace BetterVoice.Patches;

[HarmonyPatch]
internal static class VoiceBindingPatches
{
    private static float _nextUnboundRefreshTime;

    [HarmonyPatch(typeof(StartOfRound), nameof(StartOfRound.RefreshPlayerVoicePlaybackObjects))]
    [HarmonyPrefix]
    private static bool RefreshPlayerVoicePlaybackObjectsPrefix(StartOfRound __instance)
    {
        if (!Plugin.FixVoiceBindingAndRejoin.Value)
        {
            return true;
        }

        if (GameNetworkManager.Instance.localPlayerController == null)
        {
            return false;
        }

        var voiceObjects = Object.FindObjectsOfType<PlayerVoiceIngameSettings>(includeInactive: true);
        var players = __instance.allPlayerScripts;
        var mixers = SoundManager.Instance.playerVoiceMixers;

        for (int i = 0; i < players.Length; i++)
        {
            PlayerControllerB player = players[i];
            if (player == null || (!player.isPlayerControlled && !player.isPlayerDead))
            {
                continue;
            }

            var dissonancePlayer = player.gameObject.GetComponentInChildren<IDissonancePlayer>();
            string playerId = dissonancePlayer?.PlayerId;
            if (string.IsNullOrEmpty(playerId))
            {
                continue;
            }

            for (int j = 0; j < voiceObjects.Length; j++)
            {
                var settings = voiceObjects[j];
                if (settings == null || !settings.isActiveAndEnabled)
                {
                    continue;
                }

                if (settings._playerState == null)
                {
                    settings.FindPlayerIfNull();
                }

                if (settings._playerState == null || settings._playerState.Name != playerId)
                {
                    continue;
                }

                if (settings.voiceAudio == null)
                {
                    settings.InitializeComponents();
                }

                player.voicePlayerState = settings._playerState;
                player.currentVoiceChatAudioSource = settings.voiceAudio;
                player.currentVoiceChatIngameSettings = settings;

                if (settings.voiceAudio != null &&
                    mixers != null &&
                    player.playerClientId < (ulong)mixers.Length)
                {
                    settings.voiceAudio.outputAudioMixerGroup = mixers[player.playerClientId];
                }

                break;
            }
        }

        return false;
    }

    [HarmonyPatch(typeof(StartOfRound), nameof(StartOfRound.OnPlayerDC))]
    [HarmonyPostfix]
    private static void OnPlayerDCPostfix(StartOfRound __instance, int playerObjectNumber)
    {
        if (!Plugin.FixVoiceBindingAndRejoin.Value || __instance.allPlayerScripts == null)
        {
            return;
        }

        if (playerObjectNumber < 0 || playerObjectNumber >= __instance.allPlayerScripts.Length)
        {
            return;
        }

        PlayerControllerB player = __instance.allPlayerScripts[playerObjectNumber];
        if (player != null)
        {
            player.voicePlayerState = null;
            player.currentVoiceChatAudioSource = null;
            player.currentVoiceChatIngameSettings = null;
            player.voiceMuffledByEnemy = false;
        }
    }

    [HarmonyPatch(typeof(StartOfRound), nameof(StartOfRound.LateUpdate))]
    [HarmonyPostfix]
    private static void StartOfRoundLateUpdatePostfix(StartOfRound __instance)
    {
        if (!Plugin.FixVoiceBindingAndRejoin.Value ||
            GameNetworkManager.Instance.localPlayerController == null ||
            __instance.allPlayerScripts == null)
        {
            return;
        }

        if (__instance.updatePlayerVoiceInterval > 5f || Time.unscaledTime < _nextUnboundRefreshTime)
        {
            return;
        }

        var localPlayer = GameNetworkManager.Instance.localPlayerController;
        for (int i = 0; i < __instance.allPlayerScripts.Length; i++)
        {
            var player = __instance.allPlayerScripts[i];
            if (player == null || player == localPlayer || (!player.isPlayerControlled && !player.isPlayerDead))
            {
                continue;
            }

            if (player.voicePlayerState == null ||
                player.currentVoiceChatAudioSource == null ||
                player.currentVoiceChatIngameSettings == null ||
                player.currentVoiceChatIngameSettings._playerState == null)
            {
                _nextUnboundRefreshTime = Time.unscaledTime + 0.5f;
                __instance.updatePlayerVoiceInterval = 5.01f;
                break;
            }
        }
    }

    [HarmonyPatch(typeof(StartOfRound), nameof(StartOfRound.UpdatePlayerVoiceEffectsOnDelay))]
    [HarmonyPrefix]
    private static void UpdateEffectsOnDelayPrefix(StartOfRound __instance)
    {
        if (!Plugin.FixVoiceBindingAndRejoin.Value)
        {
            return;
        }

        __instance.RefreshPlayerVoicePlaybackObjects();
        __instance.UpdatePlayerVoiceEffects();
    }

    [HarmonyPatch(typeof(NfgoPlayer), nameof(NfgoPlayer.StartTracking))]
    [HarmonyPostfix]
    private static void NfgoPlayerStartTrackingPostfix() => RefreshVoicesIfInRound();

    [HarmonyPatch(typeof(NfgoPlayerModified), nameof(NfgoPlayerModified.StartTracking))]
    [HarmonyPostfix]
    private static void NfgoPlayerModifiedStartTrackingPostfix() => RefreshVoicesIfInRound();

    [HarmonyPatch(typeof(DissonanceComms), nameof(DissonanceComms.Net_PlayerJoined))]
    [HarmonyPostfix]
    private static void DissonancePlayerJoinedPostfix() => RefreshVoicesIfInRound();

    private static void RefreshVoicesIfInRound()
    {
        if (!Plugin.FixVoiceBindingAndRejoin.Value || StartOfRound.Instance == null)
        {
            return;
        }

        StartOfRound.Instance.RefreshPlayerVoicePlaybackObjects();
        StartOfRound.Instance.UpdatePlayerVoiceEffects();
    }

    internal static void ForceRebindAndResetAllVoices()
    {
        int resetCount = 0;
        var comms = Object.FindObjectOfType<DissonanceComms>();
        if (comms != null)
        {
            foreach (var playerState in comms.Players)
            {
                if (playerState == null || playerState.IsLocalPlayer)
                {
                    continue;
                }

                if (playerState.Playback is VoicePlayback playback)
                {
                    playback.ForceReset();
                    resetCount++;
                }
            }
        }

        if (StartOfRound.Instance != null)
        {
            StartOfRound.Instance.RefreshPlayerVoicePlaybackObjects();
            StartOfRound.Instance.UpdatePlayerVoiceEffects();
        }

        Networking.SteamP2PVoiceManager.Instance?.BroadcastHelloNow();
        Plugin.Logger.LogInfo($"Forced voice rebind and reset ({resetCount} playback stream(s) reset).");
    }
}
