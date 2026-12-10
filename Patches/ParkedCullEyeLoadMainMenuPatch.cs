using HarmonyLib;
using Il2Cpp;
using Il2CppInterop.Runtime.InteropTypes.Arrays;
using MelonLoader;
using UnityEngine;

namespace SeamlessInteriors
{
    [HarmonyLib.HarmonyPatch(typeof(Il2Cpp.GameManager), nameof(Il2Cpp.GameManager.LoadMainMenu))]
    public class ParkedCullEyeLoadMainMenuPatch
    {
        public static void Prefix()
        {
            ParkedCullEye.SuspendParkedCullEyeForSceneExit();
        }
    }
}
