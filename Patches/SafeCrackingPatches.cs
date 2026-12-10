using HarmonyLib;
using Il2Cpp;
using MelonLoader;

namespace SeamlessInteriors
{
    // The safe's own setup, for the same reason: an empty combination on a safe that is
    // supposed to roll one is either a step that never ran or a step that threw.
    [HarmonyLib.HarmonyPatch(typeof(Il2Cpp.SafeCracking), nameof(Il2Cpp.SafeCracking.Awake))]
    public class SafeCrackingAwakeLogPatch
    {
        public static void Postfix(Il2Cpp.SafeCracking __instance)
        {
            InteractionSetupLog.Say("SafeCracking.Awake", __instance, true);
        }
    }

    [HarmonyLib.HarmonyPatch(typeof(Il2Cpp.SafeCracking), nameof(Il2Cpp.SafeCracking.Start))]
    public class SafeCrackingStartLogPatch
    {
        public static void Prefix(Il2Cpp.SafeCracking __instance)
        {
            InteractionSetupLog.Say("SafeCracking.Start ENTER", __instance, true);
        }

        // Entry and exit are logged separately: a Start that is entered and never leaves threw halfway.
        public static void Postfix(Il2Cpp.SafeCracking __instance)
        {
            InteractionSetupLog.Say("SafeCracking.Start EXIT", __instance, true);
        }
    }
}
