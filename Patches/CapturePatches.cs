using System;
using HarmonyLib;

namespace BetterVoice.Patches;

internal static class CapturePatches
{
    private static readonly Type FrameSkipDetectorType = AccessTools.TypeByName("Dissonance.FrameSkipDetector");

    internal static void ApplyPatches(Harmony harmony)
    {
        if (FrameSkipDetectorType == null)
        {
            Plugin.Logger.LogWarning("Could not find Dissonance.FrameSkipDetector; hitch mic-reset patch skipped.");
            return;
        }

        var isFrameSkip = AccessTools.Method(FrameSkipDetectorType, "IsFrameSkip", new[] { typeof(float) });
        if (isFrameSkip != null)
        {
            harmony.Patch(
                isFrameSkip,
                prefix: new HarmonyMethod(typeof(CapturePatches), nameof(IsFrameSkipPrefix)));
        }
    }

    private static bool IsFrameSkipPrefix(float deltaTime, ref bool __result)
    {
        if (Plugin.PreventHitchMicReset.Value && deltaTime < 2.0f)
        {
            __result = false;
            return false;
        }

        return true;
    }
}
