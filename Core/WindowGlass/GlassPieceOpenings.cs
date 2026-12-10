using MelonLoader;
using Il2CppInterop.Runtime.InteropTypes.Arrays;
using System.Collections.Generic;
using UnityEngine;

namespace SeamlessInteriors
{
    // Finds room windows from bent panes and loose pieces of glass.
    internal static class GlassPieceOpenings
    {
        // A window is a four-layer stack (frame, glass, snow, painted backdrop); the portal quad sits between the snow and the frame's outer face so opaque snow occludes the view where it has geometry.

        // Default distance out from the glass, in clone-local units. 87mm to clear the snow plus
        // 6mm, which lands inside every matched Camp Office pane's 13.7mm slot.
        internal const float PORTAL_DEFAULT_OFFSET_FROM_GLASS = 0.093f;

        // Kept between the quad and whatever bounds it, so neither z-fights.
        internal const float PORTAL_PLANE_CLEARANCE = 0.002f;

        internal const string GLASS_MATERIAL_PREFIX = "STR_WindowGlassMix";

        // A bent glass (one object, several panes facing different ways) is split into one window per facing, with the outward side taken from the bend.
        internal const float BENT_GLASS_SAME_FACING_COSINE = 0.985f;   // 10 degrees

        // Where a bent glass's views stand and how large they are: each view is widened toward its neighbour at the bends, with a small overlap past the glass edge.
        internal const float BENT_GLASS_VIEW_OUTSIDE_GLASS = 0.05f;

        internal const float BENT_GLASS_VIEW_PAST_EDGE = 0.005f;

        private const float BENT_GLASS_BEND_OVERLAP = 0.002f;

        // A facing with less of the glass than this is an edge or a sliver, not a pane. The farmhouse's
        // bay is three facings of 33% each; of that room's other 17 glass pieces none has a second.
        private const float BENT_GLASS_SMALLEST_SHARE = 0.15f;

        internal static bool TryAddBentGlassOpenings(MeshRenderer glassRenderer, MeshRenderer[] all, List<InteriorWindowOpening> result)
        {
            var filter = glassRenderer.GetComponent<MeshFilter>();
            if (filter == null || filter.sharedMesh == null || !filter.sharedMesh.isReadable) return false;

            Vector3[] vertices = filter.sharedMesh.vertices;
            int[] triangles = filter.sharedMesh.triangles;
            Transform glassTransform = glassRenderer.transform;

            List<BentGlassFacing> facings = CollectBentGlassFacings(triangles, glassTransform, vertices);
            if (facings.Count < 2) return false;        // a flat pane: the ordinary way handles it

            Vector3 whole = MeasureFacingMiddles(facings);

            Renderer backdrop = FindBackdropNear(all, glassRenderer, whole);

            int firstAdded = result.Count;
            List<Renderer> companions = CollectGlassCompanions(glassTransform, filter, all, glassRenderer);

            AddFacingOpenings(facings, glassRenderer, backdrop, companions, result);

            WidenViewsPastBends(firstAdded, result);

            if (ModLogger.IsVerbose)
                ModLogger.Info($"[WINDOW] {glassRenderer.gameObject.name}: one bent piece of glass, measured as {facings.Count} separate windows, one for each way it faces.");
            return true;
        }

        // Groups the glass triangles by the way they face, dropping slivers.
        private static List<BentGlassFacing> CollectBentGlassFacings(int[] triangles, Transform glassTransform, Vector3[] vertices)
        {
            var facings = new List<BentGlassFacing>();
            float totalArea = 0f;
            for (int triangleStart = 0; triangleStart + 2 < triangles.Length; triangleStart += 3)
            {
                Vector3 firstPoint = glassTransform.TransformPoint(vertices[triangles[triangleStart]]), secondPoint = glassTransform.TransformPoint(vertices[triangles[triangleStart + 1]]), thirdPoint = glassTransform.TransformPoint(vertices[triangles[triangleStart + 2]]);
                Vector3 cross = Vector3.Cross(secondPoint - firstPoint, thirdPoint - firstPoint);
                float area = cross.magnitude * 0.5f;
                if (area < 1e-6f) continue;
                Vector3 level = new Vector3(cross.x, 0f, cross.z);
                if (level.sqrMagnitude < 1e-10f || Mathf.Abs(cross.normalized.y) > 0.3f) continue;
                level.Normalize();

                BentGlassFacing hit = null;
                for (int facingIndex = 0; facingIndex < facings.Count && hit == null; facingIndex++)
                    if (Mathf.Abs(Vector3.Dot(facings[facingIndex].Normal, level)) >= BENT_GLASS_SAME_FACING_COSINE) hit = facings[facingIndex];
                if (hit == null) { hit = new BentGlassFacing { Normal = level }; facings.Add(hit); }
                hit.Area += area; totalArea += area;
                hit.Corners.Add(firstPoint); hit.Corners.Add(secondPoint); hit.Corners.Add(thirdPoint);
            }

            for (int facingIndex = facings.Count - 1; facingIndex >= 0; facingIndex--)
                if (facings[facingIndex].Area < totalArea * BENT_GLASS_SMALLEST_SHARE) facings.RemoveAt(facingIndex);
            return facings;
        }

        // The middle of each facing and of the whole glass.
        private static Vector3 MeasureFacingMiddles(List<BentGlassFacing> facings)
        {
            Vector3 whole = Vector3.zero;
            for (int facingIndex = 0; facingIndex < facings.Count; facingIndex++)
            {
                Vector3 total = Vector3.zero;
                for (int cornerIndex = 0; cornerIndex < facings[facingIndex].Corners.Count; cornerIndex++) total += facings[facingIndex].Corners[cornerIndex];
                facings[facingIndex].Middle = total / facings[facingIndex].Corners.Count;
                whole += facings[facingIndex].Middle;
            }
            whole /= facings.Count;
            return whole;
        }

        // The painted outside that stands nearest behind the glass.
        private static Renderer FindBackdropNear(MeshRenderer[] all, MeshRenderer glassRenderer, Vector3 whole)
        {
            // The painted "outside" that stands behind this glass, to be hidden with it: the nearest.
            Renderer backdrop = null; float nearest = 4f * 4f;
            for (int index = 0; index < all.Length; index++)
            {
                var meshRenderer = all[index];
                if (meshRenderer == null || meshRenderer == glassRenderer) continue;
                string materialName = meshRenderer.sharedMaterial != null ? meshRenderer.sharedMaterial.name : string.Empty;
                if (!WindowOpenings.MatchesWindowRole(3, meshRenderer.gameObject.name, materialName)) continue;
                var meshFilter = meshRenderer.GetComponent<MeshFilter>();
                if (meshFilter == null || meshFilter.sharedMesh == null) continue;
                float distance = (meshRenderer.transform.TransformPoint(meshFilter.sharedMesh.bounds.center) - whole).sqrMagnitude;
                if (distance < nearest) { nearest = distance; backdrop = meshRenderer; }
            }
            return backdrop;
        }

        // The frame and other small parts that stand with this glass.
        private static List<Renderer> CollectGlassCompanions(Transform glassTransform, MeshFilter filter, MeshRenderer[] all, MeshRenderer glassRenderer)
        {
            // The frame and whatever else stands with this glass: its siblings whose middle is the
            // glass's middle, give or take. Not glass, not the backdrop, and not half the room.
            var companions = new List<Renderer>();
            Vector3 glassMiddle = glassTransform.TransformPoint(filter.sharedMesh.bounds.center);
            float glassReach = Vector3.Scale(filter.sharedMesh.bounds.size, glassTransform.lossyScale).magnitude;
            Transform family = glassTransform.parent;
            for (int index = 0; index < all.Length && family != null; index++)
            {
                var meshRenderer = all[index];
                if (meshRenderer == null || meshRenderer == glassRenderer || meshRenderer.transform.parent != family) continue;
                string materialName = meshRenderer.sharedMaterial != null ? meshRenderer.sharedMaterial.name : string.Empty;
                if (materialName.StartsWith(GLASS_MATERIAL_PREFIX) || WindowOpenings.MatchesWindowRole(3, meshRenderer.gameObject.name, materialName)) continue;
                var meshFilter = meshRenderer.GetComponent<MeshFilter>();
                if (meshFilter == null || meshFilter.sharedMesh == null) continue;
                if ((meshRenderer.transform.TransformPoint(meshFilter.sharedMesh.bounds.center) - glassMiddle).magnitude > 0.3f) continue;
                if (Vector3.Scale(meshFilter.sharedMesh.bounds.size, meshRenderer.transform.lossyScale).magnitude > glassReach * 1.6f) continue;
                companions.AddRange(meshRenderer.GetComponentsInChildren<Renderer>(true));
            }
            return companions;
        }

        // Adds one window opening per facing.
        private static void AddFacingOpenings(List<BentGlassFacing> facings, MeshRenderer glassRenderer, Renderer backdrop, List<Renderer> companions, List<InteriorWindowOpening> result)
        {
            for (int facingIndex = 0; facingIndex < facings.Count; facingIndex++)
            {
                var facing = facings[facingIndex];

                float othersAhead = 0f;
                for (int otherFacingIndex = 0; otherFacingIndex < facings.Count; otherFacingIndex++)
                    if (otherFacingIndex != facingIndex) othersAhead += Vector3.Dot(facings[otherFacingIndex].Middle - facing.Middle, facing.Normal);
                Vector3 outward = othersAhead > 0f ? -facing.Normal : facing.Normal;

                Vector3 up = Vector3.up;
                Vector3 right = Vector3.Cross(up, outward).normalized;
                float lowestRight = float.MaxValue, highestRight = float.MinValue, lowestUp = float.MaxValue, highestUp = float.MinValue, plane = 0f;
                for (int cornerIndex = 0; cornerIndex < facing.Corners.Count; cornerIndex++)
                {
                    Vector3 corner = facing.Corners[cornerIndex];
                    float rightCoordinate = Vector3.Dot(corner, right), upCoordinate = Vector3.Dot(corner, up);
                    if (rightCoordinate < lowestRight) lowestRight = rightCoordinate; if (rightCoordinate > highestRight) highestRight = rightCoordinate;
                    if (upCoordinate < lowestUp) lowestUp = upCoordinate; if (upCoordinate > highestUp) highestUp = upCoordinate;
                    plane += Vector3.Dot(corner, outward);
                }
                plane /= facing.Corners.Count;

                var opening = new InteriorWindowOpening();
                opening.PaneRoot = glassRenderer.transform;
                opening.Backdrop = backdrop;
                opening.Glass = new List<Renderer> { glassRenderer };
                opening.Frost = new List<Renderer>();
                opening.Companions = companions;
                opening.PortalOffsetLocal = BENT_GLASS_VIEW_OUTSIDE_GLASS;
                opening.HadFrame = false;
                opening.HadSnow = false;
                opening.Outward = outward;
                opening.Up = up;
                opening.Right = Vector3.Cross(opening.Up, opening.Outward).normalized;
                opening.GlassCenter = right * ((lowestRight + highestRight) * 0.5f) + up * ((lowestUp + highestUp) * 0.5f) + outward * plane;
                opening.PortalCenter = opening.GlassCenter + outward * BENT_GLASS_VIEW_OUTSIDE_GLASS;
                opening.Width = highestRight - lowestRight;
                opening.Height = highestUp - lowestUp;
                opening.GlassWidth = opening.Width; opening.GlassHeight = opening.Height;
                result.Add(opening);
            }
        }

        // Widens each view past its glass so neighbouring panes meet at the bend.
        private static void WidenViewsPastBends(int firstAdded, List<InteriorWindowOpening> result)
        {
            // Each view past its glass's edge, and out to meet its neighbor's at every bend.
            for (int index = firstAdded; index < result.Count; index++)
            {
                var opening = result[index];
                float left = BENT_GLASS_VIEW_PAST_EDGE, right = BENT_GLASS_VIEW_PAST_EDGE;
                for (int innerIndex = firstAdded; innerIndex < result.Count; innerIndex++)
                {
                    if (innerIndex == index) continue;
                    float angle = Vector3.Angle(opening.Outward, result[innerIndex].Outward);
                    if (angle < 5f || angle > 60f) continue;        // the pane next to this one, not the one beyond it
                    float reach = BENT_GLASS_VIEW_OUTSIDE_GLASS * Mathf.Tan(angle * 0.5f * Mathf.Deg2Rad) + BENT_GLASS_BEND_OVERLAP;
                    if (Vector3.Dot(result[innerIndex].GlassCenter - opening.GlassCenter, opening.Right) > 0f) right = Mathf.Max(right, reach);
                    else left = Mathf.Max(left, reach);
                }
                opening.Width += left + right;
                opening.Height += 2f * BENT_GLASS_VIEW_PAST_EDGE;
                opening.PortalCenter += opening.Right * ((right - left) * 0.5f);
                result[index] = opening;
            }
        }

        // A many-pane glass (one object for every window of a room): pieces are found as triangles joined at their corners and joined into windows on one wall; a glass with no backdrop nearby is not a window.
        internal const float WINDOW_LARGEST = 6f;

        internal const string MANY_PANE_GLASS_MATERIAL_PREFIX = "GLB_GlassWindow";

        // Where the picture of the outdoors stands outside the room's glass for these windows; the view's start does not move with it.
        internal const float MANY_PANE_VIEW_OUTSIDE_GLASS = 0.0025f;

        private const float MANY_PANE_SAME_DEPTH = 0.05f;

        private const float MANY_PANE_SAME_EDGE = 0.03f;

        private const float MANY_PANE_WIDEST_BAR = 0.15f;

        private const float MANY_PANE_BACKDROP_REACH = 1.5f;

        private const float MANY_PANE_BACKDROP_MARGIN = 0.3f;

        // joinStacked: a window here is two panes high as well as wide; off for the gas station glass, on for sheets named by RoomManyPaneObjects.
        internal static int TryAddManyPaneGlassOpenings(MeshRenderer glassRenderer, MeshRenderer[] all, List<InteriorWindowOpening> result, bool joinStacked = false)
        {
            var filter = glassRenderer.GetComponent<MeshFilter>();
            if (filter == null || filter.sharedMesh == null) return 0;

            // Readable from the mesh, otherwise from the GPU. See MeshReadback.TryReadMesh.
            Vector3[] vertices;
            int[] triangles;
            if (!ModServices.MeshReadback.TryReadMesh(filter.sharedMesh, out vertices, out triangles)) return 0;

            Transform glassTransform = glassRenderer.transform;
            if (triangles.Length < 3) return 0;

            // Corners at one place are one corner, whatever the mesh's seams say; then every triangle
            // joins its three.
            var parent = new int[vertices.Length];
            var byPlace = new Dictionary<Vector3Int, int>();
            for (int index = 0; index < vertices.Length; index++)
            {
                var place = new Vector3Int(Mathf.RoundToInt(vertices[index].x * 1000f), Mathf.RoundToInt(vertices[index].y * 1000f), Mathf.RoundToInt(vertices[index].z * 1000f));
                int first;
                if (byPlace.TryGetValue(place, out first)) parent[index] = first; else { byPlace[place] = index; parent[index] = index; }
            }
            for (int triangleStart = 0; triangleStart + 2 < triangles.Length; triangleStart += 3)
            {
                int rootIndex = RootOf(parent, triangles[triangleStart]);
                parent[RootOf(parent, triangles[triangleStart + 1])] = rootIndex;
                parent[RootOf(parent, triangles[triangleStart + 2])] = rootIndex;
            }

            var world = new Vector3[vertices.Length];
            for (int index = 0; index < vertices.Length; index++) world[index] = glassTransform.TransformPoint(vertices[index]);

            var pieces = new Dictionary<int, GlassPiece>();
            for (int triangleStart = 0; triangleStart + 2 < triangles.Length; triangleStart += 3)
            {
                Vector3 firstPoint = world[triangles[triangleStart]], secondPoint = world[triangles[triangleStart + 1]], thirdPoint = world[triangles[triangleStart + 2]];
                Vector3 cross = Vector3.Cross(secondPoint - firstPoint, thirdPoint - firstPoint);
                if (cross.sqrMagnitude < 1e-12f || Mathf.Abs(cross.normalized.y) > 0.3f) continue;     // a skylight is not a window
                Vector3 level = new Vector3(cross.x, 0f, cross.z).normalized;

                int root = RootOf(parent, triangles[triangleStart]);
                GlassPiece piece;
                if (!pieces.TryGetValue(root, out piece))
                {
                    piece = new GlassPiece { Normal = level, Along = Vector3.Cross(Vector3.up, level).normalized, Bottom = float.MaxValue, Top = float.MinValue, Source = glassRenderer };
                    pieces[root] = piece;
                }
                for (int deepIndex = 0; deepIndex < 3; deepIndex++)
                {
                    Vector3 cornerPoint = world[triangles[triangleStart + deepIndex]];
                    if (cornerPoint.y < piece.Bottom) piece.Bottom = cornerPoint.y; if (cornerPoint.y > piece.Top) piece.Top = cornerPoint.y;
                    piece.Corners.Add(cornerPoint);
                }
            }
            if (pieces.Count == 0) return 0;

            var list = new List<GlassPiece>(pieces.Count);
            foreach (var pair in pieces) list.Add(pair.Value);
            return AddOpeningsFromGlassPieces(list, joinStacked, all, result, glassRenderer.gameObject.name);
        }

        // Is this room object one a row asked to be read as many windows? See
        // BuildingWindowOverride.RoomManyPaneObjects.
        internal static bool IsRoomManyPaneObject(SeamlessInteriorInstance instance, string objectName)
        {
            if (instance == null || instance.Config == null || string.IsNullOrEmpty(objectName)) return false;

            BuildingWindowOverride byHand;
            if (!BuildingWindowOverrides.TryGetBuildingWindowOverride(instance.Config.ExteriorShellPrefabName, out byHand)) return false;
            if (byHand.RoomManyPaneObjects == null) return false;

            for (int index = 0; index < byHand.RoomManyPaneObjects.Length; index++)
            {
                string want = byHand.RoomManyPaneObjects[index];
                if (!string.IsNullOrEmpty(want) && objectName.StartsWith(want, System.StringComparison.Ordinal)) return true;
            }
            return false;
        }

        // One wall group per tier, derived by bucketing the openings by their distance along their own outward, since a shared wall camera needs co-planar windows.
        internal static void GroupOpeningsByTier(List<InteriorWindowOpening> openings, int from, ref int wallGroups, string label)
        {
            if (from < 0 || from >= openings.Count) return;

            // 5 cm buckets: far finer than the 7.3 m between the hangar's tiers, far coarser than
            // the millimetre wobble of corners read back from a GPU buffer.
            var groupOfPlane = new Dictionary<int, int>();
            for (int index = from; index < openings.Count; index++)
            {
                var opening = openings[index];
                int plane = Mathf.RoundToInt(Vector3.Dot(opening.PortalCenter, opening.Outward) * 20f);

                int group;
                if (!groupOfPlane.TryGetValue(plane, out group))
                {
                    group = ++wallGroups;
                    groupOfPlane[plane] = group;
                }

                opening.WallGroup = group;
                openings[index] = opening;                      // a struct in a list: written back
            }

            if (ModLogger.IsVerbose)
                ModLogger.Info($"[WINDOW-WALL] {label}: {openings.Count - from} windows, sorted into {groupOfPlane.Count} wall groups by the plane they stand on.");
        }

        // Third kind of room glass: every pane its own object under one parent; the panes go through the same joining, and a piece also joins the piece standing on it.
        internal const int LOOSE_PANES_AT_LEAST = 3;

        internal const float LOOSE_PANES_DIFFERENT_WALL_COSINE = 0.5f;

        private const float MANY_PANE_STACKED_GAP = 0.15f;

        internal static int TryAddLoosePaneOpenings(List<MeshRenderer> panes, MeshRenderer[] all, List<InteriorWindowOpening> result, string label)
        {
            var list = new List<GlassPiece>(panes.Count);
            for (int index = 0; index < panes.Count; index++)
            {
                GlassPiece piece = GlassPieceOf(panes[index]);
                if (piece != null) list.Add(piece);
            }
            if (list.Count == 0) return 0;
            return AddOpeningsFromGlassPieces(list, true, all, result, label);
        }

        // One whole glass object as one piece. null for a skylight, a mesh that cannot be read, or
        // nothing with an area.
        internal static GlassPiece GlassPieceOf(MeshRenderer pane)
        {
            var filter = pane == null ? null : pane.GetComponent<MeshFilter>();
            if (filter == null || filter.sharedMesh == null || !filter.sharedMesh.isReadable) return null;
            Vector3[] vertices = filter.sharedMesh.vertices;
            int[] triangles = filter.sharedMesh.triangles;
            if (vertices == null || triangles == null || triangles.Length < 3) return null;

            Transform paneTransform = pane.transform;
            GlassPiece piece = null;
            for (int triangleStart = 0; triangleStart + 2 < triangles.Length; triangleStart += 3)
            {
                Vector3 firstPoint = paneTransform.TransformPoint(vertices[triangles[triangleStart]]), secondPoint = paneTransform.TransformPoint(vertices[triangles[triangleStart + 1]]), thirdPoint = paneTransform.TransformPoint(vertices[triangles[triangleStart + 2]]);
                Vector3 cross = Vector3.Cross(secondPoint - firstPoint, thirdPoint - firstPoint);
                if (cross.sqrMagnitude < 1e-12f) continue;
                if (Mathf.Abs(cross.normalized.y) > 0.3f) return null;                                  // a skylight is not a window
                if (piece == null)
                {
                    Vector3 level = new Vector3(cross.x, 0f, cross.z).normalized;
                    piece = new GlassPiece { Normal = level, Along = Vector3.Cross(Vector3.up, level).normalized, Bottom = float.MaxValue, Top = float.MinValue, Source = pane };
                }
                Vector3[] corners = { firstPoint, secondPoint, thirdPoint };
                for (int deepIndex = 0; deepIndex < 3; deepIndex++)
                {
                    if (corners[deepIndex].y < piece.Bottom) piece.Bottom = corners[deepIndex].y; if (corners[deepIndex].y > piece.Top) piece.Top = corners[deepIndex].y;
                    piece.Corners.Add(corners[deepIndex]);
                }
            }
            return piece;
        }

        // The middle of the room, from every switched-on mesh in it. The room is still switched off when it is
        // scanned: activeSelf, and mesh bounds (renderer bounds read zero).
        internal static bool TryGetRoomMiddle(MeshRenderer[] all, out Vector3 middle)
        {
            middle = Vector3.zero; int counted = 0;
            for (int index = 0; index < all.Length; index++)
            {
                if (all[index] == null || !all[index].gameObject.activeSelf) continue;
                var meshFilter = all[index].GetComponent<MeshFilter>();
                if (meshFilter == null || meshFilter.sharedMesh == null) continue;
                middle += all[index].transform.TransformPoint(meshFilter.sharedMesh.bounds.center); counted++;
            }
            if (counted == 0) return false;
            middle /= counted;
            return true;
        }

        // Would turning this pane round leave it facing the middle of the room? The middle is read once a
        // scan, on the first pane that asks (read: 0 not yet, 1 read, -1 nothing to read).
        private static bool TurningFacesTheRoomMiddle(MeshRenderer[] all, Vector3 paneMiddle, Vector3 outwardSide, ref Vector3 roomMiddle, ref int read)
        {
            if (read == 0) read = all != null && TryGetRoomMiddle(all, out roomMiddle) ? 1 : -1;
            return read > 0 && Vector3.Dot(roomMiddle - paneMiddle, -outwardSide) > 0f;
        }

        // Pieces of glass into windows, windows into openings. Shared by the one-glass-object room
        // (the gas station) and the loose-pane room (Grey Mother's house).
        private static int AddOpeningsFromGlassPieces(List<GlassPiece> list, bool joinStacked, MeshRenderer[] all, List<InteriorWindowOpening> result, string label)
        {
            for (int index = 0; index < list.Count; index++) list[index].Group = index;
            var joinedByRow = JoinNamedPieces(list);
            var sources = new HashSet<Renderer>();
            for (int index = 0; index < list.Count; index++) if (list[index].Source != null) sources.Add(list[index].Source);

            JoinNeighbouringPanes(list, joinStacked);

            JoinWindowsWithinRowDistance(list);

            ReadBackdropCorners(all, sources, out List<Renderer> backdrops, out List<Vector3[]> backdropCorners);

            int added = 0, notWindows = 0;
            Vector3 roomMiddle = Vector3.zero; int roomMiddleRead = 0;
            var withoutBackdrop = new List<PendingWindow>();
            var done = new HashSet<int>();
            for (int leadIndex = 0; leadIndex < list.Count; leadIndex++)
            {
                if (!done.Add(list[leadIndex].Group)) continue;
                GlassPiece lead = list[leadIndex];
                MeasurePaneGroup(list, lead, out float lowerBound, out float upperBound, out float bottom, out float top, out float depth);
                if (upperBound - lowerBound < 0.05f || top - bottom < 0.05f) continue;

                Renderer backdrop = FindBackdropBehind(lead, lowerBound, upperBound, bottom, top, depth, backdrops, backdropCorners, out float side);
                if (joinedByRow.Contains(lead.Group))
                {
                    withoutBackdrop.Add(new PendingWindow { Lead = lead, Lower = lowerBound, Upper = upperBound, Bottom = bottom, Top = top, Depth = depth });
                    continue;
                }
                if (backdrop == null || Mathf.Abs(side) < 0.005f)
                {
                    // Named by the building's row: a window all the same, built after the others.
                    if (GroupNamedWithoutBackdrop(list, lead.Group)) { withoutBackdrop.Add(new PendingWindow { Lead = lead, Lower = lowerBound, Upper = upperBound, Bottom = bottom, Top = top, Depth = depth }); continue; }
                    notWindows++;
                    NoteGlassWithoutBackdrop(list, lead.Group);
                    continue;
                }

                Vector3 outwardSide = ChoosePaneOutward(list, all, lead, lowerBound, upperBound, depth, side, backdrop, ref roomMiddle, ref roomMiddleRead);
                AddGlassPieceOpening(list, lead, lowerBound, upperBound, bottom, top, depth, outwardSide, backdrop, result);
                added++;
            }

            added += AddWindowsWithoutBackdrop(list, withoutBackdrop, result);

            if (ModLogger.IsVerbose)
                ModLogger.Info(joinStacked
                                    ? $"[WINDOW] {label}: {list.Count} separate panes of glass under one parent, measured as {added} windows ({notWindows} more with no painted outside behind them were left alone as not windows)."
                                    : $"[WINDOW] {label}: one glass object holding {list.Count} pieces of glass, measured as {added} windows ({notWindows} more with no painted outside behind them were left alone as not windows).");
            return added;
        }

        // Joins pieces side by side (and stacked, when asked) on one plane until nothing more joins.
        private static void JoinNeighbouringPanes(List<GlassPiece> list, bool joinStacked)
        {
            // Joined until nothing more joins, each pair compared in the first one's own frame.
            bool joined = true;
            while (joined)
            {
                joined = false;
                for (int pieceIndex = 0; pieceIndex < list.Count; pieceIndex++)
                    for (int otherPieceIndex = pieceIndex + 1; otherPieceIndex < list.Count; otherPieceIndex++)
                    {
                        GlassPiece glassPiece = list[pieceIndex], otherGlassPiece = list[otherPieceIndex];
                        if (glassPiece.Group == otherGlassPiece.Group) continue;
                        if (Vector3.Dot(glassPiece.Normal, otherGlassPiece.Normal) < BENT_GLASS_SAME_FACING_COSINE) continue;
                        float firstLower, firstUpper, firstDepth, secondLower, secondUpper, secondDepth;
                        glassPiece.MeasureIn(glassPiece, out firstLower, out firstUpper, out firstDepth); otherGlassPiece.MeasureIn(glassPiece, out secondLower, out secondUpper, out secondDepth);
                        if (Mathf.Abs(firstDepth - secondDepth) > MANY_PANE_SAME_DEPTH) continue;
                        bool sideBySide = Mathf.Abs(glassPiece.Bottom - otherGlassPiece.Bottom) <= MANY_PANE_SAME_EDGE && Mathf.Abs(glassPiece.Top - otherGlassPiece.Top) <= MANY_PANE_SAME_EDGE
                                       && Mathf.Max(firstLower, secondLower) - Mathf.Min(firstUpper, secondUpper) <= MANY_PANE_WIDEST_BAR;
                        // One standing on the other: a bar's height apart, and over each other for at
                        // least half of the narrower one's width.
                        bool stacked = false;
                        if (joinStacked && !sideBySide)
                        {
                            float between = Mathf.Max(glassPiece.Bottom, otherGlassPiece.Bottom) - Mathf.Min(glassPiece.Top, otherGlassPiece.Top);
                            float shared = Mathf.Min(firstUpper, secondUpper) - Mathf.Max(firstLower, secondLower);
                            stacked = between <= MANY_PANE_STACKED_GAP && between > -MANY_PANE_SAME_EDGE
                                   && shared >= 0.5f * Mathf.Min(firstUpper - firstLower, secondUpper - secondLower);
                        }
                        if (!sideBySide && !stacked) continue;
                        int from = otherGlassPiece.Group, into = glassPiece.Group;
                        for (int memberIndex = 0; memberIndex < list.Count; memberIndex++) if (list[memberIndex].Group == from) list[memberIndex].Group = into;
                        joined = true;
                    }
            }
        }

        // Applies the building row's wider joining to whole windows side by side on one wall.
        private static void JoinWindowsWithinRowDistance(List<GlassPiece> list)
        {
            bool joined;
            // The row's wider joining (RoomManyPaneJoinWithinCm) on whole windows side by side on one wall, keeping the lower index.
            if (s_ScanManyPaneJoinWithin >= 0f)
            {
                joined = true;
                while (joined)
                {
                    joined = false;
                    for (int pieceIndex = 0; pieceIndex < list.Count && !joined; pieceIndex++)
                        for (int otherPieceIndex = 0; otherPieceIndex < list.Count && !joined; otherPieceIndex++)
                        {
                            GlassPiece glassPiece = list[pieceIndex], otherGlassPiece = list[otherPieceIndex];
                            if (glassPiece.Group == otherGlassPiece.Group || glassPiece.Group > otherGlassPiece.Group) continue;
                            if (Vector3.Dot(glassPiece.Normal, otherGlassPiece.Normal) < BENT_GLASS_SAME_FACING_COSINE) continue;
                            float firstLower = float.MaxValue, firstUpper = float.MinValue, firstBottom = float.MaxValue, firstTop = float.MinValue, firstDepth = 0f;
                            float secondLower = float.MaxValue, secondUpper = float.MinValue, secondBottom = float.MaxValue, secondTop = float.MinValue, secondDepth = 0f;
                            for (int memberIndex = 0; memberIndex < list.Count; memberIndex++)
                            {
                                if (list[memberIndex].Group != glassPiece.Group && list[memberIndex].Group != otherGlassPiece.Group) continue;
                                float lowerBound, upperBound, depth;
                                list[memberIndex].MeasureIn(glassPiece, out lowerBound, out upperBound, out depth);
                                if (list[memberIndex].Group == glassPiece.Group) { firstLower = Mathf.Min(firstLower, lowerBound); firstUpper = Mathf.Max(firstUpper, upperBound); firstBottom = Mathf.Min(firstBottom, list[memberIndex].Bottom); firstTop = Mathf.Max(firstTop, list[memberIndex].Top); firstDepth = depth; }
                                else { secondLower = Mathf.Min(secondLower, lowerBound); secondUpper = Mathf.Max(secondUpper, upperBound); secondBottom = Mathf.Min(secondBottom, list[memberIndex].Bottom); secondTop = Mathf.Max(secondTop, list[memberIndex].Top); secondDepth = depth; }
                            }
                            if (Mathf.Abs(firstDepth - secondDepth) > MANY_PANE_SAME_DEPTH) continue;
                            float gap = Mathf.Max(firstLower, secondLower) - Mathf.Min(firstUpper, secondUpper);
                            float sharedHeight = Mathf.Min(firstTop, secondTop) - Mathf.Max(firstBottom, secondBottom);
                            if (gap > s_ScanManyPaneJoinWithin || sharedHeight < 0.5f * Mathf.Min(firstTop - firstBottom, secondTop - secondBottom)) continue;
                            int from = otherGlassPiece.Group, into = glassPiece.Group;
                            for (int memberIndex = 0; memberIndex < list.Count; memberIndex++) if (list[memberIndex].Group == from) list[memberIndex].Group = into;
                            joined = true;
                        }
                }
            }
        }

        // Reads every backdrop's corners in world space, once.
        private static void ReadBackdropCorners(MeshRenderer[] all, HashSet<Renderer> sources, out List<Renderer> backdrops, out List<Vector3[]> backdropCorners)
        {
            // Every backdrop's corners, once.
            backdrops = new List<Renderer>();
            backdropCorners = new List<Vector3[]>();
            for (int index = 0; index < all.Length; index++)
            {
                var meshRenderer = all[index];
                if (meshRenderer == null || sources.Contains(meshRenderer)) continue;
                string materialName = meshRenderer.sharedMaterial != null ? meshRenderer.sharedMaterial.name : string.Empty;
                if (!WindowOpenings.MatchesWindowRole(3, meshRenderer.gameObject.name, materialName)) continue;
                var meshFilter = meshRenderer.GetComponent<MeshFilter>();
                if (meshFilter == null || meshFilter.sharedMesh == null) continue;
                // The backdrop must be read the same way as the glass (GPU readback when unreadable), or every pane in front of it is discarded.
                Vector3[] local;
                int[] unusedTriangles;
                if (!ModServices.MeshReadback.TryReadMesh(meshFilter.sharedMesh, out local, out unusedTriangles)) continue;
                var corners = new Vector3[local.Length];
                for (int cornerIndex = 0; cornerIndex < local.Length; cornerIndex++) corners[cornerIndex] = meshRenderer.transform.TransformPoint(local[cornerIndex]);
                backdrops.Add(meshRenderer); backdropCorners.Add(corners);
            }
        }

        // The extents and mean depth of a group of panes, measured in its first pane's frame.
        private static void MeasurePaneGroup(List<GlassPiece> list, GlassPiece lead, out float lowerBound, out float upperBound, out float bottom, out float top, out float depth)
        {
            lowerBound = float.MaxValue; upperBound = float.MinValue; bottom = float.MaxValue; top = float.MinValue; depth = 0f;
            int members = 0;
            for (int memberIndex = 0; memberIndex < list.Count; memberIndex++)
            {
                if (list[memberIndex].Group != lead.Group) continue;
                float keptLower, keptUpper, keptDepth;
                list[memberIndex].MeasureIn(lead, out keptLower, out keptUpper, out keptDepth);
                lowerBound = Mathf.Min(lowerBound, keptLower); upperBound = Mathf.Max(upperBound, keptUpper);
                bottom = Mathf.Min(bottom, list[memberIndex].Bottom); top = Mathf.Max(top, list[memberIndex].Top);
                depth += keptDepth; members++;
            }
            depth /= members;
        }

        // The backdrop with the most corners by this window, and which side of the glass it stands on.
        private static Renderer FindBackdropBehind(GlassPiece lead, float lowerBound, float upperBound, float bottom, float top, float depth, List<Renderer> backdrops, List<Vector3[]> backdropCorners, out float side)
        {
            // The backdrop's corners that stand by this window, and which side of the glass they are on.
            Renderer backdrop = null; side = 0f; int near = 0;
            for (int backdropIndex = 0; backdropIndex < backdrops.Count; backdropIndex++)
            {
                float total = 0f; int count = 0;
                Vector3[] corners = backdropCorners[backdropIndex];
                for (int cornerIndex = 0; cornerIndex < corners.Length; cornerIndex++)
                {
                    Vector3 fromLead = corners[cornerIndex] - lead.Corners[0];
                    float alongCoordinate = Vector3.Dot(fromLead, lead.Along), depthOffset = Vector3.Dot(fromLead, lead.Normal) - depth;
                    if (alongCoordinate < lowerBound - MANY_PANE_BACKDROP_MARGIN || alongCoordinate > upperBound + MANY_PANE_BACKDROP_MARGIN) continue;
                    if (corners[cornerIndex].y < bottom - MANY_PANE_BACKDROP_MARGIN || corners[cornerIndex].y > top + MANY_PANE_BACKDROP_MARGIN) continue;
                    if (Mathf.Abs(depthOffset) > MANY_PANE_BACKDROP_REACH) continue;
                    total += depthOffset; count++;
                }
                if (count > near) { near = count; side = total / count; backdrop = backdrops[backdropIndex]; }
            }
            return backdrop;
        }

        // Outward is the backdrop's side, turned round when that points into the middle of the room.
        private static Vector3 ChoosePaneOutward(List<GlassPiece> list, MeshRenderer[] all, GlassPiece lead, float lowerBound, float upperBound, float depth, float side, Renderer backdrop, ref Vector3 roomMiddle, ref int roomMiddleRead)
        {
            Vector3 outwardSide = side > 0f ? lead.Normal : -lead.Normal;
            Vector3 sheetMiddle = Vector3.zero;
            for (int memberIndex = 0; memberIndex < list.Count; memberIndex++) sheetMiddle += list[memberIndex].Corners[0];
            sheetMiddle /= Mathf.Max(1, list.Count);
            Vector3 paneMiddle = lead.Corners[0] + lead.Along * ((lowerBound + upperBound) * 0.5f) + lead.Normal * depth;
            if (Vector3.Dot(paneMiddle - sheetMiddle, outwardSide) < -0.5f
                && !TurningFacesTheRoomMiddle(all, paneMiddle, outwardSide, ref roomMiddle, ref roomMiddleRead))
            {
                outwardSide = -outwardSide;
                ModLogger.Info($"[WINDOW] {s_ScanBuildingId}: a pane of '{(lead.Source != null ? lead.Source.gameObject.name : "?")}' had its outside toward the middle of the room, because '{backdrop.gameObject.name}' stands on the room side of the glass; turned to face out.");
            }
            return outwardSide;
        }

        // Adds the row's windows with no backdrop last, facing like the nearest window of their wall.
        private static int AddWindowsWithoutBackdrop(List<GlassPiece> list, List<PendingWindow> withoutBackdrop, List<InteriorWindowOpening> result)
        {
            int added = 0;
            // The row's windows with no backdrop come last so earlier numbers are unchanged; their side comes from the nearest window already found on the same wall.
            int beforeNamed = result.Count;
            Vector3 glassMiddle = Vector3.zero; int glassCount = 0;
            for (int memberIndex = 0; memberIndex < list.Count; memberIndex++) { glassMiddle += list[memberIndex].Corners[0]; glassCount++; }
            if (glassCount > 0) glassMiddle /= glassCount;
            for (int pendingIndex = 0; pendingIndex < withoutBackdrop.Count; pendingIndex++)
            {
                var pendingWindow = withoutBackdrop[pendingIndex];
                Vector3 center = pendingWindow.Lead.Corners[0] + pendingWindow.Lead.Along * ((pendingWindow.Lower + pendingWindow.Upper) * 0.5f) + pendingWindow.Lead.Normal * pendingWindow.Depth;
                center.y = (pendingWindow.Bottom + pendingWindow.Top) * 0.5f;
                int nearest = -1; float nearestPlane = 1f;
                for (int namedIndex = 0; namedIndex < beforeNamed; namedIndex++)
                {
                    if (Mathf.Abs(Vector3.Dot(result[namedIndex].Outward, pendingWindow.Lead.Normal)) < 0.95f) continue;
                    float plane = Mathf.Abs(Vector3.Dot(center - result[namedIndex].GlassCenter, pendingWindow.Lead.Normal));
                    if (plane <= nearestPlane) { nearestPlane = plane; nearest = namedIndex; }
                }
                string name = pendingWindow.Lead.Source != null ? pendingWindow.Lead.Source.gameObject.name : "?";
                float fromMiddle = glassCount > 0 ? Vector3.Dot(center - glassMiddle, pendingWindow.Lead.Normal) : 0f;
                if (nearest < 0 && Mathf.Abs(fromMiddle) >= 0.5f)
                {
                    Vector3 away = fromMiddle > 0f ? pendingWindow.Lead.Normal : -pendingWindow.Lead.Normal;
                    AddGlassPieceOpening(list, pendingWindow.Lead, pendingWindow.Lower, pendingWindow.Upper, pendingWindow.Bottom, pendingWindow.Top, pendingWindow.Depth, away, null, result);
                    added++;
                    ModLogger.Info($"[WINDOW] {s_ScanBuildingId}: '{name}' taken as a window with no backdrop, by the building's row (room window {result.Count - 1}); its outside is the side facing away from the middle of the room's glass ({fromMiddle:F1} m).");
                    continue;
                }
                if (nearest < 0)
                {
                    ModLogger.Warning($"[WINDOW] {s_ScanBuildingId}: '{name}' is named as a window with no backdrop, but no window in the same wall says which side is outside; left out.");
                    continue;
                }
                Vector3 outward = Vector3.Dot(result[nearest].Outward, pendingWindow.Lead.Normal) > 0f ? pendingWindow.Lead.Normal : -pendingWindow.Lead.Normal;
                AddGlassPieceOpening(list, pendingWindow.Lead, pendingWindow.Lower, pendingWindow.Upper, pendingWindow.Bottom, pendingWindow.Top, pendingWindow.Depth, outward, null, result);
                added++;
                ModLogger.Info($"[WINDOW] {s_ScanBuildingId}: '{name}' taken as a window with no backdrop, by the building's row (room window {result.Count - 1}); its outside is the side room window {nearest}'s faces.");
            }
            return added;
        }

        private static void AddGlassPieceOpening(List<GlassPiece> list, GlassPiece lead, float lowerBound, float upperBound, float bottom, float top, float depth, Vector3 outward, Renderer backdrop, List<InteriorWindowOpening> result)
        {
            {
                Vector3 up = Vector3.up;
                Vector3 right = Vector3.Cross(up, outward).normalized;
                Vector3 glassCenter = lead.Corners[0] + lead.Along * ((lowerBound + upperBound) * 0.5f) + lead.Normal * depth;
                glassCenter.y = (bottom + top) * 0.5f;

                var opening = new InteriorWindowOpening();
                opening.PaneRoot = lead.Source != null ? lead.Source.transform : null;
                opening.Backdrop = backdrop;
                opening.Glass = new List<Renderer>();
                for (int deepIndex = 0; deepIndex < list.Count; deepIndex++)
                    if (list[deepIndex].Group == lead.Group && list[deepIndex].Source != null && !opening.Glass.Contains(list[deepIndex].Source)) opening.Glass.Add(list[deepIndex].Source);
                opening.Frost = new List<Renderer>();
                opening.Companions = new List<Renderer>();
                opening.PortalOffsetLocal = MANY_PANE_VIEW_OUTSIDE_GLASS;
                opening.HadFrame = false;
                opening.HadSnow = false;
                opening.Outward = outward;
                opening.Up = up;
                opening.Right = right;
                opening.GlassCenter = glassCenter;
                opening.PortalCenter = glassCenter + outward * MANY_PANE_VIEW_OUTSIDE_GLASS;
                opening.Width = (upperBound - lowerBound) + 2f * BENT_GLASS_VIEW_PAST_EDGE;
                opening.Height = (top - bottom) + 2f * BENT_GLASS_VIEW_PAST_EDGE;
                opening.GlassWidth = upperBound - lowerBound; opening.GlassHeight = top - bottom;
                result.Add(opening);
            }
        }

        // Window glass with no backdrop: a row can name such panes, each building logs the glass it left out, and RoomViewOutsideGlassCm moves each view out and grows it.
        internal static void PushRoomViewsOut(List<InteriorWindowOpening> openings, SeamlessInteriorInstance instance)
        {
            BuildingWindowOverride row;
            if (instance == null || instance.Config == null || !BuildingWindowOverrides.TryGetBuildingWindowOverride(instance.Config.ExteriorShellPrefabName, out row)
                || float.IsNaN(row.RoomViewOutsideGlassCentimeters)) return;
            float outside = row.RoomViewOutsideGlassCentimeters * 0.01f;
            for (int index = 0; index < openings.Count; index++)
            {
                var interiorWindowOpening = openings[index];
                float grow = Mathf.Max(0f, outside - interiorWindowOpening.PortalOffsetLocal) * 2f;
                Vector3 moved = interiorWindowOpening.GlassCenter + interiorWindowOpening.Outward * outside;
                interiorWindowOpening.ViewPushedOut += Vector3.Dot(moved - interiorWindowOpening.PortalCenter, interiorWindowOpening.Outward);
                interiorWindowOpening.PortalOffsetLocal = outside;
                interiorWindowOpening.PortalCenter = moved;
                interiorWindowOpening.Width += grow; interiorWindowOpening.Height += grow;
                openings[index] = interiorWindowOpening;
            }
        }

        internal static string[] s_ScanWindowsWithoutBackdrop;

        internal static string[][] s_ScanWindowJoins;

        internal static float s_ScanManyPaneJoinWithin = -1f;   // meters; < 0 = the ordinary joining only (BuildingWindowOverride.RoomManyPaneJoinWithinCm)

        // Every piece named in one of the row's sets goes into one group before the joining starts, so
        // the set is one window however far apart its pieces stand. Returns the groups so made.
        private static HashSet<int> JoinNamedPieces(List<GlassPiece> list)
        {
            var made = new HashSet<int>();
            if (s_ScanWindowJoins == null) return made;
            foreach (var set in s_ScanWindowJoins)
            {
                if (set == null) continue;
                int group = -1;
                for (int deepIndex = 0; deepIndex < list.Count; deepIndex++)
                {
                    if (list[deepIndex].Source == null || System.Array.IndexOf(set, list[deepIndex].Source.gameObject.name) < 0) continue;
                    if (group < 0) group = list[deepIndex].Group;
                    else { int from = list[deepIndex].Group; for (int innerIndex = 0; innerIndex < list.Count; innerIndex++) if (list[innerIndex].Group == from) list[innerIndex].Group = group; }
                }
                if (group >= 0) made.Add(group);
            }
            return made;
        }

        internal static string s_ScanBuildingId;

        private static readonly HashSet<string> s_NotedGlassWithoutBackdrop = new HashSet<string>();

        private static bool GroupNamedWithoutBackdrop(List<GlassPiece> list, int group)
        {
            if (s_ScanWindowsWithoutBackdrop == null) return false;
            for (int deepIndex = 0; deepIndex < list.Count; deepIndex++)
            {
                if (list[deepIndex].Group != group || list[deepIndex].Source == null) continue;
                string name = list[deepIndex].Source.gameObject.name;
                for (int nameIndex = 0; nameIndex < s_ScanWindowsWithoutBackdrop.Length; nameIndex++)
                    if (name == s_ScanWindowsWithoutBackdrop[nameIndex]) return true;
            }
            return false;
        }

        private static void NoteGlassWithoutBackdrop(List<GlassPiece> list, int group)
        {
            var names = new List<string>();
            for (int deepIndex = 0; deepIndex < list.Count; deepIndex++)
                if (list[deepIndex].Group == group && list[deepIndex].Source != null && !names.Contains(list[deepIndex].Source.gameObject.name)) names.Add(list[deepIndex].Source.gameObject.name);
            string joined = string.Join(" + ", names);
            if (!s_NotedGlassWithoutBackdrop.Add((s_ScanBuildingId ?? "?") + "|" + joined)) return;
            ModLogger.Info($"[WINDOW-NO-BACKDROP] {s_ScanBuildingId}: window glass '{joined}' has no painted outside behind it, so it is not taken as a window. A building row can name it (RoomWindowsWithoutBackdrop).");
        }

        internal static int RootOf(int[] parent, int index)
        {
            while (parent[index] != index) { parent[index] = parent[parent[index]]; index = parent[index]; }
            return index;
        }

        internal static readonly Dictionary<int, WindowOpeningsFound> s_WindowOpeningsFound = new Dictionary<int, WindowOpeningsFound>();

        // A room window whose glass is not a rectangle gets its outline, so its view is cut to the glass (ShapedViews.cs).
        internal static void MeasureRoomWindowOutlines(List<InteriorWindowOpening> openings, string instanceId)
        {
            string odd = "";
            for (int index = 0; index < openings.Count; index++)
            {
                var interiorWindowOpening = openings[index];
                if (interiorWindowOpening.Glass == null || interiorWindowOpening.Glass.Count == 0) continue;
                float boxWidth = interiorWindowOpening.GlassWidth > 0.01f ? interiorWindowOpening.GlassWidth : interiorWindowOpening.Width, boxHeight = interiorWindowOpening.GlassHeight > 0.01f ? interiorWindowOpening.GlassHeight : interiorWindowOpening.Height;
                if (boxWidth < 0.01f || boxHeight < 0.01f) continue;
                var corners = new List<Vector2>();
                foreach (var renderer in interiorWindowOpening.Glass)
                {
                    var filter = renderer != null ? renderer.GetComponent<MeshFilter>() : null;
                    Vector3[] vertices; int[] triangles;
                    if (filter == null || !ModServices.MeshReadback.TryReadMesh(filter.sharedMesh, out vertices, out triangles)) continue;
                    for (int vertexIndex = 0; vertexIndex < vertices.Length; vertexIndex++)
                    {
                        Vector3 glassOffset = renderer.transform.TransformPoint(vertices[vertexIndex]) - interiorWindowOpening.GlassCenter;
                        corners.Add(new Vector2(Vector3.Dot(glassOffset, interiorWindowOpening.Right), Vector3.Dot(glassOffset, interiorWindowOpening.Up)));
                    }
                }
                var hull = ShellWindows.OutlineOf(corners);
                if (hull.Count < 3 || ShellWindows.AreaOf(hull) / (boxWidth * boxHeight) >= ShellWindows.SHELL_WINDOW_RECTANGLE_SHARE) continue;
                interiorWindowOpening.Outline = new Vector3[hull.Count];
                for (int hullIndex = 0; hullIndex < hull.Count; hullIndex++) interiorWindowOpening.Outline[hullIndex] = interiorWindowOpening.GlassCenter + interiorWindowOpening.Right * hull[hullIndex].x + interiorWindowOpening.Up * hull[hullIndex].y;
                openings[index] = interiorWindowOpening;
                odd += (odd.Length > 0 ? ", " : "") + index + " (" + (ShellWindows.AreaOf(hull) / (boxWidth * boxHeight) * 100f).ToString("F0") + "%)";
            }
            if (odd.Length > 0)
                ModLogger.Info($"[WINDOW] {instanceId}: room windows that are not rectangles, their views cut to the glass's own outline (share of their rectangle): {odd}.");
        }

        // The room windows a row names as views out only (BuildingWindowOverride.RoomGlassViewOutOnly), marked
        // once when the room is read.
        internal static void MarkViewOutOnly(List<InteriorWindowOpening> openings, SeamlessInteriorInstance instance)
        {
            BuildingWindowOverride byHand;
            if (openings == null || instance == null || instance.Config == null) return;
            if (!BuildingWindowOverrides.TryGetBuildingWindowOverride(instance.Config.ExteriorShellPrefabName, out byHand) || byHand.RoomGlassViewOutOnly == null) return;
            // Strips are not windows: glass narrower than this is dropped, and comes after the real windows so no judged number moves.
            const float VIEW_OUT_ONLY_NARROWEST = 0.30f;
            int marked = 0, strips = 0;
            for (int index = openings.Count - 1; index >= 0; index--)
            {
                var interiorWindowOpening = openings[index];
                if (interiorWindowOpening.PaneRoot == null || System.Array.IndexOf(byHand.RoomGlassViewOutOnly, interiorWindowOpening.PaneRoot.name) < 0) continue;
                float wide = interiorWindowOpening.GlassWidth > 0.01f ? interiorWindowOpening.GlassWidth : interiorWindowOpening.Width;
                if (wide < VIEW_OUT_ONLY_NARROWEST) { openings.RemoveAt(index); strips++; continue; }
                interiorWindowOpening.ViewOutOnly = true; openings[index] = interiorWindowOpening; marked++;
            }
            if (strips > 0)
                ModLogger.Info($"[WINDOW] {instance.Config.InstanceId}: {strips} narrow strips of the views-out-only glass were left out; they are not windows.");
            if (marked > 0)
                ModLogger.Info($"[WINDOW] {instance.Config.InstanceId}: {marked} room windows are views out only, by the building's row; they are never paired with a building window.");
        }
    }
}
