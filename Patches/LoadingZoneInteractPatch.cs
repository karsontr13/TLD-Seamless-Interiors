using System.Collections.Generic;
using HarmonyLib;
using Il2Cpp;
using MelonLoader;
using UnityEngine;

namespace SeamlessInteriors
{
    [HarmonyLib.HarmonyPatch(typeof(LoadingZone), nameof(LoadingZone.PerformInteraction))]
    public class LoadingZoneInteractPatch
    {
        public static void Prefix(LoadingZone __instance)
        {
            if (__instance != null) PortalMagicPatch.OnLoadingZone(__instance.m_PartnerLoadScene);
        }
    }
}
