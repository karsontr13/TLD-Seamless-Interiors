using Il2Cpp;
using UnityEngine;

namespace SeamlessInteriors
{
    [HarmonyLib.HarmonyPatch(typeof(TorchItem), nameof(TorchItem.Update))]
    public class TorchWindowWindPatch
    {
        public static void Postfix(TorchItem __instance) { SeamlessInteriorsMod.MaybeBlowOutTorchAtWindow(__instance); }
    }
}
