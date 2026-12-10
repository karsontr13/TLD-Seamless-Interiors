using Il2Cpp;
using MelonLoader;
using UnityEngine;

namespace SeamlessInteriors
{
    internal static class SafeSavePosition
    {
        // The parked room the point stands in; the player's recorded building first, since neighbors overlap up there.
        internal static SeamlessInteriorInstance ParkedRoomHolding(Vector3 position)
        {
            SeamlessInteriorInstance recorded;
            string instanceId = PlayerLocation.PlayerInteriorId;
            if (instanceId != null && ModServices.InteriorRegistry.ActiveInteriors.TryGetValue(instanceId, out recorded) && IsLiveParkedRoomAt(recorded, position))
                return recorded;

            foreach (var instance in ModServices.InteriorRegistry.ActiveInteriors.Values)
                if (IsLiveParkedRoomAt(instance, position)) return instance;
            return null;
        }

        private static bool IsLiveParkedRoomAt(SeamlessInteriorInstance instance, Vector3 position)
        {
            return instance != null && instance.Config != null && instance.Config.IsParked && instance.RunCompleted
                && instance.MasterInterior != null && instance.IsPositionInParkedRoom(position);
        }

        // The exit point of the room's region door nearest to the player. A sub-interior with no such door
        // (the farmhouse basement) uses its parent building's doors.
        internal static bool TryGetSafeOutdoorPoint(SeamlessInteriorInstance room, Vector3 near, out Vector3 safe)
        {
            safe = Vector3.zero;
            if (TryNearestRegionExit(room, near, out safe)) return true;

            foreach (var parent in ModServices.InteriorRegistry.ActiveInteriors.Values)
            {
                if (parent == null || parent == room || !PlayerLocation.IsSubInteriorLinked(parent, room.Config.ResolvedInstanceId)) continue;
                if (TryNearestRegionExit(parent, near, out safe)) return true;
            }
            return false;
        }

        private static bool TryNearestRegionExit(SeamlessInteriorInstance instance, Vector3 near, out Vector3 safe)
        {
            safe = Vector3.zero;
            if (instance.MasterInterior == null) return false;

            LoadScene best = null;
            float bestSquaredDistance = float.MaxValue;
            foreach (var door in instance.MasterInterior.GetComponentsInChildren<LoadScene>(true))
            {
                if (!PortalMagicPatch.IsDoorToRegion(door)) continue;
                float squaredDistance = (door.transform.position - near).sqrMagnitude;
                if (squaredDistance < bestSquaredDistance) { bestSquaredDistance = squaredDistance; best = door; }
            }
            if (best == null) return false;

            Vector3 point = PortalMagicPatch.ResolveExitPoint(instance, best);
            if (point == Vector3.zero || ParkedRoomHolding(point) != null) return false;

            // Onto the ground as the exit door does: Camp Office's front point stands 1.75 m over its porch step.
            point = PortalMagicPatch.SnapToGround(point);

            // A point still near park height is no ground: refuse it rather than save a fall.
            if (point.y > instance.MasterInterior.transform.position.y - instance.Config.ParkOffset.y * 0.5f) return false;

            safe = point;
            return true;
        }
    }
}
