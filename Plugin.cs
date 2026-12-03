using System;
using BepInEx;
using BepInEx.Bootstrap;
using BepInEx.Configuration;
using BepInEx.Logging;
using BetterVoice.Networking;
using BetterVoice.Patches;
using Dissonance;
using Dissonance.Audio.Capture;
using HarmonyLib;
using UnityEngine;

namespace BetterVoice;

public enum VoiceFrameSizeOption
{
    Tiny_10ms,
    Small_20ms,
    Medium_40ms_Vanilla,
    Large_60ms
}

[BepInPlugin(MyPluginInfo.PLUGIN_GUID, MyPluginInfo.PLUGIN_NAME, MyPluginInfo.PLUGIN_VERSION)]
[BepInDependency("ainavt.lc.lethalconfig", BepInDependency.DependencyFlags.SoftDependency)]
public sealed class Plugin : BaseUnityPlugin
{
    internal const string LethalConfigGuid = "ainavt.lc.lethalconfig";

    internal static new ManualLogSource Logger { get; private set; }

    // 1. Audio Quality (Client-only + works with everyone)
    internal static ConfigEntry<int> OpusBitrateKbps { get; private set; }
    internal static ConfigEntry<VoiceFrameSizeOption> FrameSize { get; private set; }
    internal static ConfigEntry<bool> ForwardErrorCorrection { get; private set; }
    internal static ConfigEntry<NoiseSuppressionLevels> NoiseSuppression { get; private set; }
    internal static ConfigEntry<bool> BackgroundNoiseRemovalRNNoise { get; private set; }
    internal static ConfigEntry<float> BackgroundNoiseRemovalStrength { get; private set; }

    // 2. Filters & Immersion (Client-only)
    internal static ConfigEntry<float> ClearVoiceHighCutoffHz { get; private set; }
    internal static ConfigEntry<float> WallOcclusionIntensity { get; private set; }
    internal static ConfigEntry<bool> DisableFacilityVoiceReverb { get; private set; }

    // 3. Stability & Binding Fixes (Client-only)
    internal static ConfigEntry<bool> FixVoiceBindingAndRejoin { get; private set; }
    internal static ConfigEntry<bool> PreventHitchMicReset { get; private set; }
    internal static ConfigEntry<bool> DisableTransportNagle { get; private set; }

    // 4. Steam P2P Voice (Direct Steam Datagram Relay tunnel)
    internal static ConfigEntry<bool> EnableSteamP2PVoice { get; private set; }
    internal static ConfigEntry<int> P2PVirtualPort { get; private set; }
    internal static ConfigEntry<bool> P2PImmediateSend { get; private set; }
    internal static ConfigEntry<bool> LogP2PEvents { get; private set; }

    private Harmony _harmony;

    private void Awake()
    {
        Logger = base.Logger;
        BindConfig();

        if (Chainloader.PluginInfos.ContainsKey(LethalConfigGuid))
        {
            try
            {
                LethalConfigCompat.Register();
            }
            catch (Exception ex)
            {
                Logger.LogWarning($"Failed to register LethalConfig entries: {ex.Message}");
            }
        }

        SteamP2PVoiceManager.EnsureInitialized();

        _harmony = new Harmony(MyPluginInfo.PLUGIN_GUID);
        AudioQualityPatches.ApplyPatches(_harmony);
        AudioFilterPatches.ApplyPatches(_harmony);
        CapturePatches.ApplyPatches(_harmony);
        TransportPatches.ApplyPatches(_harmony);
        VoiceBindingPatches.ApplyPatches(_harmony);
        DissonanceP2PPatches.ApplyPatches(_harmony);

        int patchedCount = 0;
        foreach (var method in _harmony.GetPatchedMethods())
        {
            patchedCount++;
            Logger.LogDebug($"Patched: {method.DeclaringType?.Name}.{method.Name}");
        }

        Logger.LogInfo($"{MyPluginInfo.PLUGIN_GUID} v{MyPluginInfo.PLUGIN_VERSION} loaded ({patchedCount} patched methods).");
    }

    private void BindConfig()
    {
        OpusBitrateKbps = Config.Bind(
            "1. Audio Quality",
            "OpusBitrateKbps",
            48,
            new ConfigDescription(
                "Outgoing Opus voice bitrate in kbps (Vanilla Medium = 17, High = 24). Takes effect immediately and is compatible with vanilla players.",
                new AcceptableValueRange<int>(16, 96)));

        FrameSize = Config.Bind(
            "1. Audio Quality",
            "FrameSize",
            VoiceFrameSizeOption.Small_20ms,
            "Opus frame duration. Smaller frames (20ms) reduce voice latency compared to vanilla (40ms). Applies when joining or hosting a lobby.");

        ForwardErrorCorrection = Config.Bind(
            "1. Audio Quality",
            "ForwardErrorCorrection",
            true,
            "Enables Opus in-band Forward Error Correction (FEC) to recover from occasional dropped voice packets.");

        NoiseSuppression = Config.Bind(
            "1. Audio Quality",
            "NoiseSuppression",
            NoiseSuppressionLevels.Moderate,
            "WebRTC microphone noise suppression level. Lower or disable if your voice sounds robotic.");

        BackgroundNoiseRemovalRNNoise = Config.Bind(
            "1. Audio Quality",
            "BackgroundNoiseRemovalRNNoise",
            false,
            "Enables Dissonance's built-in RNNoise neural background sound suppression (fans, keyboard noise).");

        BackgroundNoiseRemovalStrength = Config.Bind(
            "1. Audio Quality",
            "BackgroundNoiseRemovalStrength",
            0.65f,
            new ConfigDescription(
                "Wet mix for RNNoise background removal when enabled (0 = bypass, 1 = full suppression).",
                new AcceptableValueRange<float>(0f, 1f)));

        ClearVoiceHighCutoffHz = Config.Bind(
            "2. Filters & Immersion",
            "ClearVoiceHighCutoffHz",
            20000f,
            new ConfigDescription(
                "Low-pass filter cutoff frequency (Hz) for unoccluded nearby player voices (Vanilla = 10000 Hz).",
                new AcceptableValueRange<float>(10000f, 22000f)));

        WallOcclusionIntensity = Config.Bind(
            "2. Filters & Immersion",
            "WallOcclusionIntensity",
            0.75f,
            new ConfigDescription(
                "How strongly walls/geometry muffle voices (1.0 = vanilla occlusion, 0.0 = no wall muffling).",
                new AcceptableValueRange<float>(0f, 1f)));

        DisableFacilityVoiceReverb = Config.Bind(
            "2. Filters & Immersion",
            "DisableFacilityVoiceReverb",
            false,
            "Disables the indoor AudioReverbFilter on player voices inside the facility.");

        FixVoiceBindingAndRejoin = Config.Bind(
            "3. Stability & Binding Fixes",
            "FixVoiceBindingAndRejoin",
            true,
            "Fixes StartOfRound's 12-second voice delay, playback object linking skip bug, and stale disconnect references that leave random players unheard.");

        PreventHitchMicReset = Config.Bind(
            "3. Stability & Binding Fixes",
            "PreventHitchMicReset",
            true,
            "Prevents Dissonance's FrameSkipDetector from resetting your microphone capture during FPS hitches or level loading (< 2s stalls).");

        DisableTransportNagle = Config.Bind(
            "3. Stability & Binding Fixes",
            "DisableTransportNagle",
            true,
            "Forces FacepunchTransport to flush unreliable Netcode/voice packets with SendType.NoNagle instead of buffering them.");

        EnableSteamP2PVoice = Config.Bind(
            "4. Steam P2P Voice",
            "EnableSteamP2PVoice",
            true,
            "Uses Valve's Steam Datagram Relay (SteamNetworkingSockets) to send voice directly between modded peers in the lobby (no external server). Automatically falls back to the vanilla host relay for unmodded players.");

        P2PVirtualPort = Config.Bind(
            "4. Steam P2P Voice",
            "P2PVirtualPort",
            77,
            new ConfigDescription(
                "SteamNetworkingSockets virtual port for direct P2P voice (vanilla Netcode uses 0). Modded peers must match.",
                new AcceptableValueRange<int>(1, 255)));

        P2PImmediateSend = Config.Bind(
            "4. Steam P2P Voice",
            "P2PImmediateSend",
            true,
            "Uses SendType.NoNagle | SendType.NoDelay for direct P2P voice packets to minimize latency.");

        LogP2PEvents = Config.Bind(
            "4. Steam P2P Voice",
            "LogP2PEvents",
            false,
            "Logs Steam P2P peer connections, handshakes, and fallback status to the BepInEx console.");

        // Live updates
        OpusBitrateKbps.SettingChanged += (_, _) => AudioQualityPatches.ApplyLiveVoiceSettings();
        FrameSize.SettingChanged += (_, _) => AudioQualityPatches.ApplyLiveVoiceSettings();
        ForwardErrorCorrection.SettingChanged += (_, _) => AudioQualityPatches.ApplyLiveVoiceSettings();
        NoiseSuppression.SettingChanged += (_, _) => AudioQualityPatches.ApplyLiveVoiceSettings();
        BackgroundNoiseRemovalRNNoise.SettingChanged += (_, _) => AudioQualityPatches.ApplyLiveVoiceSettings();
        BackgroundNoiseRemovalStrength.SettingChanged += (_, _) => AudioQualityPatches.ApplyLiveVoiceSettings();

        EnableSteamP2PVoice.SettingChanged += (_, _) => SteamP2PVoiceManager.Instance?.OnConfigChanged();
        P2PVirtualPort.SettingChanged += (_, _) => SteamP2PVoiceManager.Instance?.OnPortChanged();
    }

    internal static Dissonance.FrameSize ToDissonanceFrameSize(VoiceFrameSizeOption option) => option switch
    {
        VoiceFrameSizeOption.Tiny_10ms => Dissonance.FrameSize.Tiny,
        VoiceFrameSizeOption.Small_20ms => Dissonance.FrameSize.Small,
        VoiceFrameSizeOption.Medium_40ms_Vanilla => Dissonance.FrameSize.Medium,
        VoiceFrameSizeOption.Large_60ms => Dissonance.FrameSize.Large,
        _ => Dissonance.FrameSize.Small
    };
}
