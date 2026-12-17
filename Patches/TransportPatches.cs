using HarmonyLib;
using Netcode.Transports.Facepunch;
using Steamworks.Data;
using Unity.Netcode;

namespace BetterVoice.Patches;

[HarmonyPatch(typeof(FacepunchTransport))]
internal static class TransportPatches
{
    [HarmonyPatch(nameof(FacepunchTransport.NetworkDeliveryToSendType), typeof(NetworkDelivery))]
    [HarmonyPostfix]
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
