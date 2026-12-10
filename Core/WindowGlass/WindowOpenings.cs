using MelonLoader;
using Il2CppInterop.Runtime.InteropTypes.Arrays;
using System.Collections.Generic;
using UnityEngine;

namespace SeamlessInteriors
{
    internal static class WindowOpenings
    {
        // The room's windows that may be paired with the building's: all but the views out only.
        internal static List<InteriorWindowOpening> WithoutViewOutOnly(List<InteriorWindowOpening> openings)
        {
            bool any = false;
            for (int index = 0; index < openings.Count && !any; index++) any = openings[index].ViewOutOnly;
            if (!any) return openings;
            var kept = new List<InteriorWindowOpening>(openings.Count);
            for (int index = 0; index < openings.Count; index++) if (!openings[index].ViewOutOnly) kept.Add(openings[index]);
            return kept;
        }

        public static List<InteriorWindowOpening> FindInteriorWindowOpenings(SeamlessInteriorInstance instance)
        {
            if (instance == null || instance.MasterInterior == null) return new List<InteriorWindowOpening>();
            GameObject room = instance.MasterInterior;
            int key = room.GetInstanceID();
            Matrix4x4 placed = room.transform.localToWorldMatrix;

            WindowOpeningsFound found;
            if (!GlassPieceOpenings.s_WindowOpeningsFound.TryGetValue(key, out found) || found.Room != room || found.Placed != placed)
            {
                // Room panes the building's row accepts with no backdrop behind them (see
                // BuildingWindowOverride.RoomWindowsWithoutBackdrop), held for this one scan.
                BuildingWindowOverride byHand;
                GlassPieceOpenings.s_ScanWindowsWithoutBackdrop = instance.Config != null && BuildingWindowOverrides.TryGetBuildingWindowOverride(instance.Config.ExteriorShellPrefabName, out byHand)
                    ? byHand.RoomWindowsWithoutBackdrop : null;
                GlassPieceOpenings.s_ScanWindowJoins = instance.Config != null && BuildingWindowOverrides.TryGetBuildingWindowOverride(instance.Config.ExteriorShellPrefabName, out byHand)
                    ? byHand.RoomWindowJoins : null;
                GlassPieceOpenings.s_ScanManyPaneJoinWithin = instance.Config != null && BuildingWindowOverrides.TryGetBuildingWindowOverride(instance.Config.ExteriorShellPrefabName, out byHand)
                    && !float.IsNaN(byHand.RoomManyPaneJoinWithinCentimeters) ? byHand.RoomManyPaneJoinWithinCentimeters / 100f : -1f;
                GlassPieceOpenings.s_ScanBuildingId = instance.Config != null ? instance.Config.InstanceId : null;
                long stepStart = PerfProbe.Begin();
                try { found = new WindowOpeningsFound { Room = room, Placed = placed, Openings = ScanInteriorWindowOpenings(instance) }; }
                finally { GlassPieceOpenings.s_ScanWindowsWithoutBackdrop = null; GlassPieceOpenings.s_ScanWindowJoins = null; GlassPieceOpenings.s_ScanManyPaneJoinWithin = -1f; GlassPieceOpenings.s_ScanBuildingId = null; }
                stepStart = PerfProbe.Step("openings-scan", stepStart);
                GlassPieceOpenings.MarkViewOutOnly(found.Openings, instance);
                stepStart = PerfProbe.Step("openings-view-only", stepStart);
                GlassPieceOpenings.MeasureRoomWindowOutlines(found.Openings, instance.Config != null ? instance.Config.InstanceId : "?");
                stepStart = PerfProbe.Step("openings-outlines", stepStart);
                GlassPieceOpenings.PushRoomViewsOut(found.Openings, instance);
                PerfProbe.Step("openings-push-out", stepStart);
                GlassPieceOpenings.s_WindowOpeningsFound[key] = found;
            }

            var copy = new List<InteriorWindowOpening>(found.Openings.Count);
            foreach (var interiorWindowOpening in found.Openings)
            {
                var otherInteriorWindowOpening = interiorWindowOpening;
                otherInteriorWindowOpening.Glass = interiorWindowOpening.Glass != null ? new List<Renderer>(interiorWindowOpening.Glass) : null;
                otherInteriorWindowOpening.Frost = interiorWindowOpening.Frost != null ? new List<Renderer>(interiorWindowOpening.Frost) : null;
                otherInteriorWindowOpening.Companions = interiorWindowOpening.Companions != null ? new List<Renderer>(interiorWindowOpening.Companions) : null;
                copy.Add(otherInteriorWindowOpening);
            }
            return copy;
        }

        private static List<InteriorWindowOpening> ScanInteriorWindowOpenings(SeamlessInteriorInstance instance)
        {
            var result = new List<InteriorWindowOpening>();
            if (instance == null || instance.MasterInterior == null) return result;

            Transform rootTransform = instance.MasterInterior.transform;
            Matrix4x4 worldToLocal = rootTransform.worldToLocalMatrix;

            // The glass is the aperture: a zero-thickness plane carrying the STR_WindowGlassMix material, found by material rather than by object name.
            var seenPaneRoots = new HashSet<int>();
            var renderers = instance.MasterInterior.GetComponentsInChildren<MeshRenderer>(true);

            // Which objects have a backdrop beneath them, asked once per object in this scan.
            var backdropBelowByObject = new Dictionary<int, bool>();

            // Loose panes first: a parent holding glass on more than one wall is a house, not a window; its panes are joined into windows by where they stand.
            HashSet<int> loosePanes = AddLoosePaneOpenings(instance, rootTransform, renderers, backdropBelowByObject, result);

            int wallGroups = 0;
            foreach (var glassRenderer in renderers)
            {
                if (glassRenderer == null) continue;
                if (loosePanes.Contains(glassRenderer.GetInstanceID())) continue;
                // Glass the game itself keeps switched off is no window.
                if (!glassRenderer.gameObject.activeSelf) continue;
                // A sheet named by a row is read whether or not the mesh is readable and cut into windows by its own geometry.
                if (GlassPieceOpenings.IsRoomManyPaneObject(instance, glassRenderer.gameObject.name))
                {
                    int before = result.Count;
                    if (GlassPieceOpenings.TryAddManyPaneGlassOpenings(glassRenderer, renderers, result, true) > 0)
                        GlassPieceOpenings.GroupOpeningsByTier(result, before, ref wallGroups, glassRenderer.gameObject.name);
                    continue;
                }

                var material = glassRenderer.sharedMaterial;
                if (material == null) continue;
                // The second kind of room glass: one object for every window. See TryAddManyPaneGlassOpenings.
                if (material.name.StartsWith(GlassPieceOpenings.MANY_PANE_GLASS_MATERIAL_PREFIX)) { GlassPieceOpenings.TryAddManyPaneGlassOpenings(glassRenderer, renderers, result); continue; }
                if (!material.name.StartsWith(GlassPieceOpenings.GLASS_MATERIAL_PREFIX)) continue;

                // The window's root is the nearest ancestor that owns a backdrop, not always the glass's parent; a bent glass is several windows.
                if (GlassPieceOpenings.TryAddBentGlassOpenings(glassRenderer, renderers, result)) continue;

                Transform paneRoot = FindWindowRoot(glassRenderer.transform, rootTransform, backdropBelowByObject);
                if (paneRoot == null) continue;
                if (!seenPaneRoots.Add(paneRoot.GetInstanceID())) continue;   // one opening per window

                Bounds glass, snow, frame, backdrop;
                Renderer backdropRenderer;
                bool hasGlass = TryLocalBoundsOfRole(paneRoot, rootTransform, worldToLocal, 0, out glass, out backdropRenderer);
                if (!hasGlass) continue;
                bool hasSnow = TryLocalBoundsOfRole(paneRoot, rootTransform, worldToLocal, 1, out snow, out backdropRenderer);
                bool hasFrame = TryLocalBoundsOfRole(paneRoot, rootTransform, worldToLocal, 2, out frame, out backdropRenderer);
                bool hasBackdrop = TryLocalBoundsOfRole(paneRoot, rootTransform, worldToLocal, 3, out backdrop, out backdropRenderer);

                // The thinnest axis of a zero-thickness plane is its normal.
                Vector3 glassSize = glass.size;
                int axis = 0;
                if (glassSize.y < glassSize.x && glassSize.y < glassSize.z) axis = 1;
                else if (glassSize.z < glassSize.x && glassSize.z < glassSize.y) axis = 2;

                if (!TryFindOutwardSign(paneRoot, glass, hasSnow, snow, hasBackdrop, backdrop, axis, out float sign)) continue;

                float chosen = ChoosePortalPlane(paneRoot, glass, hasSnow, snow, hasFrame, frame, hasBackdrop, backdrop, axis, sign, out bool clampedIn, out bool clampedOut);

                InteriorWindowOpening opening = DescribeOpening(paneRoot, rootTransform, glass, backdropRenderer, axis, sign, chosen, clampedIn, clampedOut, hasFrame, hasSnow);

                // Not a window: it does not stand upright or is larger than any window; a grouping mistake should cost a missing view.
                if (TableWindowOpenings.TryAddBandOfWindows(instance, opening, result, ref wallGroups)) continue;
                if (TableWindowOpenings.TryAddWindowsCarriedFromBuilding(instance, opening, result)) continue;

                if (Mathf.Abs(opening.Outward.y) > 0.3f || opening.Width > GlassPieceOpenings.WINDOW_LARGEST || opening.Height > GlassPieceOpenings.WINDOW_LARGEST)
                {
                    ModLogger.Warning($"[WINDOW] {paneRoot.name}: not a window, skipped ({opening.Width:F1} x {opening.Height:F1} m, its outward pointing {opening.Outward.y:F2} up or down).");
                    continue;
                }

                result.Add(opening);
            }

            TableWindowOpenings.AddHandSetOpenings(instance, rootTransform, renderers, result);

            if (ModLogger.IsVerbose)
            {
                int clamped = 0;
                foreach (var interiorWindowOpening in result) if (interiorWindowOpening.ClampedIn || interiorWindowOpening.ClampedOut) clamped++;
                ModLogger.Info($"[WINDOW] {instance.Config.ResolvedInstanceId}: {result.Count} window openings in the room, {clamped} moved off the fixed distance.");
            }

            return result;
        }

        // Joins the panes of a parent that holds glass on several walls, and returns the panes used.
        private static HashSet<int> AddLoosePaneOpenings(SeamlessInteriorInstance instance, Transform rootTransform, Il2CppArrayBase<MeshRenderer> renderers, Dictionary<int, bool> backdropBelowByObject, List<InteriorWindowOpening> result)
        {
            var loosePanes = new HashSet<int>();
            var byRoot = new Dictionary<int, List<MeshRenderer>>();
            var rootNames = new Dictionary<int, string>();
            foreach (var candidate in renderers)
            {
                if (candidate == null || candidate.sharedMaterial == null) continue;
                if (!candidate.sharedMaterial.name.StartsWith(GlassPieceOpenings.GLASS_MATERIAL_PREFIX)) continue;
                if (!candidate.gameObject.activeSelf) continue;   // switched off by the game; see the loop below
                // A row's many-pane sheet is cut by its own geometry below, not read as one piece.
                if (GlassPieceOpenings.IsRoomManyPaneObject(instance, candidate.gameObject.name)) continue;
                Transform root = FindWindowRoot(candidate.transform, rootTransform, backdropBelowByObject);
                if (root == null) continue;
                List<MeshRenderer> under;
                if (!byRoot.TryGetValue(root.GetInstanceID(), out under)) { under = new List<MeshRenderer>(); byRoot[root.GetInstanceID()] = under; rootNames[root.GetInstanceID()] = root.name; }
                under.Add(candidate);
            }
            foreach (var pair in byRoot)
            {
                List<MeshRenderer> under = pair.Value;
                if (under.Count < GlassPieceOpenings.LOOSE_PANES_AT_LEAST) continue;
                GlassPiece first = null; bool otherWall = false;
                for (int innerIndex = 0; innerIndex < under.Count && !otherWall; innerIndex++)
                {
                    GlassPiece piece = GlassPieceOpenings.GlassPieceOf(under[innerIndex]);
                    if (piece == null) continue;
                    if (first == null) first = piece;
                    else if (Vector3.Dot(first.Normal, piece.Normal) < GlassPieceOpenings.LOOSE_PANES_DIFFERENT_WALL_COSINE) otherWall = true;
                }
                if (!otherWall) continue;
                for (int innerIndex = 0; innerIndex < under.Count; innerIndex++) loosePanes.Add(under[innerIndex].GetInstanceID());
                GlassPieceOpenings.TryAddLoosePaneOpenings(under, renderers, result, rootNames[pair.Key]);
            }
            return loosePanes;
        }

        // Which way along its thinnest axis the pane faces, told by the snow or the backdrop.
        private static bool TryFindOutwardSign(Transform paneRoot, Bounds glass, bool hasSnow, Bounds snow, bool hasBackdrop, Bounds backdrop, int axis, out float sign)
        {
            sign = 0f;
            // Outward comes from the glass-to-snow vector, since the snow always sits outboard of the glass; a centroid comparison fails for a window near the room's middle.
                        if (hasSnow)
            {
                sign = (snow.center[axis] - glass.center[axis]) >= 0f ? 1f : -1f;
            }
            else if (hasBackdrop)
            {
                // No snow: the backdrop is also always outboard, so it answers the same
                // question a little less precisely.
                sign = (backdrop.center[axis] - glass.center[axis]) >= 0f ? 1f : -1f;
            }
            else
            {
                // Nothing to orient against: skip rather than guess, since a portal facing into the room renders the world backwards.
                if (ModLogger.IsVerbose)
                    ModLogger.Info($"[WINDOW] {paneRoot.name}: could not tell which way it faces (no snow and no backdrop), skipped.");
                return false;
            }
            return true;
        }

        // Where along the axis the portal stands: the fixed distance, clamped between the snow and the frame.
        private static float ChoosePortalPlane(Transform paneRoot, Bounds glass, bool hasSnow, Bounds snow, bool hasFrame, Bounds frame, bool hasBackdrop, Bounds backdrop, int axis, float sign, out bool clampedIn, out bool clampedOut)
        {
            float glassPlane = glass.center[axis];
            float target = glassPlane + sign * GlassPieceOpenings.PORTAL_DEFAULT_OFFSET_FROM_GLASS;

            // Clamp into what this pane has: erring inwards only loses snow, erring outwards slices through a drift or pushes the quad past the wall.
            float inner = glassPlane + sign * GlassPieceOpenings.PORTAL_PLANE_CLEARANCE;
            if (hasSnow)
            {
                float snowOuter = sign > 0f ? snow.max[axis] : snow.min[axis];
                inner = snowOuter + sign * GlassPieceOpenings.PORTAL_PLANE_CLEARANCE;
            }

            bool hasOuterLimit = false;
            float outer = 0f;
            if (hasFrame)
            {
                float frameOuter = sign > 0f ? frame.max[axis] : frame.min[axis];
                outer = frameOuter - sign * GlassPieceOpenings.PORTAL_PLANE_CLEARANCE;
                hasOuterLimit = true;
            }
            if (hasBackdrop)
            {
                float backdropInner = sign > 0f ? backdrop.min[axis] : backdrop.max[axis];
                float candidate = backdropInner - sign * GlassPieceOpenings.PORTAL_PLANE_CLEARANCE;
                if (!hasOuterLimit || (sign > 0f ? candidate < outer : candidate > outer))
                {
                    outer = candidate;
                    hasOuterLimit = true;
                }
            }

            float chosen = target;
            clampedIn = false;
            clampedOut = false;
            if (hasOuterLimit && (sign > 0f ? chosen > outer : chosen < outer)) { chosen = outer; clampedIn = true; }
            if (sign > 0f ? chosen < inner : chosen > inner) { chosen = inner; clampedOut = true; }

            // A pane whose limits cross cannot be satisfied; fall back to the default and warn so the building gets a look.
            if (clampedIn && clampedOut)
            {
                chosen = target;
                ModLogger.Warning($"[WINDOW] {paneRoot.name}: the snow and the frame overlap, fell back to the fixed distance.");
            }
            return chosen;
        }

        // Builds the opening from the pane's bounds: its renderers, world axes and size.
        private static InteriorWindowOpening DescribeOpening(Transform paneRoot, Transform rootTransform, Bounds glass, Renderer backdropRenderer, int axis, float sign, float chosen, bool clampedIn, bool clampedOut, bool hasFrame, bool hasSnow)
        {
            float glassPlane = glass.center[axis];
            Vector3 glassSize = glass.size;
            var opening = new InteriorWindowOpening();
            opening.PaneRoot = paneRoot;
            opening.Backdrop = backdropRenderer;
            opening.Glass = CollectRoleRenderers(paneRoot, 0);
            opening.Frost = CollectRoleRenderers(paneRoot, 1);
            CoverBanks.HideFrameSnowSlots(paneRoot);
            opening.PortalOffsetLocal = sign * (chosen - glassPlane);
            opening.ClampedIn = clampedIn;
            opening.ClampedOut = clampedOut;
            opening.HadFrame = hasFrame;
            opening.HadSnow = hasSnow;

            // Local to world: the in-plane axes are the two that are not the normal, and "up" is the one closest to world up, not decided by index order.
            int rightAxis = (axis + 1) % 3, upAxis = (axis + 2) % 3;
            Vector3 firstInPlaneAxis = Vector3.zero; firstInPlaneAxis[rightAxis] = 1f;
            Vector3 secondInPlaneAxis = Vector3.zero; secondInPlaneAxis[upAxis] = 1f;
            float firstAxisUpAlignment = Mathf.Abs(Vector3.Dot(rootTransform.TransformDirection(firstInPlaneAxis).normalized, Vector3.up));
            float secondAxisUpAlignment = Mathf.Abs(Vector3.Dot(rootTransform.TransformDirection(secondInPlaneAxis).normalized, Vector3.up));
            if (firstAxisUpAlignment > secondAxisUpAlignment) { int swap = rightAxis; rightAxis = upAxis; upAxis = swap; }   // the first axis is the up one

            Vector3 localGlassCentre = glass.center;
            Vector3 localPortalCentre = glass.center;
            localPortalCentre[axis] = chosen;

            Vector3 localNormal = Vector3.zero; localNormal[axis] = sign;
            Vector3 localRight = Vector3.zero; localRight[rightAxis] = 1f;
            Vector3 localUp = Vector3.zero; localUp[upAxis] = 1f;

            opening.GlassCenter = rootTransform.TransformPoint(localGlassCentre);
            opening.PortalCenter = rootTransform.TransformPoint(localPortalCentre);
            opening.Outward = rootTransform.TransformDirection(localNormal).normalized;
            opening.Up = rootTransform.TransformDirection(localUp).normalized;

            // Right is derived so that cross(Right, Up) is Outward, which an off-axis projection assumes; otherwise the view is mirrored.
            opening.Right = Vector3.Cross(opening.Up, opening.Outward).normalized;

            // Sizes go through the transform too: the clone's scale is non-uniform, so a
            // local extent is not a world extent.
            opening.Width = (rootTransform.TransformVector(localRight * glassSize[rightAxis])).magnitude;
            opening.Height = (rootTransform.TransformVector(localUp * glassSize[upAxis])).magnitude;
            return opening;
        }

        // The backdrop is known by its material family (GLB_GlowExt), not by one style's object name; it tells which way a window faces when it has no snow.
        internal const string BACKDROP_MATERIAL_PREFIX = "GLB_GlowExt";

        // role: 0 glass, 1 snow, 2 frame, 3 backdrop.
        internal static bool MatchesWindowRole(int role, string objectName, string materialName)
        {
            if (role == 0) return materialName.StartsWith(GlassPieceOpenings.GLASS_MATERIAL_PREFIX);
            if (role == 1) return objectName.IndexOf("WindowSnow", System.StringComparison.OrdinalIgnoreCase) >= 0;
            if (role == 2) return objectName.EndsWith("_LOD0")
                               || objectName.IndexOf("WindowFrame", System.StringComparison.OrdinalIgnoreCase) >= 0;
            return objectName.IndexOf("InteriorWindow", System.StringComparison.OrdinalIgnoreCase) >= 0
                || materialName.StartsWith(BACKDROP_MATERIAL_PREFIX);
        }

        // The nearest ancestor of a glass pane, at most three levels up and never the clone root, that has a backdrop beneath it; falls back to the glass's parent.
        private static Transform FindWindowRoot(Transform glass, Transform cloneRoot, Dictionary<int, bool> backdropBelowByObject)
        {
            Transform current = glass.parent;
            for (int up = 0; up < 3 && current != null && current != cloneRoot; up++, current = current.parent)
            {
                int objectId = current.GetInstanceID();
                bool backdropBelow;
                if (!backdropBelowByObject.TryGetValue(objectId, out backdropBelow))
                {
                    backdropBelow = HasBackdropBelow(current);
                    backdropBelowByObject[objectId] = backdropBelow;
                }
                if (backdropBelow) return current;
            }
            return glass.parent;
        }

        private static bool HasBackdropBelow(Transform root)
        {
            var renderers = root.GetComponentsInChildren<MeshRenderer>(true);
            for (int index = 0; index < renderers.Length; index++)
            {
                var meshRenderer = renderers[index];
                if (meshRenderer == null) continue;
                string materialName = meshRenderer.sharedMaterial != null ? meshRenderer.sharedMaterial.name : string.Empty;
                if (MatchesWindowRole(3, meshRenderer.gameObject.name, materialName)) return true;
            }
            return false;
        }

        // Every renderer of one role under a pane, since a pane can carry several (for example one frost mesh per variant).
        private static List<Renderer> CollectRoleRenderers(Transform paneRoot, int role)
        {
            var found = new List<Renderer>();

            var renderers = paneRoot.GetComponentsInChildren<MeshRenderer>(true);
            foreach (var meshRenderer in renderers)
            {
                if (meshRenderer == null) continue;

                string materialName = meshRenderer.sharedMaterial != null ? meshRenderer.sharedMaterial.name : string.Empty;
                string objectName = meshRenderer.gameObject.name;

                bool match = MatchesWindowRole(role, objectName, materialName);

                if (match) found.Add(meshRenderer);
            }

            return found;
        }

        // role: 0 glass (by material), 1 snow, 2 frame, 3 backdrop; mesh bounds through the transform, because renderer bounds of an inactive object are at the origin.
        private static bool TryLocalBoundsOfRole(Transform paneRoot, Transform rootTransform, Matrix4x4 worldToLocal,
                                                 int role, out Bounds bounds, out Renderer roleRenderer)
        {
            bounds = default(Bounds);
            roleRenderer = null;

            Vector3 minimumCorner = new Vector3(float.MaxValue, float.MaxValue, float.MaxValue);
            Vector3 maximumCorner = new Vector3(float.MinValue, float.MinValue, float.MinValue);
            bool any = false;

            var filters = paneRoot.GetComponentsInChildren<MeshFilter>(true);
            foreach (var meshFilter in filters)
            {
                if (meshFilter == null || meshFilter.sharedMesh == null) continue;

                var meshRenderer = meshFilter.GetComponent<MeshRenderer>();
                string materialName = (meshRenderer != null && meshRenderer.sharedMaterial != null) ? meshRenderer.sharedMaterial.name : string.Empty;
                string objectName = meshFilter.gameObject.name;

                bool match = MatchesWindowRole(role, objectName, materialName);
                if (!match) continue;

                if (role == 3 && meshRenderer != null) roleRenderer = meshRenderer;

                Bounds meshBounds = meshFilter.sharedMesh.bounds;
                Matrix4x4 localToWorld = meshFilter.transform.localToWorldMatrix;
                for (int deepIndex = 0; deepIndex < 8; deepIndex++)
                {
                    Vector3 corner = meshBounds.center + new Vector3(
                        ((deepIndex & 1) == 0) ? meshBounds.extents.x : -meshBounds.extents.x,
                        ((deepIndex & 2) == 0) ? meshBounds.extents.y : -meshBounds.extents.y,
                        ((deepIndex & 4) == 0) ? meshBounds.extents.z : -meshBounds.extents.z);
                    Vector3 local = worldToLocal.MultiplyPoint3x4(localToWorld.MultiplyPoint3x4(corner));
                    minimumCorner = Vector3.Min(minimumCorner, local);
                    maximumCorner = Vector3.Max(maximumCorner, local);
                }
                any = true;
            }

            if (!any) return false;
            bounds = new Bounds();
            bounds.SetMinMax(minimumCorner, maximumCorner);
            return true;
        }
    }
}
