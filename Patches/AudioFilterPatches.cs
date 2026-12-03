using System.Runtime.CompilerServices;
using HarmonyLib;
using UnityEngine;

namespace BetterVoice.Patches;

internal static class AudioFilterPatches
{
    private sealed class CachedVoiceFlags
    {
        public bool IsPlayerVoice;
    }

    private static readonly ConditionalWeakTable<OccludeAudio, CachedVoiceFlags> VoiceCache = new();

    private static readonly AccessTools.FieldRef<OccludeAudio, AudioLowPassFilter> LowPassFilterRef =
        AccessTools.FieldRefAccess<OccludeAudio, AudioLowPassFilter>("lowPassFilter");

    private static readonly AccessTools.FieldRef<OccludeAudio, AudioReverbFilter> ReverbFilterRef =
        AccessTools.FieldRefAccess<OccludeAudio, AudioReverbFilter>("reverbFilter");

    private static readonly AccessTools.FieldRef<OccludeAudio, bool> OccludedRef =
        AccessTools.FieldRefAccess<OccludeAudio, bool>("occluded");

    private static readonly AccessTools.FieldRef<OccludeAudio, AudioSource> ThisAudioRef =
        AccessTools.FieldRefAccess<OccludeAudio, AudioSource>("thisAudio");

    internal static void ApplyPatches(Harmony harmony)
    {
        var updateMethod = AccessTools.Method(typeof(OccludeAudio), "Update");
        if (updateMethod != null)
        {
            harmony.Patch(
                updateMethod,
                prefix: new HarmonyMethod(typeof(AudioFilterPatches), nameof(OccludeAudioUpdatePrefix)),
                postfix: new HarmonyMethod(typeof(AudioFilterPatches), nameof(OccludeAudioUpdatePostfix)));
        }
    }

    private static bool IsPlayerVoice(OccludeAudio instance)
    {
        if (VoiceCache.TryGetValue(instance, out var cached))
        {
            return cached.IsPlayerVoice;
        }

        bool isPlayer = instance.GetComponent<PlayerVoiceIngameSettings>() != null;
        VoiceCache.Add(instance, new CachedVoiceFlags { IsPlayerVoice = isPlayer });
        return isPlayer;
    }

    private static void OccludeAudioUpdatePrefix(OccludeAudio __instance, out float __state)
    {
        __state = -1f;
        if (__instance == null || !IsPlayerVoice(__instance))
        {
            return;
        }

        var lowPass = LowPassFilterRef(__instance);
        if (lowPass != null)
        {
            __state = lowPass.cutoffFrequency;
        }
    }

    private static void OccludeAudioUpdatePostfix(OccludeAudio __instance, float __state)
    {
        if (__instance == null || __state < 0f || !IsPlayerVoice(__instance))
        {
            return;
        }

        var audioSource = ThisAudioRef(__instance);
        if (audioSource != null && audioSource.isVirtual)
        {
            return;
        }

        if (Plugin.DisableFacilityVoiceReverb.Value && __instance.useReverb)
        {
            var reverb = ReverbFilterRef(__instance);
            if (reverb != null)
            {
                reverb.enabled = false;
            }
        }

        if (__instance.overridingLowPass)
        {
            return;
        }

        var lowPass = LowPassFilterRef(__instance);
        if (lowPass == null)
        {
            return;
        }

        float clearCutoff = Plugin.ClearVoiceHighCutoffHz.Value;
        bool isOccluded = OccludedRef(__instance);

        if (!isOccluded)
        {
            if (clearCutoff > 10001f)
            {
                lowPass.cutoffFrequency = Mathf.Lerp(__state, clearCutoff, Time.deltaTime * 8f);
            }
            return;
        }

        float intensity = Plugin.WallOcclusionIntensity.Value;
        if (intensity < 0.999f && StartOfRound.Instance != null && StartOfRound.Instance.audioListener != null && audioSource != null)
        {
            float dist = Vector3.Distance(StartOfRound.Instance.audioListener.transform.position, __instance.transform.position);
            float denom = dist / Mathf.Max(0.01f, audioSource.maxDistance / 2f);
            float vanillaTarget = denom > 0.0001f ? Mathf.Clamp(2500f / denom, 900f, 4000f) : 4000f;
            float blendedTarget = Mathf.Lerp(clearCutoff, vanillaTarget, intensity);
            lowPass.cutoffFrequency = Mathf.Lerp(__state, blendedTarget, Time.deltaTime * 8f);
        }
    }
}
