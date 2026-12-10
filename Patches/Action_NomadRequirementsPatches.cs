using System;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using Il2Cpp;
using MelonLoader;
using UnityEngine;

namespace SeamlessInteriors
{
    [HarmonyPatch(typeof(Action_NomadRequirements), nameof(Action_NomadRequirements.GetCurrentSceneKey))]
    internal static class NomadSceneKeyPatch
    {
        private static void Postfix(Action_NomadRequirements __instance, ref string __result)
        {
            try { SeamlessInteriorsMod.NomadSceneKey(__instance, ref __result); }
            catch (Exception exception) { ModLogger.ErrorOnce("[CHALLENGE] Nomad", exception); }
        }
    }
}
