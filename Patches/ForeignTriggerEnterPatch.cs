using System;
using System.Collections;
using System.Reflection;
using Il2Cpp;
using Il2CppInterop.Runtime.InteropTypes;
using MelonLoader;
using UnityEngine;

namespace SeamlessInteriors
{
    [HarmonyLib.HarmonyPatch(typeof(IndoorSpaceTrigger), nameof(IndoorSpaceTrigger.OnTriggerEnter))]
    internal static class ForeignTriggerEnterPatch
    {
        private static void Postfix(IndoorSpaceTrigger __instance, Collider __0)
        {
            try { VanillaView.NoteForeignTriggerEvent(__instance, __0, true); }
            catch (System.Exception exception) { ModLogger.ErrorOnce("[VANILLA-SPACE] Noting a trigger enter failed", exception); }
        }
    }
}
