using Dissonance;
using HarmonyLib;

namespace BetterVoice.Patches;

[HarmonyPatch(typeof(FrameSkipDetector))]
internal static class CapturePatches
{
    [HarmonyPatch(nameof(FrameSkipDetector.IsFrameSkip), typeof(float))]
    [HarmonyPrefix]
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
