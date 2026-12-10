using Il2Cpp;
using UnityEngine;
using MelonLoader;
using Il2CppTLD.Placement;

namespace SeamlessInteriors
{
    internal static class Safehouse
    {
        // Registers a cloned interior with the safehouse system so that decorating
        // and item placement work inside it just like in a vanilla interior.
        public static void ApplySafehouseCustomizationFix(SeamlessInteriorInstance instance)
        {
            if (instance.MasterInterior == null) return;

            if (Il2Cpp.SafehouseManager.s_SafehouseIndoorSpaceTriggerColliders == null)
            {
                Il2Cpp.SafehouseManager.s_SafehouseIndoorSpaceTriggerColliders = new Il2CppSystem.Collections.Generic.List<Collider>();
            }

            // The instance's own trigger volume counts as safehouse space.
            if (instance.InteriorTrigger != null && !Il2Cpp.SafehouseManager.s_SafehouseIndoorSpaceTriggerColliders.Contains(instance.InteriorTrigger))
            {
                Il2Cpp.SafehouseManager.s_SafehouseIndoorSpaceTriggerColliders.Add(instance.InteriorTrigger);
            }

            // Plus every IndoorSpaceTrigger the original scene already marked as valid.
            var allTriggers = instance.MasterInterior.GetComponentsInChildren<Il2Cpp.IndoorSpaceTrigger>(true);
            foreach (var trigger in allTriggers)
            {
                if (trigger != null && trigger.m_ValidSafehouse)
                {
                    var collider = trigger.GetComponent<Collider>();
                    if (collider != null && !Il2Cpp.SafehouseManager.s_SafehouseIndoorSpaceTriggerColliders.Contains(collider))
                    {
                        Il2Cpp.SafehouseManager.s_SafehouseIndoorSpaceTriggerColliders.Add(collider);
                    }
                }
            }

            // Cloning invalidates placeables; clear the flag so they stay interactive.
            var placeables = ModServices.InteriorScan.Placeables(instance.MasterInterior);
            foreach (var placeable in placeables)
            {
                if (placeable != null) placeable.m_Invalidated = false;
            }
        }

        // One-slot cache for repeated queries within the same frame, since six safehouse/placement patches ask the same question for the same position.
        private static int s_InsideAnyFrame = -1;
        private static Vector3 s_InsideAnyPosition;
        private static bool s_InsideAnyResult;

        // Central check: is the player inside any active, fully built instance? A distance pre-filter skips the raycast for instances more than 80 m from their FallbackPosition.
        public static bool IsPositionInsideAnyInstance(Vector3 position)
        {
            int frame = Time.frameCount;
            if (s_InsideAnyFrame == frame && (s_InsideAnyPosition - position).sqrMagnitude < 0.0001f)
                return s_InsideAnyResult;

            bool result = false;
            foreach (var instance in ModServices.InteriorRegistry.ActiveInteriors.Values)
            {
                if (!instance.RunCompleted) continue;

                // A hidden clone cannot contain the player. IsPositionInside would say
                // the same, but bailing here also skips the config/distance work.
                if (instance.MasterInterior == null || !instance.MasterInterior.activeSelf) continue;

                // Distance pre-filter: too far from either half of the building, no raycast.
                if (instance.DistanceFrom(position) > 80f) continue;

                if (instance.IsPositionInside(position)) { result = true; break; }
            }

            s_InsideAnyFrame = frame;
            s_InsideAnyPosition = position;
            s_InsideAnyResult = result;
            return result;
        }

        public static bool IsAnyCloningActive()
        {
            foreach (var instance in ModServices.InteriorRegistry.ActiveInteriors.Values)
                if (instance != null && instance.IsCloningRoutineActive) return true;
            return false;
        }

        // The buildings the player can see into or walk to within the next seconds.
        internal const float NEARBY_BUILDING_RANGE = OutsideInPortals.OUTSIDE_IN_DRESSING_RANGE;

        // A building built far away changes nothing the player can see or stand in, so only the
        // player's own building or one within reach pauses the player-facing checks.
        public static bool IsCloningNearPlayer()
        {
            Vector3 playerPosition;
            bool playerPlaced = RegionLifecycle.TryGetPlacedPlayerPosition(out playerPosition);
            string playerInteriorId = PlayerLocation.PlayerInteriorId;
            foreach (var instance in ModServices.InteriorRegistry.ActiveInteriors.Values)
            {
                if (instance == null || !instance.IsCloningRoutineActive) continue;
                if (!playerPlaced || instance.Config == null) return true;
                if (playerInteriorId != null && instance.Config.ResolvedInstanceId == playerInteriorId) return true;
                if (instance.DistanceFrom(playerPosition) <= NEARBY_BUILDING_RANGE) return true;
            }
            return false;
        }

        // A building of the region being played is being built; a real indoor scene loading elsewhere is not one.
        public static bool IsCloningInActiveRegion()
        {
            string region = VanillaView.ReadReal(() => GameManager.m_ActiveScene);
            foreach (var instance in ModServices.InteriorRegistry.ActiveInteriors.Values)
            {
                if (instance == null || !instance.IsCloningRoutineActive || instance.Config == null) continue;
                if (string.IsNullOrEmpty(region) || instance.Config.ExteriorSceneName == region) return true;
            }
            return false;
        }

        // Only the loaded region's rooms: InteriorRegistry.ActiveInteriors keeps rooms of regions loaded earlier in the
        // session, which never finish again. A room nobody asked to build yet does not count.
        public static bool AreAllInstancesReady()
        {
            if (OnDemandBuild.IsTemplatePrewarmPending) return false;
            string region = VanillaView.ReadReal(() => GameManager.m_ActiveScene);
            foreach (var instance in ModServices.InteriorRegistry.ActiveInteriors.Values)
            {
                if (instance == null) continue;
                if (!string.IsNullOrEmpty(region) && instance.Config != null && instance.Config.ExteriorSceneName != region) continue;
                if (instance.BuildQueued || instance.IsCloningRoutineActive) return false;
            }
            return true;
        }
    }
}
