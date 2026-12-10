using Il2Cpp;
using MelonLoader;
using UnityEngine;

namespace SeamlessInteriors
{
    internal static class PlayerLocation
    {
        // Where is the player: the inside flag changes only through MarkPlayerInside and MarkPlayerOutside, which also record which building and announce the change through SeamlessInteriorsApi events; handlers that throw are logged and skipped.

        internal static bool IsPlayerInside { get; private set; }

        private static string s_PlayerInteriorId = null;

        // Arriving from another scene: a door in a scene SI does not clone leads back into a cloned building by loading the region, and the player then arrives at this point in the clone.
        internal static string PendingArrivalInstance { get; private set; }
        internal static string PendingArrivalPoint { get; private set; }

        internal static void SetPendingArrival(string instanceId, string pointName)
        {
            PendingArrivalInstance = instanceId;
            PendingArrivalPoint = pointName;
        }

        internal static void ForgetPendingArrival() => SetPendingArrival(null, null);
        private static float s_ArrivalGraceUntil;
        internal static bool ArrivalProtected => !string.IsNullOrEmpty(PendingArrivalInstance) || Time.realtimeSinceStartup < s_ArrivalGraceUntil;

        // The pending arrival point inside this clone; false when none is waiting for it.
        internal static bool TryTakePendingArrival(SeamlessInteriorInstance instance, out Vector3 position, bool consume = true)
        {
            position = Vector3.zero;
            if (instance == null || instance.MasterInterior == null
                || PendingArrivalInstance != instance.Config.ResolvedInstanceId) return false;

            string pointName = PendingArrivalPoint;
            if (consume) { ForgetPendingArrival(); }

            foreach (Transform transform in instance.MasterInterior.GetComponentsInChildren<Transform>(true))
            {
                if (transform == null || transform.name != pointName) continue;
                position = transform.position;
                ModLogger.Info($"[RETURN] {instance.Config.ResolvedInstanceId}: placing the player at point '{pointName}' in the room.");
                return true;
            }
            ModLogger.Warning($"[RETURN] {instance.Config.ResolvedInstanceId}: point '{pointName}' was not found in the room.");
            return false;
        }

        // The game spawns the player itself late in the load, so the arrival is placed again once the screen opens,
        // and once more if they still drop through the terrain.
        internal static System.Collections.IEnumerator FinishPendingArrival()
        {
            if (string.IsNullOrEmpty(PendingArrivalInstance)) yield break;
            s_ArrivalGraceUntil = Time.realtimeSinceStartup + 4f;   // covers the landing after the last placement
            SeamlessInteriorInstance instance = null;
            foreach (var interiorInstance in ModServices.InteriorRegistry.ActiveInteriors.Values)
                if (interiorInstance != null && interiorInstance.Config.ResolvedInstanceId == PendingArrivalInstance) instance = interiorInstance;
            if (instance == null || !TryTakePendingArrival(instance, out Vector3 arrival)) { ForgetPendingArrival(); yield break; }

            for (int pass = 0; pass < 3; pass++)
            {
                if (instance.MasterInterior == null) yield break;
                if (!instance.MasterInterior.activeSelf) instance.MasterInterior.SetActive(true);
                Transform playerTransform = GameManager.GetPlayerTransform();
                if (playerTransform == null) yield break;
                if (pass == 0 || playerTransform.position.y < arrival.y - 2f || Vector3.Distance(playerTransform.position, arrival) > 40f)
                {
                    GameManager.GetPlayerManagerComponent().TeleportPlayer(InteriorQueries.EnsureAboveGround(arrival, instance), playerTransform.rotation);
                    MarkPlayerInside(instance, "return from the mine");
                    Visibility.SyncExternalHiddenObjects();
                    if (pass > 0) ModLogger.Info($"[RETURN] {instance.Config.ResolvedInstanceId}: the player was falling and was placed again.");
                }
                yield return new WaitForSeconds(0.5f);
            }
        }

        // The building the player is in (its ResolvedInstanceId), or null while outside.
        public static string PlayerInteriorId
        {
            get { return IsPlayerInside ? s_PlayerInteriorId : null; }
        }

        // The door put the player in ANOTHER parked building, not linked to this one. Neighbors' rooms
        // overlap at park height, so this one's box must not count then.
        internal static bool PlayerIsInAnotherParkedBuilding(SeamlessInteriorInstance instance)
        {
            string inRoom = PlayerInteriorId;
            if (instance == null || instance.Config == null || !instance.Config.IsParked || string.IsNullOrEmpty(inRoom)) return false;
            string own = instance.Config.ResolvedInstanceId;
            if (inRoom == own || IsSubInteriorLinked(instance, inRoom)) return false;
            SeamlessInteriorInstance other;
            return ModServices.InteriorRegistry.ActiveInteriors.TryGetValue(inRoom, out other) && other != null && !IsSubInteriorLinked(other, own);
        }

        internal static bool IsSubInteriorLinked(SeamlessInteriorInstance instance, string targetId)
        {
            var links = instance.Config.SubInteriorLinks;
            if (links == null) return false;
            for (int index = 0; index < links.Count; index++) if (links[index] != null && links[index].TargetInstanceId == targetId) return true;
            return false;
        }

        public static void MarkPlayerInside(SeamlessInteriorInstance instance, string reason)
        {
            if (instance == null) return;
            MarkPlayerInside(instance.Config.ResolvedInstanceId, reason);
        }

        // The id form is for the load path, which has to set the flag before the building
        // has been built.
        public static void MarkPlayerInside(string instanceId, string reason)
        {
            if (string.IsNullOrEmpty(instanceId)) return;

            string previous = PlayerInteriorId;
            IsPlayerInside = true;
            s_PlayerInteriorId = instanceId;

            long stepStart = PerfProbe.Begin();
            if (previous != instanceId)
            {
                if (ModLogger.IsVerbose)
                    ModLogger.Info($"[LOCATION] The player is inside: {instanceId} (before: {previous ?? "outside"}, reason: {reason})");

                // Straight from one building into another (a farmhouse into its basement) is a
                // departure AND an arrival.
                if (previous != null) SeamlessInteriorsApi.RaisePlayerExitedInterior(previous);
                SeamlessInteriorsApi.RaisePlayerEnteredInterior(instanceId);
            }

            stepStart = PerfProbe.Step("inside-events", stepStart);

            // After the events: the game's own indoor space follows (see VanillaView.cs).
            VanillaView.SyncVanillaIndoorSpace();
            PerfProbe.Step("inside-game-space", stepStart);
        }

        public static void MarkPlayerOutside(string reason)
        {
            string previous = PlayerInteriorId;
            IsPlayerInside = false;
            s_PlayerInteriorId = null;

            if (previous != null)
            {
                if (ModLogger.IsVerbose)
                    ModLogger.Info($"[LOCATION] The player is outside (before: {previous}, reason: {reason})");

                SeamlessInteriorsApi.RaisePlayerExitedInterior(previous);
            }

            VanillaView.SyncVanillaIndoorSpace();
        }

        // Leaving a building: closes the clone, puts the shell back, restores outside objects, lifts audio occlusion and clears the inside state; playerIsLeaving says the caller knows the player left.
        public static void ExitInteriorState(SeamlessInteriorInstance instance, string reason, bool playerIsLeaving)
        {
            if (instance == null) return;

            bool leaving = playerIsLeaving || PlayerInteriorId == instance.Config.ResolvedInstanceId;

            // ORDER MATTERS: hide the items and deactivate MasterInterior FIRST. Anything that
            // moves the player afterwards must not meet the clone's colliders.
            Spawning.HideInteriorCompletely(instance);
            if (instance.ExteriorShell != null) instance.ExteriorShell.SetActive(true);

            // SUB-INTERIOR: an instance without a shell of its own (the basement) sits under its
            // parent's shell, so the parent's shell and external objects come back with it.
            if (leaving && instance.ExteriorShell == null)
            {
                foreach (var parentInstance in ModServices.InteriorRegistry.ActiveInteriors.Values)
                {
                    if (parentInstance == null || parentInstance.Config.SubInteriorLinks == null) continue;
                    foreach (var link in parentInstance.Config.SubInteriorLinks)
                    {
                        if (link.TargetInstanceId != instance.Config.ResolvedInstanceId) continue;

                        Spawning.HideInteriorCompletely(parentInstance);
                        if (parentInstance.ExteriorShell != null) parentInstance.ExteriorShell.SetActive(true);
                        break;
                    }
                }
            }

            Visibility.SyncExternalHiddenObjects();

            if (!leaving) return;

            PlayerAudio.SetAudioOcclusion(false);
            MarkPlayerOutside(reason);

            // Make sure wind is running again (ForceStopped may have been left set).
            var wind = GameManager.GetWindComponent();
            if (wind != null) wind.m_WindAudioForceStopped = false;
        }

        // Leaving without a door: closes the gap for players moved out by sleepwalking, a teleport or a console, using the watchdog's evidence several checks in a row.
        private const float DOORLESS_EXIT_CHECK_INTERVAL = 0.25f;
        private const int DOORLESS_EXIT_CONFIRMATIONS = 3;
        private const float DOORLESS_EXIT_VOLUME_PADDING = 3f;

        private static float s_NextDoorlessExitCheck = 0f;
        private static int s_DoorlessExitConfirmations = 0;

        public static void TickDoorlessExitDetection(Vector3 playerPosition)
        {
            string instanceId = PlayerInteriorId;
            if (instanceId == null)
            {
                s_DoorlessExitConfirmations = 0;
                return;
            }

            if (Time.time < s_NextDoorlessExitCheck) return;
            s_NextDoorlessExitCheck = Time.time + DOORLESS_EXIT_CHECK_INTERVAL;

            if (Time.time - SeamlessInteriorsMod.s_LastPortalUseTime <= SeamlessInteriorsMod.PORTAL_SUPPRESS_WINDOW
                || SeamlessInteriorsMod.IsLoadStateAuthoritative() || Safehouse.IsCloningNearPlayer() || SeamlessInteriorsMod.s_ScreenHeldBlack)
            {
                s_DoorlessExitConfirmations = 0;
                return;
            }

            SeamlessInteriorInstance instance;
            if (!ModServices.InteriorRegistry.ActiveInteriors.TryGetValue(instanceId, out instance) || instance == null)
            {
                s_DoorlessExitConfirmations = 0;
                return;
            }

            // The building belongs to a region that is not loaded, so nobody can be standing in it and the saved entry is stale.
            if (instance.InteriorPersisted || !IsExteriorSceneLoaded(instance))
            {
                if (++s_DoorlessExitConfirmations < DOORLESS_EXIT_CONFIRMATIONS) return;
                s_DoorlessExitConfirmations = 0;

                MarkPlayerOutside("building is not in the loaded region");
                PlayerAudio.SetAudioOcclusion(false);

                // At the main menu the saved entry belongs to the save the player just left and must survive.
                string activeScene = VanillaView.RealSceneName(UnityEngine.SceneManagement.SceneManager.GetActiveScene());
                if (string.IsNullOrEmpty(activeScene) || activeScene.StartsWith("MainMenu", System.StringComparison.Ordinal)) return;

                ModLogger.Info($"[DOORLESS-EXIT] {instanceId}: the building is not in the loaded region, so the saved 'player is inside' state was cleared.");
                SaveData.ClearSavedPlayerInsideState();
                return;
            }

            // A closed clone with the flag still set is the stuck-flag guard's case (InsideFlag.cs).
            if (!instance.RunCompleted || instance.MasterInterior == null || instance.InteriorTrigger == null
                || !instance.MasterInterior.activeInHierarchy)
            {
                s_DoorlessExitConfirmations = 0;
                return;
            }

            if (instance.IsPositionInVolume(playerPosition, DOORLESS_EXIT_VOLUME_PADDING) || instance.IsPositionInside(playerPosition))
            {
                s_DoorlessExitConfirmations = 0;
                return;
            }

            if (++s_DoorlessExitConfirmations < DOORLESS_EXIT_CONFIRMATIONS) return;
            s_DoorlessExitConfirmations = 0;

            ModLogger.Info($"[DOORLESS-EXIT] {instanceId}: the player has left the building without using a door (pos={playerPosition}), closing the interior.");

            // Same as a door: the watchdog stands back for a moment and the post-load authority ends.
            SeamlessInteriorsMod.NotifyPortalUsed();
            ExitInteriorState(instance, "exit without a door", true);
        }

        public static bool IsExteriorSceneLoaded(SeamlessInteriorInstance instance)
        {
            if (instance == null || string.IsNullOrEmpty(instance.Config.ExteriorSceneName)) return false;
            return SceneRootView.RealSceneByName(instance.Config.ExteriorSceneName).isLoaded;
        }
    }
}
