using Il2Cpp;
using MelonLoader;
using UnityEngine;

namespace SeamlessInteriors
{
    internal static class IndoorState
    {
        // Tells the game the player went indoors: registers the clone's IndoorSpaceTrigger with the player manager, following the inside flag every tick so missed enters and exits are corrected.

        internal static IndoorSpaceTrigger s_RegisteredIndoorTrigger = null;
        private static string s_RegisteredIndoorInstanceId = null;

        public static void TickIndoorSpaceRegistration()
        {
            var playerManager = GameManager.GetPlayerManagerComponent();
            if (playerManager == null) return;

            SeamlessInteriorInstance wanted = PlayerLocation.IsPlayerInside ? ResolveOccupiedInstance() : null;
            IndoorSpaceTrigger wantedTrigger = (wanted == null) ? null : GetIndoorTrigger(wanted);

            // Already in the right state, which is the case on almost every tick.
            if (ReferenceEquals(wantedTrigger, s_RegisteredIndoorTrigger) && s_RegisteredIndoorTrigger != null)
                return;
            if (wantedTrigger == null && s_RegisteredIndoorTrigger == null)
                return;

            // Drop the old registration first, even when a new one is about to replace it:
            // moving between a building and its sub-interior must not leave two registered.
            if (s_RegisteredIndoorTrigger != null)
                ReleaseIndoorRegistration(playerManager);

            if (wantedTrigger == null) return;

            playerManager.EnterIndoorSpaceTrigger(wantedTrigger);
            s_RegisteredIndoorTrigger = wantedTrigger;
            s_RegisteredIndoorInstanceId = wanted.Config.ResolvedInstanceId;

            if (ModLogger.IsVerbose)
                ModLogger.Info($"[INDOOR-STATE] {s_RegisteredIndoorInstanceId}: the indoor space trigger was registered (count={playerManager.IndoorSpaceTriggerCount}).");
        }

        // Hands the registration back. Safe to call when nothing is registered.
        private static void ReleaseIndoorRegistration(PlayerManager playerManager)
        {
            if (s_RegisteredIndoorTrigger == null) return;

            string releasedId = s_RegisteredIndoorInstanceId;

            // Unity's overloaded == detects a destroyed native object here, so ReferenceEquals is not used.
            if (s_RegisteredIndoorTrigger != null && !s_RegisteredIndoorTrigger.Equals(null))
            {
                playerManager.ExitIndoorSpaceTrigger(s_RegisteredIndoorTrigger);

                if (ModLogger.IsVerbose)
                    ModLogger.Info($"[INDOOR-STATE] {releasedId}: the indoor space trigger was released (count={playerManager.IndoorSpaceTriggerCount}).");
            }
            else
            {
                // The clone was destroyed with a registration outstanding; warn, since the stale entry stays in PlayerManager's list.
                ModLogger.Warning($"[INDOOR-STATE] {releasedId}: the clone was destroyed while its trigger was still registered - the registration could not be released.");
            }

            s_RegisteredIndoorTrigger = null;
            s_RegisteredIndoorInstanceId = null;
        }

        // Which building the player is standing in: an open clone, with the volume test choosing between a building and its sub-interior during the transition.
        internal static SeamlessInteriorInstance ResolveOccupiedInstance()
        {
            SeamlessInteriorInstance onlyOpen = null;
            int openCount = 0;

            foreach (var instance in ModServices.InteriorRegistry.ActiveInteriors.Values)
            {
                if (instance == null || instance.MasterInterior == null) continue;
                if (!instance.MasterInterior.activeInHierarchy) continue;

                openCount++;
                if (onlyOpen == null) onlyOpen = instance;
            }

            if (openCount == 0) return null;
            if (openCount == 1) return onlyOpen;

            Vector3 playerPosition = GameManager.GetPlayerTransform().position;
            foreach (var instance in ModServices.InteriorRegistry.ActiveInteriors.Values)
            {
                if (instance == null || instance.MasterInterior == null) continue;
                if (!instance.MasterInterior.activeInHierarchy) continue;
                if (instance.IsPositionInVolume(playerPosition)) return instance;
            }

            // Several open and the player in none of their volumes: mid-transition. Registering
            // a guess here would be worse than waiting a tick for it to settle.
            return null;
        }

        private static IndoorSpaceTrigger GetIndoorTrigger(SeamlessInteriorInstance instance)
        {
            // The trigger shares the ParticleKiller object with the instance's box collider.
            if (instance.InteriorTrigger == null) return null;
            return instance.InteriorTrigger.gameObject.GetComponent<IndoorSpaceTrigger>();
        }
    }
}
