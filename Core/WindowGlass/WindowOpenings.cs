using MelonLoader;
using Il2CppInterop.Runtime.InteropTypes.Arrays;
using System.Collections.Generic;
using UnityEngine;

namespace SeamlessInteriors
{
    internal static class WindowOpenings
    {
        // A window is a four-layer stack (frame, glass, snow, painted backdrop); the portal quad sits between the snow and the frame's outer face so opaque snow occludes the view where it has geometry.

        // Default distance out from the glass, in clone-local units. 87mm to clear the snow plus
        // 6mm, which lands inside every matched Camp Office pane's 13.7mm slot.
        private const float PORTAL_DEFAULT_OFFSET_FROM_GLASS = 0.093f;

        // Kept between the quad and whatever bounds it, so neither z-fights.
        private const float PORTAL_PLANE_CLEARANCE = 0.002f;

        internal const string GLASS_MATERIAL_PREFIX = "STR_WindowGlassMix";

        // A bent glass (one object, several panes facing different ways) is split into one window per facing, with the outward side taken from the bend.
        private const float BENT_GLASS_SAME_FACING_COSINE = 0.985f;   // 10 degrees

        // Where a bent glass's views stand and how large they are: each view is widened toward its neighbour at the bends, with a small overlap past the glass edge.
        private const float BENT_GLASS_VIEW_OUTSIDE_GLASS = 0.05f;
        private const float BENT_GLASS_VIEW_PAST_EDGE = 0.005f;
        private const float BENT_GLASS_BEND_OVERLAP = 0.002f;
        // A facing with less of the glass than this is an edge or a sliver, not a pane. The farmhouse's
        // bay is three facings of 33% each; of that room's other 17 glass pieces none has a second.
        private const float BENT_GLASS_SMALLEST_SHARE = 0.15f;

        private static bool TryAddBentGlassOpenings(MeshRenderer glassRenderer, MeshRenderer[] all, List<InteriorWindowOpening> result)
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
                if (!MatchesWindowRole(3, meshRenderer.gameObject.name, materialName)) continue;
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
                if (materialName.StartsWith(GLASS_MATERIAL_PREFIX) || MatchesWindowRole(3, meshRenderer.gameObject.name, materialName)) continue;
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
        private const float WINDOW_LARGEST = 6f;
        internal const string MANY_PANE_GLASS_MATERIAL_PREFIX = "GLB_GlassWindow";
        // Where the picture of the outdoors stands outside the room's glass for these windows; the view's start does not move with it.
        private const float MANY_PANE_VIEW_OUTSIDE_GLASS = 0.0025f;
        private const float MANY_PANE_SAME_DEPTH = 0.05f;
        private const float MANY_PANE_SAME_EDGE = 0.03f;
        private const float MANY_PANE_WIDEST_BAR = 0.15f;
        private const float MANY_PANE_BACKDROP_REACH = 1.5f;
        private const float MANY_PANE_BACKDROP_MARGIN = 0.3f;

        // joinStacked: a window here is two panes high as well as wide; off for the gas station glass, on for sheets named by RoomManyPaneObjects.
        private static int TryAddManyPaneGlassOpenings(MeshRenderer glassRenderer, MeshRenderer[] all, List<InteriorWindowOpening> result, bool joinStacked = false)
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
        private static bool IsRoomManyPaneObject(SeamlessInteriorInstance instance, string objectName)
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
        private static void GroupOpeningsByTier(List<InteriorWindowOpening> openings, int from, ref int wallGroups, string label)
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
        private const int LOOSE_PANES_AT_LEAST = 3;
        private const float LOOSE_PANES_DIFFERENT_WALL_COSINE = 0.5f;
        private const float MANY_PANE_STACKED_GAP = 0.15f;

        private static int TryAddLoosePaneOpenings(List<MeshRenderer> panes, MeshRenderer[] all, List<InteriorWindowOpening> result, string label)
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
        private static GlassPiece GlassPieceOf(MeshRenderer pane)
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
        private static bool TryGetRoomMiddle(MeshRenderer[] all, out Vector3 middle)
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
                if (!MatchesWindowRole(3, meshRenderer.gameObject.name, materialName)) continue;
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
        private static void PushRoomViewsOut(List<InteriorWindowOpening> openings, SeamlessInteriorInstance instance)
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

        private static string[] s_ScanWindowsWithoutBackdrop;
        private static string[][] s_ScanWindowJoins;
        private static float s_ScanManyPaneJoinWithin = -1f;   // meters; < 0 = the ordinary joining only (BuildingWindowOverride.RoomManyPaneJoinWithinCm)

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
        private static string s_ScanBuildingId;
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

        private static int RootOf(int[] parent, int index)
        {
            while (parent[index] != index) { parent[index] = parent[parent[index]]; index = parent[index]; }
            return index;
        }

        internal static readonly Dictionary<int, WindowOpeningsFound> s_WindowOpeningsFound = new Dictionary<int, WindowOpeningsFound>();

        // A room window whose glass is not a rectangle gets its outline, so its view is cut to the glass (ShapedViews.cs).
        private static void MeasureRoomWindowOutlines(List<InteriorWindowOpening> openings, string instanceId)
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
        private static void MarkViewOutOnly(List<InteriorWindowOpening> openings, SeamlessInteriorInstance instance)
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
            if (!s_WindowOpeningsFound.TryGetValue(key, out found) || found.Room != room || found.Placed != placed)
            {
                // Room panes the building's row accepts with no backdrop behind them (see
                // BuildingWindowOverride.RoomWindowsWithoutBackdrop), held for this one scan.
                BuildingWindowOverride byHand;
                s_ScanWindowsWithoutBackdrop = instance.Config != null && BuildingWindowOverrides.TryGetBuildingWindowOverride(instance.Config.ExteriorShellPrefabName, out byHand)
                    ? byHand.RoomWindowsWithoutBackdrop : null;
                s_ScanWindowJoins = instance.Config != null && BuildingWindowOverrides.TryGetBuildingWindowOverride(instance.Config.ExteriorShellPrefabName, out byHand)
                    ? byHand.RoomWindowJoins : null;
                s_ScanManyPaneJoinWithin = instance.Config != null && BuildingWindowOverrides.TryGetBuildingWindowOverride(instance.Config.ExteriorShellPrefabName, out byHand)
                    && !float.IsNaN(byHand.RoomManyPaneJoinWithinCentimeters) ? byHand.RoomManyPaneJoinWithinCentimeters / 100f : -1f;
                s_ScanBuildingId = instance.Config != null ? instance.Config.InstanceId : null;
                long stepStart = PerfProbe.Begin();
                try { found = new WindowOpeningsFound { Room = room, Placed = placed, Openings = ScanInteriorWindowOpenings(instance) }; }
                finally { s_ScanWindowsWithoutBackdrop = null; s_ScanWindowJoins = null; s_ScanManyPaneJoinWithin = -1f; s_ScanBuildingId = null; }
                stepStart = PerfProbe.Step("openings-scan", stepStart);
                MarkViewOutOnly(found.Openings, instance);
                stepStart = PerfProbe.Step("openings-view-only", stepStart);
                MeasureRoomWindowOutlines(found.Openings, instance.Config != null ? instance.Config.InstanceId : "?");
                stepStart = PerfProbe.Step("openings-outlines", stepStart);
                PushRoomViewsOut(found.Openings, instance);
                PerfProbe.Step("openings-push-out", stepStart);
                s_WindowOpeningsFound[key] = found;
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
                if (IsRoomManyPaneObject(instance, glassRenderer.gameObject.name))
                {
                    int before = result.Count;
                    if (TryAddManyPaneGlassOpenings(glassRenderer, renderers, result, true) > 0)
                        GroupOpeningsByTier(result, before, ref wallGroups, glassRenderer.gameObject.name);
                    continue;
                }

                var material = glassRenderer.sharedMaterial;
                if (material == null) continue;
                // The second kind of room glass: one object for every window. See TryAddManyPaneGlassOpenings.
                if (material.name.StartsWith(MANY_PANE_GLASS_MATERIAL_PREFIX)) { TryAddManyPaneGlassOpenings(glassRenderer, renderers, result); continue; }
                if (!material.name.StartsWith(GLASS_MATERIAL_PREFIX)) continue;

                // The window's root is the nearest ancestor that owns a backdrop, not always the glass's parent; a bent glass is several windows.
                if (TryAddBentGlassOpenings(glassRenderer, renderers, result)) continue;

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
                if (TryAddBandOfWindows(instance, opening, result, ref wallGroups)) continue;
                if (TryAddWindowsCarriedFromBuilding(instance, opening, result)) continue;

                if (Mathf.Abs(opening.Outward.y) > 0.3f || opening.Width > WINDOW_LARGEST || opening.Height > WINDOW_LARGEST)
                {
                    ModLogger.Warning($"[WINDOW] {paneRoot.name}: not a window, skipped ({opening.Width:F1} x {opening.Height:F1} m, its outward pointing {opening.Outward.y:F2} up or down).");
                    continue;
                }

                result.Add(opening);
            }

            AddHandSetOpenings(instance, rootTransform, renderers, result);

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
                if (!candidate.sharedMaterial.name.StartsWith(GLASS_MATERIAL_PREFIX)) continue;
                if (!candidate.gameObject.activeSelf) continue;   // switched off by the game; see the loop below
                // A row's many-pane sheet is cut by its own geometry below, not read as one piece.
                if (IsRoomManyPaneObject(instance, candidate.gameObject.name)) continue;
                Transform root = FindWindowRoot(candidate.transform, rootTransform, backdropBelowByObject);
                if (root == null) continue;
                List<MeshRenderer> under;
                if (!byRoot.TryGetValue(root.GetInstanceID(), out under)) { under = new List<MeshRenderer>(); byRoot[root.GetInstanceID()] = under; rootNames[root.GetInstanceID()] = root.name; }
                under.Add(candidate);
            }
            foreach (var pair in byRoot)
            {
                List<MeshRenderer> under = pair.Value;
                if (under.Count < LOOSE_PANES_AT_LEAST) continue;
                GlassPiece first = null; bool otherWall = false;
                for (int innerIndex = 0; innerIndex < under.Count && !otherWall; innerIndex++)
                {
                    GlassPiece piece = GlassPieceOf(under[innerIndex]);
                    if (piece == null) continue;
                    if (first == null) first = piece;
                    else if (Vector3.Dot(first.Normal, piece.Normal) < LOOSE_PANES_DIFFERENT_WALL_COSINE) otherWall = true;
                }
                if (!otherWall) continue;
                for (int innerIndex = 0; innerIndex < under.Count; innerIndex++) loosePanes.Add(under[innerIndex].GetInstanceID());
                TryAddLoosePaneOpenings(under, renderers, result, rootNames[pair.Key]);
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
            float target = glassPlane + sign * PORTAL_DEFAULT_OFFSET_FROM_GLASS;

            // Clamp into what this pane has: erring inwards only loses snow, erring outwards slices through a drift or pushes the quad past the wall.
            float inner = glassPlane + sign * PORTAL_PLANE_CLEARANCE;
            if (hasSnow)
            {
                float snowOuter = sign > 0f ? snow.max[axis] : snow.min[axis];
                inner = snowOuter + sign * PORTAL_PLANE_CLEARANCE;
            }

            bool hasOuterLimit = false;
            float outer = 0f;
            if (hasFrame)
            {
                float frameOuter = sign > 0f ? frame.max[axis] : frame.min[axis];
                outer = frameOuter - sign * PORTAL_PLANE_CLEARANCE;
                hasOuterLimit = true;
            }
            if (hasBackdrop)
            {
                float backdropInner = sign > 0f ? backdrop.min[axis] : backdrop.max[axis];
                float candidate = backdropInner - sign * PORTAL_PLANE_CLEARANCE;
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
            CoverLayers.HideFrameSnowSlots(paneRoot);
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

        // Adds the openings the building's window row sets by hand.
        private static void AddHandSetOpenings(SeamlessInteriorInstance instance, Transform rootTransform, Il2CppArrayBase<MeshRenderer> renderers, List<InteriorWindowOpening> result)
        {
            BuildingWindowOverride byHand;
            if (BuildingWindowOverrides.TryGetBuildingWindowOverride(instance.Config.ExteriorShellPrefabName, out byHand) && byHand.OpeningsWithNoGlass)
                TryAddOpeningsWithNoGlass(instance, renderers, result);
            if (byHand != null && byHand.RoomGlassSlotObjects != null)
                AddRoomGlassSlotOpenings(byHand.RoomGlassSlotObjects, renderers, rootTransform, result, instance.Config.InstanceId, GlassSlotJoinWithin(byHand));
            if (byHand != null && byHand.RoomOpeningsByHand != null)
                AddRoomOpeningsByHand(byHand.RoomOpeningsByHand, result, instance.Config.InstanceId);
        }

        // "Parent/prefix" also asks for the parent's name: same-named windows of a switched-off room ride along
        // in the keeper cabin's scene. A plain prefix matches as before.
        private static bool SlotObjectNamed(Transform transform, string name)
        {
            int slash = name.IndexOf('/');
            if (slash < 0) return transform.name.StartsWith(name, System.StringComparison.Ordinal);
            Transform parent = transform.parent;
            return parent != null && parent.name == name.Substring(0, slash)
                && transform.name.StartsWith(name.Substring(slash + 1), System.StringComparison.Ordinal);
        }

        // A "Parent/prefix" row faces its panes away from that parent's middle: the switched-off rooms beside the
        // keeper cabin pulled the whole scene's middle past its south window, turning it inward.
        private static Transform SlotScope(string[] names, MeshRenderer[] all)
        {
            foreach (var name in names)
            {
                int slash = name.IndexOf('/');
                if (slash < 0) continue;
                string parentName = name.Substring(0, slash);
                foreach (var meshRenderer in all)
                    if (meshRenderer != null && meshRenderer.transform.parent != null && meshRenderer.transform.parent.name == parentName) return meshRenderer.transform.parent;
            }
            return null;
        }

        private static bool TryGetMiddleUnder(MeshRenderer[] all, Transform scope, out Vector3 middle)
        {
            middle = Vector3.zero; int counted = 0;
            foreach (var meshRenderer in all)
            {
                if (meshRenderer == null || !meshRenderer.gameObject.activeSelf || !meshRenderer.transform.IsChildOf(scope)) continue;
                var meshFilter = meshRenderer.GetComponent<MeshFilter>();
                if (meshFilter == null || meshFilter.sharedMesh == null) continue;
                middle += meshRenderer.transform.TransformPoint(meshFilter.sharedMesh.bounds.center); counted++;
            }
            if (counted == 0) return false;
            middle /= counted;
            return true;
        }

        // Windows a row names (RoomGlassSlotObjects) whose glass the rule misses: measured from the submesh
        // whose material says Glass alone; added after the rule's windows so those keep their numbers.
        private static void AddRoomGlassSlotOpenings(string[] names, MeshRenderer[] all, Transform rootTransform, List<InteriorWindowOpening> result, string instanceId, float joinWithin)
        {
            Vector3 middle;
            Transform scope = SlotScope(names, all);
            if (scope != null ? !TryGetMiddleUnder(all, scope, out middle) : !TryGetRoomMiddle(all, out middle)) return;

            int added = 0;
            for (int index = 0; index < all.Length; index++)
            {
                var meshRenderer = all[index];
                if (meshRenderer == null || !meshRenderer.gameObject.activeSelf) continue;
                bool named = false;
                for (int nameIndex = 0; nameIndex < names.Length && !named; nameIndex++) named = SlotObjectNamed(meshRenderer.transform, names[nameIndex]);
                if (!named) continue;

                var filter = meshRenderer.GetComponent<MeshFilter>();
                Mesh mesh = filter != null ? filter.sharedMesh : null;
                if (mesh == null) continue;
                Material[] materials = meshRenderer.sharedMaterials;
                int slot = -1;
                for (int deepIndex = 0; deepIndex < materials.Length && deepIndex < mesh.subMeshCount && slot < 0; deepIndex++)
                    if (materials[deepIndex] != null && materials[deepIndex].name.IndexOf("Glass", System.StringComparison.Ordinal) >= 0) slot = deepIndex;
                if (slot < 0) continue;

                Vector3[] vertices; int[] slotTriangles;
                if (!TryReadSlot(mesh, slot, out vertices, out slotTriangles)) continue;
                // An object big enough to hold rooms (the mine's 66 m connector) faces out from its own middle.
                Vector3 own = Vector3.Scale(mesh.bounds.size, meshRenderer.transform.lossyScale);
                Vector3 from = own.magnitude > SLOT_GLASS_OWN_MIDDLE_ABOVE ? meshRenderer.transform.TransformPoint(mesh.bounds.center) : middle;
                foreach (var corners in SplitSlotGlassIntoWindows(vertices, slotTriangles, meshRenderer.transform, joinWithin))
                {
                    AddSlotGlassOpening(meshRenderer, corners, from, result);
                    added++;
                }
            }
            if (added > 0)
                ModLogger.Info($"[WINDOW] {instanceId}: {added} window(s) the row names measured from the glass slot they share with their frame.");
        }

        // A glass submesh can hold several windows and roof lights; only upright triangles are used, and pieces are joined on one wall across bars and cardboarded panes.
        private const float SLOT_GLASS_BAR_GAP = 1.0f;
        // The frame's opening stands past the glass: the view is drawn this much wider and taller in all
        // (the room's frame hides the rest). Set by eye on the shed's garage strips.
        private const float SLOT_GLASS_VIEW_EXTRA_WIDTH = 0.20f;
        private const float SLOT_GLASS_VIEW_EXTRA_HEIGHT = 0.08f;
        private const float SLOT_GLASS_OWN_MIDDLE_ABOVE = 30f;

        // One submesh's triangles; an unreadable mesh is read from the GPU, whose index buffer is cut by the
        // submesh's own range.
        internal static bool TryReadSlot(Mesh mesh, int slot, out Vector3[] vertices, out int[] triangles)
        {
            vertices = null; triangles = null;
            if (mesh.isReadable) { vertices = mesh.vertices; triangles = mesh.GetTriangles(slot); return true; }

            int[] all;
            if (!ModServices.MeshReadback.TryReadMesh(mesh, out vertices, out all)) return false;
            var sub = mesh.GetSubMesh(slot);
            if (sub.indexStart < 0 || sub.indexStart + sub.indexCount > all.Length) return false;
            triangles = new int[sub.indexCount];
            for (int index = 0; index < sub.indexCount; index++)
            {
                int vertexIndex = all[sub.indexStart + index] + sub.baseVertex;
                if (vertexIndex < 0 || vertexIndex >= vertices.Length) return false;
                triangles[index] = vertexIndex;
            }
            return true;
        }

        // A row's GlassSlotJoinWithinCm, or the bar gap when it has none.
        internal static float GlassSlotJoinWithin(BuildingWindowOverride row)
        {
            return row != null && !float.IsNaN(row.GlassSlotJoinWithinCentimeters) ? row.GlassSlotJoinWithinCentimeters / 100f : SLOT_GLASS_BAR_GAP;
        }

        // joinStacked: rows of panes one above the other are one window too (the mine's three-row windows).
        internal static List<List<Vector3>> SplitSlotGlassIntoWindows(Vector3[] vertices, int[] triangles, Transform transform, float joinWithin, bool joinStacked = false)
        {
            var triangles2 = new List<Vector3[]>();
            var levels = new List<Vector3>();
            var parent = new List<int>();
            var byCorner = new Dictionary<Vector3Int, int>();
            for (int deepIndex = 0; deepIndex + 2 < triangles.Length; deepIndex += 3)
            {
                Vector3 firstPoint = transform.TransformPoint(vertices[triangles[deepIndex]]), secondPoint = transform.TransformPoint(vertices[triangles[deepIndex + 1]]), thirdPoint = transform.TransformPoint(vertices[triangles[deepIndex + 2]]);
                Vector3 cross = Vector3.Cross(secondPoint - firstPoint, thirdPoint - firstPoint);
                if (cross.sqrMagnitude < 1e-12f || Mathf.Abs(cross.normalized.y) > 0.3f) continue;
                int ownIndex = triangles2.Count;
                triangles2.Add(new[] { firstPoint, secondPoint, thirdPoint });
                levels.Add(new Vector3(cross.x, 0f, cross.z).normalized);
                parent.Add(ownIndex);
                foreach (var cornerPoint in triangles2[ownIndex])
                {
                    var key = new Vector3Int(Mathf.RoundToInt(cornerPoint.x * 1000f), Mathf.RoundToInt(cornerPoint.y * 1000f), Mathf.RoundToInt(cornerPoint.z * 1000f));
                    int other;
                    if (byCorner.TryGetValue(key, out other)) parent[FindPiece(parent, ownIndex)] = FindPiece(parent, other);
                    else byCorner[key] = ownIndex;
                }
            }

            // Pieces, each with its facing, then joined where they share a wall and stand a bar apart.
            var pieces = new Dictionary<int, List<int>>();
            for (int index = 0; index < triangles2.Count; index++)
            {
                int root = FindPiece(parent, index);
                List<int> members;
                if (!pieces.TryGetValue(root, out members)) { members = new List<int>(); pieces[root] = members; }
                members.Add(index);
            }
            var groups = new List<List<Vector3>>();
            var normals = new List<Vector3>();
            foreach (var members in pieces.Values)
            {
                var corners = new List<Vector3>();
                Vector3 summedNormal = Vector3.zero;
                foreach (int index in members)
                {
                    Vector3 level = levels[index];
                    if (summedNormal.sqrMagnitude > 0f && Vector3.Dot(level, summedNormal) < 0f) level = -level;
                    summedNormal += level;
                    corners.AddRange(triangles2[index]);
                }
                groups.Add(corners);
                normals.Add(summedNormal.normalized);
            }
            for (bool joined = true; joined;)
            {
                joined = false;
                for (int firstGroupIndex = 0; firstGroupIndex < groups.Count && !joined; firstGroupIndex++)
                    for (int secondGroupIndex = firstGroupIndex + 1; secondGroupIndex < groups.Count && !joined; secondGroupIndex++)
                    {
                        if (Mathf.Abs(Vector3.Dot(normals[firstGroupIndex], normals[secondGroupIndex])) < BENT_GLASS_SAME_FACING_COSINE) continue;
                        Vector3 groupNormal = normals[firstGroupIndex], right = Vector3.Cross(Vector3.up, groupNormal).normalized;
                        float firstLower, firstUpper, firstBottom, firstTop, firstPlane, secondLower, secondUpper, secondBottom, secondTop, secondPlane;
                        SpanOf(groups[firstGroupIndex], right, groupNormal, out firstLower, out firstUpper, out firstBottom, out firstTop, out firstPlane);
                        SpanOf(groups[secondGroupIndex], right, groupNormal, out secondLower, out secondUpper, out secondBottom, out secondTop, out secondPlane);
                        if (Mathf.Abs(firstPlane - secondPlane) > 0.1f) continue;
                        bool sideBySide = Mathf.Min(firstTop, secondTop) - Mathf.Max(firstBottom, secondBottom) >= 0.5f * Mathf.Min(firstTop - firstBottom, secondTop - secondBottom)
                                          && Mathf.Max(secondLower - firstUpper, firstLower - secondUpper) <= joinWithin;
                        bool stacked = joinStacked && Mathf.Min(firstUpper, secondUpper) - Mathf.Max(firstLower, secondLower) >= 0.5f * Mathf.Min(firstUpper - firstLower, secondUpper - secondLower)
                                       && Mathf.Max(secondBottom - firstTop, firstBottom - secondTop) <= joinWithin;
                        if (!sideBySide && !stacked) continue;
                        groups[firstGroupIndex].AddRange(groups[secondGroupIndex]);
                        groups.RemoveAt(secondGroupIndex); normals.RemoveAt(secondGroupIndex);
                        joined = true;
                    }
            }
            return groups;
        }

        private static int FindPiece(List<int> parent, int index)
        {
            while (parent[index] != index) { parent[index] = parent[parent[index]]; index = parent[index]; }
            return index;
        }

        private static void SpanOf(List<Vector3> corners, Vector3 right, Vector3 normal, out float lowerBound, out float upperBound, out float bottom, out float top, out float plane)
        {
            lowerBound = bottom = float.MaxValue; upperBound = top = float.MinValue; plane = 0f;
            foreach (var corner in corners)
            {
                float rightCoordinate = Vector3.Dot(corner, right), heightCoordinate = corner.y;
                if (rightCoordinate < lowerBound) lowerBound = rightCoordinate; if (rightCoordinate > upperBound) upperBound = rightCoordinate;
                if (heightCoordinate < bottom) bottom = heightCoordinate; if (heightCoordinate > top) top = heightCoordinate;
                plane += Vector3.Dot(corner, normal);
            }
            plane /= corners.Count;
        }

        private static void AddSlotGlassOpening(MeshRenderer meshRenderer, List<Vector3> corners, Vector3 middle, List<InteriorWindowOpening> result)
        {
            {
                Vector3 normal = Vector3.zero, total = Vector3.zero;
                for (int deepIndex = 0; deepIndex + 2 < corners.Count; deepIndex += 3)
                {
                    Vector3 cross = Vector3.Cross(corners[deepIndex + 1] - corners[deepIndex], corners[deepIndex + 2] - corners[deepIndex]);
                    Vector3 level = new Vector3(cross.x, 0f, cross.z);
                    if (normal.sqrMagnitude > 0f && Vector3.Dot(level, normal) < 0f) level = -level;
                    normal += level;
                    total += corners[deepIndex] + corners[deepIndex + 1] + corners[deepIndex + 2];
                }
                Vector3 glassMiddle = total / corners.Count;
                Vector3 outward = normal.normalized;
                if (Vector3.Dot(glassMiddle - middle, outward) < 0f) outward = -outward;

                Vector3 up = Vector3.up;
                Vector3 right = Vector3.Cross(up, outward).normalized;
                float lowestRight = float.MaxValue, highestRight = float.MinValue, lowestUp = float.MaxValue, highestUp = float.MinValue, plane = 0f;
                foreach (var corner in corners)
                {
                    float rightCoordinate = Vector3.Dot(corner, right), upCoordinate = Vector3.Dot(corner, up);
                    if (rightCoordinate < lowestRight) lowestRight = rightCoordinate; if (rightCoordinate > highestRight) highestRight = rightCoordinate;
                    if (upCoordinate < lowestUp) lowestUp = upCoordinate; if (upCoordinate > highestUp) highestUp = upCoordinate;
                    plane += Vector3.Dot(corner, outward);
                }
                plane /= corners.Count;

                var opening = new InteriorWindowOpening();
                opening.PaneRoot = meshRenderer.transform;
                opening.Glass = new List<Renderer> { meshRenderer };
                opening.Frost = new List<Renderer>();
                opening.Companions = new List<Renderer>();
                opening.PortalOffsetLocal = BENT_GLASS_VIEW_OUTSIDE_GLASS;
                opening.Outward = outward;
                opening.Up = up;
                opening.Right = Vector3.Cross(up, outward).normalized;
                opening.GlassCenter = right * ((lowestRight + highestRight) * 0.5f) + up * ((lowestUp + highestUp) * 0.5f) + outward * plane;
                opening.PortalCenter = opening.GlassCenter + outward * BENT_GLASS_VIEW_OUTSIDE_GLASS;
                opening.GlassWidth = highestRight - lowestRight;
                opening.GlassHeight = highestUp - lowestUp;
                opening.Width = opening.GlassWidth + SLOT_GLASS_VIEW_EXTRA_WIDTH;
                opening.Height = opening.GlassHeight + SLOT_GLASS_VIEW_EXTRA_HEIGHT;
                result.Add(opening);
            }
        }

        // Openings set by hand beside a found room window: its wall, width and facing, their own height.
        // Added last, with no glass, so the found windows keep their numbers. See RoomHandOpening.
        private static void AddRoomOpeningsByHand(RoomHandOpening[] rows, List<InteriorWindowOpening> result, string instanceId)
        {
            int found = result.Count;
            for (int index = 0; index < rows.Length; index++)
            {
                var row = rows[index];
                if (row == null || row.LikeRoomWindow < 0 || row.LikeRoomWindow >= found || row.TopCentimeters <= row.BottomCentimeters)
                {
                    ModLogger.Warning($"[WINDOW] {instanceId}: hand-set room opening {index} is not valid, skipped.");
                    continue;
                }
                var like = result[row.LikeRoomWindow];
                var opening = like;
                opening.Backdrop = null;
                opening.Glass = new List<Renderer>();
                opening.Frost = new List<Renderer>();
                opening.Companions = new List<Renderer>();
                opening.Outline = null;
                opening.WallGroup = 0;
                float middle = (row.BottomCentimeters + row.TopCentimeters) * 0.005f;
                Vector3 slide = like.Up * middle + like.Right * (row.AcrossCentimeters * 0.01f);
                opening.GlassCenter = like.GlassCenter + slide;
                opening.PortalCenter = float.IsNaN(row.PictureOutCentimeters)
                    ? like.PortalCenter + slide
                    : opening.GlassCenter + like.Outward * (row.PictureOutCentimeters * 0.01f);
                if (!float.IsNaN(row.PictureOutCentimeters))
                    opening.CoverOut = Mathf.Max(0f, row.PictureOutCentimeters * 0.01f - CoverLayers.COVER_BANK_OUTSIDE_NEEDS - 0.002f);
                if (!float.IsNaN(row.WidthCentimeters))
                {
                    float glassWidth = row.WidthCentimeters * 0.01f;
                    opening.Width = glassWidth + (like.Width - (like.GlassWidth > 0.01f ? like.GlassWidth : like.Width));
                    opening.GlassWidth = like.GlassWidth > 0.01f ? glassWidth : 0f;
                }
                float glassHeight = (row.TopCentimeters - row.BottomCentimeters) * 0.01f;
                opening.Height = glassHeight + (like.Height - (like.GlassHeight > 0.01f ? like.GlassHeight : like.Height));
                opening.GlassHeight = like.GlassHeight > 0.01f ? glassHeight : 0f;
                result.Add(opening);
            }
        }

        // An opening with no glass: found from the painted piece (where), a window on the same wall (which way is out) and the wall's corners (how large).
        private const float NO_GLASS_NEAR_A_WINDOW = 1.0f;
        private const float NO_GLASS_SMALLEST_PIECE = 0.3f;
        private const float NO_GLASS_WALL_EITHER_SIDE = 0.30f;       // of the same wall's glass plane
        private const float NO_GLASS_SAME_WALL_WITHIN = 8f, NO_GLASS_SAME_WALL_PLANE = 0.75f;
        private const float NO_GLASS_MIDDLE_BAND = 0.10f, NO_GLASS_CLEAR_OF_THE_SIDES = 0.05f;
        private const float NO_GLASS_WIDEST = 4f, NO_GLASS_TALLEST = 3f, NO_GLASS_SMALLEST_HOLE = 0.15f;

        // The windows of one wall group each carry their own room-to-building offset and a shared view uses one; their disagreement is logged once per group in the wall's own frame, in centimetres.
        internal static void LogWallGroupOffsets(string shellName, List<InteriorWindowOpening> openings, List<Vector3> offsets)
        {
            if (openings == null || offsets == null) return;
            int groups = 0;
            for (int index = 0; index < openings.Count; index++) if (openings[index].WallGroup > groups) groups = openings[index].WallGroup;

            for (int groupNumber = 1; groupNumber <= groups; groupNumber++)
            {
                // Each against the group's mean: the offsets themselves hold the whole way from a room
                // parked in the sky to its building, and only how they differ says anything.
                int members = 0; Vector3 mean = Vector3.zero;
                for (int innerIndex = 0; innerIndex < openings.Count && innerIndex < offsets.Count; innerIndex++)
                    if (openings[innerIndex].WallGroup == groupNumber) { mean += offsets[innerIndex]; members++; }
                if (members > 0) mean /= members;

                Vector3 lowerBound = Vector3.zero, upperBound = Vector3.zero; bool first = true;
                var each = new System.Text.StringBuilder();
                for (int innerIndex = 0; innerIndex < openings.Count && innerIndex < offsets.Count; innerIndex++)
                {
                    if (openings[innerIndex].WallGroup != groupNumber) continue;
                    var interiorWindowOpening = openings[innerIndex];
                    Vector3 off = offsets[innerIndex] - mean;
                    Vector3 inWall = new Vector3(Vector3.Dot(off, interiorWindowOpening.Right), Vector3.Dot(off, interiorWindowOpening.Up), Vector3.Dot(off, interiorWindowOpening.Outward)) * 100f;
                    if (first) { lowerBound = inWall; upperBound = inWall; first = false; } else { lowerBound = Vector3.Min(lowerBound, inWall); upperBound = Vector3.Max(upperBound, inWall); }
                    each.Append(innerIndex).Append(": ").Append(inWall.x.ToString("F1")).Append(" / ").Append(inWall.y.ToString("F1")).Append(" / ").Append(inWall.z.ToString("F1")).Append("; ");
                }
                if (members == 0) continue;
                Vector3 spread = upperBound - lowerBound;
                ModLogger.Info($"[WINDOW-WALL] {shellName}: wall group {groupNumber}, {members} windows; how far each window's offset from the room to the building is from the group's mean, across / up / outward in cm: {each}they differ by at most {spread.x:F1} / {spread.y:F1} / {spread.z:F1} cm.");
            }
        }

        // Room glass whose windows are the building's: every window measured on the building is carried into the parked room, and one landing in the sheet's box is a window of the sheet.
        private const float CARRIED_WINDOW_BOX_MARGIN = 0.8f;     // m past the sheet's box a carried window may land
        private static bool TryAddWindowsCarriedFromBuilding(SeamlessInteriorInstance instance, InteriorWindowOpening sheet, List<InteriorWindowOpening> result)
        {
            BuildingWindowOverride byHand;
            if (instance == null || instance.Config == null || sheet.PaneRoot == null || instance.ExteriorShell == null) return false;
            if (!BuildingWindowOverrides.TryGetBuildingWindowOverride(instance.Config.ExteriorShellPrefabName, out byHand) || byHand.RoomWindowsFromBuilding == null) return false;
            bool named = false;
            for (int index = 0; index < byHand.RoomWindowsFromBuilding.Length && !named; index++)
                if (byHand.RoomWindowsFromBuilding[index] != null && sheet.PaneRoot.name.StartsWith(byHand.RoomWindowsFromBuilding[index], System.StringComparison.Ordinal)) named = true;
            if (!named) return false;

            WindowSpot[] spots;
            if (!ShellWindows.TryGetShellWindows(instance, out spots))
            {
                ModLogger.Warning($"[WINDOW] {sheet.PaneRoot.name}: its windows were to be taken from the building's, and the building's could not be measured; skipped.");
                return true;
            }

            // The sheet's box, from its glass renderers, with room for the carry's error.
            bool any = false; Bounds box = new Bounds();
            if (sheet.Glass != null)
                foreach (var renderer in sheet.Glass) { if (renderer == null) continue; if (!any) { box = renderer.bounds; any = true; } else box.Encapsulate(renderer.bounds); }
            if (!any) return false;
            box.Expand(CARRIED_WINDOW_BOX_MARGIN * 2f);

            Transform shell = instance.ExteriorShell.transform;
            Quaternion turn = Quaternion.AngleAxis(instance.ParkedYawCorrection, Vector3.up);
            int added = 0;
            for (int spotIndex = 0; spotIndex < spots.Length; spotIndex++)
            {
                Vector3 carried = ParkedRoomYaw.ParkedInteriorPoint(instance, shell.TransformPoint(new Vector3(spots[spotIndex].X, spots[spotIndex].Y, spots[spotIndex].Z)));
                if (!box.Contains(carried)) continue;
                Vector3 outward = (turn * shell.TransformDirection(new Vector3(spots[spotIndex].NormalX, 0f, spots[spotIndex].NormalZ))).normalized;

                InteriorWindowOpening interiorWindowOpening = new InteriorWindowOpening();
                interiorWindowOpening.PaneRoot = sheet.PaneRoot;
                interiorWindowOpening.GlassCenter = carried;
                interiorWindowOpening.Outward = outward; interiorWindowOpening.Up = Vector3.up; interiorWindowOpening.Right = Vector3.Cross(interiorWindowOpening.Up, interiorWindowOpening.Outward).normalized;
                interiorWindowOpening.Width = spots[spotIndex].Width; interiorWindowOpening.Height = spots[spotIndex].Height;
                interiorWindowOpening.GlassWidth = interiorWindowOpening.Width; interiorWindowOpening.GlassHeight = interiorWindowOpening.Height;
                interiorWindowOpening.PortalCenter = carried + outward * MANY_PANE_VIEW_OUTSIDE_GLASS;
                interiorWindowOpening.PortalOffsetLocal = MANY_PANE_VIEW_OUTSIDE_GLASS;
                // The sheet's glass, frost and painted backdrop belong to the first window carried
                // into it: they are one renderer each and are handled once.
                interiorWindowOpening.Backdrop = added == 0 ? sheet.Backdrop : null;
                interiorWindowOpening.Glass = added == 0 ? sheet.Glass : new List<Renderer>();
                interiorWindowOpening.Frost = added == 0 ? sheet.Frost : new List<Renderer>();
                result.Add(interiorWindowOpening);
                added++;
            }

            ModLogger.Info($"[WINDOW-WALL] {sheet.PaneRoot.name}: {added} of the building's {spots.Length} windows were carried into this sheet of glass.");
            return true;
        }

        // One band of glass that is several windows and cannot be read: the table says it is N windows of a width, and the box is cut evenly, first and last flush with its ends.
        private const float BAND_FRAME_DEPTH = 0.6f;                  // m either side of the glass a room frame may stand
        private const float BAND_FRAME_ABOVE_BELOW = 1.5f;            // m a frame's middle may sit above or below the glass's
        private const float BAND_PICTURE_PAST_OUTBOARD_FRAME = 0.04f; // his: the picture 4 cm past a frame standing outside the glass
        private const float BAND_PICTURE_PAST_INBOARD_FRAME = 0.08f;  // and 8 cm past one standing inside it
        internal const float BAND_VIEW_PAST_INBOARD_FRAME = 0.15f;    // looking in: the view starts 15 cm past a frame inside the glass
        internal const float BAND_ROOM_PIECE_LARGEST = 100f;     // m; no room piece is larger, a sky or a particle system is
        private static bool TryAddBandOfWindows(SeamlessInteriorInstance instance, InteriorWindowOpening band, List<InteriorWindowOpening> result, ref int wallGroups)
        {
            BuildingWindowOverride byHand;
            if (instance == null || instance.Config == null || band.PaneRoot == null) return false;
            if (!BuildingWindowOverrides.TryGetBuildingWindowOverride(instance.Config.ExteriorShellPrefabName, out byHand) || byHand.RoomBands == null) return false;

            RoomWindowBand row = null;
            for (int index = 0; index < byHand.RoomBands.Length && row == null; index++)
                if (byHand.RoomBands[index] != null && band.PaneRoot.name.StartsWith(byHand.RoomBands[index].Object, System.StringComparison.Ordinal)) row = byHand.RoomBands[index];
            if (row == null) return false;

            float width = row.WindowWidthCentimeters * 0.01f;
            if (row.Windows < 2 || width < 0.15f || width * row.Windows > band.Width || band.Height > WINDOW_LARGEST || Mathf.Abs(band.Outward.y) > 0.3f)
            {
                ModLogger.Warning($"[WINDOW] {band.PaneRoot.name}: the table's band ({row.Windows} windows of {row.WindowWidthCentimeters:F0} cm) does not fit glass of {band.Width:F2} x {band.Height:F2} m, its outward pointing {band.Outward.y:F2} up or down; skipped.");
                return true;        // named in the table and wrong: no windows, never one 24 m picture
            }

            // Which way is out for a band: the middle of the room's believable meshes decides, since a band glazing a whole wall stands at the edge of its room.
            Vector3 roomMiddle = band.GlassCenter; bool anyRenderer = false; Bounds room = new Bounds();
            if (instance.MasterInterior != null)
                foreach (var meshRenderer in instance.MasterInterior.GetComponentsInChildren<MeshRenderer>(true))
                {
                    if (meshRenderer == null) continue;
                    Bounds rendererBounds = meshRenderer.bounds;
                    if (rendererBounds.size.x > BAND_ROOM_PIECE_LARGEST || rendererBounds.size.y > BAND_ROOM_PIECE_LARGEST || rendererBounds.size.z > BAND_ROOM_PIECE_LARGEST) continue;
                    if (!anyRenderer) { room = rendererBounds; anyRenderer = true; } else room.Encapsulate(rendererBounds);
                }
            if (anyRenderer) roomMiddle = room.center;
            bool flipped = false;
            if (Vector3.Dot(band.Outward, band.GlassCenter - roomMiddle) < 0f)
            {
                float pastGlass = Mathf.Abs(Vector3.Dot(band.PortalCenter - band.GlassCenter, band.Outward));
                band.Outward = -band.Outward; band.Right = -band.Right;
                band.PortalCenter = band.GlassCenter + band.Outward * pastGlass;
                flipped = true;
            }

            wallGroups++;
            float pitch = (band.Width - width) / (row.Windows - 1);

            FindBandFrames(anyRenderer, instance, band, width, row, out List<float> frameAcross, out List<float> frameDepth, out bool framesFound);

            for (int index = 0; index < row.Windows; index++)
            {
                float along = framesFound ? frameAcross[index] : -band.Width * 0.5f + width * 0.5f + pitch * index;
                InteriorWindowOpening strip = band;         // the band's frame and depth, as they are
                strip.GlassCenter = band.GlassCenter + band.Right * along;
                strip.PortalCenter = band.PortalCenter + band.Right * along;
                strip.FrameDepthKnown = false;
                if (framesFound)
                {
                    float depthIn = frameDepth[index];
                    float plane = -depthIn + (depthIn < 0f ? BAND_PICTURE_PAST_OUTBOARD_FRAME : BAND_PICTURE_PAST_INBOARD_FRAME);
                    strip.PortalCenter = strip.GlassCenter + band.Outward * plane;
                    strip.PortalOffsetLocal = plane;
                    strip.FrameDepthIntoRoom = depthIn; strip.FrameDepthKnown = true;
                    // The frost stands on this window's own picture rather than the band's single glass sheet, on the room side of the picture.
                    strip.CoverOut = plane;
                }
                strip.Width = width;
                strip.GlassWidth = width; strip.GlassHeight = band.Height;
                strip.FromBand = true;
                strip.WallGroup = wallGroups;
                if (index > 0)
                {
                    strip.Backdrop = null;
                    strip.Glass = new List<Renderer>(); strip.Frost = new List<Renderer>();
                    strip.Companions = null;
                }
                result.Add(strip);
            }

            string framesEn = framesFound ? $", the windows placed on the room's {row.Windows} frames" : $", {frameAcross.Count} frames found in the room ({row.Windows} needed), so cut evenly";
            ModLogger.Info($"[WINDOW-WALL] {band.PaneRoot.name}: a band of glass {band.Width:F2} x {band.Height:F2} m was cut into {row.Windows} windows by the table ({row.WindowWidthCentimeters:F0} cm wide, {pitch * 100f:F1} cm from one to the next), wall group {wallGroups}{(flipped ? ", turned to face away from the room's middle" : "")}{framesEn}.");
            return true;
        }

        // The positions and depths of the frames along a band of windows.
        private static void FindBandFrames(bool anyRenderer, SeamlessInteriorInstance instance, InteriorWindowOpening band, float width, RoomWindowBand row, out List<float> frameAcross, out List<float> frameDepth, out bool framesFound)
        {
            // Window positions and frame depths come from the room's own frame centres, which can be trusted, with the stated margins past a frame.
            frameAcross = new List<float>(); frameDepth = new List<float>();
            if (anyRenderer)
                foreach (var meshRenderer in instance.MasterInterior.GetComponentsInChildren<MeshRenderer>(true))
                {
                    // The band's own glass and painted backdrop are not frames; everything else under
                    // the window root may be, and at the hangar the door panels are its children.
                    if (meshRenderer == null || meshRenderer == band.Backdrop || (band.Glass != null && band.Glass.Contains(meshRenderer))) continue;
                    Bounds rendererBounds = meshRenderer.bounds;
                    Vector3 relativeCenter = rendererBounds.center - band.GlassCenter;
                    float across = Vector3.Dot(relativeCenter, band.Right), depthIn = -Vector3.Dot(relativeCenter, band.Outward), up = Vector3.Dot(relativeCenter, band.Up);
                    if (Mathf.Abs(across) > band.Width * 0.5f || Mathf.Abs(up) > band.Height * 0.5f + BAND_FRAME_ABOVE_BELOW || Mathf.Abs(depthIn) > BAND_FRAME_DEPTH) continue;
                    // A frame is at least as tall as most of the glass and no wider than a few windows:
                    // furniture against the wall and the glass sheet's own pieces are neither.
                    if (rendererBounds.size.y < band.Height * 0.6f || rendererBounds.size.y > band.Height * 2f) continue;
                    float wide = Mathf.Max(rendererBounds.size.x, rendererBounds.size.z);
                    if (wide < width * 0.8f || wide > width * 4f) continue;
                    int foundIndex = -1;
                    for (int deepIndex = 0; deepIndex < frameAcross.Count && foundIndex < 0; deepIndex++) if (Mathf.Abs(frameAcross[deepIndex] - across) < width * 0.5f) foundIndex = deepIndex;
                    if (foundIndex < 0) { frameAcross.Add(across); frameDepth.Add(depthIn); }
                }
            framesFound = frameAcross.Count == row.Windows;
            if (framesFound)
            {
                // Sorted along the band's right.
                for (int index = 0; index < frameAcross.Count; index++)
                    for (int deepIndex = index + 1; deepIndex < frameAcross.Count; deepIndex++)
                        if (frameAcross[deepIndex] < frameAcross[index]) { float swapValue = frameAcross[index]; frameAcross[index] = frameAcross[deepIndex]; frameAcross[deepIndex] = swapValue; swapValue = frameDepth[index]; frameDepth[index] = frameDepth[deepIndex]; frameDepth[deepIndex] = swapValue; }
            }
        }

        // The renderers that can be the wall around a hole: no backdrop, glass or shadow, with a readable mesh.
        private static List<MeshFilter> CollectNoGlassWallFilters(MeshRenderer[] renderers)
        {
            var wallFilters = new List<MeshFilter>();
            for (int index = 0; index < renderers.Length; index++)
            {
                var wall = renderers[index];
                if (wall == null || wall.sharedMaterial == null) continue;
                string objectName = wall.gameObject.name, materialName = wall.sharedMaterial.name;
                if (MatchesWindowRole(3, objectName, materialName) || MatchesWindowRole(0, objectName, materialName)) continue;
                if (objectName.IndexOf("Shadow", System.StringComparison.OrdinalIgnoreCase) >= 0) continue;
                var wallFilter = wall.GetComponent<MeshFilter>();
                if (wallFilter == null || wallFilter.sharedMesh == null || !wallFilter.sharedMesh.isReadable) continue;
                wallFilters.Add(wallFilter);
            }
            return wallFilters;
        }

        // The box round each connected piece's points, keyed by the piece's root point, in the order the pieces appear.
        private static Dictionary<int, Bounds> PieceBounds(Vector3[] worldVertices, int[] parent)
        {
            var lowestCorners = new Dictionary<int, Vector3>();
            var highestCorners = new Dictionary<int, Vector3>();
            var pieceOrder = new List<int>();
            for (int index = 0; index < worldVertices.Length; index++)
            {
                int piece = RootOf(parent, index);
                Vector3 point = worldVertices[index], lowest, highest;
                if (!lowestCorners.TryGetValue(piece, out lowest))
                {
                    pieceOrder.Add(piece);
                    lowestCorners[piece] = point;
                    highestCorners[piece] = point;
                    continue;
                }
                highest = highestCorners[piece];
                lowestCorners[piece] = new Vector3(System.Math.Min(lowest.x, point.x), System.Math.Min(lowest.y, point.y), System.Math.Min(lowest.z, point.z));
                highestCorners[piece] = new Vector3(System.Math.Max(highest.x, point.x), System.Math.Max(highest.y, point.y), System.Math.Max(highest.z, point.z));
            }

            var pieces = new Dictionary<int, Bounds>();
            foreach (int piece in pieceOrder)
            {
                var bounds = new Bounds();
                bounds.SetMinMax(lowestCorners[piece], highestCorners[piece]);
                pieces[piece] = bounds;
            }
            return pieces;
        }

        private static void TryAddOpeningsWithNoGlass(SeamlessInteriorInstance instance, MeshRenderer[] renderers, List<InteriorWindowOpening> result)
        {
            Transform rootTransform = instance.MasterInterior.transform;
            string instanceId = instance.Config.ResolvedInstanceId;

            // The room's middle, to check which way is out against.
            bool any = false; Bounds room = new Bounds();
            for (int index = 0; index < result.Count; index++) { if (!any) { room = new Bounds(result[index].GlassCenter, Vector3.zero); any = true; } else room.Encapsulate(result[index].GlassCenter); }
            if (!any) return;                                                                            // a room with no window found is not helped by this

            int found = result.Count;
            List<MeshFilter> wallFilters = null;
            var wallPointsByFilter = new Dictionary<int, Vector3[]>();
            for (int index = 0; index < renderers.Length; index++)
            {
                var sheet = renderers[index];
                if (sheet == null || sheet.sharedMaterial == null) continue;
                if (!MatchesWindowRole(3, sheet.gameObject.name, sheet.sharedMaterial.name)) continue;
                var filter = sheet.GetComponent<MeshFilter>();
                if (filter == null || filter.sharedMesh == null || !filter.sharedMesh.isReadable) continue;
                Vector3[] vertices = filter.sharedMesh.vertices;
                int[] triangles = filter.sharedMesh.triangles;
                if (vertices == null || triangles == null || triangles.Length < 3) continue;

                int[] parent = JoinVerticesIntoPieces(vertices, triangles);

                Transform sheetTransform = sheet.transform;
                var world = WindowSashes.WorldVerts(filter);
                var pieces = PieceBounds(world, parent);

                foreach (var pair in pieces)
                {
                    Bounds pieceBounds = pair.Value;
                    if (pieceBounds.size.magnitude < NO_GLASS_SMALLEST_PIECE) continue;
                    bool byAWindow = false;
                    for (int windowIndex = 0; windowIndex < found && !byAWindow; windowIndex++)
                        if (pieceBounds.SqrDistance(result[windowIndex].GlassCenter) < NO_GLASS_NEAR_A_WINDOW * NO_GLASS_NEAR_A_WINDOW) byAWindow = true;
                    if (byAWindow) continue;

                    if (!TryFindSameWall(pieceBounds, found, result, out Vector3 intoRoom, out Vector3 along, out Vector3 middle)) continue;

                    if (!TryMeasureNoGlassHole(world, parent, pair, middle, along, pieceBounds, ref wallFilters, renderers, wallPointsByFilter, intoRoom, instanceId, out float left, out float right, out float bottom, out float top, out float width, out float height)) continue;

                    AddNoGlassOpening(intoRoom, sheetTransform, sheet, middle, along, left, right, bottom, top, width, height, result);

                    if (ModLogger.IsVerbose)
                        ModLogger.Info($"[WINDOW] {instanceId}: an opening with no glass read as a window, {width * 100f:F0} x {height * 100f:F0} cm (the hole in the wall in front of a piece of the painted outside '{sheet.gameObject.name}').");
                }
            }
        }

        // Joins vertices at one place and along triangles into separate pieces.
        private static int[] JoinVerticesIntoPieces(Vector3[] vertices, int[] triangles)
        {
            var parent = new int[vertices.Length];
            var byPlace = new Dictionary<Vector3Int, int>();
            for (int vertexIndex = 0; vertexIndex < vertices.Length; vertexIndex++)
            {
                Vector3 vertex = vertices[vertexIndex];
                var place = new Vector3Int((int)System.Math.Round(vertex.x * 100f), (int)System.Math.Round(vertex.y * 100f), (int)System.Math.Round(vertex.z * 100f));
                int first;
                if (byPlace.TryGetValue(place, out first)) parent[vertexIndex] = first; else { byPlace[place] = vertexIndex; parent[vertexIndex] = vertexIndex; }
            }
            for (int triangleStart = 0; triangleStart + 2 < triangles.Length; triangleStart += 3)
            {
                int rootIndex = RootOf(parent, triangles[triangleStart]);
                parent[RootOf(parent, triangles[triangleStart + 1])] = rootIndex;
                parent[RootOf(parent, triangles[triangleStart + 2])] = rootIndex;
            }
            return parent;
        }

        // Which way the wall of a piece faces, taken from a window on the same wall.
        private static bool TryFindSameWall(Bounds pieceBounds, int found, List<InteriorWindowOpening> result, out Vector3 intoRoom, out Vector3 along, out Vector3 middle)
        {
            intoRoom = default;
            along = default;
            middle = default;
            // Which way the wall faces comes from a window on the same wall, never from the painted piece, whose triangles can face many ways.
            Vector3 pieceMiddle = pieceBounds.center;
            int sameWall = -1; float nearestPlane = float.MaxValue;
            for (int windowIndex = 0; windowIndex < found; windowIndex++)
            {
                Vector3 toPiece = pieceMiddle - result[windowIndex].GlassCenter;
                Vector3 level = new Vector3(toPiece.x, 0f, toPiece.z);
                if (level.magnitude > NO_GLASS_SAME_WALL_WITHIN) continue;
                float fromPlane = Mathf.Abs(Vector3.Dot(toPiece, result[windowIndex].Outward));
                if (fromPlane < nearestPlane) { nearestPlane = fromPlane; sameWall = windowIndex; }
            }
            if (sameWall < 0 || nearestPlane > NO_GLASS_SAME_WALL_PLANE) return false;
            Vector3 wallOutward = new Vector3(result[sameWall].Outward.x, 0f, result[sameWall].Outward.z).normalized;
            intoRoom = -wallOutward;
            along = Vector3.Cross(Vector3.up, intoRoom).normalized;
            // The piece's middle carried onto that glass plane: depth is measured from there.
            middle = pieceMiddle - wallOutward * Vector3.Dot(pieceMiddle - result[sameWall].GlassCenter, wallOutward);
            return true;
        }

        // The hole in the wall round a piece, from the wall's own corners.
        private static bool TryMeasureNoGlassHole(Vector3[] world, int[] parent, KeyValuePair<int, Bounds> pair, Vector3 middle, Vector3 along, Bounds pieceBounds, ref List<MeshFilter> wallFilters, MeshRenderer[] renderers, Dictionary<int, Vector3[]> wallPointsByFilter, Vector3 intoRoom, string instanceId, out float left, out float right, out float bottom, out float top, out float width, out float height)
        {
            left = default;
            right = default;
            bottom = default;
            top = default;
            width = default;
            height = default;
            // The wall's corners round the piece, in the piece's own frame.
            float reachAlong = 0f;
            for (int vertexIndex = 0; vertexIndex < world.Length; vertexIndex++)
                if (RootOf(parent, vertexIndex) == pair.Key) reachAlong = System.Math.Max(reachAlong, System.Math.Abs(NoGarbageMath.Dot(NoGarbageMath.Sub(world[vertexIndex], middle), along)));
            reachAlong = Mathf.Max(reachAlong, 1.2f);
            float reachUp = Mathf.Max(pieceBounds.extents.y, 0.6f);
            var corners = new List<Vector2>();
            if (wallFilters == null) wallFilters = CollectNoGlassWallFilters(renderers);
            for (int wallIndex = 0; wallIndex < wallFilters.Count; wallIndex++)
            {
                var wallFilter = wallFilters[wallIndex];
                Transform wallTransform = wallFilter.transform;
                // Only a mesh that contains the hole, judged by the mesh's own box, since renderer bounds cannot be trusted while the room is switched off.
                if (wallFilter.sharedMesh.bounds.SqrDistance(wallTransform.InverseTransformPoint(middle)) > 0.01f) continue;
                int filterId = wallFilter.GetInstanceID();
                Vector3[] wallPoints;
                if (!wallPointsByFilter.TryGetValue(filterId, out wallPoints))
                {
                    wallPoints = WindowSashes.WorldVerts(wallFilter);
                    wallPointsByFilter[filterId] = wallPoints;
                }
                for (int vertexIndex = 0; vertexIndex < wallPoints.Length; vertexIndex++)
                {
                    Vector3 wallPoint = NoGarbageMath.Sub(wallPoints[vertexIndex], middle);
                    float depth = NoGarbageMath.Dot(wallPoint, intoRoom);
                    if (System.Math.Abs(depth) > NO_GLASS_WALL_EITHER_SIDE) continue;
                    float alongCoordinate = NoGarbageMath.Dot(wallPoint, along);
                    if (System.Math.Abs(alongCoordinate) > reachAlong + 0.3f || System.Math.Abs(wallPoint.y) > reachUp + 0.3f) continue;
                    corners.Add(new Vector2(alongCoordinate, wallPoint.y));
                }
            }
            if (corners.Count == 0) return false;

            left = -(reachAlong + 0.3f); right = reachAlong + 0.3f; bottom = -(reachUp + 0.3f); top = reachUp + 0.3f;
            for (int cornerIndex = 0; cornerIndex < corners.Count; cornerIndex++)
            {
                if (System.Math.Abs(corners[cornerIndex].y) >= NO_GLASS_MIDDLE_BAND) continue;
                if (corners[cornerIndex].x < 0f && corners[cornerIndex].x > left) left = corners[cornerIndex].x;
                if (corners[cornerIndex].x > 0f && corners[cornerIndex].x < right) right = corners[cornerIndex].x;
            }
            for (int cornerIndex = 0; cornerIndex < corners.Count; cornerIndex++)
            {
                if (corners[cornerIndex].x <= left + NO_GLASS_CLEAR_OF_THE_SIDES || corners[cornerIndex].x >= right - NO_GLASS_CLEAR_OF_THE_SIDES) continue;
                if (corners[cornerIndex].y < 0f && corners[cornerIndex].y > bottom) bottom = corners[cornerIndex].y;
                if (corners[cornerIndex].y > 0f && corners[cornerIndex].y < top) top = corners[cornerIndex].y;
            }
            width = right - left; height = top - bottom;
            if (width < NO_GLASS_SMALLEST_HOLE || height < NO_GLASS_SMALLEST_HOLE || width > NO_GLASS_WIDEST || height > NO_GLASS_TALLEST
                || width > 2f * reachAlong + 0.5f || height > 2f * reachUp + 0.5f)
            {
                ModLogger.Warning($"[WINDOW] {instanceId}: an opening with no glass measured {width * 100f:F0} x {height * 100f:F0} cm, which no hole in a wall is; skipped.");
                return false;
            }
            return true;
        }

        // Adds a window opening for a hole that has no glass.
        private static void AddNoGlassOpening(Vector3 intoRoom, Transform sheetTransform, MeshRenderer sheet, Vector3 middle, Vector3 along, float left, float right, float bottom, float top, float width, float height, List<InteriorWindowOpening> result)
        {
            Vector3 outward = -intoRoom;
            var opening = new InteriorWindowOpening();
            opening.PaneRoot = sheetTransform;
            opening.Backdrop = sheet;
            opening.Glass = new List<Renderer>();
            opening.Frost = new List<Renderer>();
            opening.Companions = new List<Renderer>();
            opening.PortalOffsetLocal = 0f;
            opening.HadFrame = false;
            opening.HadSnow = false;
            opening.Outward = outward;
            opening.Up = Vector3.up;
            opening.Right = Vector3.Cross(Vector3.up, outward).normalized;
            opening.GlassCenter = middle + along * ((left + right) * 0.5f) + Vector3.up * ((bottom + top) * 0.5f);
            opening.PortalCenter = opening.GlassCenter;
            opening.Width = width + 2f * BENT_GLASS_VIEW_PAST_EDGE;
            opening.Height = height + 2f * BENT_GLASS_VIEW_PAST_EDGE;
            opening.GlassWidth = width; opening.GlassHeight = height;
            result.Add(opening);
        }

        // The backdrop is known by its material family (GLB_GlowExt), not by one style's object name; it tells which way a window faces when it has no snow.
        internal const string BACKDROP_MATERIAL_PREFIX = "GLB_GlowExt";

        // role: 0 glass, 1 snow, 2 frame, 3 backdrop.
        internal static bool MatchesWindowRole(int role, string objectName, string materialName)
        {
            if (role == 0) return materialName.StartsWith(GLASS_MATERIAL_PREFIX);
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
