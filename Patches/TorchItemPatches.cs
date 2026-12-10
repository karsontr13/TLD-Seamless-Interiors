using Il2Cpp;
using UnityEngine;

namespace SeamlessInteriors
{
    [HarmonyLib.HarmonyPatch(typeof(TorchItem), nameof(TorchItem.Update))]
    public class TorchWindowWindPatch
    {
        public static void Postfix(TorchItem __instance) { WindowWeather.MaybeBlowOutTorchAtWindow(__instance); }
    }
}
