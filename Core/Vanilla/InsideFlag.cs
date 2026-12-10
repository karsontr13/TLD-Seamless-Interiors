using MelonLoader;
using UnityEngine;

namespace SeamlessInteriors
{
    internal static class InsideFlag
    {
        // The "player is inside a clone" flag drives the wind shelter, occlusion and indoor temperature patches; a guard clears it when no clone is open, together with the saved state that would restore it.

        // Checked this often rather than every frame; a stuck flag is not urgent.
        private const float INSIDE_FLAG_CHECK_INTERVAL = 0.5f;

        // How many consecutive checks must agree before the flag is cleared. Matches the
        // confidence the visibility watchdog demands before it force-closes a clone.
        private const int INSIDE_FLAG_CONFIRMATIONS = 6;

        private static float s_NextInsideFlagCheckTime = 0f;
        private static int s_InsideFlagOutsideConfirmations = 0;
        private static bool s_InsideFlagParkedWarned;

        // Does any building the mod handles in this scene answer to this instance id? Used to spot a saved "player is inside" entry from another region or save.
        public static bool SceneOwnsInstanceId(string sceneName, string instanceId)
        {
            if (string.IsNullOrEmpty(instanceId)) return false;

            foreach (var config in SeamlessInteriorsMod.SupportedInteriors)
            {
                if (config == null) continue;
                if (config.ExteriorSceneName == sceneName && config.ResolvedInstanceId == instanceId)
                    return true;
            }
            return false;
        }

        // There is deliberately no always-on "is the player in a room" check; failures happen at a load and the load is covered where it happens (ResolvePlayerInside).

        public static void TickPlayerInsideCloneFlagGuard()
        {
            if (!SeamlessInteriorsMod.s_IsPlayerInsideClone)
            {
                s_InsideFlagOutsideConfirmations = 0;
                return;
            }

            if (Time.time < s_NextInsideFlagCheckTime) return;
            s_NextInsideFlagCheckTime = Time.time + INSIDE_FLAG_CHECK_INTERVAL;

            // Not at the main menu and never against a save that is not loaded: there the in-memory flag may go quietly, but the save's own record may not be wiped.
            if (Il2Cpp.GameManager.IsMainMenuActive() || SeamlessInteriorsMod.ActiveInteriors.Count == 0)
            {
                s_InsideFlagOutsideConfirmations = 0;
                if (Il2Cpp.GameManager.IsMainMenuActive())
                {
                    SeamlessInteriorsMod.MarkPlayerOutside("main menu");
                    SeamlessInteriorsMod.SetAudioOcclusion(false);
                }
                return;
            }

            // A door transition owns the flag for a moment after it runs.
            if (Time.time - SeamlessInteriorsMod.s_LastPortalUseTime <= SeamlessInteriorsMod.PORTAL_SUPPRESS_WINDOW)
            {
                s_InsideFlagOutsideConfirmations = 0;
                return;
            }

            // Right after a load the saved state outranks everything else, since the clone the player saved in may not be built yet.
            if (SeamlessInteriorsMod.IsLoadStateAuthoritative() || SeamlessInteriorsMod.IsCloningNearPlayer() || SeamlessInteriorsMod.s_ScreenHeldBlack)
            {
                s_InsideFlagOutsideConfirmations = 0;
                return;
            }

            // The deciding test is not geometric: entering a building opens its clone, so with every clone closed the player cannot be inside it.
            foreach (var instance in SeamlessInteriorsMod.ActiveInteriors.Values)
            {
                // A building being built far away is switched on unseen, with nobody inside it.
                if (instance == null || instance.IsCloningRoutineActive) continue;
                if (instance.MasterInterior == null) continue;
                if (instance.MasterInterior.activeInHierarchy)
                {
                    s_InsideFlagOutsideConfirmations = 0;
                    return;
                }
            }

            // "No clone is open" is not the same as "the player is outside": for a parked building the padded box settles it by position; for a co-located building the clone-open rule stands alone.
            Transform playerTransform = Il2Cpp.GameManager.GetPlayerTransform();
            if (playerTransform != null)
            {
                foreach (var instance in SeamlessInteriorsMod.ActiveInteriors.Values)
                {
                    if (instance == null || !instance.IsPositionInParkedRoom(playerTransform.position, 2f)) continue;

                    s_InsideFlagOutsideConfirmations = 0;
                    if (!s_InsideFlagParkedWarned)
                    {
                        s_InsideFlagParkedWarned = true;
                        ModLogger.Warning($"[INSIDE-FLAG] {instance.Config.ResolvedInstanceId}: no clone is open, but the player is standing inside the parked interior's space - the flag and the save were left AS THEY ARE. The interior was closed around the player; that is the real bug.");
                    }
                    return;
                }
            }
            s_InsideFlagParkedWarned = false;

            s_InsideFlagOutsideConfirmations++;
            if (s_InsideFlagOutsideConfirmations < INSIDE_FLAG_CONFIRMATIONS) return;
            s_InsideFlagOutsideConfirmations = 0;

            SeamlessInteriorsMod.MarkPlayerOutside("takili bayrak bekcisi");
            SeamlessInteriorsMod.SetAudioOcclusion(false);

            // The saved entry is what keeps bringing the flag back on every scene load, so
            // it goes too. The player is outside; that is what the save should say.
            SeamlessInteriorsMod.ClearSavedPlayerInsideState();

            ModLogger.Info("[INSIDE-FLAG] The 'player inside' flag was left on while no clone scene was open - cleared (wind shelter and indoor temperature are back to normal).");
        }
    }
}
