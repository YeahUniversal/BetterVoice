using HarmonyLib;
using Netcode.Transports.Facepunch;
using Steamworks.Data;
using Unity.Netcode;

namespace BetterVoice.Patches;

internal static class TransportPatches
{
    internal static void ApplyPatches(Harmony harmony)
    {
        var method = AccessTools.Method(
            typeof(FacepunchTransport),
            "NetworkDeliveryToSendType",
            new[] { typeof(NetworkDelivery) });

        if (method != null)
        {
            harmony.Patch(
                method,
                postfix: new HarmonyMethod(typeof(TransportPatches), nameof(NetworkDeliveryToSendTypePostfix)));
        }
        else
        {
            Plugin.Logger.LogWarning("Could not find FacepunchTransport.NetworkDeliveryToSendType; NoNagle patch skipped.");
        }
    }

    private static void NetworkDeliveryToSendTypePostfix(NetworkDelivery delivery, ref SendType __result)
    {
        if (!Plugin.DisableTransportNagle.Value)
        {
            return;
        }

        if (delivery == NetworkDelivery.Unreliable || delivery == NetworkDelivery.UnreliableSequenced)
        {
            __result = SendType.Unreliable | SendType.NoNagle;
        }
    }
}
