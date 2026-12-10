using HarmonyLib;
using MelonLoader;
using UnityEngine;

namespace SeamlessInteriors
{
    [HarmonyLib.HarmonyPatch(typeof(Il2Cpp.TodAmbientLight), nameof(Il2Cpp.TodAmbientLight.SetAmbientLightValue))]
    public class BlockClonedInteriorAmbientPatch
    {
        public static bool Prefix(Il2Cpp.TodAmbientLight __instance, out bool __state)
        {
            __state = false;
            if (__instance == null) return true;

            var instance = ClonedInteriorLightingGuard.FindOwningInstance(__instance.transform);

            if (instance == null && ClonedInteriorLightingGuard.IsInCloneTemplateScene(__instance)) return false;

            if (instance == null)
            {
                // Not a clone: the outside world's TodAmbientLight (or one the owner picked up by mistake); a call inside the owner's write window is let through, otherwise the outdoor writer is cut off here because Utils.SetAmbientLight may be inlined.
                if (ClonedInteriorLightingGuard.IsOwnerWriting
                    && !ClonedInteriorLightingGuard.OwnerAmbientOrphan) return true;

                if (!ClonedInteriorLightingGuard.OwnerAmbientEstablished) return true;
                return ClonedInteriorLightingGuard.BeginExteriorSample();
            }

            if (ClonedInteriorLightingGuard.IsOwner(instance))
            {
                // The owner: allow the write and open the window for the Utils patch.
                ClonedInteriorLightingGuard.BeginOwnerWrite();
                __state = true;
                return true;
            }

            ClonedInteriorLightingGuard.LogOnce(instance, __instance, "global ambient yazmasi");
            return false; // do not run the original
        }

        public static void Postfix(bool __state)
        {
            ClonedInteriorLightingGuard.EndExteriorSample();
            if (!__state) return;
            ClonedInteriorLightingGuard.EndOwnerWrite();
        }
    }
}
