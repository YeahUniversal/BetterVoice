using Dissonance;
using Dissonance.Integrations.Unity_NFGO;
using GameNetcodeStuff;
using HarmonyLib;
using UnityEngine;

namespace BetterVoice.Patches;

internal static class VoiceBindingPatches
{
    private static readonly AccessTools.FieldRef<StartOfRound, float> UpdateVoiceIntervalRef =
        AccessTools.FieldRefAccess<StartOfRound, float>("updatePlayerVoiceInterval");

    private static float _nextUnboundRefreshTime;

    internal static void ApplyPatches(Harmony harmony)
    {
        var refreshMethod = AccessTools.Method(typeof(StartOfRound), nameof(StartOfRound.RefreshPlayerVoicePlaybackObjects));
        if (refreshMethod != null)
        {
            harmony.Patch(
                refreshMethod,
                prefix: new HarmonyMethod(typeof(VoiceBindingPatches), nameof(RefreshPlayerVoicePlaybackObjectsPrefix)));
        }

        var onPlayerDcMethod = AccessTools.Method(typeof(StartOfRound), nameof(StartOfRound.OnPlayerDC));
        if (onPlayerDcMethod != null)
        {
            harmony.Patch(
                onPlayerDcMethod,
                postfix: new HarmonyMethod(typeof(VoiceBindingPatches), nameof(OnPlayerDCPostfix)));
        }

        var lateUpdateMethod = AccessTools.Method(typeof(StartOfRound), nameof(StartOfRound.LateUpdate));
        if (lateUpdateMethod != null)
        {
            harmony.Patch(
                lateUpdateMethod,
                postfix: new HarmonyMethod(typeof(VoiceBindingPatches), nameof(StartOfRoundLateUpdatePostfix)));
        }

        var updateDelayMethod = AccessTools.Method(typeof(StartOfRound), "UpdatePlayerVoiceEffectsOnDelay");
        if (updateDelayMethod != null)
        {
            harmony.Patch(
                updateDelayMethod,
                prefix: new HarmonyMethod(typeof(VoiceBindingPatches), nameof(UpdateEffectsOnDelayPrefix)));
        }

        var startTracking1 = AccessTools.Method(typeof(NfgoPlayer), "StartTracking");
        if (startTracking1 != null)
        {
            harmony.Patch(
                startTracking1,
                postfix: new HarmonyMethod(typeof(VoiceBindingPatches), nameof(NfgoPlayerStartTrackingPostfix)));
        }

        var startTracking2 = AccessTools.Method(typeof(NfgoPlayerModified), "StartTracking");
        if (startTracking2 != null)
        {
            harmony.Patch(
                startTracking2,
                postfix: new HarmonyMethod(typeof(VoiceBindingPatches), nameof(NfgoPlayerStartTrackingPostfix)));
        }

        var netPlayerJoined = AccessTools.Method(typeof(DissonanceComms), "Net_PlayerJoined");
        if (netPlayerJoined != null)
        {
            harmony.Patch(
                netPlayerJoined,
                postfix: new HarmonyMethod(typeof(VoiceBindingPatches), nameof(DissonancePlayerJoinedPostfix)));
        }
    }

    private static bool RefreshPlayerVoicePlaybackObjectsPrefix(StartOfRound __instance)
    {
        if (!Plugin.FixVoiceBindingAndRejoin.Value)
        {
            return true;
        }

        if (GameNetworkManager.Instance == null || GameNetworkManager.Instance.localPlayerController == null)
        {
            return false;
        }

        var voiceObjects = Object.FindObjectsOfType<PlayerVoiceIngameSettings>(includeInactive: true);
        var players = __instance.allPlayerScripts;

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
                    SoundManager.Instance != null &&
                    SoundManager.Instance.playerVoiceMixers != null &&
                    player.playerClientId < (ulong)SoundManager.Instance.playerVoiceMixers.Length)
                {
                    settings.voiceAudio.outputAudioMixerGroup = SoundManager.Instance.playerVoiceMixers[player.playerClientId];
                }

                break;
            }
        }

        return false;
    }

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

    private static void StartOfRoundLateUpdatePostfix(StartOfRound __instance)
    {
        if (!Plugin.FixVoiceBindingAndRejoin.Value ||
            GameNetworkManager.Instance == null ||
            GameNetworkManager.Instance.localPlayerController == null ||
            __instance.allPlayerScripts == null)
        {
            return;
        }

        float currentInterval = UpdateVoiceIntervalRef(__instance);
        if (currentInterval > 5f || Time.unscaledTime < _nextUnboundRefreshTime)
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
                // UpdatePlayerVoiceEffects() resets updatePlayerVoiceInterval to 2f, so throttle with unscaledTime.
                _nextUnboundRefreshTime = Time.unscaledTime + 0.5f;
                UpdateVoiceIntervalRef(__instance) = 5.01f;
                break;
            }
        }
    }

    private static void UpdateEffectsOnDelayPrefix(StartOfRound __instance)
    {
        if (!Plugin.FixVoiceBindingAndRejoin.Value || __instance == null)
        {
            return;
        }

        __instance.RefreshPlayerVoicePlaybackObjects();
        __instance.UpdatePlayerVoiceEffects();
    }

    private static void NfgoPlayerStartTrackingPostfix()
    {
        if (!Plugin.FixVoiceBindingAndRejoin.Value || StartOfRound.Instance == null)
        {
            return;
        }

        StartOfRound.Instance.RefreshPlayerVoicePlaybackObjects();
        StartOfRound.Instance.UpdatePlayerVoiceEffects();
    }

    private static void DissonancePlayerJoinedPostfix()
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

                if (playerState.Playback is Dissonance.Audio.Playback.VoicePlayback playback)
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
