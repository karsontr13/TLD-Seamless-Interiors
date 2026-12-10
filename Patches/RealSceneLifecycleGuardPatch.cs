using System;
using System.Collections;
using System.Reflection;
using Il2Cpp;
using Il2CppInterop.Runtime.InteropTypes;
using MelonLoader;
using UnityEngine;

namespace SeamlessInteriors
{
    // The game's own load and save steps: mods see the scene the game really loads or saves, the region.
    // SI's replays for a building call other mods' patches directly and never pass through here.
    [HarmonyLib.HarmonyPatch]
    internal static class RealSceneLifecycleGuardPatch
    {
        private static System.Collections.Generic.IEnumerable<System.Reflection.MethodBase> TargetMethods()
        {
            var targets = new System.Reflection.MethodBase[]
            {
                HarmonyLib.AccessTools.Method(typeof(Il2Cpp.GameManager), "Awake"),
                HarmonyLib.AccessTools.Method(typeof(Il2Cpp.GameManager), "Start"),
                HarmonyLib.AccessTools.Method(typeof(Il2Cpp.GameManager), "InstantiatePlayerObject"),
                HarmonyLib.AccessTools.Method(typeof(Il2Cpp.QualitySettingsManager), "ApplyCurrentQualitySettings"),
                HarmonyLib.AccessTools.Method(typeof(Il2Cpp.SaveGameSystem), "LoadSceneData"),
                HarmonyLib.AccessTools.Method(typeof(Il2Cpp.SaveGameSystem), "SaveSceneData")
            };
            foreach (var target in targets)
                if (target != null) yield return target;
        }

        [HarmonyLib.HarmonyPriority(HarmonyLib.Priority.First)]
        private static void Prefix() { SeamlessInteriorsMod.EnterUnitySceneCallback(); }

        private static void Finalizer() { SeamlessInteriorsMod.ExitUnitySceneCallback(); }
    }
}
