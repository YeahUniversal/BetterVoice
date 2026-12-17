using System;
using System.Collections.Generic;
using Dissonance;
using Dissonance.Audio.Codecs.Opus;
using Dissonance.Config;
using HarmonyLib;

namespace BetterVoice.Patches;

[HarmonyPatch]
internal static class AudioQualityPatches
{
    private static readonly List<WeakReference<OpusEncoder>> ActiveEncoders = new();

    internal static float GetEffectivePacketLoss(float measuredLoss)
    {
        float clamped = Math.Max(0f, Math.Min(1f, measuredLoss));
        if (!Plugin.ForwardErrorCorrection.Value)
        {
            return clamped;
        }

        float floor = Math.Max(0f, Math.Min(0.5f, Plugin.OpusFecPacketLossFloorPercent.Value / 100f));
        return Math.Max(clamped, floor);
    }

    internal static void ApplyLiveVoiceSettings()
    {
        var settings = VoiceSettings.Instance;
        settings.Quality = AudioQuality.High;
        settings.FrameSize = Plugin.ToDissonanceFrameSize(Plugin.FrameSize.Value);
        settings.ForwardErrorCorrection = Plugin.ForwardErrorCorrection.Value;
        settings.DenoiseAmount = Plugin.NoiseSuppression.Value;
        settings.VadSensitivity = Plugin.VadSensitivity.Value;
        settings.BackgroundSoundRemovalEnabled = Plugin.BackgroundNoiseRemovalRNNoise.Value;
        settings.BackgroundSoundRemovalAmount = Plugin.BackgroundNoiseRemovalStrength.Value;

        UpdateActiveOpusEncoders();
    }

    internal static int GetActiveEncoderCount()
    {
        int count = 0;
        lock (ActiveEncoders)
        {
            for (int i = ActiveEncoders.Count - 1; i >= 0; i--)
            {
                if (ActiveEncoders[i].TryGetTarget(out var target) && target != null)
                {
                    count++;
                }
                else
                {
                    ActiveEncoders.RemoveAt(i);
                }
            }
        }
        return count;
    }

    private static void UpdateActiveOpusEncoders()
    {
        int targetBitrate = Plugin.OpusBitrateKbps.Value * 1000;
        bool fecEnabled = Plugin.ForwardErrorCorrection.Value;
        float fecLossFloor = GetEffectivePacketLoss(0f);

        lock (ActiveEncoders)
        {
            for (int i = ActiveEncoders.Count - 1; i >= 0; i--)
            {
                if (!ActiveEncoders[i].TryGetTarget(out var encoder) || encoder == null)
                {
                    ActiveEncoders.RemoveAt(i);
                    continue;
                }

                try
                {
                    var nativeEncoder = encoder._encoder;
                    if (nativeEncoder != null)
                    {
                        nativeEncoder.Bitrate = targetBitrate;
                        nativeEncoder.EnableForwardErrorCorrection = fecEnabled;
                        nativeEncoder.PacketLoss = fecLossFloor;
                    }
                }
                catch (ObjectDisposedException)
                {
                    ActiveEncoders.RemoveAt(i);
                }
            }
        }
    }

    [HarmonyPatch(typeof(CodecSettingsLoader), nameof(CodecSettingsLoader.Start))]
    [HarmonyPrefix]
    private static void CodecSettingsLoaderStartPrefix()
    {
        ApplyLiveVoiceSettings();
    }

    [HarmonyPatch(typeof(OpusEncoder), nameof(OpusEncoder.GetTargetBitrate), typeof(AudioQuality))]
    [HarmonyPostfix]
    private static void GetTargetBitratePostfix(ref int __result)
    {
        __result = Plugin.OpusBitrateKbps.Value * 1000;
    }

    [HarmonyPatch(typeof(OpusEncoder), nameof(OpusEncoder.PacketLoss), MethodType.Setter)]
    [HarmonyPrefix]
    private static void SetPacketLossPrefix(ref float value)
    {
        value = GetEffectivePacketLoss(value);
    }

    [HarmonyPatch(typeof(OpusEncoder), MethodType.Constructor, typeof(AudioQuality), typeof(FrameSize), typeof(bool))]
    [HarmonyPostfix]
    private static void OpusEncoderCtorPostfix(OpusEncoder __instance)
    {
        lock (ActiveEncoders)
        {
            ActiveEncoders.Add(new WeakReference<OpusEncoder>(__instance));
        }

        UpdateActiveOpusEncoders();
    }
}
