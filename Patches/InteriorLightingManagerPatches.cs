using HarmonyLib;
using MelonLoader;
using UnityEngine;

namespace SeamlessInteriors
{
    // A running clone's InteriorLightingManager writes the global _LightingStrength (its room tint,
    // black at night), which zeroed the ambient of the whole outdoors while outside-in portals held rooms open.
    [HarmonyLib.HarmonyPatch(typeof(Il2Cpp.InteriorLightingManager), nameof(Il2Cpp.InteriorLightingManager.Update))]
    public class KeepClonedLightingStrengthInRoomPatch
    {
        private static readonly int s_LightingStrengthId = Shader.PropertyToID("_LightingStrength");
        private static readonly System.Collections.Generic.Dictionary<int, SeamlessInteriorInstance> s_CloneOf =
            new System.Collections.Generic.Dictionary<int, SeamlessInteriorInstance>();
        private static Vector4 s_Saved;

        public static void Prefix(Il2Cpp.InteriorLightingManager __instance, out bool __state)
        {
            __state = false;
            if (__instance == null) return;

            int unityId = __instance.GetInstanceID();
            SeamlessInteriorInstance clone;
            // Only a found clone is cached: a scene-loaded room runs before it is registered as one.
            if (!s_CloneOf.TryGetValue(unityId, out clone))
            {
                clone = ClonedInteriorLightingGuard.FindOwningInstance(__instance.transform);
                if (clone != null) s_CloneOf[unityId] = clone;
            }
            // A template scene's manager (OnDemandBuild.cs) is no room anyone stands in: its write is undone too.
            if (clone == null && !ClonedInteriorLightingGuard.IsInCloneTemplateScene(__instance)) return;
            if (clone != null && ClonedInteriorLightingGuard.IsOwner(clone)) return;

            __state = true;
            s_Clone = clone;
            s_Before = Shader.GetGlobalVector(s_LightingStrengthId);
            if (ClonedInteriorLightingGuard.Owner != null) s_Saved = s_Before;
        }

        private static SeamlessInteriorInstance s_Clone;
        private static Vector4 s_Before;

        // A finalizer, so the restore also runs when Update throws (a template room's half-built light group
        // throws for a few frames while loading); the throw is swallowed, as it is unpatched.
        public static System.Exception Finalizer(bool __state)
        {
            if (!__state) return null;
            Vector4 written = Shader.GetGlobalVector(s_LightingStrengthId);
            if (written != s_Before && s_Clone != null) ClonedInteriorLightingGuard.RecordRoomLightingStrength(s_Clone, written);
            if (ClonedInteriorLightingGuard.Owner == null) Il2Cpp.LightingManager.SetLightingStrengthDefault();
            else Shader.SetGlobalVector(s_LightingStrengthId, s_Saved);
            return null;
        }
    }
}
