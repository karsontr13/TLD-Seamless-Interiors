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
            ModServices.InteractionSetupLog.Say("ContainerInteraction.Awake", __instance);
        }
    }
}
