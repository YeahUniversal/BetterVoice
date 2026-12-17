using System.Runtime.CompilerServices;
using HarmonyLib;
using UnityEngine;

namespace BetterVoice.Patches;

[HarmonyPatch(typeof(OccludeAudio))]
internal static class AudioFilterPatches
{
    private sealed class CachedVoiceFlags
    {
        public bool IsPlayerVoice;
    }

    private static readonly ConditionalWeakTable<OccludeAudio, CachedVoiceFlags> VoiceCache = new();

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

    [HarmonyPatch(nameof(OccludeAudio.Update))]
    [HarmonyPrefix]
    private static void UpdatePrefix(OccludeAudio __instance, out float __state)
    {
        __state = -1f;
        if (!IsPlayerVoice(__instance))
        {
            return;
        }

        if (__instance.lowPassFilter != null)
        {
            __state = __instance.lowPassFilter.cutoffFrequency;
        }
    }

    [HarmonyPatch(nameof(OccludeAudio.Update))]
    [HarmonyPostfix]
    private static void UpdatePostfix(OccludeAudio __instance, float __state)
    {
        if (__state < 0f || !IsPlayerVoice(__instance))
        {
            return;
        }

        var audioSource = __instance.thisAudio;
        if (audioSource != null && audioSource.isVirtual)
        {
            return;
        }

        if (Plugin.DisableFacilityVoiceReverb.Value && __instance.useReverb && __instance.reverbFilter != null)
        {
            __instance.reverbFilter.enabled = false;
        }

        if (__instance.overridingLowPass || __instance.lowPassFilter == null)
        {
            return;
        }

        float clearCutoff = Plugin.ClearVoiceHighCutoffHz.Value;
        if (!__instance.occluded)
        {
            if (clearCutoff > 10001f)
            {
                __instance.lowPassFilter.cutoffFrequency = Mathf.Lerp(__state, clearCutoff, Time.deltaTime * 8f);
            }
            return;
        }

        float intensity = Plugin.WallOcclusionIntensity.Value;
        if (intensity < 0.999f && StartOfRound.Instance.audioListener != null && audioSource != null)
        {
            float dist = Vector3.Distance(StartOfRound.Instance.audioListener.transform.position, __instance.transform.position);
            float denom = dist / Mathf.Max(0.01f, audioSource.maxDistance / 2f);
            float vanillaTarget = denom > 0.0001f ? Mathf.Clamp(2500f / denom, 900f, 4000f) : 4000f;
            float blendedTarget = Mathf.Lerp(clearCutoff, vanillaTarget, intensity);
            __instance.lowPassFilter.cutoffFrequency = Mathf.Lerp(__state, blendedTarget, Time.deltaTime * 8f);
        }
    }
}
