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
    // A hold-to-use door (the whaling ship's hull) is finished by LoadScene.Update calling Activate itself,
    // never PerformInteraction; it loaded the original scene. Doors already decided this frame pass.
    [HarmonyLib.HarmonyPatch(typeof(LoadScene), nameof(LoadScene.Activate), new[] { typeof(bool) })]
    public class PortalActivatePatch
    {
        public static bool Prefix(LoadScene __instance)
        {
            if (__instance == null || PortalMagicPatch.DecidedThisFrame(__instance)) return true;
            if (PortalMagicPatch.Prefix(__instance)) return true;
            // In the game a scene load ends this wait; with none, Update used the door again every frame.
            __instance.m_ActivateWhenPlayerTouchGround = false;
            GameManager.GetPlayerManagerComponent()?.ResetInteraction();
            return false;
        }
    }
}
