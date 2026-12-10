using System;
using System.Collections;
using System.Reflection;
using Il2Cpp;
using Il2CppInterop.Runtime.InteropTypes;
using MelonLoader;
using UnityEngine;

namespace SeamlessInteriors
{
    // Unity announces scene loads and unloads here, and MelonLoader reads the scene's name inside.
    // Running first, this keeps the scene view off until the callback is over.
    [HarmonyLib.HarmonyPatch(typeof(UnityEngine.SceneManagement.SceneManager), "Internal_SceneLoaded")]
    internal static class SceneLoadedViewGuardPatch
    {
        [HarmonyLib.HarmonyPriority(HarmonyLib.Priority.First)]
        private static void Prefix() { SeamlessInteriorsMod.EnterUnitySceneCallback(); }

        private static void Finalizer() { SeamlessInteriorsMod.ExitUnitySceneCallback(); }
    }

    [HarmonyLib.HarmonyPatch(typeof(UnityEngine.SceneManagement.SceneManager), "Internal_SceneUnloaded")]
    internal static class SceneUnloadedViewGuardPatch
    {
        [HarmonyLib.HarmonyPriority(HarmonyLib.Priority.First)]
        private static void Prefix() { SeamlessInteriorsMod.EnterUnitySceneCallback(); }

        private static void Finalizer() { SeamlessInteriorsMod.ExitUnitySceneCallback(); }
    }
}
