using HarmonyLib;
using Il2Cpp;
using MelonLoader;

namespace SeamlessInteriors
{
    // Did this object's setup ever run? Watches the four interaction setup entry points and logs whether they ran for the safe and the locker (verbose only).
    internal static class InteractionSetupLog
    {
        // Name filter, not a line budget: only the two objects in question are logged, with the cap as a runaway guard.
        private const int LIMIT = 400;
        private static int s_Lines;

        private static bool Interesting(string name)
        {
            if (string.IsNullOrEmpty(name)) return false;

            return name.IndexOf("Safe", System.StringComparison.OrdinalIgnoreCase) >= 0
                || name.IndexOf("Locker", System.StringComparison.OrdinalIgnoreCase) >= 0;
        }

        // alwaysLog is for the safe's own components: there are only a handful of them in
        // a region, and every one of them is evidence.
        public static void Say(string what, UnityEngine.Component component, bool alwaysLog = false)
        {
            if (!SeamlessInteriorsMod.s_DebugBounds) return;
            if (s_Lines >= LIMIT) return;

            string name = "?";
            try { name = component != null && component.gameObject != null ? component.gameObject.name : "(none)"; }
            catch (System.Exception exception) { ModLogger.ErrorOnce("[INTERACTION-DIAG] Reading the component's name failed", exception); }

            if (!alwaysLog && !Interesting(name)) return;

            s_Lines++;
            ModLogger.Info($"[SETUP] {what} '{name}'");
        }

        public static void Reset() { s_Lines = 0; }
    }

    // Not patched: BaseInteraction.Start, since hooking a Unity message on the abstract base under IL2CPP took the game down; InitializeInteraction answers the same question.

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
