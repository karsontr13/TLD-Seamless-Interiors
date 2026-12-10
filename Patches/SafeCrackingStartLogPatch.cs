using HarmonyLib;
using Il2Cpp;
using MelonLoader;

namespace SeamlessInteriors
{
    [HarmonyLib.HarmonyPatch(typeof(Il2Cpp.SafeCracking), nameof(Il2Cpp.SafeCracking.Start))]
    public class SafeCrackingStartLogPatch
    {
        public static void Prefix(Il2Cpp.SafeCracking __instance)
        {
            ModServices.InteractionSetupLog.Say("SafeCracking.Start ENTER", __instance, true);
        }

        // Entry and exit are logged separately: a Start that is entered and never leaves threw halfway.
        public static void Postfix(Il2Cpp.SafeCracking __instance)
        {
            ModServices.InteractionSetupLog.Say("SafeCracking.Start EXIT", __instance, true);
        }
    }
}
