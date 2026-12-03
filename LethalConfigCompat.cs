using System.Runtime.CompilerServices;
using BetterVoice.Diagnostics;
using BetterVoice.Networking;
using BetterVoice.Patches;
using Dissonance.Audio.Capture;
using LethalConfig;
using LethalConfig.ConfigItems;
using LethalConfig.ConfigItems.Options;

namespace BetterVoice;

internal static class LethalConfigCompat
{
    [MethodImpl(MethodImplOptions.NoInlining)]
    internal static void Register()
    {
        var assembly = typeof(Plugin).Assembly;

        LethalConfigManager.SetModDescription(
            "Fixes Lethal Company voice chat quality, audio holes (Opus FEC & jitter buffer), delayed/missing player binding, hitch mic resets, transport Nagle buffering, and routes voice directly over Steam SDR P2P between modded peers.");

        // 1. Audio Quality
        LethalConfigManager.AddConfigItem(new IntSliderConfigItem(Plugin.OpusBitrateKbps, new IntSliderOptions
        {
            Min = 16,
            Max = 96,
            RequiresRestart = false
        }), assembly);

        LethalConfigManager.AddConfigItem(new EnumDropDownConfigItem<VoiceFrameSizeOption>(Plugin.FrameSize, new EnumDropDownOptions
        {
            RequiresRestart = false
        }), assembly);

        LethalConfigManager.AddConfigItem(new BoolCheckBoxConfigItem(Plugin.ForwardErrorCorrection, new BoolCheckBoxOptions
        {
            RequiresRestart = false
        }), assembly);

        LethalConfigManager.AddConfigItem(new IntSliderConfigItem(Plugin.OpusFecPacketLossFloorPercent, new IntSliderOptions
        {
            Min = 0,
            Max = 50,
            RequiresRestart = false
        }), assembly);

        LethalConfigManager.AddConfigItem(new EnumDropDownConfigItem<NoiseSuppressionLevels>(Plugin.NoiseSuppression, new EnumDropDownOptions
        {
            RequiresRestart = false
        }), assembly);

        LethalConfigManager.AddConfigItem(new EnumDropDownConfigItem<VadSensitivityLevels>(Plugin.VadSensitivity, new EnumDropDownOptions
        {
            RequiresRestart = false
        }), assembly);

        LethalConfigManager.AddConfigItem(new IntSliderConfigItem(Plugin.VoiceActivationHangTimeMs, new IntSliderOptions
        {
            Min = 150,
            Max = 1000,
            RequiresRestart = false
        }), assembly);

        LethalConfigManager.AddConfigItem(new BoolCheckBoxConfigItem(Plugin.BackgroundNoiseRemovalRNNoise, new BoolCheckBoxOptions
        {
            RequiresRestart = false
        }), assembly);

        LethalConfigManager.AddConfigItem(new FloatSliderConfigItem(Plugin.BackgroundNoiseRemovalStrength, new FloatSliderOptions
        {
            Min = 0f,
            Max = 1f,
            RequiresRestart = false
        }), assembly);

        // 2. Filters & Immersion
        LethalConfigManager.AddConfigItem(new FloatSliderConfigItem(Plugin.ClearVoiceHighCutoffHz, new FloatSliderOptions
        {
            Min = 10000f,
            Max = 22000f,
            RequiresRestart = false
        }), assembly);

        LethalConfigManager.AddConfigItem(new FloatSliderConfigItem(Plugin.WallOcclusionIntensity, new FloatSliderOptions
        {
            Min = 0f,
            Max = 1f,
            RequiresRestart = false
        }), assembly);

        LethalConfigManager.AddConfigItem(new BoolCheckBoxConfigItem(Plugin.DisableFacilityVoiceReverb, new BoolCheckBoxOptions
        {
            RequiresRestart = false
        }), assembly);

        // 3. Stability & Binding Fixes
        LethalConfigManager.AddConfigItem(new BoolCheckBoxConfigItem(Plugin.FixVoiceBindingAndRejoin, new BoolCheckBoxOptions
        {
            RequiresRestart = false
        }), assembly);

        LethalConfigManager.AddConfigItem(new BoolCheckBoxConfigItem(Plugin.PreventHitchMicReset, new BoolCheckBoxOptions
        {
            RequiresRestart = false
        }), assembly);

        LethalConfigManager.AddConfigItem(new BoolCheckBoxConfigItem(Plugin.DisableTransportNagle, new BoolCheckBoxOptions
        {
            RequiresRestart = false
        }), assembly);

        LethalConfigManager.AddConfigItem(new IntSliderConfigItem(Plugin.MinJitterBufferMs, new IntSliderOptions
        {
            Min = 30,
            Max = 250,
            RequiresRestart = false
        }), assembly);

        LethalConfigManager.AddConfigItem(new GenericButtonConfigItem(
            "3. Stability & Binding Fixes",
            "Force Rebind & Reset Voices",
            "Rebinds all player voice objects, resets stuck playback streams, and re-syncs P2P handshakes without leaving the lobby.",
            "Reset Voices",
            VoiceBindingPatches.ForceRebindAndResetAllVoices), assembly);

        // 4. Steam P2P Voice
        LethalConfigManager.AddConfigItem(new BoolCheckBoxConfigItem(Plugin.EnableSteamP2PVoice, new BoolCheckBoxOptions
        {
            RequiresRestart = false
        }), assembly);

        LethalConfigManager.AddConfigItem(new IntSliderConfigItem(Plugin.P2PVirtualPort, new IntSliderOptions
        {
            Min = 1,
            Max = 255,
            RequiresRestart = false
        }), assembly);

        LethalConfigManager.AddConfigItem(new BoolCheckBoxConfigItem(Plugin.P2PImmediateSend, new BoolCheckBoxOptions
        {
            RequiresRestart = false
        }), assembly);

        LethalConfigManager.AddConfigItem(new BoolCheckBoxConfigItem(Plugin.LogP2PEvents, new BoolCheckBoxOptions
        {
            RequiresRestart = false
        }), assembly);

        LethalConfigManager.AddConfigItem(new GenericButtonConfigItem(
            "4. Steam P2P Voice",
            "Reconnect P2P Peers",
            "Re-scans the current Steam lobby and refreshes direct P2P voice tunnels.",
            "Reconnect",
            () => SteamP2PVoiceManager.Instance?.ForceRefreshConnections()), assembly);

        // 5. Diagnostics
        LethalConfigManager.AddConfigItem(new BoolCheckBoxConfigItem(Plugin.EnableDissonanceWarnings, new BoolCheckBoxOptions
        {
            RequiresRestart = false
        }), assembly);

        LethalConfigManager.AddConfigItem(new IntSliderConfigItem(Plugin.PeriodicVoiceStatsIntervalSec, new IntSliderOptions
        {
            Min = 0,
            Max = 60,
            RequiresRestart = false
        }), assembly);

        LethalConfigManager.AddConfigItem(new GenericButtonConfigItem(
            "5. Diagnostics",
            "Dump Voice Diagnostics Now",
            "Logs a full snapshot of every player's voice binding, route (P2P vs HostRelay), ping, packet loss, jitter, and audio state to LogOutput.log.",
            "Dump Stats",
            () => VoiceDiagnostics.DumpSnapshot("Manual Button")), assembly);
    }
}
