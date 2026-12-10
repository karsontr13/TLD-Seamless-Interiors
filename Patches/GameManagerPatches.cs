using HarmonyLib;
using Il2Cpp;
using Il2CppInterop.Runtime.InteropTypes.Arrays;
using MelonLoader;
using UnityEngine;

namespace SeamlessInteriors
{
    // An interior scene loaded for cloning brings its own GameManager along.
    // That duplicate would fight the real one, so it is killed on Awake.
    [HarmonyLib.HarmonyPatch(typeof(GameManager), "Awake")]
    public class PreventFakeManagerPatch
    {
        public static bool Prefix(GameManager __instance)
        {
            string sceneName = SeamlessInteriorsMod.RealSceneName(__instance.gameObject.scene);
            // Base name of the _SANDBOX / _DLC01 variants too: LakeCabinC_SANDBOX's manager slipped through.
            string baseName = SeamlessInteriorsMod.GetInteriorBaseName(sceneName);

            // A GameManager waking inside a template we are cloning, or inside a clone, is fake:
            // destroy it and skip the original Awake.
            if (SeamlessInteriorsMod.IsUnderAnyMasterInteriorPublic(__instance.transform))
            {
                // Only the component: its object may carry room content.
                UnityEngine.Object.Destroy(__instance);
                return false;
            }
            if (SeamlessInteriorsMod.IsPrewarmingTemplate(baseName))
            {
                UnityEngine.Object.Destroy(__instance.gameObject);
                return false;
            }
            foreach (var instance in SeamlessInteriorsMod.ActiveInteriors.Values)
            {
                if (instance.IsCloningRoutineActive && baseName != null && baseName == instance.Config.InteriorSceneBaseName)
                {
                    UnityEngine.Object.Destroy(__instance.gameObject);
                    return false;
                }
            }
            return true;
        }
    }

    // Leaving for the main menu: the stand-in eye is let go before the scene starts coming down, on both of the game's routes to the menu.
    [HarmonyLib.HarmonyPatch(typeof(Il2Cpp.GameManager), nameof(Il2Cpp.GameManager.DoExitToMainMenu))]
    public class ParkedCullEyeExitToMenuPatch
    {
        public static void Prefix()
        {
            SeamlessInteriorsMod.SuspendParkedCullEyeForSceneExit();
        }
    }

    [HarmonyLib.HarmonyPatch(typeof(Il2Cpp.GameManager), nameof(Il2Cpp.GameManager.LoadMainMenu))]
    public class ParkedCullEyeLoadMainMenuPatch
    {
        public static void Prefix()
        {
            SeamlessInteriorsMod.SuspendParkedCullEyeForSceneExit();
        }
    }
}
