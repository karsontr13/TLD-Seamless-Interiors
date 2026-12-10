using System;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using Il2Cpp;
using MelonLoader;
using UnityEngine;

namespace SeamlessInteriors
{
    [HarmonyPatch(typeof(Action_WhiteoutGearRequirements), nameof(Action_WhiteoutGearRequirements.OnUpdate))]
    internal static class WhiteoutStockpilePatch
    {
        private static void Prefix(Action_WhiteoutGearRequirements __instance)
        {
            try { SeamlessInteriorsMod.WhiteoutStockpile(__instance); }
            catch (Exception exception) { ModLogger.ErrorOnce("[CHALLENGE] Whiteout", exception); }
        }
    }
}
