using Il2Cpp;
using Il2CppTLD.Placement;
using MelonLoader;
using UnityEngine;

namespace SeamlessInteriors
{
    // A save made in a parked room stores a door's outdoor exit point instead of the room 80 m up, so a game loaded without SI starts at the door; the player is moved only for the length of PlayerManager.Serialize.
    [HarmonyLib.HarmonyPatch(typeof(PlayerManager), nameof(PlayerManager.Serialize))]
    public class SafeSavePositionPatch
    {
        public static void Prefix(out Vector3? __state)
        {
            __state = null;
            try
            {
                Transform playerTransform = GameManager.GetPlayerTransform();
                if (playerTransform == null) return;

                Vector3 here = playerTransform.position;
                SeamlessInteriorInstance room = SeamlessInteriorsMod.ParkedRoomHolding(here);
                if (room == null) return;

                if (!SeamlessInteriorsMod.TryGetSafeOutdoorPoint(room, here, out Vector3 safe))
                {
                    ModLogger.Warning($"[SAFE-SAVE] {room.Config.ResolvedInstanceId}: no door point found, the save keeps the room's position.");
                    return;
                }

                __state = here;
                playerTransform.position = safe;
                ModLogger.Info($"[SAFE-SAVE] {room.Config.ResolvedInstanceId}: the game's save holds the door point ({safe.x:F1}, {safe.y:F1}, {safe.z:F1}); SI puts the player back in the room.");
            }
            catch (System.Exception exception) { ModLogger.ErrorOnce("[SAFE-SAVE] Prefix error", exception); }
        }

        public static void Postfix(Vector3? __state)
        {
            if (!__state.HasValue) return;
            try
            {
                Transform playerTransform = GameManager.GetPlayerTransform();
                if (playerTransform != null) playerTransform.position = __state.Value;
            }
            catch (System.Exception exception) { ModLogger.ErrorOnce("[SAFE-SAVE] Postfix error", exception); }
        }
    }

    // No blocking-collider test.
    [HarmonyLib.HarmonyPatch(typeof(PlayerManager), nameof(PlayerManager.ObjectToPlaceOverlapsWithObjectsThatBlockPlacement))]
    public class FreePlacement_OverlapPatch
    {
        public static bool Prefix(ref Collider __result)
        {
            SeamlessInteriorsMod.PerfProbe.Count(SeamlessInteriorsMod.PerfProbe.Hit.PlacementChecks);

            Transform playerTransform = GameManager.GetPlayerTransform();
            if (playerTransform != null && SeamlessInteriorsMod.IsPositionInsideAnyInstance(playerTransform.position))
            {
                __result = null;
                return false;
            }
            return true;
        }
    }

    // No collision-penetration test.
    [HarmonyLib.HarmonyPatch(typeof(PlayerManager), nameof(PlayerManager.HasCollisionPenetration))]
    public class FreePlacement_PenetrationPatch
    {
        public static bool Prefix(ref bool __result)
        {
            SeamlessInteriorsMod.PerfProbe.Count(SeamlessInteriorsMod.PerfProbe.Hit.PlacementChecks);

            Transform playerTransform = GameManager.GetPlayerTransform();
            if (playerTransform != null && SeamlessInteriorsMod.IsPositionInsideAnyInstance(playerTransform.position))
            {
                __result = false;
                return false;
            }
            return true;
        }
    }

    // No out-of-bounds test.
    [HarmonyLib.HarmonyPatch(typeof(PlayerManager), nameof(PlayerManager.IsHitPointOutOfBounds))]
    public class FreePlacement_OutOfBoundsPatch
    {
        public static bool Prefix(ref bool __result)
        {
            SeamlessInteriorsMod.PerfProbe.Count(SeamlessInteriorsMod.PerfProbe.Hit.PlacementChecks);

            Transform playerTransform = GameManager.GetPlayerTransform();
            if (playerTransform != null && SeamlessInteriorsMod.IsPositionInsideAnyInstance(playerTransform.position))
            {
                __result = false;
                return false;
            }
            return true;
        }
    }
}
