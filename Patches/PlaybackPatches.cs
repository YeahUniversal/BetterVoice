using System;
using Dissonance;
using Dissonance.Audio.Playback;
using HarmonyLib;

namespace BetterVoice.Patches;

internal static class PlaybackPatches
{
    internal static void ApplyPatches(Harmony harmony)
    {
        var delayGetter = AccessTools.PropertyGetter(typeof(SpeechSession), nameof(SpeechSession.Delay));
        if (delayGetter != null)
        {
            harmony.Patch(
                delayGetter,
                postfix: new HarmonyMethod(typeof(PlaybackPatches), nameof(SpeechSessionDelayPostfix)));
        }
        else
        {
            Plugin.Logger.LogWarning("Could not find SpeechSession.Delay getter; jitter buffer floor patch skipped.");
        }

        var broadcastUpdate = AccessTools.Method(typeof(VoiceBroadcastTrigger), "Update");
        if (broadcastUpdate != null)
        {
            harmony.Patch(
                broadcastUpdate,
                prefix: new HarmonyMethod(typeof(PlaybackPatches), nameof(VoiceBroadcastTriggerUpdatePrefix)));
        }
        else
        {
            Plugin.Logger.LogWarning("Could not find VoiceBroadcastTrigger.Update; VAD hang-time patch skipped.");
        }
    }

    private static void SpeechSessionDelayPostfix(ref TimeSpan __result)
    {
        int minMs = Plugin.MinJitterBufferMs.Value;
        if (minMs <= 0)
        {
            return;
        }

        // Clamp safely within Dissonance's 750ms max delay ceiling.
        double clampedMs = Math.Min(750.0, minMs);
        if (__result.TotalMilliseconds < clampedMs)
        {
            __result = TimeSpan.FromMilliseconds(clampedMs);
        }
    }

    private static void VoiceBroadcastTriggerUpdatePrefix(VoiceBroadcastTrigger __instance)
    {
        if (__instance == null || __instance.ActivationFader == null)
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
