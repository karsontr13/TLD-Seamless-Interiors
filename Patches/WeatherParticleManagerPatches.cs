using HarmonyLib;
using Il2Cpp;
using Il2CppTLD.WeatherParticle;
using UnityEngine;

namespace SeamlessInteriors
{
    [HarmonyPatch(typeof(WeatherParticleManager), "ScheduleFallingSnowParticleJobs")]
    public class ParkedSnowBoxFallingPatch
    {
        public static void Prefix(WeatherParticleManager __instance) { ParkedSnowBoxShift.Apply(__instance); }
    }

    [HarmonyPatch(typeof(WeatherParticleManager), "ScheduleBlowingSnowParticleJobs")]
    public class ParkedSnowBoxBlowingPatch
    {
        public static void Prefix(WeatherParticleManager __instance) { ParkedSnowBoxShift.Apply(__instance); }
    }
}
