using HarmonyLib;
using Il2Cpp;
using Il2CppInterop.Runtime.InteropTypes.Arrays;
using MelonLoader;
using UnityEngine;

namespace SeamlessInteriors
{
    // Leaving for the main menu: the stand-in eye is let go before the scene starts coming down, on both of the game's routes to the menu.
    [HarmonyLib.HarmonyPatch(typeof(Il2Cpp.GameManager), nameof(Il2Cpp.GameManager.DoExitToMainMenu))]
    public class ParkedCullEyeExitToMenuPatch
    {
        public static void Prefix()
        {
            ParkedCullEye.SuspendParkedCullEyeForSceneExit();
        }
    }
}
