using HarmonyLib;
using Il2Cpp;
using MelonLoader;

namespace SeamlessInteriors
{
    [HarmonyLib.HarmonyPatch(typeof(Il2Cpp.ContainerInteraction), nameof(Il2Cpp.ContainerInteraction.Awake))]
    public class ContainerInteractionAwakeLogPatch
    {
        public static void Postfix(Il2Cpp.ContainerInteraction __instance)
        {
            InteractionSetupLog.Say("ContainerInteraction.Awake", __instance);
        }
    }

    // Fires exactly when an interaction finishes wiring itself up (BaseInteraction.Start calls InitializeInteraction, which ContainerInteraction overrides).
    [HarmonyLib.HarmonyPatch(typeof(Il2Cpp.ContainerInteraction), nameof(Il2Cpp.ContainerInteraction.InitializeInteraction))]
    public class ContainerInteractionInitLogPatch
    {
        public static void Postfix(Il2Cpp.ContainerInteraction __instance)
        {
            InteractionSetupLog.Say("ContainerInteraction.InitializeInteraction", __instance);
        }
    }
}
