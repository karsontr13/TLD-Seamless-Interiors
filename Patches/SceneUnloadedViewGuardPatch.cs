using System;
using System.Collections;
using System.Reflection;
using Il2Cpp;
using Il2CppInterop.Runtime.InteropTypes;
using MelonLoader;
using UnityEngine;

namespace SeamlessInteriors
{
    [HarmonyLib.HarmonyPatch(typeof(UnityEngine.SceneManagement.SceneManager), "Internal_SceneUnloaded")]
    internal static class SceneUnloadedViewGuardPatch
    {
        [HarmonyLib.HarmonyPriority(HarmonyLib.Priority.First)]
        private static void Prefix() { VanillaView.EnterUnitySceneCallback(); }

        private static void Finalizer() { VanillaView.ExitUnitySceneCallback(); }
    }
}
