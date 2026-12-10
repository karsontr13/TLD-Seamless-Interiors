using MelonLoader;
using Il2CppInterop.Runtime.InteropTypes.Arrays;
using System.Collections.Generic;
using UnityEngine;

namespace SeamlessInteriors
{
    // Room windows that come from a building's override row or have no glass.
    internal static class TableWindowOpenings
    {
        // Adds the openings the building's window row sets by hand.
        internal static void AddHandSetOpenings(SeamlessInteriorInstance instance, Transform rootTransform, Il2CppArrayBase<MeshRenderer> renderers, List<InteriorWindowOpening> result)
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
            if (scope != null ? !TryGetMiddleUnder(all, scope, out middle) : !GlassPieceOpenings.TryGetRoomMiddle(all, out middle)) return;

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
                        if (Mathf.Abs(Vector3.Dot(normals[firstGroupIndex], normals[secondGroupIndex])) < GlassPieceOpenings.BENT_GLASS_SAME_FACING_COSINE) continue;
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
                opening.PortalOffsetLocal = GlassPieceOpenings.BENT_GLASS_VIEW_OUTSIDE_GLASS;
                opening.Outward = outward;
                opening.Up = up;
                opening.Right = Vector3.Cross(up, outward).normalized;
                opening.GlassCenter = right * ((lowestRight + highestRight) * 0.5f) + up * ((lowestUp + highestUp) * 0.5f) + outward * plane;
                opening.PortalCenter = opening.GlassCenter + outward * GlassPieceOpenings.BENT_GLASS_VIEW_OUTSIDE_GLASS;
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

        internal static bool TryAddWindowsCarriedFromBuilding(SeamlessInteriorInstance instance, InteriorWindowOpening sheet, List<InteriorWindowOpening> result)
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
                interiorWindowOpening.PortalCenter = carried + outward * GlassPieceOpenings.MANY_PANE_VIEW_OUTSIDE_GLASS;
                interiorWindowOpening.PortalOffsetLocal = GlassPieceOpenings.MANY_PANE_VIEW_OUTSIDE_GLASS;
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

        internal static bool TryAddBandOfWindows(SeamlessInteriorInstance instance, InteriorWindowOpening band, List<InteriorWindowOpening> result, ref int wallGroups)
        {
            BuildingWindowOverride byHand;
            if (instance == null || instance.Config == null || band.PaneRoot == null) return false;
            if (!BuildingWindowOverrides.TryGetBuildingWindowOverride(instance.Config.ExteriorShellPrefabName, out byHand) || byHand.RoomBands == null) return false;

            RoomWindowBand row = null;
            for (int index = 0; index < byHand.RoomBands.Length && row == null; index++)
                if (byHand.RoomBands[index] != null && band.PaneRoot.name.StartsWith(byHand.RoomBands[index].Object, System.StringComparison.Ordinal)) row = byHand.RoomBands[index];
            if (row == null) return false;

            float width = row.WindowWidthCentimeters * 0.01f;
            if (row.Windows < 2 || width < 0.15f || width * row.Windows > band.Width || band.Height > GlassPieceOpenings.WINDOW_LARGEST || Mathf.Abs(band.Outward.y) > 0.3f)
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
                if (WindowOpenings.MatchesWindowRole(3, objectName, materialName) || WindowOpenings.MatchesWindowRole(0, objectName, materialName)) continue;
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
                int piece = GlassPieceOpenings.RootOf(parent, index);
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
                if (!WindowOpenings.MatchesWindowRole(3, sheet.gameObject.name, sheet.sharedMaterial.name)) continue;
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
                int rootIndex = GlassPieceOpenings.RootOf(parent, triangles[triangleStart]);
                parent[GlassPieceOpenings.RootOf(parent, triangles[triangleStart + 1])] = rootIndex;
                parent[GlassPieceOpenings.RootOf(parent, triangles[triangleStart + 2])] = rootIndex;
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
                if (GlassPieceOpenings.RootOf(parent, vertexIndex) == pair.Key) reachAlong = System.Math.Max(reachAlong, System.Math.Abs(NoGarbageMath.Dot(NoGarbageMath.Sub(world[vertexIndex], middle), along)));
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
            opening.Width = width + 2f * GlassPieceOpenings.BENT_GLASS_VIEW_PAST_EDGE;
            opening.Height = height + 2f * GlassPieceOpenings.BENT_GLASS_VIEW_PAST_EDGE;
            opening.GlassWidth = width; opening.GlassHeight = height;
            result.Add(opening);
        }
    }
}
