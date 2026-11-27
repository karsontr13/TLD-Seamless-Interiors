using MelonLoader;
using UnityEngine;

namespace SeamlessInteriors
{
    public partial class SeamlessInteriorsMod
    {
        // A building is built at load and during play once the player is this close (a setting); 0 builds it only at its door.
        private const float MINIMUM_BUILD_RANGE = 0f;
        private const float MAXIMUM_BUILD_RANGE = 500f;
        private static float OnDemandBuildRange => Mathf.Clamp(s_PrefInteriorBuildRange?.Value ?? DEFAULT_BUILD_RANGE, MINIMUM_BUILD_RANGE, MAXIMUM_BUILD_RANGE);
        private const float ON_DEMAND_BUILD_CHECK_INTERVAL = 0.5f;
        private static float s_NextOnDemandBuildCheck;

        // One building can jump the queue: the others wait for the scene load lock until it has taken it.
        private static SeamlessInteriorInstance s_PriorityBuildInstance;
        private static bool s_PriorityBuildTookLock;
        private static float s_PriorityBuildRequestedAt;

        // A building is shown on screen while it is built behind the black screen of a door.
        private static bool s_DoorBuildHeldBlack;

        public static bool IsDoorBuildHoldingScreen => s_DoorBuildHeldBlack;

        // Builds this building before any other that has not started loading its scene; true when it is built or being built.
        public static bool RequestPriorityBuild(SeamlessInteriorInstance instance)
        {
            if (instance == null || instance.Config == null) return false;
            if (instance.InteriorPersisted) return instance.RunCompleted;
            if (instance.RunCompleted && !instance.IsCloningRoutineActive) return true;
            if (!IsExteriorSceneLoaded(instance) || s_Instance == null) return false;

            if (!ReferenceEquals(s_PriorityBuildInstance, instance))
            {
                s_PriorityBuildInstance = instance;
                s_PriorityBuildTookLock = false;
                s_PriorityBuildRequestedAt = Time.realtimeSinceStartup;
                ModLogger.Info($"[PRIORITY-BUILD] {instance.Config.ResolvedInstanceId} is built before the remaining buildings.");
            }

            if (!instance.IsCloningRoutineActive)
            {
                instance.BuildQueued = true;
                MelonCoroutines.Start(s_Instance.Run(instance));
            }
            return true;
        }

        // The nearest unbuilt building within range is built; one at a time, so a build during play costs one building's frames.
        public static void TickOnDemandBuilds(Vector3 playerPosition)
        {
            if (!IsOnDemandBuildEnabled || s_ScreenHeldBlack || s_Instance == null) return;
            if (Time.time < s_NextOnDemandBuildCheck) return;
            s_NextOnDemandBuildCheck = Time.time + ON_DEMAND_BUILD_CHECK_INTERVAL;

            SeamlessInteriorInstance nearest = null;
            float nearestDistance = OnDemandBuildRange;
            foreach (var instance in ActiveInteriors.Values)
            {
                if (instance == null || instance.Config == null || instance.InteriorPersisted) continue;
                if (!IsExteriorSceneLoaded(instance)) continue;
                if (instance.BuildQueued || instance.IsCloningRoutineActive) return;
                if (instance.RunCompleted) continue;

                float distance = instance.DistanceFrom(playerPosition);
                if (distance > nearestDistance) continue;
                nearestDistance = distance;
                nearest = instance;
            }
            if (nearest == null) return;

            nearest.BuildQueued = true;
            ModLogger.Info($"[ON-DEMAND] {nearest.Config.ResolvedInstanceId} is {nearestDistance:F0} m away, building it.");
            MelonCoroutines.Start(s_Instance.Run(nearest));
        }

        // A building built after the region's load batch: its share of that batch, without the region-wide environment reset the batch does.
        private static void FinishBuildAfterLoad(SeamlessInteriorInstance instance)
        {
            GuardedCall(() => RevalidateExteriorShell(instance, "built on demand"), instance.Config.ResolvedInstanceId, "shell check after an on-demand build");
            FixPlaceableManagerSerializeInventoryPatch.PruneCloneEntries("built on demand");
        }

        // Another building asked to go first and has not loaded its scene yet; a request older than the lock cap is ignored.
        private static bool IsWaitingBehindPriorityBuild(SeamlessInteriorInstance instance)
        {
            SeamlessInteriorInstance priority = s_PriorityBuildInstance;
            if (priority == null || ReferenceEquals(priority, instance) || s_PriorityBuildTookLock) return false;
            return Time.realtimeSinceStartup - s_PriorityBuildRequestedAt <= SCENE_LOAD_LOCK_MAXIMUM_SECONDS;
        }

        private static bool IsPriorityBuild(SeamlessInteriorInstance instance)
        {
            return instance != null && ReferenceEquals(s_PriorityBuildInstance, instance);
        }

        // A building asked for first, or one the player is already close enough to see into, is built with the short waits.
        private static bool IsUrgentBuild(SeamlessInteriorInstance instance)
        {
            if (IsPriorityBuild(instance)) return true;
            Vector3 playerPosition;
            if (instance == null || !TryGetPlacedPlayerPosition(out playerPosition)) return false;
            return instance.DistanceFrom(playerPosition) <= OUTSIDE_IN_DRESSING_RANGE;
        }

        private static void NotePriorityBuildTookLock(SeamlessInteriorInstance instance)
        {
            if (IsPriorityBuild(instance)) s_PriorityBuildTookLock = true;
        }

        private static void FinishPriorityBuild(SeamlessInteriorInstance instance)
        {
            if (IsPriorityBuild(instance)) s_PriorityBuildInstance = null;
        }

        private static void ResetPriorityBuild()
        {
            s_PriorityBuildInstance = null;
            s_PriorityBuildTookLock = false;
            s_DoorBuildHeldBlack = false;
        }

        // Holds the loading text over a door's black screen while its building is built.
        public static void SetDoorBuildHoldingScreen(bool holding)
        {
            if (holding && !s_DoorBuildHeldBlack) ShowLoadingOverlay();
            s_DoorBuildHeldBlack = holding;
            if (!holding) HideLoadingOverlay();
        }

        public static bool IsBuiltAndReadyForPlay(SeamlessInteriorInstance instance)
        {
            return instance != null && IsBuiltForPlay(instance);
        }
    }
}
