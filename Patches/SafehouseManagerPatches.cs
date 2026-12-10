using Il2Cpp;
using Il2CppTLD.Placement;
using MelonLoader;
using UnityEngine;

namespace SeamlessInteriors
{
    // Cloned interiors sit in the region scene, which the game calls "outdoors",
    // so safehouse customization would be refused. Allow it inside any instance.
    [HarmonyLib.HarmonyPatch(typeof(SafehouseManager), nameof(SafehouseManager.InCustomizableSafehouse))]
    public class AllowCustomizationOutdoorsPatch
    {
        public static void Postfix(ref bool __result)
        {
            if (__result) return;
            SeamlessInteriorsMod.PerfProbe.Count(SeamlessInteriorsMod.PerfProbe.Hit.CustomizableSafehouse);

            // The HUD asks every frame: the door state answers without raycasts.
            if (SeamlessInteriorsMod.s_IsPlayerInsideClone) __result = true;
        }
    }

    // StartCustomizing asks CanClearJunk for the "R" prompt inside the same call, so the
    // clone's state has to be in the flag before it runs.
    [HarmonyLib.HarmonyPatch(typeof(SafehouseManager), nameof(SafehouseManager.StartCustomizing))]
    public class JunkFlagOnStartCustomizingPatch
    {
        public static void Prefix()
        {
            try { SeamlessInteriorsMod.OnStartCustomizing(); }
            catch (System.Exception exception) { ModLogger.ErrorOnce("[JUNK] StartCustomizing prefix error", exception); }
        }
    }

    [HarmonyLib.HarmonyPatch(typeof(SafehouseManager), nameof(SafehouseManager.StartCustomizing))]
    public class ProbeAfterStartCustomizingPatch
    {
        public static void Postfix()
        {
            try { SeamlessInteriorsMod.ReapplyAllInteriorProbes(); }
            catch (System.Exception exception) { ModLogger.ErrorOnce("[INTERIOR-PROBES] StartCustomizing postfix", exception); }
        }
    }

    [HarmonyLib.HarmonyPatch(typeof(SafehouseManager), nameof(SafehouseManager.StopCustomizing))]
    public class ProbeAfterStopCustomizingPatch
    {
        public static void Postfix()
        {
            try { SeamlessInteriorsMod.ReapplyAllInteriorProbes(); }
            catch (System.Exception exception) { ModLogger.ErrorOnce("[INTERIOR-PROBES] StopCustomizing postfix", exception); }
        }
    }

    [HarmonyLib.HarmonyPatch(typeof(SafehouseManager), nameof(SafehouseManager.DisableOutlinePropertyBlock))]
    public class ProbeAfterOutlineOffPatch
    {
        public static void Postfix(Il2CppSystem.Collections.Generic.List<Renderer> renderers)
        {
            try { SeamlessInteriorsMod.ReapplyInteriorProbes(renderers); }
            catch (System.Exception exception) { ModLogger.ErrorOnce("[INTERIOR-PROBES] DisableOutlinePropertyBlock postfix", exception); }
        }
    }

    // Decoration items dropped inside a clone must count as "inside the safehouse".
    [HarmonyLib.HarmonyPatch(typeof(SafehouseManager), nameof(SafehouseManager.IsDecorationItemInsideSafehouse))]
    public class AllowDecorationPlacementPatch
    {
        public static void Postfix(Il2Cpp.DecorationItem item, ref bool __result)
        {
            if (__result) return;
            SeamlessInteriorsMod.PerfProbe.Count(SeamlessInteriorsMod.PerfProbe.Hit.DecorationInside);

            Transform playerTransform = GameManager.GetPlayerTransform();
            if (playerTransform != null && SeamlessInteriorsMod.IsPositionInsideAnyInstance(playerTransform.position))
            {
                __result = true;
            }
        }
    }
}
