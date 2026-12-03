using System;
using System.Collections.Generic;
using System.Reflection;
using Dissonance;
using Dissonance.Config;
using HarmonyLib;

namespace BetterVoice.Patches;

internal static class AudioQualityPatches
{
    private static readonly Type OpusEncoderType = AccessTools.TypeByName("Dissonance.Audio.Codecs.Opus.OpusEncoder");
    private static readonly Type CodecSettingsLoaderType = AccessTools.TypeByName("Dissonance.CodecSettingsLoader");

    private static readonly FieldInfo OpusNativeEncoderField = OpusEncoderType != null
        ? AccessTools.Field(OpusEncoderType, "_encoder")
        : null;

    private static readonly PropertyInfo NativeBitrateProperty = OpusNativeEncoderField != null
        ? AccessTools.Property(OpusNativeEncoderField.FieldType, "Bitrate")
        : null;

    private static readonly PropertyInfo NativePacketLossProperty = OpusNativeEncoderField != null
        ? AccessTools.Property(OpusNativeEncoderField.FieldType, "PacketLoss")
        : null;

    private static readonly PropertyInfo NativeFecProperty = OpusNativeEncoderField != null
        ? AccessTools.Property(OpusNativeEncoderField.FieldType, "EnableForwardErrorCorrection")
        : null;

    private static readonly List<WeakReference<object>> ActiveEncoders = new();

    internal static void ApplyPatches(Harmony harmony)
    {
        if (OpusEncoderType != null)
        {
            var getBitrate = AccessTools.Method(OpusEncoderType, "GetTargetBitrate", new[] { typeof(AudioQuality) });
            if (getBitrate != null)
            {
                harmony.Patch(
                    getBitrate,
                    postfix: new HarmonyMethod(typeof(AudioQualityPatches), nameof(GetTargetBitratePostfix)));
            }

            var ctor = AccessTools.Constructor(OpusEncoderType, new[] { typeof(AudioQuality), typeof(FrameSize), typeof(bool) });
            if (ctor != null)
            {
                harmony.Patch(
                    ctor,
                    postfix: new HarmonyMethod(typeof(AudioQualityPatches), nameof(OpusEncoderCtorPostfix)));
            }

            var setPacketLoss = AccessTools.PropertySetter(OpusEncoderType, "PacketLoss");
            if (setPacketLoss != null)
            {
                harmony.Patch(
                    setPacketLoss,
                    prefix: new HarmonyMethod(typeof(AudioQualityPatches), nameof(SetPacketLossPrefix)));
            }
        }
        else
        {
            Plugin.Logger.LogWarning("Could not find Dissonance OpusEncoder type; bitrate/FEC patch skipped.");
        }

        if (CodecSettingsLoaderType != null)
        {
            var startMethod = AccessTools.Method(CodecSettingsLoaderType, "Start");
            if (startMethod != null)
            {
                harmony.Patch(
                    startMethod,
                    prefix: new HarmonyMethod(typeof(AudioQualityPatches), nameof(CodecSettingsLoaderStartPrefix)));
            }
        }
        else
        {
            Plugin.Logger.LogWarning("Could not find Dissonance CodecSettingsLoader type; frame size/FEC patch skipped.");
        }
    }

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
        try
        {
            var settings = VoiceSettings.Instance;
            settings.Quality = AudioQuality.High;
            settings.FrameSize = Plugin.ToDissonanceFrameSize(Plugin.FrameSize.Value);
            settings.ForwardErrorCorrection = Plugin.ForwardErrorCorrection.Value;
            settings.DenoiseAmount = Plugin.NoiseSuppression.Value;
            settings.VadSensitivity = Plugin.VadSensitivity.Value;
            settings.BackgroundSoundRemovalEnabled = Plugin.BackgroundNoiseRemovalRNNoise.Value;
            settings.BackgroundSoundRemovalAmount = Plugin.BackgroundNoiseRemovalStrength.Value;
        }
        catch (Exception ex)
        {
            Plugin.Logger.LogWarning($"Failed to apply VoiceSettings: {ex.Message}");
        }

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
        if (OpusNativeEncoderField == null)
        {
            return;
        }

        int targetBitrate = Plugin.OpusBitrateKbps.Value * 1000;
        bool fecEnabled = Plugin.ForwardErrorCorrection.Value;
        float fecLossFloor = GetEffectivePacketLoss(0f);

        lock (ActiveEncoders)
        {
            for (int i = ActiveEncoders.Count - 1; i >= 0; i--)
            {
                if (!ActiveEncoders[i].TryGetTarget(out var encoderInstance) || encoderInstance == null)
                {
                    ActiveEncoders.RemoveAt(i);
                    continue;
                }

                try
                {
                    var nativeEncoder = OpusNativeEncoderField.GetValue(encoderInstance);
                    if (nativeEncoder != null)
                    {
                        NativeBitrateProperty?.SetValue(nativeEncoder, targetBitrate);
                        NativeFecProperty?.SetValue(nativeEncoder, fecEnabled);
                        NativePacketLossProperty?.SetValue(nativeEncoder, fecLossFloor);
                    }
                }
                catch
                {
                    // Encoder was likely disposed when capture stopped; drop reference.
                    ActiveEncoders.RemoveAt(i);
                }
            }
        }
    }

    private static void CodecSettingsLoaderStartPrefix()
    {
        ApplyLiveVoiceSettings();
    }

    private static void GetTargetBitratePostfix(ref int __result)
    {
        __result = Plugin.OpusBitrateKbps.Value * 1000;
    }

    private static void SetPacketLossPrefix(ref float value)
    {
        value = GetEffectivePacketLoss(value);
    }

    private static void OpusEncoderCtorPostfix(object __instance)
    {
        if (__instance == null)
        {
            return;
        }

        lock (ActiveEncoders)
        {
            ActiveEncoders.Add(new WeakReference<object>(__instance));
        }

        UpdateActiveOpusEncoders();
    }
}
