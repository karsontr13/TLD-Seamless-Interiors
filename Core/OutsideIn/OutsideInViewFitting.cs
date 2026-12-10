using Il2Cpp;
using MelonLoader;
using System.Collections.Generic;
using UnityEngine;

namespace SeamlessInteriors
{
    // Where the picture of a room stands behind each building window.
    internal static class OutsideInViewFitting
    {
        // Where in the room a view from outside starts (OutsideInCutMode): 0 at the room window's PortalCenter, 1 at the outer face of the room's own frame measured per window (default), 2 behind the frame.
        private static int OutsideInCutMode = 1;

        // How far the picture reaches past the hole on every side, in meters, and what the fit is multiplied by (under 1 draws the room larger); levers are WindowFitDev.ViewPastHoleCm and ViewZoomPercent.
        private static float OutsideInViewPastHole = 0.015f;

        // THE 97% IS THE FARMHOUSE'S ALONE: its row in BuildingWindowOverrides.cs carries it, and this
        // lever multiplies whatever the building's row says (1 = as the row says).
        private static float OutsideInViewZoom = 1f;

        // The picture stands this far in front of the building's glass and the room comes that far toward the viewer with it; the frost and dark backing go with the picture.
        internal static float OutsideInViewTowardViewer = 0.01f;

        // The picture plane of one window: its own row value, else its building's, else the global above.
        // Meters. Worked out when the windows are fitted and kept on the window (ShellAperture.Toward).
        internal static float PicturePlaneFor(string shellName, int window)
        {
            BuildingWindowOverride row;
            if (!string.IsNullOrEmpty(shellName) && BuildingWindowOverrides.TryGetBuildingWindowOverride(shellName, out row))
            {
                if (row.PicturePlaneCentimetersByWindow != null && window >= 0 && window < row.PicturePlaneCentimetersByWindow.Length && !float.IsNaN(row.PicturePlaneCentimetersByWindow[window]))
                    return row.PicturePlaneCentimetersByWindow[window] * 0.01f;
                if (!float.IsNaN(row.PicturePlaneCentimeters)) return row.PicturePlaneCentimeters * 0.01f;
            }
            return OutsideInViewTowardViewer;
        }

        private static bool OutsideInCutBehindRoomFrame { get { return OutsideInCutMode == 2; } }

        private const float ROOM_FRAME_FACE_CLEARED_BY = 0.001f;

        internal static bool s_OutsideInRebuildAsked;

        private const float ROOM_FRAME_RIM = 0.12f;

        private const float ROOM_FRAME_DEEPEST = 0.30f;

        private const float ROOM_FRAME_CLEARED_BY = 0.003f;

        // The point in the room a view from outside is taken from: where along the wall it starts (RoomPointAlongTheWall), then for a hand-set window slid sideways and up in the room.
        internal static Vector3 RoomPointBehindPane(InteriorWindowOpening opening, string shellName, int window)
        {
            Vector3 point = RoomPointAlongTheWall(opening, shellName, window);
            WindowFit thisWindow;
            if (window >= 0 && WindowFitReader.TryGetWindowFit(shellName, window, out thisWindow) && (thisWindow.RoomRightCentimeters != 0f || thisWindow.RoomUpCentimeters != 0f))
                point += opening.Right * (thisWindow.RoomRightCentimeters * 0.01f) + opening.Up * (thisWindow.RoomUpCentimeters * 0.01f);
            return point;
        }

        private static Vector3 RoomPointAlongTheWall(InteriorWindowOpening opening, string shellName, int window)
        {
            // A start set by hand wins over anything measured: this window's own (WindowFit.ViewStartCentimeters) first, then the building's (s_BuildingWindowOverrides).
            WindowFit thisWindow;
            if (window >= 0 && WindowFitReader.TryGetWindowFit(shellName, window, out thisWindow) && thisWindow.HasViewStart)
                return opening.GlassCenter + opening.Outward * (thisWindow.ViewStartCentimeters * 0.01f);

            BuildingWindowOverride byHand;
            if (BuildingWindowOverrides.TryGetBuildingWindowOverride(shellName, out byHand) && !float.IsNaN(byHand.ViewFromOutsideStartsCentimeters))
                return opening.GlassCenter + opening.Outward * (byHand.ViewFromOutsideStartsCentimeters * 0.01f);

            // A band strip knows its frame's depth from the frame's box: the view starts 15 cm past a frame inside the glass, and at the glass where the frame stands outside it.
            if (opening.FrameDepthKnown)
                return opening.GlassCenter - opening.Outward * (opening.FrameDepthIntoRoom > -TableWindowOpenings.BAND_VIEW_PAST_INBOARD_FRAME ? opening.FrameDepthIntoRoom + TableWindowOpenings.BAND_VIEW_PAST_INBOARD_FRAME : 0f);

            float reach;
            if (OutsideInCutMode == 2 && TryMeasureRoomFrameReach(opening, true, out reach))
                return opening.GlassCenter - opening.Outward * (reach + ROOM_FRAME_CLEARED_BY);

            // A bent glass keeps its own plane (BENT_GLASS_VIEW_OUTSIDE_GLASS), since round a bend the corner posts reach further out than the panes' own frames.
            if (OutsideInCutMode == 1 && opening.Companions == null && TryMeasureRoomFrameReach(opening, false, out reach))
            {
                Vector3 onGlass = opening.PortalCenter - opening.Outward * Vector3.Dot(opening.PortalCenter - opening.GlassCenter, opening.Outward);
                return onGlass + opening.Outward * (reach + ROOM_FRAME_FACE_CLEARED_BY);
            }
            return opening.PortalCenter;
        }

        // How far the window's own frame reaches from its glass, in meters: INTO the room, or OUT of it
        // toward the yard.
        private static bool TryMeasureRoomFrameReach(InteriorWindowOpening opening, bool intoRoom, out float inner)
        {
            inner = 0f;
            if (opening.PaneRoot == null) return false;

            var parts = new List<Renderer>(opening.PaneRoot.GetComponentsInChildren<Renderer>(true));
            if (opening.Companions != null) parts.AddRange(opening.Companions);

            float halfWidth = (opening.GlassWidth > 0.01f ? opening.GlassWidth : opening.Width) * 0.5f;
            float halfHeight = (opening.GlassHeight > 0.01f ? opening.GlassHeight : opening.Height) * 0.5f;
            bool any = false;

            for (int partIndex = 0; partIndex < parts.Count; partIndex++)
            {
                var renderer = parts[partIndex] as MeshRenderer;
                if (renderer == null) continue;
                string materialName = renderer.sharedMaterial != null ? renderer.sharedMaterial.name : string.Empty;
                string objectName = renderer.gameObject.name;
                if (objectName.StartsWith("SeamlessInteriors_", System.StringComparison.Ordinal)) continue;
                if (WindowOpenings.MatchesWindowRole(0, objectName, materialName) || WindowOpenings.MatchesWindowRole(1, objectName, materialName) || WindowOpenings.MatchesWindowRole(3, objectName, materialName)) continue;
                if (materialName.IndexOf("FrostedGlass", System.StringComparison.Ordinal) >= 0) continue;
                if (renderer.shadowCastingMode == UnityEngine.Rendering.ShadowCastingMode.ShadowsOnly) continue;

                var filter = renderer.GetComponent<MeshFilter>();
                if (filter == null || filter.sharedMesh == null || !filter.sharedMesh.isReadable) continue;
                Vector3[] vertices = filter.sharedMesh.vertices;
                Transform transform = renderer.transform;
                for (int innerIndex = 0; innerIndex < vertices.Length; innerIndex++)
                {
                    Vector3 cornerOffset = transform.TransformPoint(vertices[innerIndex]) - opening.GlassCenter;
                    float across = Mathf.Abs(Vector3.Dot(cornerOffset, opening.Right)), up = Mathf.Abs(Vector3.Dot(cornerOffset, opening.Up));
                    // Round the opening's rim only: a sill board or a shelf further off is not the frame.
                    if (across > halfWidth + ROOM_FRAME_RIM || up > halfHeight + ROOM_FRAME_RIM) continue;
                    if (across < halfWidth - ROOM_FRAME_RIM && up < halfHeight - ROOM_FRAME_RIM) continue;
                    float into = intoRoom ? -Vector3.Dot(cornerOffset, opening.Outward) : Vector3.Dot(cornerOffset, opening.Outward);
                    if (into < 0f || into > ROOM_FRAME_DEEPEST) continue;
                    if (into > inner) inner = into;
                    any = true;
                }
            }
            return any && inner > 0.005f;
        }

        // One view for a double window: a real pair whose room window is much wider than its pane plus an unpaired pane in the same wall share one camera spanning both; frost, backing and snow stay per pane.
        internal const float DOUBLE_WINDOW_ROOM_WIDER_BY = 1.4f;

        internal const float DOUBLE_WINDOW_SAME_PLANE = 0.05f;

        internal const float DOUBLE_WINDOW_WIDTH_AGREES_WITHIN = 0.30f;

        // A pretend window's view moved by hand: the same three levers as a room window, from where the view would otherwise start.
        private static Vector3 PretendWindowHandMove(string shellName, int window, Vector3 roomOutward)
        {
            WindowFit fit;
            if (string.IsNullOrEmpty(shellName) || !WindowFitReader.TryGetWindowFit(shellName, window, out fit)) return Vector3.zero;
            Vector3 right = Vector3.Cross(Vector3.up, roomOutward).normalized;
            Vector3 move = right * (fit.RoomRightCentimeters * 0.01f) + Vector3.up * (fit.RoomUpCentimeters * 0.01f);
            if (fit.HasViewStart) move += roomOutward * (fit.ViewStartCentimeters * 0.01f);
            return move;
        }

        internal static void AssignOutsideInViews(string instanceId)
        {
            string viewsShellName = OutsideInPortals.s_OutsideInInstance != null && OutsideInPortals.s_OutsideInInstance.Config != null ? OutsideInPortals.s_OutsideInInstance.Config.ExteriorShellPrefabName : null;
            int count = OutsideInPortals.s_OutsideInApertures.Count;
            for (int apertureIndex = 0; apertureIndex < count; apertureIndex++)
            {
                var pane = OutsideInPortals.s_OutsideInApertures[apertureIndex];
                pane.ViewCenter = pane.Center; pane.ViewDelta = pane.Delta;
                if (pane.Paired && pane.Pretend) pane.ViewDelta += PretendWindowHandMove(viewsShellName, apertureIndex, pane.RoomOutward);
                pane.ViewWidth = pane.Width; pane.ViewHeight = pane.Height;
                pane.ViewFollows = -1;
                OutsideInPortals.s_OutsideInApertures[apertureIndex] = pane;
            }

            string doubles = JoinDoubleWindows(count, viewsShellName);

            // The fit of each view to its room window. The room window's size is its GLASS as measured,
            // not a view widened to meet a neighbor at a bend.
            string fits = "";
            for (int apertureIndex = 0; apertureIndex < count; apertureIndex++)
            {
                var pane = OutsideInPortals.s_OutsideInApertures[apertureIndex];
                pane.FitAcross = 1f; pane.FitUp = 1f;
                if (pane.Paired && !pane.Pretend && pane.ViewFollows < 0 && apertureIndex < OutsideInPortals.s_OutsideInApertureOpenings.Count)
                {
                    var opening = OutsideInPortals.s_OutsideInApertureOpenings[apertureIndex];
                    float roomWidth = opening.GlassWidth > 0.01f ? opening.GlassWidth : opening.Width;
                    float roomHeight = opening.GlassHeight > 0.01f ? opening.GlassHeight : opening.Height;
                    if (roomWidth > 0.01f && roomHeight > 0.01f && pane.ViewWidth > 0.01f && pane.ViewHeight > 0.01f)
                    {
                        pane.FitAcross = Mathf.Clamp(roomWidth / pane.ViewWidth, 0.5f, 2f);
                        pane.FitUp = Mathf.Clamp(roomHeight / pane.ViewHeight, 0.5f, 2f);
                        float startsAt = -Vector3.Dot(RoomPointBehindPane(opening, viewsShellName, apertureIndex) - opening.GlassCenter, opening.Outward);
                        fits += $"{apertureIndex}: {pane.FitAcross * 100f:F0}x{pane.FitUp * 100f:F0} @{startsAt * 100f:F1}  ";
                    }
                }
                // The room a little larger than the plain fit and the picture larger than the hole, so slanted views see the room's own frame instead of the dark backing.
                float roomSize = OutsideInViewZoom;
                BuildingWindowOverride sizeRow;
                if (BuildingWindowOverrides.TryGetBuildingWindowOverride(viewsShellName, out sizeRow) && !float.IsNaN(sizeRow.ViewRoomSizePercent))
                    roomSize *= sizeRow.ViewRoomSizePercent / 100f;
                pane.FitAcross *= roomSize; pane.FitUp *= roomSize;
                // The room stretched inside the hole by hand, where its window is a different shape
                // from the building's. See WindowFit.RoomTallerPercent.
                WindowFit stretch;
                if (WindowFitReader.TryGetWindowFit(viewsShellName, apertureIndex, out stretch))
                {
                    if (stretch.RoomWiderPercent > -90f) pane.FitAcross /= 1f + stretch.RoomWiderPercent / 100f;
                    if (stretch.RoomTallerPercent > -90f) pane.FitUp /= 1f + stretch.RoomTallerPercent / 100f;
                }
                if (pane.Paired && pane.ViewFollows < 0)
                {
                    pane.ViewWidth += 2f * OutsideInViewPastHole;
                    pane.ViewHeight += 2f * OutsideInViewPastHole;
                }
                OutsideInPortals.s_OutsideInApertures[apertureIndex] = pane;
            }
            if (fits.Length > 0 && ModLogger.IsVerbose)
                ModLogger.Info($"[OUTSIDE-IN] {instanceId}: what each view would be scaled by for the room's window to fill the building's, percent across x up (the lever stands at {OutsideInPortals.OutsideInViewFit * 100f:F0}% of that), and @ how many cm INSIDE the room's glass the view starts (negative = outside it; cut mode {OutsideInCutMode}: 0 as found, 1 at the room frame's outer face, 2 behind the frame): {fits}");

            if (doubles.Length > 0 && ModLogger.IsVerbose)
                ModLogger.Info($"[OUTSIDE-IN] {instanceId}: double windows share one view (window+its neighbor): {doubles}. One wide window in the room, two panes and a post between them outside.");
        }

        // Lets one view cover two building windows that share one wide room window.
        private static string JoinDoubleWindows(int count, string viewsShellName)
        {
            string doubles = "";
            for (int apertureIndex = 0; apertureIndex < count; apertureIndex++)
            {
                var pane = OutsideInPortals.s_OutsideInApertures[apertureIndex];
                if (!pane.Paired || pane.Pretend || pane.ViewFollows >= 0 || apertureIndex >= OutsideInPortals.s_OutsideInApertureInteriorSize.Count || apertureIndex >= OutsideInPortals.s_OutsideInApertureOpenings.Count) continue;
                float roomWidth = OutsideInPortals.s_OutsideInApertureInteriorSize[apertureIndex].x;
                if (roomWidth < pane.BaseWidth * DOUBLE_WINDOW_ROOM_WIDER_BY) continue;

                int partner = -1; float bestMiss = DOUBLE_WINDOW_WIDTH_AGREES_WITHIN;
                for (int otherApertureIndex = 0; otherApertureIndex < count; otherApertureIndex++)
                {
                    if (otherApertureIndex == apertureIndex) continue;
                    var other = OutsideInPortals.s_OutsideInApertures[otherApertureIndex];
                    if ((other.Paired && !other.Pretend) || other.ViewFollows >= 0) continue;
                    if (Vector3.Dot(other.Outward, pane.Outward) < 0.999f) continue;
                    Vector3 between = other.BaseCenter - pane.BaseCenter;
                    if (Mathf.Abs(Vector3.Dot(between, pane.Outward)) > DOUBLE_WINDOW_SAME_PLANE) continue;
                    if (Mathf.Abs(Vector3.Dot(between, pane.Up)) > DOUBLE_WINDOW_SAME_PLANE) continue;
                    float spacing = Mathf.Abs(Vector3.Dot(between, pane.Right));
                    float miss = Mathf.Abs(spacing + (pane.BaseWidth + other.BaseWidth) * 0.5f - roomWidth);
                    if (miss >= bestMiss) continue;
                    bestMiss = miss; partner = otherApertureIndex;
                }
                if (partner < 0) continue;

                var follower = OutsideInPortals.s_OutsideInApertures[partner];

                // The rectangle over both panes, as they are DRAWN (a hand-set fit included)...
                float acrossOther = Vector3.Dot(follower.Center - pane.Center, pane.Right);
                float left = Mathf.Min(-pane.Width * 0.5f, acrossOther - follower.Width * 0.5f);
                float right = Mathf.Max(pane.Width * 0.5f, acrossOther + follower.Width * 0.5f);
                pane.ViewCenter = pane.Center + pane.Right * ((left + right) * 0.5f);
                pane.ViewWidth = right - left;
                pane.ViewHeight = Mathf.Max(pane.Height, follower.Height);

                // ...and the slide that carries the middle of the two panes AS MEASURED onto the middle
                // of the room's window, which is what a single pane's Delta is for a single window.
                float baseAcrossOther = Vector3.Dot(follower.BaseCenter - pane.BaseCenter, pane.Right);
                float baseLeft = Mathf.Min(-pane.BaseWidth * 0.5f, baseAcrossOther - follower.BaseWidth * 0.5f);
                float baseRight = Mathf.Max(pane.BaseWidth * 0.5f, baseAcrossOther + follower.BaseWidth * 0.5f);
                Vector3 measuredMiddle = pane.BaseCenter + pane.Right * ((baseLeft + baseRight) * 0.5f);
                pane.ViewDelta = RoomPointBehindPane(OutsideInPortals.s_OutsideInApertureOpenings[apertureIndex], viewsShellName, apertureIndex) - measuredMiddle;

                follower.ViewFollows = apertureIndex;
                OutsideInPortals.s_OutsideInApertures[apertureIndex] = pane;
                OutsideInPortals.s_OutsideInApertures[partner] = follower;
                doubles += (doubles.Length > 0 ? ", " : "") + apertureIndex + "+" + partner;
            }
            return doubles;
        }
    }
}
