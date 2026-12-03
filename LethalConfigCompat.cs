using System.Runtime.CompilerServices;
using BetterVoice.Networking;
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
            "Fixes Lethal Company voice chat quality, delayed/missing player voice binding, hitch mic resets, transport Nagle buffering, and optionally routes voice directly over Steam SDR P2P between modded peers.");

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

        LethalConfigManager.AddConfigItem(new EnumDropDownConfigItem<NoiseSuppressionLevels>(Plugin.NoiseSuppression, new EnumDropDownOptions
        {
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
    }
}
