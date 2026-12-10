using HarmonyLib;
using MelonLoader;
using UnityEngine;

namespace SeamlessInteriors
{
    [HarmonyLib.HarmonyPatch(typeof(Il2Cpp.DarkLightingManager), nameof(Il2Cpp.DarkLightingManager.UpdateAmbient))]
    public class BlockClonedDarkLightingAmbientPatch
    {
        public static bool Prefix(Il2Cpp.DarkLightingManager __instance, out bool __state)
        {
            __state = false;
            if (__instance == null) return true;

            var instance = ClonedInteriorLightingGuard.FindOwningInstance(__instance.transform);
            if (instance == null) return !ClonedInteriorLightingGuard.IsInCloneTemplateScene(__instance);

            if (ClonedInteriorLightingGuard.IsOwner(instance))
            {
                ClonedInteriorLightingGuard.BeginOwnerWrite();
                __state = true;
                return true;
            }

            ClonedInteriorLightingGuard.LogOnce(instance, __instance, "UpdateAmbient (global ambient)");
            return false;
        }

        public static void Postfix(bool __state)
        {
            if (!__state) return;
            ClonedInteriorLightingGuard.EndOwnerWrite();
        }
    }
}
