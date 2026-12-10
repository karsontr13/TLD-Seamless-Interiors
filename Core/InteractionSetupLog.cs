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
}
