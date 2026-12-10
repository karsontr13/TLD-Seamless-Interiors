using System.Collections.Generic;
using HarmonyLib;
using Il2Cpp;
using MelonLoader;
using UnityEngine;

namespace SeamlessInteriors
{
    // The heart of the mod: every door that would trigger a scene load becomes a teleport inside the current region. This patch stops fall damage when arriving back from the mine, where the game spawns the player at a point the region lacks.
    [HarmonyLib.HarmonyPatch(typeof(FallDamage), nameof(FallDamage.ApplyFallDamage))]
    public class ArrivalFallDamagePatch
    {
        public static bool Prefix()
        {
            if (!SeamlessInteriorsMod.ArrivalProtected) return true;
            ModLogger.Info("[RETURN] Fall damage on arriving in the room was blocked.");
            return false;
        }
    }
}
