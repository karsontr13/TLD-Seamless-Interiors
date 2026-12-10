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

    [HarmonyLib.HarmonyPatch(typeof(Il2Cpp.DarkLightingManager), nameof(Il2Cpp.DarkLightingManager.UpdateLightmaps))]
    public class BlockClonedDarkLightingLightmapPatch
    {
        private static readonly int s_LightingStrengthId = Shader.PropertyToID("_LightingStrength");
        private static Vector4 s_Saved;
        private static SeamlessInteriorInstance s_Running;

        // A non-owner room still runs, so its tint is known for the views in; the global is put back after.
        public static bool Prefix(Il2Cpp.DarkLightingManager __instance)
        {
            s_Running = null;
            if (__instance == null) return true;

            var instance = ClonedInteriorLightingGuard.FindOwningInstance(__instance.transform);
            if (instance == null) return true;

            if (ClonedInteriorLightingGuard.IsOwner(instance))
            {
                if (ClonedInteriorLightingGuard.BlockOwnerLightmapTint) return false;
                s_Running = instance;
                return true;
            }

            s_Saved = Shader.GetGlobalVector(s_LightingStrengthId);
            s_Running = instance;
            return true;
        }

        public static System.Exception Finalizer(Il2Cpp.DarkLightingManager __instance)
        {
            var instance = s_Running;
            s_Running = null;
            if (instance == null) return null;
            ClonedInteriorLightingGuard.RecordRoomLightingStrength(instance, Shader.GetGlobalVector(s_LightingStrengthId));
            if (!ClonedInteriorLightingGuard.IsOwner(instance)) Shader.SetGlobalVector(s_LightingStrengthId, s_Saved);
            return null;
        }
    }
}
