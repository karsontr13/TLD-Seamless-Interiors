using System.Collections.Generic;
using HarmonyLib;
using Il2Cpp;
using MelonLoader;
using UnityEngine;

namespace SeamlessInteriors
{
    [HarmonyLib.HarmonyPatch(typeof(LoadingZone), nameof(LoadingZone.OnTriggerEnter))]
    public class LoadingZoneEnterPatch
    {
        public static void Prefix(LoadingZone __instance, Collider other)
        {
            if (__instance == null || other == null || !ModServices.PlayerRefs.IsUnderPlayer(other.transform)) return;
            PortalMagicPatch.OnLoadingZone(__instance.m_PartnerLoadScene);
        }
    }
}
