using System;
using Dissonance;
using Dissonance.Audio.Playback;
using HarmonyLib;

namespace BetterVoice.Patches;

[HarmonyPatch]
internal static class PlaybackPatches
{
    [HarmonyPatch(typeof(SpeechSession), nameof(SpeechSession.Delay), MethodType.Getter)]
    [HarmonyPostfix]
    private static void SpeechSessionDelayPostfix(ref TimeSpan __result)
    {
        int minMs = Plugin.MinJitterBufferMs.Value;
        if (minMs <= 0)
        {
            return;
        }

        double clampedMs = Math.Min(750.0, minMs);
        if (__result.TotalMilliseconds < clampedMs)
        {
            __result = TimeSpan.FromMilliseconds(clampedMs);
        }
    }

    [HarmonyPatch(typeof(VoiceBroadcastTrigger), nameof(VoiceBroadcastTrigger.Update))]
    [HarmonyPrefix]
    private static void VoiceBroadcastTriggerUpdatePrefix(VoiceBroadcastTrigger __instance)
    {
        if (__instance.ActivationFader == null)
        {
            return;
        }

        int hangMs = Plugin.VoiceActivationHangTimeMs.Value;
        if (hangMs >= 150)
        {
            var desired = TimeSpan.FromMilliseconds(hangMs);
            if (__instance.ActivationFader.FadeOut != desired)
            {
                __instance.ActivationFader.FadeOut = desired;
            }
        }
    }
}
