using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Text;
using HarmonyLib;
using Il2Cpp;
using MelonLoader;
using UnityEngine;

namespace SeamlessInteriors
{
    // Walk-in transitions (the whaling ship's hull opening) fire from OnTriggerEnter and never
    // reach PerformInteraction; route the player's contact through the same door logic.
    [HarmonyLib.HarmonyPatch(typeof(LoadScene), nameof(LoadScene.OnTriggerEnter))]
    public class PortalContactPatch
    {
        public static bool Prefix(LoadScene __instance, Collider other)
        {
            if (__instance == null || other == null || !__instance.m_TransitionOnContact) return true;
            if (!ModServices.PlayerRefs.IsUnderPlayer(other.transform)) return true;
            if (PortalMagicPatch.Prefix(__instance)) return true;

            // No click ended this one: drop the hovered trigger, or the clone's exit prompt stays on screen.
            GameManager.GetPlayerManagerComponent()?.ResetInteraction();
            return false;
        }
    }
}
