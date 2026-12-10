using Il2Cpp;
using MelonLoader;
using System.Collections;
using System.Collections.Generic;
using UnityEngine;

namespace SeamlessInteriors
{
    // Finds the outdoor building a room belongs to and keeps that choice right.
    internal static class ShellMatching
    {
        // Splits the occupied grid cells into as few rectangles as a greedy pass finds.
        internal static List<System.Tuple<int, int, int, int>> DecomposeIntoRectangles(int width, int height, bool[,] grid, bool[,] used, int gridMinimumX, int gridMinimumZ)
        {
            // 4. Greedy rectangle decomposition: split the occupied cells into maximal rectangles.
            var rectangles = new List<System.Tuple<int, int, int, int>>(); // x0, z0, x1, z1 (inclusive)

            for (int columnIndex = 0; columnIndex < width; columnIndex++)
            {
                for (int rowIndex = 0; rowIndex < height; rowIndex++)
                {
                    if (!grid[columnIndex, rowIndex] || used[columnIndex, rowIndex]) continue;

                    // Extend to the right from this cell.
                    int maximumX = columnIndex;
                    while (maximumX + 1 < width && grid[maximumX + 1, rowIndex] && !used[maximumX + 1, rowIndex])
                        maximumX++;

                    // Then extend downwards, but only while the whole row is free.
                    int maximumZ = rowIndex;
                    bool canExtendZ = true;
                    while (canExtendZ && maximumZ + 1 < height)
                    {
                        for (int extensionColumn = columnIndex; extensionColumn <= maximumX; extensionColumn++)
                        {
                            if (!grid[extensionColumn, maximumZ + 1] || used[extensionColumn, maximumZ + 1])
                            {
                                canExtendZ = false;
                                break;
                            }
                        }
                        if (canExtendZ) maximumZ++;
                    }

                    // Mark the cells as consumed.
                    for (int cellColumn = columnIndex; cellColumn <= maximumX; cellColumn++)
                        for (int cellRow = rowIndex; cellRow <= maximumZ; cellRow++)
                            used[cellColumn, cellRow] = true;

                    rectangles.Add(new System.Tuple<int, int, int, int>(gridMinimumX + columnIndex, gridMinimumZ + rowIndex, gridMinimumX + maximumX, gridMinimumZ + maximumZ));
                }
            }
            return rectangles;
        }

        // Tight local bounds around the renderers of each rectangle, dropping nearly empty ones.
        internal static List<Bounds> MeasureRectangleBounds(HashSet<long> occupiedCells, List<System.Tuple<int, int, int, int>> rectangles, List<RendererCell> valid, Transform rootTransform)
        {
            // Step 5: tight bounds per rectangle from a cell-to-rectangle map, walking the renderer list once instead of once per rectangle.
            var cellToRectangle = new Dictionary<long, int>(occupiedCells.Count);
            for (int rectangleIndex = 0; rectangleIndex < rectangles.Count; rectangleIndex++)
            {
                var rectangle = rectangles[rectangleIndex];
                for (int cellColumn = rectangle.Item1; cellColumn <= rectangle.Item3; cellColumn++)
                    for (int cellRow = rectangle.Item2; cellRow <= rectangle.Item4; cellRow++)
                        cellToRectangle[(long)cellColumn * 100000L + cellRow] = rectangleIndex;
            }

            int rectangleCount = rectangles.Count;
            var rectangleMinimumCorners = new Vector3[rectangleCount];
            var rectangleMaximumCorners = new Vector3[rectangleCount];
            var rectangleHits = new int[rectangleCount];

            for (int rectangleIndex = 0; rectangleIndex < rectangleCount; rectangleIndex++)
            {
                rectangleMinimumCorners[rectangleIndex] = new Vector3(float.MaxValue, float.MaxValue, float.MaxValue);
                rectangleMaximumCorners[rectangleIndex] = new Vector3(float.MinValue, float.MinValue, float.MinValue);
            }

            for (int index = 0; index < valid.Count; index++)
            {
                RendererCell rendererCell = valid[index];

                int rectangleIndex;
                if (!cellToRectangle.TryGetValue((long)rendererCell.GridX * 100000L + rendererCell.GridZ, out rectangleIndex)) continue;

                Vector3 cellCenter = rendererCell.world.center;
                Vector3 cellExtents = rendererCell.world.extents;

                // The eight world corners are converted to local space, since the clone can
                // be rotated relative to the world.
                for (int deepIndex = 0; deepIndex < 8; deepIndex++)
                {
                    Vector3 corner = cellCenter + new Vector3(
                        ((deepIndex & 1) == 0) ? cellExtents.x : -cellExtents.x,
                        ((deepIndex & 2) == 0) ? cellExtents.y : -cellExtents.y,
                        ((deepIndex & 4) == 0) ? cellExtents.z : -cellExtents.z);

                    Vector3 local = rootTransform.InverseTransformPoint(corner);
                    rectangleMinimumCorners[rectangleIndex] = Vector3.Min(rectangleMinimumCorners[rectangleIndex], local);
                    rectangleMaximumCorners[rectangleIndex] = Vector3.Max(rectangleMaximumCorners[rectangleIndex], local);
                }

                rectangleHits[rectangleIndex]++;
            }

            var subBounds = new List<Bounds>();
            for (int rectangleIndex = 0; rectangleIndex < rectangleCount; rectangleIndex++)
            {
                // Skip rectangles with very few renderers (noise filter).
                if (rectangleHits[rectangleIndex] < 3) continue;

                Vector3 size = rectangleMaximumCorners[rectangleIndex] - rectangleMinimumCorners[rectangleIndex];
                if (size.x < 1f || size.z < 1f) continue;

                Bounds regionBounds = new Bounds();
                regionBounds.SetMinMax(rectangleMinimumCorners[rectangleIndex], rectangleMaximumCorners[rectangleIndex]);
                subBounds.Add(regionBounds);
            }
            return subBounds;
        }

        internal static List<Bounds> MergeSmallBounds(List<Bounds> bounds, float minimumVolume = 8f)
        {
            if (bounds.Count <= 1) return bounds;

            var merged = new bool[bounds.Count];

            for (int index = 0; index < bounds.Count; index++)
            {
                if (merged[index]) continue;

                Bounds currentBounds = bounds[index];
                float vol = currentBounds.size.x * currentBounds.size.y * currentBounds.size.z;

                if (vol < minimumVolume)
                {
                    // Find the closest remaining neighbour and merge into it.
                    float minimumDistance = float.MaxValue;
                    int closestIndex = -1;

                    for (int innerIndex = 0; innerIndex < bounds.Count; innerIndex++)
                    {
                        if (index == innerIndex || merged[innerIndex]) continue;
                        float distance = Vector3.Distance(currentBounds.center, bounds[innerIndex].center);
                        if (distance < minimumDistance) { minimumDistance = distance; closestIndex = innerIndex; }
                    }

                    if (closestIndex >= 0)
                    {
                        Bounds target = bounds[closestIndex];
                        target.Encapsulate(currentBounds);
                        bounds[closestIndex] = target;
                        merged[index] = true;
                    }
                }
            }

            var result = new List<Bounds>();
            for (int index = 0; index < bounds.Count; index++)
            {
                if (!merged[index]) result.Add(bounds[index]);
            }
            return result;
        }

        // No single interior mesh piece is legitimately bigger than this. A renderer that
        // is - a skybox proxy, a backdrop, a stray effect - would swallow the whole answer.
        private const float PREFAB_BOUNDS_OUTLIER_SIZE = 40f;

        // The clone's own bounding box in local space from mesh bounds, a blunter measure than ComputeInteriorSubBounds, which covers the whole building for weather kill volumes.
        public static bool TryComputePrefabLocalBounds(GameObject root, out Bounds localBounds,
                                                       out int meshesUsed, out int meshesSkipped)
        {
            localBounds = default;
            meshesUsed = 0;
            meshesSkipped = 0;
            if (root == null) return false;

            Transform rootTransform = root.transform;
            Matrix4x4 worldToLocal = rootTransform.worldToLocalMatrix;

            Vector3 minimumCorner = new Vector3(float.MaxValue, float.MaxValue, float.MaxValue);
            Vector3 maximumCorner = new Vector3(float.MinValue, float.MinValue, float.MinValue);

            var filters = root.GetComponentsInChildren<MeshFilter>(true);
            foreach (var meshFilter in filters)
            {
                if (meshFilter == null) continue;

                // Shadow-only duplicates of real geometry; they add nothing and some are
                // deliberately oversized.
                if (meshFilter.gameObject.name.Contains("Shadow_Caster")) { meshesSkipped++; continue; }

                var mesh = meshFilter.sharedMesh;
                if (mesh == null) { meshesSkipped++; continue; }

                Bounds meshBounds = mesh.bounds;
                Matrix4x4 localToWorld = meshFilter.transform.localToWorldMatrix;

                Vector3 meshCenter = meshBounds.center;
                Vector3 meshExtents = meshBounds.extents;

                // All eight corners, because the piece can sit at any rotation relative to the clone root; world bounds first for the outlier test.
                Vector3 worldMinimum = new Vector3(float.MaxValue, float.MaxValue, float.MaxValue);
                Vector3 worldMaximum = new Vector3(float.MinValue, float.MinValue, float.MinValue);

                for (int deepIndex = 0; deepIndex < 8; deepIndex++)
                {
                    Vector3 corner = meshCenter + new Vector3(
                        ((deepIndex & 1) == 0) ? meshExtents.x : -meshExtents.x,
                        ((deepIndex & 2) == 0) ? meshExtents.y : -meshExtents.y,
                        ((deepIndex & 4) == 0) ? meshExtents.z : -meshExtents.z);

                    Vector3 world = localToWorld.MultiplyPoint3x4(corner);
                    worldMinimum = Vector3.Min(worldMinimum, world);
                    worldMaximum = Vector3.Max(worldMaximum, world);
                }

                // Reject outliers on their real world size, with scale and rotation applied.
                Vector3 worldSize = worldMaximum - worldMinimum;
                if (worldSize.x > PREFAB_BOUNDS_OUTLIER_SIZE ||
                    worldSize.y > PREFAB_BOUNDS_OUTLIER_SIZE ||
                    worldSize.z > PREFAB_BOUNDS_OUTLIER_SIZE)
                {
                    meshesSkipped++;
                    continue;
                }

                // Accumulate from the mesh corners rather than the world box, which would loosen the bounds on every rotated child.
                for (int deepIndex = 0; deepIndex < 8; deepIndex++)
                {
                    Vector3 corner = meshCenter + new Vector3(
                        ((deepIndex & 1) == 0) ? meshExtents.x : -meshExtents.x,
                        ((deepIndex & 2) == 0) ? meshExtents.y : -meshExtents.y,
                        ((deepIndex & 4) == 0) ? meshExtents.z : -meshExtents.z);

                    Vector3 local = worldToLocal.MultiplyPoint3x4(localToWorld.MultiplyPoint3x4(corner));
                    minimumCorner = Vector3.Min(minimumCorner, local);
                    maximumCorner = Vector3.Max(maximumCorner, local);
                }

                meshesUsed++;
            }

            if (meshesUsed == 0) return false;

            localBounds = new Bounds();
            localBounds.SetMinMax(minimumCorner, maximumCorner);
            return true;
        }

        // The old ComputeLocalInteriorBounds, kept for compatibility.
        // It now returns the combined version of ComputeInteriorSubBounds.
        public static Bounds ComputeLocalInteriorBounds(GameObject root, float radius = 30f)
        {
            var subs = Environment.ComputeInteriorSubBounds(root, 2.0f, radius);
            if (subs.Count == 0) return new Bounds(new Vector3(0, 2f, 0), new Vector3(25f, 18f, 25f));
            Bounds combined = subs[0];
            for (int index = 1; index < subs.Count; index++)
                combined.Encapsulate(subs[index]);
            return combined;
        }

        // Further than this, the shell is another building's: with a house burned in this save
        // (RandomBurnedHouses), its door used to lead into this clone. Real shells sit within ~4m.
        internal const float SHELL_MATCH_MAXIMUM_DISTANCE = 10f;

        // The game switches the RandomBurnedHouses groups 1-3 s after their RandomSpawnObject starts,
        // which can be after AlignWithExteriorShell ran: re-match shells left in a group it turned off.
        internal static void RevalidateExteriorShells()
        {
            ModServices.SceneObjectIndex.Invalidate();
            try
            {
                foreach (var instance in ModServices.InteriorRegistry.ActiveInteriors.Values)
                    RevalidateExteriorShell(instance, "end of load");
            }
            finally
            {
                ModServices.SceneObjectIndex.Invalidate();
            }
        }

        // When the groups switch varies per load, often after the load's own revalidation. A parent check
        // every 2 s catches it; the re-match itself runs once per stale shell.
        private const float SHELL_VARIANT_CHECK_INTERVAL = 2f;

        private static float s_NextShellVariantCheck;

        public static void TickShellVariantGuard()
        {
            float now = Time.realtimeSinceStartup;
            if (now < s_NextShellVariantCheck) return;
            s_NextShellVariantCheck = now + SHELL_VARIANT_CHECK_INTERVAL;
            if (SeamlessInteriorsMod.s_ScreenHeldBlack || ModServices.SceneScan.InLoadPhase) return;

            bool stale = false;
            foreach (var instance in ModServices.InteriorRegistry.ActiveInteriors.Values)
            {
                if (instance.RunCompleted && IsShellInDisabledVariant(instance.ExteriorShell)) { stale = true; break; }
            }
            if (!stale) return;

            // A load window for the duration: one renderer scan shared by every hide list rebuilt here.
            ModServices.SceneScan.SetLoadPhase(true);
            try { RevalidateExteriorShells(); }
            finally { ModServices.SceneScan.SetLoadPhase(false); }
        }

        // Is this shell in a variant group the game switched off? (activeSelf false alone is the mod hiding it.)
        private static bool IsShellInDisabledVariant(GameObject shell)
        {
            if (shell == null) return false;
            Transform parent = shell.transform.parent;
            return parent != null && !parent.gameObject.activeInHierarchy;
        }

        internal static bool RevalidateExteriorShell(SeamlessInteriorInstance instance, string reason)
        {
            if (instance == null || !instance.RunCompleted || instance.MasterInterior == null) return false;
            if (string.IsNullOrEmpty(instance.Config.ExteriorShellPrefabName)) return false;

            // Parked clones of other regions have no shell to look for.
            if (VanillaView.RealSceneName(instance.MasterInterior.scene) != instance.Config.ExteriorSceneName) return false;

            // No shell stays no shell: the groups are only ever switched off during a load.
            GameObject old = instance.ExteriorShell;
            if (!IsShellInDisabledVariant(old)) return false;

            instance.ExteriorShell = null;
            GameObject found = FindClosestShell(instance.Config.ExteriorShellPrefabName, instance.Config.FallbackPosition);
            if (found == null)
            {
                // Burned in this save: no shell, as if it had never matched. Undo the mod's hiding of the old one.
                if (!old.activeSelf) old.SetActive(true);
                ModLogger.Info($"[SHELL-MATCH] {instance.Config.ResolvedInstanceId}: the shell was in a switched-off variant group ('{old.transform.parent.name}'), this save has no building there - the shell was let go ({reason}).");
                return true;
            }

            bool inside = PlayerLocation.PlayerInteriorId == instance.Config.ResolvedInstanceId;

            // Give the old one back the state the scene had; the mod may have hidden it.
            if (old != null && !old.activeSelf) old.SetActive(true);
            instance.ExteriorShell = found;
            found.SetActive(!inside);

            // The hide list was built around the wrong shell, so the real one's walls are in it.
            // Its inside test needs the clone's colliders, as in SaveData.IsPositionInsideFull.
            bool wasActive = instance.MasterInterior.activeSelf;
            if (!wasActive) instance.MasterInterior.SetActive(true);
            try
            {
                if (VanillaView.s_Instance != null) Environment.AutoResolveOverlappingExternalObjects(instance);
            }
            finally
            {
                if (!wasActive) instance.MasterInterior.SetActive(false);
            }
            Visibility.SyncExternalHiddenObjects();

            ModLogger.Info($"[SHELL-MATCH] {instance.Config.ResolvedInstanceId}: the shell was in a switched-off variant group ('{old.transform.parent.name}'), replaced with the one in '{found.transform.parent.name}' ({reason}).");
            return true;
        }

        // Door-time safety net for a shell that went stale after the load.
        internal static void RevalidateExteriorShellAtDoor(SeamlessInteriorInstance instance)
        {
            if (instance == null || !IsShellInDisabledVariant(instance.ExteriorShell)) return;
            ModServices.SceneObjectIndex.Invalidate();
            try { RevalidateExteriorShell(instance, "entered by the door"); }
            finally { ModServices.SceneObjectIndex.Invalidate(); }
        }

        internal static bool IsUnderAnyCloneOrClaimedShell(Transform transform)
        {
            foreach (var instance in ModServices.InteriorRegistry.ActiveInteriors.Values)
            {
                if (instance.MasterInterior != null && transform.IsChildOf(instance.MasterInterior.transform)) return true;
                if (instance.ExteriorShell != null && transform.IsChildOf(instance.ExteriorShell.transform)) return true;
            }
            return false;
        }

        // Shells that group several buildings under one parent whose pivot stands far off in the region
        // (the mine's three buildings, pivot 1.1 km away): matched by name alone, placed at the room's spot.
        private static readonly HashSet<string> s_ShellGroups = new HashSet<string> { "Mine_Buildings" };

        // Shells whose pivot stands further from the room's spot than SHELL_MATCH_MAX_DISTANCE allows, with
        // their own limit.
        private static readonly Dictionary<string, float> s_ShellMatchFarther = new Dictionary<string, float>
        {
            { "STR_BarnSmallA_Exterior_Prefab", 15f },
        };

        private static bool IsShellGroup(string shellPrefabName)
        {
            return shellPrefabName != null && s_ShellGroups.Contains(shellPrefabName);
        }

        // Where the building stands, for distances: the shell's pivot, or for a group the room's configured spot.
        internal static Vector3 ShellPosition(SeamlessInteriorInstance instance)
        {
            if (instance.Config != null && IsShellGroup(instance.Config.ExteriorShellPrefabName)) return instance.Config.FallbackPosition;
            return instance.ExteriorShell.transform.position;
        }

        // How far the eye is from the building: from the pivot, or for a group from the box round its
        // buildings, so each building's windows are drawn when it is near (the headframe stands 140 m off).
        private static readonly Dictionary<int, Bounds> s_ShellGroupBounds = new Dictionary<int, Bounds>();

        internal static float ShellDistanceFrom(SeamlessInteriorInstance instance, Vector3 eye)
        {
            if (instance.Config == null || !IsShellGroup(instance.Config.ExteriorShellPrefabName))
                return (instance.ExteriorShell.transform.position - eye).magnitude;

            int unityId = instance.ExteriorShell.GetInstanceID();
            Bounds box;
            if (!s_ShellGroupBounds.TryGetValue(unityId, out box))
            {
                bool any = false;
                foreach (var meshRenderer in instance.ExteriorShell.GetComponentsInChildren<MeshRenderer>(false))
                {
                    if (!any) { box = meshRenderer.bounds; any = true; } else box.Encapsulate(meshRenderer.bounds);
                }
                if (!any) box = new Bounds(ShellPosition(instance), Vector3.zero);
                s_ShellGroupBounds[unityId] = box;
            }
            return Mathf.Sqrt(box.SqrDistance(eye));
        }

        internal static GameObject FindClosestShell(string shellPrefabName, Vector3 fallbackPosition)
        {
            if (string.IsNullOrEmpty(shellPrefabName)) return null;
            bool group = IsShellGroup(shellPrefabName);
            float limit;
            if (!s_ShellMatchFarther.TryGetValue(shellPrefabName, out limit)) limit = SHELL_MATCH_MAXIMUM_DISTANCE;

            // Collect the shells already claimed by other instances.
            var usedShells = new HashSet<int>();
            foreach (var instance in ModServices.InteriorRegistry.ActiveInteriors.Values)
            {
                if (instance.ExteriorShell != null)
                    usedShells.Add(instance.ExteriorShell.GetInstanceID());
            }

            // Exact matches plus prefix matches (there may be a "(Clone)" suffix).
            var candidates = new List<GameObject>();
            ModServices.SceneObjectIndex.CollectByPrefix(shellPrefabName, candidates);

            GameObject best = null;
            float bestDistance = float.MaxValue;

            foreach (var gameObject in candidates)
            {
                if (gameObject == null) continue;
                if (!gameObject.activeInHierarchy) continue; // the name index can predate the variant pick
                if (usedShells.Contains(gameObject.GetInstanceID())) continue; // already in use

                float distance = group ? 0f : Vector3.Distance(gameObject.transform.position, fallbackPosition);
                if (distance <= limit && distance < bestDistance)
                {
                    bestDistance = distance;
                    best = gameObject;
                }
            }

            if (ModLogger.IsVerbose && best != null)
                ModLogger.Info($"[SHELL-MATCH] '{shellPrefabName}' -> '{best.name}' pos={best.transform.position} dist={bestDistance:F1} (fallback={fallbackPosition})");
            else if (ModLogger.IsVerbose)
                ModLogger.Info($"[SHELL-MATCH] '{shellPrefabName}': no active shell within {SHELL_MATCH_MAXIMUM_DISTANCE}m (fallback={fallbackPosition}) - this save may have no building there, or it burned down.");

            return best;
        }
    }
}
