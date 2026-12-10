using MelonLoader;
using System.Collections.Generic;
using UnityEngine;

namespace SeamlessInteriors
{
    internal static class ParkedRoomYaw
    {
        // Turns a parked room about its own origin to line its windows up with its shell, choosing the yaw that matches the most windows; if too few match, the room is left as authored.

        // A room window and a shell window further apart than this across the ground, after the
        // turn, are not the same window. See "NEAR IS LOOSE" above.
        private const float PARKED_YAW_MATCH_DISTANCE = 6f;

        // A proposal this close to shell yaw minus room yaw is the one the transforms agree with.
        private const float PARKED_YAW_TRANSFORM_AGREEMENT = 1f;

        // Normals within this of each other, after the turn, face the same way (about 8 degrees).
        private const float PARKED_YAW_MATCH_DOT = 0.99f;

        // Computes and applies the turn. Called at the end of AlignWithExteriorShell, which has just
        // set the author's rotation, so calling it again starts from the same place every time.
        internal static void TurnParkedRoomToShell(SeamlessInteriorInstance instance)
        {
            if (instance == null) return;
            instance.ParkedYawCorrection = 0f;

            if (instance.Config == null || !instance.Config.IsParked) return;
            if (instance.MasterInterior == null || instance.ExteriorShell == null) return;

            // A turn set by hand for this building wins over the rule. See BuildingWindowOverride.RoomTurnDegrees.
            BuildingWindowOverride byHand;
            if (BuildingWindowOverrides.TryGetBuildingWindowOverride(instance.Config.ExteriorShellPrefabName, out byHand) && !float.IsNaN(byHand.RoomTurnDegrees))
            {
                instance.MasterInterior.transform.rotation = Quaternion.AngleAxis(byHand.RoomTurnDegrees, Vector3.up) * instance.MasterInterior.transform.rotation;
                instance.ParkedYawCorrection = byHand.RoomTurnDegrees;
                if (ModLogger.IsVerbose)
                    ModLogger.Info($"[ROOM-TURN] {instance.Config.ResolvedInstanceId}: room turned {byHand.RoomTurnDegrees:F1} degrees to match its building, as set by hand for this building.");
                return;
            }

            WindowSpot[] spots;
            if (!ShellWindows.TryGetShellWindows(instance, out spots)) return;

            var openings = WindowOpenings.WithoutViewOutOnly(WindowOpenings.FindInteriorWindowOpenings(instance));
            if (openings.Count == 0) return;

            string instanceId = instance.Config.ResolvedInstanceId;
            Transform shell = instance.ExteriorShell.transform;
            Transform room = instance.MasterInterior.transform;
            Vector3 pivot = room.position;

            var shellCenters = new Vector3[spots.Length];
            var shellNormals = new Vector3[spots.Length];
            for (int spotIndex = 0; spotIndex < spots.Length; spotIndex++)
            {
                shellCenters[spotIndex] = shell.TransformPoint(new Vector3(spots[spotIndex].X, spots[spotIndex].Y, spots[spotIndex].Z));
                shellNormals[spotIndex] = Flat(shell.TransformDirection(new Vector3(spots[spotIndex].NormalX, 0f, spots[spotIndex].NormalZ)));
            }

            var roomNormals = new Vector3[openings.Count];
            for (int index = 0; index < openings.Count; index++) roomNormals[index] = Flat(openings[index].Outward);

            float transformYaw = Mathf.DeltaAngle(room.eulerAngles.y, shell.eulerAngles.y);

            FindBestParkedYaw(openings, spots, roomNormals, shellNormals, pivot, shellCenters, transformYaw, out int bestMatched, out float bestMeanSquaredDistance, out float bestYaw);

            // All but one of the windows both sides have, and never fewer than two: one window fixes
            // a yaw but cannot tell it from a wrong one.
            int needed = Mathf.Max(2, Mathf.Min(openings.Count, spots.Length) - 1);
            if (bestMatched < needed)
            {
                ModLogger.Warning($"[ROOM-TURN] {instanceId}: room NOT turned to match its building. The best angle, {bestYaw:F1} degrees, lined up only {bestMatched} windows (needed {needed}; the room has {openings.Count}, the building {spots.Length}).");
                return;
            }

            room.rotation = Quaternion.AngleAxis(bestYaw, Vector3.up) * room.rotation;
            instance.ParkedYawCorrection = bestYaw;

            // The refusal above is always logged. A turn that went through is routine, and is said
            // only with Verbose Logging on (F7).
            if (ModLogger.IsVerbose)
                ModLogger.Info($"[ROOM-TURN] {instanceId}: room turned {bestYaw:F1} degrees to match its building, {bestMatched} windows lined up (the room has {openings.Count}, the building {spots.Length}), on average {Mathf.Sqrt(bestMeanSquaredDistance):F2} m from their twins; comparing the two objects' rotations alone would give {transformYaw:F1} degrees.");
        }

        // Tries every turn that puts a room window onto a shell window and keeps the best one.
        private static void FindBestParkedYaw(List<InteriorWindowOpening> openings, WindowSpot[] spots, Vector3[] roomNormals, Vector3[] shellNormals, Vector3 pivot, Vector3[] shellCenters, float transformYaw, out int bestMatched, out float bestMeanSquaredDistance, out float bestYaw)
        {
            bestMatched = 0;
            bool bestAgrees = false;
            bestMeanSquaredDistance = float.MaxValue;
            bestYaw = 0f;
            var tried = new List<float>();

            for (int index = 0; index < openings.Count; index++)
            {
                for (int spotIndex = 0; spotIndex < spots.Length; spotIndex++)
                {
                    float yaw = Vector3.SignedAngle(roomNormals[index], shellNormals[spotIndex], Vector3.up);

                    bool seen = false;
                    for (int triedIndex = 0; triedIndex < tried.Count; triedIndex++)
                        if (Mathf.Abs(Mathf.DeltaAngle(tried[triedIndex], yaw)) < 0.25f) { seen = true; break; }
                    if (seen) continue;
                    tried.Add(yaw);

                    int matched;
                    float cost, refine;
                    ScoreParkedYaw(yaw, pivot, openings, roomNormals, shellCenters, shellNormals, out matched, out cost, out refine);

                    if (matched == 0) continue;

                    // More windows landing wins. Between equals, the one the transforms agree with
                    // wins, and only then the closer landing.
                    bool agrees = Mathf.Abs(Mathf.DeltaAngle(yaw, transformYaw)) <= PARKED_YAW_TRANSFORM_AGREEMENT;
                    bool better = matched > bestMatched;
                    if (!better && matched == bestMatched)
                    {
                        if (agrees != bestAgrees) better = agrees;
                        else better = cost < bestMeanSquaredDistance;
                    }
                    if (better)
                    {
                        bestMatched = matched;
                        bestAgrees = agrees;
                        bestMeanSquaredDistance = cost;
                        bestYaw = yaw + refine;
                    }
                }
            }
        }

        // Scores a proposed yaw: cost is the mean squared distance of matched windows, refine the mean remaining angle between matched normals.
        private static void ScoreParkedYaw(float yaw, Vector3 pivot,
                                           List<InteriorWindowOpening> openings, Vector3[] roomNormals,
                                           Vector3[] shellCenters, Vector3[] shellNormals,
                                           out int matched, out float cost, out float refine)
        {
            matched = 0;
            cost = float.MaxValue;
            refine = 0f;

            Quaternion turn = Quaternion.AngleAxis(yaw, Vector3.up);
            var taken = new bool[shellCenters.Length];
            float sumOfSquares = 0f;
            float sumAngle = 0f;

            for (int index = 0; index < openings.Count; index++)
            {
                // Turned about the room's origin. Compared across the ground only, so neither the
                // park nor the room's own height above its shell comes into it.
                Vector3 center = pivot + turn * (openings[index].GlassCenter - pivot);
                Vector3 normal = turn * roomNormals[index];

                int best = -1;
                float bestSquaredDistance = PARKED_YAW_MATCH_DISTANCE * PARKED_YAW_MATCH_DISTANCE;
                for (int spotIndex = 0; spotIndex < shellCenters.Length; spotIndex++)
                {
                    if (taken[spotIndex]) continue;
                    if (Vector3.Dot(normal, shellNormals[spotIndex]) < PARKED_YAW_MATCH_DOT) continue;
                    float deltaX = center.x - shellCenters[spotIndex].x;
                    float deltaZ = center.z - shellCenters[spotIndex].z;
                    float squaredDistance = deltaX * deltaX + deltaZ * deltaZ;
                    if (squaredDistance < bestSquaredDistance) { bestSquaredDistance = squaredDistance; best = spotIndex; }
                }
                if (best < 0) continue;

                taken[best] = true;
                matched++;
                sumOfSquares += bestSquaredDistance;
                sumAngle += Vector3.SignedAngle(normal, shellNormals[best], Vector3.up);
            }

            if (matched == 0) return;
            cost = sumOfSquares / matched;
            refine = sumAngle / matched;
        }

        private static Vector3 Flat(Vector3 vector)
        {
            vector.y = 0f;
            return vector.sqrMagnitude > 1e-8f ? vector.normalized : Vector3.forward;
        }

        // Carries a hand-typed world position the same way the parked room was moved and turned; positions read from objects inside the room must not come through here.
        internal static Vector3 ParkedInteriorPoint(SeamlessInteriorInstance instance, Vector3 authored)
        {
            if (instance == null || instance.Config == null) return authored;

            Vector3 park = instance.Config.ParkOffset;
            if (instance.MasterInterior == null) return authored + park;

            Vector3 pivot = instance.MasterInterior.transform.position - park;
            Vector3 fromPivot = authored - pivot;

            // Hand-typed points were authored against a stretched room, so the stretch is taken out in the room's frame before the carry.
            Vector3 stretch = instance.Config.ScaleAdjustment;
            if (instance.Config.IsParked && stretch != Vector3.one && stretch.x > 0.01f && stretch.y > 0.01f && stretch.z > 0.01f)
            {
                Quaternion asAuthored = Quaternion.AngleAxis(-instance.ParkedYawCorrection, Vector3.up) * instance.MasterInterior.transform.rotation;
                Vector3 inRoom = Quaternion.Inverse(asAuthored) * fromPivot;
                inRoom = new Vector3(inRoom.x / stretch.x, inRoom.y / stretch.y, inRoom.z / stretch.z);
                fromPivot = asAuthored * inRoom;
            }

            if (instance.ParkedYawCorrection == 0f) return pivot + fromPivot + park;
            return pivot + Quaternion.AngleAxis(instance.ParkedYawCorrection, Vector3.up) * fromPivot + park;
        }

        // Objects the game puts back where a parked room used to stand are judged as if carried by ParkOffset (and the room's turn), only for a filled room and never when a twin exists.
        internal static bool TryCarryStrayToParkedRoom(SeamlessInteriorInstance instance, Transform stray, Bounds filter, ref Vector3 position)
        {
            if (instance == null || instance.Config == null || !instance.Config.IsParked) return false;
            if (instance.MasterInterior == null || !instance.ContentHydrated) return false;

            // Only loose objects: one under a parent is the region's own design (the note pinned to
            // Foreman's Retreat's outside board was carried in and hung in the air).
            if (stray != null && stray.parent != null) return false;

            Vector3 carried = ParkedInteriorPoint(instance, position);
            if (!filter.Contains(carried)) return false;

            position = carried;
            return true;
        }

        private static bool RoomOwnsTwinAt(SeamlessInteriorInstance instance, string cleanName, Vector3 point)
        {
            float squaredRadius = GearLeak.LEAKED_GEAR_MATCH_RADIUS * GearLeak.LEAKED_GEAR_MATCH_RADIUS;
            foreach (var owned in instance.MasterInterior.GetComponentsInChildren<Il2Cpp.GearItem>(true))
            {
                if (owned == null || owned.gameObject == null) continue;
                if ((owned.transform.position - point).sqrMagnitude > squaredRadius) continue;
                if (SaveText.CleanGearName(owned.gameObject.name) == cleanName) return true;
            }
            return false;
        }

        // Places an adopted object where the room is now. Returns false, and moves nothing, when
        // the room already owns its twin there. The caller reparents it afterwards as it always did.
        internal static bool CarryStrayIntoParkedRoom(SeamlessInteriorInstance instance, Transform stray, Vector3 point)
        {
            string name = SaveText.CleanGearName(stray.gameObject.name);
            if (RoomOwnsTwinAt(instance, name, point)) return false;
            // A copy saved while the room was still stretched has its twin at the unstretched spot.
            if (GearLeak.TryUndoPreParkStretch(instance, point, out Vector3 unstretched) && RoomOwnsTwinAt(instance, name, unstretched)) return false;

            stray.rotation = Quaternion.AngleAxis(instance.ParkedYawCorrection, Vector3.up) * stray.rotation;
            stray.position = point;
            ModLogger.Info($"[ADOPT] {instance.Config.ResolvedInstanceId}: '{stray.gameObject.name}' was lying where the room used to stand, at the building; carried up into the room.");
            return true;
        }
    }
}
