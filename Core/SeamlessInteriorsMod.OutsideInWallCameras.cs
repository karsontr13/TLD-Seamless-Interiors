using Il2Cpp;
using Il2CppInterop.Runtime.InteropTypes.Arrays;
using MelonLoader;
using System.Collections.Generic;
using UnityEngine;

namespace SeamlessInteriors
{
    public partial class SeamlessInteriorsMod
    {
        // ─── ONE CAMERA PER WALL FOR THE VIEWS INTO A ROOM, TOO ───
        //
        // The views out of a parked room draw a wall's windows with one camera (WallCameras.cs). The
        // views in did not, and from outside the hangar 25 panes wanted a view while the limit of 10
        // gave one to 10 and left 15 on the dark backing (owner, 2026-09-26: "Many of the outside-in
        // cameras aren't rendering"). This is the same scheme turned round:
        //
        // - A pane's camera stands where the player's eye lands when it is carried from the building
        //   into the room (RenderOutsideInPane): the room window's offset, the room's own axes, and
        //   the fit across and up. That carry is one affine map per pane. Panes whose maps agree, to
        //   tighter allowances than the views out (2 cm sideways and up, 5 cm along the view, and
        //   the fits within 1 percent), share one camera.
        // - That camera is the player's lens with the map folded into its view matrix, narrowed to
        //   the screen rectangle round the group's visible panes. Each pane is a grid whose texture
        //   coordinates are its points' screen positions, so the picture lines up with every hole.
        // - Drawn in the postfix on vp_FPSCamera.LateUpdate, after the zoom, like the views out; the
        //   mod's tick only hands the group a slot. Rendered by hand, like every view in, inside the
        //   room's own ambient.
        // - The per-pane camera cut its picture at the pane, so nothing between the eye and the room
        //   window was ever drawn. The group camera draws from the eye, so the room's pieces standing
        //   wholly outside its windows (on the viewer's side of the glass) are switched off while it
        //   renders. The room's walls are seen from behind from there and draw nothing.
        // - A pane alone in its group keeps the per-pane camera, as it does looking out. A failed
        //   group camera leaves its panes on the backing, never on the per-pane cameras, and the
        //   failure is logged once. OutsideInWallCameras off brings the per-pane cameras back at once.

        private const float OUTSIDE_IN_WALL_SAME_FIT = 0.01f;
        // TIGHTER THAN THE VIEWS OUT, because a view in shows the room's own window frame right behind
        // the building's, so an eye in the wrong place shows as a frame beside a frame. With the views
        // out's 10 cm and 25 cm, the hangar's eight front doors, on four staggered planes, shared one
        // camera whose eye stood up to 9.8 cm from where a door's own would; up close and zoomed the
        // room's frames stood visibly off the doors', and gone with each door on its own camera
        // (owner, 2026-09-26: "The interior frames are obvious", then, per door, "Yeah that looks
        // great"). At 2 cm and 5 cm the hangar keeps 8 wall cameras, the long sides mostly whole.
        // LIVE LEVERS, in meters, so the old and new allowances can be compared at one standing spot
        // (0.10 and 0.25 are the views out's). A change regroups every building on its next frame.
        internal static float OutsideInWallSameAcross = 0.02f;
        internal static float OutsideInWallSameAlong = 0.05f;

        // THE PICTURE STARTS AT THE NEAREST GLASS, a cut square to the gaze at the closest point of the
        // group's visible panes, so the room's pieces reaching out past its windows are not drawn,
        // as the per-pane camera, whose picture starts at its own pane, never drew them. The hangar's
        // front doors are thick: paired on one camera, 0+35 and 36+40 "look bad from off-angle" while
        // 37, 38, 39 and 41 on their own "look great from any angle" (owner, 2026-09-26), with the
        // pairs' eyes within 0.9 cm of their own. Only the near distance moves, so the far edge and
        // the depth of what is drawn are the player's (the turned cut, rejected for the views out,
        // moved the far edge). A lever for the owner's A/B: false = from the eye, as before.
        internal static bool OutsideInWallCutAtGlass = true;

        // ─── THE PLANE CAMERA: ONE CAMERA LOOKING SQUARE AT A PLANE, THE DEFAULT SINCE 2026-09-26 ───
        //
        // The owner's plan from the start, one camera per plane, taken literally. It is the per-pane
        // camera he tuned (RenderOutsideInPane) stretched over the rectangle round every visible pane
        // of the group: the eye carried into the room by the group's map, the camera looking along the
        // room's facing, and an off-axis frustum whose near plane IS the plane, so the picture starts
        // on the glass at any angle and the room's frames in front of it are never drawn. Each pane is
        // a four-corner quad on its own glass taking its own part of the rectangle; with the near plane
        // on the plane, the picture is linear in the plane's coordinates, so no grid is needed.
        //
        // Why it replaced the screen-aligned camera for the views in: that camera draws from the eye,
        // and a cut square to the gaze cannot follow a plane seen at an angle; at X 137.11, Z -637.88
        // its cut stood at 6.72 m while pane 35's glass was 9.44 m out along the gaze, and the room's
        // thick door frames showed on 35 and 0 (owner: "35/0 show visible interior frames", 0926-25).
        // Drawn in the mod's tick, like the per-pane camera. The known cost: seen at a steep angle,
        // the far end of a long plane gets more texels than it needs; sized, as the per-pane camera
        // is, from the rectangle's on-screen footprint. Rollback: OutsideInWallMode = 1.
        internal static int OutsideInWallMode = 0;     // 0 plane camera, 1 screen-aligned (a1ffc65 to 6712d91)

        // ─── GROUPS MADE BY HAND, PER BUILDING (BuildingWindowOverride.ViewInGroups) ───
        //
        // A building's row may force panes onto one camera that the rules would split, with room
        // objects to switch off while it renders. Such a group is drawn by the screen-aligned camera
        // whatever OutsideInWallMode says, in the late postfix after the zoom, from the mean of its
        // panes' eyes, with no per-pane correction (see the row's comment for why). The hangar's
        // front: one camera for eight doors in place of seven (2026-09-26). Live lever; a change
        // regroups every building on its next frame. False = the rules alone, as before.
        internal static bool OutsideInHandGroups = true;
        private static readonly List<MeshRenderer> s_OutsideInPlaneShown = new List<MeshRenderer>();
        private static readonly List<int> s_OutsideInPlaneOnScreen = new List<int>();

        // Called at the top of the tick's drawing: last frame's plane-camera quads off.
        private static void BeginOutsideInPlaneFrame()
        {
            for (int index = 0; index < s_OutsideInPlaneShown.Count; index++) if (s_OutsideInPlaneShown[index] != null) s_OutsideInPlaneShown[index].enabled = false;
            s_OutsideInPlaneShown.Clear();
        }

        private static OutsideInWallGrid EnsureOutsideInPlaneQuad(OutsideInBuilding outsideInBuilding, int index)
        {
            var grid = outsideInBuilding.WallGrids[index];
            if (grid != null && grid.Quad != null && grid.Plain) return grid;
            if (grid != null)
            {
                if (grid.Mesh != null) Object.Destroy(grid.Mesh);
                if (grid.Quad != null) Object.Destroy(grid.Quad);
            }
            grid = new OutsideInWallGrid { Plain = true };
            grid.Mesh = new Mesh();
            grid.Mesh.vertices = new Vector3[4];
            grid.Mesh.uv = new Vector2[4];
            grid.Mesh.triangles = new int[] { 0, 1, 2, 0, 2, 3 };
            grid.Mesh.MarkDynamic();
            grid.Quad = new GameObject("SI_OutsideInPlaneQuad");
            grid.Quad.layer = WINDOW_PORTAL_QUAD_LAYER;
            grid.Quad.AddComponent<MeshFilter>().sharedMesh = grid.Mesh;
            grid.Renderer = grid.Quad.AddComponent<MeshRenderer>();
            grid.Renderer.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            grid.Renderer.receiveShadows = false;
            grid.Renderer.motionVectorGenerationMode = MotionVectorGenerationMode.Object;
            grid.Renderer.enabled = false;
            outsideInBuilding.WallGrids[index] = grid;
            return grid;
        }

        // Draws the group into the slot now. False when nothing of it is on screen.
        private static bool RenderOutsideInPlaneGroup(OutsideInBuilding outsideInBuilding, OutsideInWallGroup group, int slot, Camera main, Vector3 eye)
        {
            // The plane's frame: the first member's. Members stand within WallSamePlane of it.
            var reference = OutsideInViewOf(outsideInBuilding.Apertures[group.Members[0]]);
            Vector3 right = reference.Right, up = reference.Up, outward = reference.Outward;
            float recess = Mathf.Max(OutsideInWindowRecess, 0f);
            Vector3 origin = reference.Center - outward * recess;

            float minimumRight = float.MaxValue, maximumRight = float.MinValue, minimumUp = float.MaxValue, maximumUp = float.MinValue;
            s_OutsideInPlaneOnScreen.Clear();
            foreach (int memberIndex in group.Members)
            {
                var shellAperture = OutsideInViewOf(outsideInBuilding.Apertures[memberIndex]);
                if (Vector3.Dot(eye - shellAperture.Center, shellAperture.Outward) <= OUTSIDE_IN_MINIMUM_EYE_DISTANCE) continue;
                if (!OutsideInPaneOnScreen(shellAperture)) continue;
                s_OutsideInPlaneOnScreen.Add(memberIndex);
                for (int pointIndex = 0; pointIndex < s_WindowPortalPoly.Count; pointIndex++)
                {
                    Vector3 offset = s_WindowPortalPoly[pointIndex] - origin;
                    float rightCoordinate = Vector3.Dot(offset, right), upCoordinate = Vector3.Dot(offset, up);
                    if (rightCoordinate < minimumRight) minimumRight = rightCoordinate; if (rightCoordinate > maximumRight) maximumRight = rightCoordinate;
                    if (upCoordinate < minimumUp) minimumUp = upCoordinate; if (upCoordinate > maximumUp) maximumUp = upCoordinate;
                }
            }
            if (s_OutsideInPlaneOnScreen.Count == 0 || maximumRight - minimumRight < 0.005f || maximumUp - minimumUp < 0.005f) return false;
            float marginRight = Mathf.Max((maximumRight - minimumRight) * OUTSIDE_IN_SUBRECT_MARGIN, OUTSIDE_IN_SUBRECT_MARGIN_FLOOR);
            float marginUp = Mathf.Max((maximumUp - minimumUp) * OUTSIDE_IN_SUBRECT_MARGIN, OUTSIDE_IN_SUBRECT_MARGIN_FLOOR);
            minimumRight -= marginRight; maximumRight += marginRight; minimumUp -= marginUp; maximumUp += marginUp;

            Vector3 firstPoint = origin + right * minimumRight + up * minimumUp, secondPoint = origin + right * maximumRight + up * minimumUp, thirdPoint = origin + right * minimumRight + up * maximumUp;
            Vector3 firstVector = firstPoint - eye, secondVector = secondPoint - eye, thirdVector = thirdPoint - eye;
            Vector3 forward = -outward;
            float near = Vector3.Dot(firstVector, forward);
            if (near <= OUTSIDE_IN_MINIMUM_EYE_DISTANCE) return false;

            int width, height;
            ComputeWindowPortalPixelSize(firstPoint, secondPoint, thirdPoint, main, out width, out height);
            if (!EnsureOutsideInSlot(slot, main, width, height)) return false;
            var slotQuad = s_OutsideInQuads[slot];
            if (slotQuad != null) { var meshRenderer = slotQuad.GetComponent<MeshRenderer>(); if (meshRenderer != null) meshRenderer.enabled = false; }

            // Exactly RenderOutsideInPane's frustum and carry, over the group's rectangle.
            float fitAcross = group.FitAcross, fitUp = group.FitUp;
            float left = Vector3.Dot(right, firstVector) * fitAcross, rightExtent = Vector3.Dot(right, secondVector) * fitAcross;
            float bottom = Vector3.Dot(up, firstVector) * fitUp, top = Vector3.Dot(up, thirdVector) * fitUp;
            Camera camera = s_OutsideInCams[slot];
            camera.ResetWorldToCameraMatrix();
            camera.transform.position = group.BuildingToRoom.MultiplyPoint3x4(eye);
            camera.transform.rotation = Quaternion.LookRotation(-reference.RoomOutward, Vector3.up);
            camera.nearClipPlane = near;
            camera.farClipPlane = OUTSIDE_IN_FAR_CLIP;
            camera.fieldOfView = s_FrustumCapturedLate ? s_LateFieldOfView : main.fieldOfView;
            camera.aspect = (rightExtent - left) / (top - bottom);
            camera.projectionMatrix = Matrix4x4.Frustum(left, rightExtent, bottom, top, near, OUTSIDE_IN_FAR_CLIP);
            TellTaaHowViewMoves(camera, main, group.BuildingToRoom.inverse);   // see ViewMotionVectors.cs

            // Each visible pane: a quad on its own glass taking its part of the rectangle.
            float rightSpan = maximumRight - minimumRight, upSpan = maximumUp - minimumUp;
            foreach (int memberIndex in s_OutsideInPlaneOnScreen)
            {
                var shellAperture = OutsideInViewOf(outsideInBuilding.Apertures[memberIndex]);
                var quad = EnsureOutsideInPlaneQuad(outsideInBuilding, memberIndex);
                Vector3 otherThirdPoint = shellAperture.Center - shellAperture.Outward * recess;
                Vector3 otherFirstPoint = otherThirdPoint - shellAperture.Right * (shellAperture.Width * 0.5f) - shellAperture.Up * (shellAperture.Height * 0.5f);
                Vector3 otherSecondPoint = otherFirstPoint + shellAperture.Right * shellAperture.Width, fourthPoint = otherFirstPoint + shellAperture.Up * shellAperture.Height, topRightPoint = otherSecondPoint + shellAperture.Up * shellAperture.Height;
                System.Func<Vector3, Vector2> textureCoordinateOf = point => new Vector2((Vector3.Dot(point - origin, right) - minimumRight) / rightSpan, (Vector3.Dot(point - origin, up) - minimumUp) / upSpan);
                quad.Mesh.vertices = new Vector3[] { otherFirstPoint, fourthPoint, topRightPoint, otherSecondPoint };
                quad.Mesh.uv = new Vector2[] { textureCoordinateOf(otherFirstPoint), textureCoordinateOf(fourthPoint), textureCoordinateOf(topRightPoint), textureCoordinateOf(otherSecondPoint) };
                quad.Mesh.RecalculateBounds();
                ApplyViewFade(quad.Renderer, slot, OutsideInPaneLevel(outsideInBuilding, memberIndex));
                quad.Renderer.enabled = true;
                s_OutsideInPlaneShown.Add(quad.Renderer);
                TellTaaWhichSheet(camera, quad.Renderer);
            }

            var savedMode = RenderSettings.ambientMode;
            var savedLight = RenderSettings.ambientLight;
            try
            {
                SwitchOffForViewIn(OutsideInBackdrops(outsideInBuilding), s_OutsideInWallSwitchedOff);
                ApplyOutsideInAmbient(outsideInBuilding);
                camera.cullingMask = 1 << outsideInBuilding.Layer;
                camera.Render();
            }
            finally
            {
                RenderSettings.ambientMode = savedMode; RenderSettings.ambientLight = savedLight; RestoreOutsideInLightingStrength();
                SwitchBackOn(s_OutsideInWallSwitchedOff);
            }
            return true;
        }
        private const float OUTSIDE_IN_WALL_HIDE_REACH = 40f;

        private static MelonPreferences_Entry<bool> s_PrefOutsideInWallCameras;

        private sealed class OutsideInWallGroup
        {
            public readonly List<int> Members = new List<int>();
            public Matrix4x4 BuildingToRoom;          // the carry, averaged over the members
            public Vector3 RoomOutward;
            public int ClaimedFrame = -1;
            public List<Renderer> Hidden;             // built on first draw, from the room's relayered renderers
            public float FitAcross = 1f, FitUp = 1f;  // the members' fits, averaged (they agree within 1%)
            public bool ScreenAligned;                // drawn by the screen-aligned camera in the postfix, whatever the mode
            public string[] HideByName;               // a hand-made group's room objects to switch off while it renders
            public OutsideInHandGroup HandRow;        // the row entry a hand-made group came from, or null
            public Renderer ClearOn;                  // the nearest copy whose materials are cleared while it renders, or null
            public int[] ClearSlots;                  // ClearOn's material slots drawn transparent while it renders
        }

        private sealed class OutsideInWallGrid
        {
            public GameObject Quad;
            public MeshRenderer Renderer;
            public bool Plain;                        // a four-corner quad for the plane camera, not a grid
            public Mesh Mesh;
            public float[] VertexXs, VertexYs, VertexZs, UVF;
            public Il2CppStructArray<Vector2> TextureCoordinates;
        }

        private static bool s_OutsideInWallFaulted;
        private static int s_OutsideInWallFrame = -1;
        private static OutsideInBuilding[] s_OutsideInSlotWallBuilding;
        private static int[] s_OutsideInSlotWallGroup;
        private static readonly List<MeshRenderer> s_OutsideInWallShown = new List<MeshRenderer>();
        private static readonly List<Renderer> s_OutsideInWallSwitchedOff = new List<Renderer>();
        private static readonly List<int> s_OutsideInWallOnScreen = new List<int>();

        private static bool OutsideInWallCamerasWanted()
        {
            return s_PrefOutsideInWallCameras != null && s_PrefOutsideInWallCameras.Value;
        }

        // A pane as its camera sees it: its view rectangle, everything toward the viewer. The same
        // three lines RenderOutsideInPane starts with.
        private static ShellAperture OutsideInViewOf(ShellAperture pane)
        {
            pane.Center = pane.ViewCenter; pane.Delta = pane.ViewDelta;
            pane.Width = pane.ViewWidth; pane.Height = pane.ViewHeight;
            pane.Center += pane.Outward * pane.Toward;
            pane.Delta -= pane.Outward * pane.Toward + pane.RoomOutward * pane.Toward;
            return pane;
        }

        // The carry of RenderOutsideInPane as one matrix: a building point p lands in the room at
        // Center + Delta + RoomRight (p-Center).Right fa + up (p-Center).Up fu + RoomOutward (p-Center).Outward.
        private static Matrix4x4 OutsideInBuildingToRoom(ShellAperture shellAperture, out float fitAcross, out float fitUp)
        {
            fitAcross = Mathf.Lerp(1f, shellAperture.FitAcross > 0f ? shellAperture.FitAcross : 1f, OutsideInViewFit);
            fitUp = Mathf.Lerp(1f, shellAperture.FitUp > 0f ? shellAperture.FitUp : 1f, OutsideInViewFit);
            Vector3 roomRightAxis = shellAperture.RoomRight * fitAcross, roomUpAxis = Vector3.up * fitUp, roomOutwardAxis = shellAperture.RoomOutward;
            Vector3 rightDirection = shellAperture.Right, upDirection = shellAperture.Up, outwardDirection = shellAperture.Outward;
            var matrix = Matrix4x4.identity;
            matrix.m00 = roomRightAxis.x * rightDirection.x + roomUpAxis.x * upDirection.x + roomOutwardAxis.x * outwardDirection.x; matrix.m01 = roomRightAxis.x * rightDirection.y + roomUpAxis.x * upDirection.y + roomOutwardAxis.x * outwardDirection.y; matrix.m02 = roomRightAxis.x * rightDirection.z + roomUpAxis.x * upDirection.z + roomOutwardAxis.x * outwardDirection.z;
            matrix.m10 = roomRightAxis.y * rightDirection.x + roomUpAxis.y * upDirection.x + roomOutwardAxis.y * outwardDirection.x; matrix.m11 = roomRightAxis.y * rightDirection.y + roomUpAxis.y * upDirection.y + roomOutwardAxis.y * outwardDirection.y; matrix.m12 = roomRightAxis.y * rightDirection.z + roomUpAxis.y * upDirection.z + roomOutwardAxis.y * outwardDirection.z;
            matrix.m20 = roomRightAxis.z * rightDirection.x + roomUpAxis.z * upDirection.x + roomOutwardAxis.z * outwardDirection.x; matrix.m21 = roomRightAxis.z * rightDirection.y + roomUpAxis.z * upDirection.y + roomOutwardAxis.z * outwardDirection.y; matrix.m22 = roomRightAxis.z * rightDirection.z + roomUpAxis.z * upDirection.z + roomOutwardAxis.z * outwardDirection.z;
            Vector3 apertureCenter = shellAperture.Center;
            Vector3 mappedCenter = new Vector3(matrix.m00 * apertureCenter.x + matrix.m01 * apertureCenter.y + matrix.m02 * apertureCenter.z, matrix.m10 * apertureCenter.x + matrix.m11 * apertureCenter.y + matrix.m12 * apertureCenter.z, matrix.m20 * apertureCenter.x + matrix.m21 * apertureCenter.y + matrix.m22 * apertureCenter.z);
            Vector3 translation = apertureCenter + shellAperture.Delta - mappedCenter;
            matrix.m03 = translation.x; matrix.m13 = translation.y; matrix.m23 = translation.z;
            return matrix;
        }

        // ─── SETUP, PER BUILDING, ON FIRST NEED ───

        private static void EnsureOutsideInWallGroups(OutsideInBuilding outsideInBuilding)
        {
            if (outsideInBuilding.WallGroups != null && outsideInBuilding.WallBuiltFit == OutsideInViewFit && outsideInBuilding.WallBuiltToward == OutsideInViewTowardViewer
                && outsideInBuilding.WallBuiltPaired == outsideInBuilding.PairedCount && outsideInBuilding.WallBuiltCount == outsideInBuilding.Apertures.Count
                && outsideInBuilding.WallBuiltAcross == OutsideInWallSameAcross && outsideInBuilding.WallBuiltAlong == OutsideInWallSameAlong
                && outsideInBuilding.WallBuiltPlane == WallSamePlane && outsideInBuilding.WallBuiltSorted == WallGroupingSorted && outsideInBuilding.WallBuiltHand == OutsideInHandGroups) return;
            DestroyOutsideInWall(outsideInBuilding);

            int apertureCount = outsideInBuilding.Apertures.Count;
            outsideInBuilding.WallGroups = new List<OutsideInWallGroup>();
            outsideInBuilding.ApertureWallGroup = new int[apertureCount];
            outsideInBuilding.WallGrids = new OutsideInWallGrid[apertureCount];
            var maps = new Matrix4x4[apertureCount];
            var fits = new Vector2[apertureCount];
            var views = new ShellAperture[apertureCount];
            var valid = new bool[apertureCount];
            for (int index = 0; index < apertureCount; index++)
            {
                outsideInBuilding.ApertureWallGroup[index] = -1;
                var pane = outsideInBuilding.Apertures[index];
                // A window that is not a rectangle keeps its own camera: a wall camera draws one flat
                // rectangle over the whole group, with no outline to cut it to (ShapedViews.cs).
                if (!pane.Paired || pane.ViewFollows >= 0 || pane.Outline != null) continue;
                valid[index] = true;
                views[index] = OutsideInViewOf(pane);
                float viewFitAcross, viewFitUp;
                maps[index] = OutsideInBuildingToRoom(views[index], out viewFitAcross, out viewFitUp);
                fits[index] = new Vector2(viewFitAcross, viewFitUp);
            }
            // The building's hand-made groups first; the rules then group what is left.
            int handMade = 0;
            BuildingWindowOverride row;
            string shellName = outsideInBuilding.Instance != null && outsideInBuilding.Instance.Config != null ? outsideInBuilding.Instance.Config.ExteriorShellPrefabName : null;
            if (OutsideInHandGroups && TryGetBuildingWindowOverride(shellName, out row) && row.ViewInGroups != null)
            {
                foreach (var hand in row.ViewInGroups)
                {
                    if (hand == null || hand.Panes == null) continue;
                    var group = new OutsideInWallGroup { ScreenAligned = true, HideByName = hand.HideWhileRendering ?? new string[0], HandRow = hand };
                    foreach (int apertureIndex in hand.Panes)
                    {
                        if (apertureIndex < 0 || apertureIndex >= apertureCount || !valid[apertureIndex] || outsideInBuilding.ApertureWallGroup[apertureIndex] >= 0) continue;
                        if (group.Members.Count == 0) group.RoomOutward = views[apertureIndex].RoomOutward;
                        group.Members.Add(apertureIndex);
                        outsideInBuilding.ApertureWallGroup[apertureIndex] = outsideInBuilding.WallGroups.Count;
                    }
                    if (group.Members.Count == 0) continue;
                    outsideInBuilding.WallGroups.Add(group);
                    handMade++;
                }
            }

            var groupingOrder = WallGroupingOrder(apertureCount, index => valid[index] && outsideInBuilding.ApertureWallGroup[index] < 0, index => views[index].Outward, index => Vector3.Dot(views[index].Center, views[index].Outward),
                                                  index => new Vector3(maps[index].m03, maps[index].m13, maps[index].m23));
            foreach (int index in groupingOrder)
            {
                float fitAcross = fits[index].x, fitUp = fits[index].y;
                int home = -1;
                for (int groupIndex = 0; groupIndex < outsideInBuilding.WallGroups.Count && home < 0; groupIndex++)
                {
                    var group = outsideInBuilding.WallGroups[groupIndex];
                    if (group.HideByName != null) continue;       // hand-made: its members are fixed
                    bool agrees = true;
                    for (int deepIndex = 0; deepIndex < group.Members.Count && agrees; deepIndex++)
                    {
                        int otherIndex = group.Members[deepIndex];
                        if (Vector3.Dot(views[otherIndex].Outward, views[index].Outward) < WALL_SAME_FACING
                            || Vector3.Dot(views[otherIndex].RoomOutward, views[index].RoomOutward) < WALL_SAME_FACING
                            || Mathf.Abs(fits[otherIndex].x - fitAcross) > OUTSIDE_IN_WALL_SAME_FIT || Mathf.Abs(fits[otherIndex].y - fitUp) > OUTSIDE_IN_WALL_SAME_FIT) { agrees = false; break; }
                        // One plane (WallSamePlane, WallCameras.cs), then one eye.
                        if (Mathf.Abs(Vector3.Dot(views[otherIndex].Center - views[index].Center, views[index].Outward)) > WallSamePlane) { agrees = false; break; }
                        // With the same map, the eye lands this far apart in the room.
                        Vector3 apart = new Vector3(maps[otherIndex].m03 - maps[index].m03, maps[otherIndex].m13 - maps[index].m13, maps[otherIndex].m23 - maps[index].m23);
                        float along = Vector3.Dot(apart, views[index].RoomOutward);
                        agrees = Mathf.Abs(along) <= OutsideInWallSameAlong
                              && (apart - views[index].RoomOutward * along).magnitude <= OutsideInWallSameAcross;
                    }
                    if (agrees) home = groupIndex;
                }
                if (home < 0)
                {
                    outsideInBuilding.WallGroups.Add(new OutsideInWallGroup { RoomOutward = views[index].RoomOutward });
                    home = outsideInBuilding.WallGroups.Count - 1;
                }
                outsideInBuilding.WallGroups[home].Members.Add(index);
                outsideInBuilding.ApertureWallGroup[index] = home;
            }

            int grouped = 0, alone = 0;
            var report = new System.Text.StringBuilder();
            for (int groupIndex = 0; groupIndex < outsideInBuilding.WallGroups.Count; groupIndex++)
            {
                var group = outsideInBuilding.WallGroups[groupIndex];
                // Averaged field by field: the members agree to within the allowances above.
                var mean = Matrix4x4.identity;
                float memberWeight = 1f / group.Members.Count;
                mean.m00 = 0f; mean.m11 = 0f; mean.m22 = 0f;
                foreach (int memberIndex in group.Members)
                {
                    var memberMap = maps[memberIndex];
                    mean.m00 += memberMap.m00 * memberWeight; mean.m01 += memberMap.m01 * memberWeight; mean.m02 += memberMap.m02 * memberWeight; mean.m03 += memberMap.m03 * memberWeight;
                    mean.m10 += memberMap.m10 * memberWeight; mean.m11 += memberMap.m11 * memberWeight; mean.m12 += memberMap.m12 * memberWeight; mean.m13 += memberMap.m13 * memberWeight;
                    mean.m20 += memberMap.m20 * memberWeight; mean.m21 += memberMap.m21 * memberWeight; mean.m22 += memberMap.m22 * memberWeight; mean.m23 += memberMap.m23 * memberWeight;
                }
                group.BuildingToRoom = mean;
                group.FitAcross = 0f; group.FitUp = 0f;
                foreach (int memberIndex in group.Members) { group.FitAcross += fits[memberIndex].x * memberWeight; group.FitUp += fits[memberIndex].y * memberWeight; }
                if (group.Members.Count > 1) { grouped++; report.Append(grouped).Append(": ").Append(string.Join(",", group.Members)).Append(group.HideByName != null ? " (by hand, screen camera); " : "; "); }
                else alone++;
            }
            outsideInBuilding.WallBuiltFit = OutsideInViewFit; outsideInBuilding.WallBuiltToward = OutsideInViewTowardViewer;
            outsideInBuilding.WallBuiltPaired = outsideInBuilding.PairedCount; outsideInBuilding.WallBuiltCount = apertureCount;
            outsideInBuilding.WallBuiltAcross = OutsideInWallSameAcross; outsideInBuilding.WallBuiltAlong = OutsideInWallSameAlong; outsideInBuilding.WallBuiltPlane = WallSamePlane; outsideInBuilding.WallBuiltSorted = WallGroupingSorted;
            outsideInBuilding.WallBuiltHand = OutsideInHandGroups;
            ModLogger.Info($"[WALL-CAMERA-IN] {outsideInBuilding.InstanceId}: views into the room from outside: {grouped} wall cameras for grouped panes, {alone} panes alone on their own camera ({handMade} by hand from the building's row; allowance {OutsideInWallSameAcross * 100f:F1} cm sideways, {OutsideInWallSameAlong * 100f:F1} cm along, plane {WallSamePlane * 100f:F1} cm, {(WallGroupingSorted ? "sorted" : "by index")}; {(OutsideInWallMode == 0 ? "plane cameras" : "screen-aligned cameras, cut at the glass " + (OutsideInWallCutAtGlass ? "on" : "off"))}). Groups (pane numbers): {report}");
        }

        private static void DestroyOutsideInWall(OutsideInBuilding outsideInBuilding)
        {
            if (outsideInBuilding == null) return;
            if (outsideInBuilding.WallGrids != null)
                foreach (var grid in outsideInBuilding.WallGrids)
                {
                    if (grid == null) continue;
                    if (grid.Mesh != null) Object.Destroy(grid.Mesh);
                    if (grid.Quad != null) Object.Destroy(grid.Quad);
                }
            outsideInBuilding.WallGrids = null;
            outsideInBuilding.WallGroups = null;
            outsideInBuilding.ApertureWallGroup = null;
            outsideInBuilding.Backdrops = null;
            // A room given back and borrowed again starts its views from nothing.
            outsideInBuilding.PaneLevel.Clear(); outsideInBuilding.PaneDrawnFrame.Clear(); outsideInBuilding.PaneWanted.Clear(); outsideInBuilding.PaneDrawnLastFrame.Clear();
        }

        // The same perspective with its near distance moved, far kept. Left as it was if the matrix is
        // not a plain perspective one or the new near would not be nearer than the far.
        private static Matrix4x4 WithNearDistance(Matrix4x4 proj, float near, float minimumNear)
        {
            if (Mathf.Abs(proj.m32 + 1f) > 1e-4f || Mathf.Abs(proj.m33) > 1e-4f) return proj;
            float depthScale = proj.m22, depthOffset = proj.m23;
            if (Mathf.Abs(depthScale - 1f) < 1e-6f || Mathf.Abs(depthScale + 1f) < 1e-6f) return proj;
            float oldNear = depthOffset / (depthScale - 1f), far = depthOffset / (depthScale + 1f);
            if (oldNear <= 0f || far <= oldNear) return proj;
            near = Mathf.Max(near, minimumNear);
            if (near >= far * 0.5f) return proj;
            proj.m22 = -(far + near) / (far - near);
            proj.m23 = -2f * far * near / (far - near);
            return proj;
        }

        // ─── A WINDOW'S FAR-AWAY MODEL MUST NOT COVER ITS VIEW ───
        //
        // The mod hides the painted glass of the building's window models, but only on the model it
        // measured, the detailed one. From about 45 m the game swaps a window for its far-away model,
        // whose glass is untouched and stands over the view: at the hangar panes 25 and 26 at 47 and
        // 50 m and five more past 66 m showed the vanilla window while their wall camera drew them
        // (2026-09-26). His rule: a wall camera's panes are not dropped by distance. So while the
        // building's cameras are on, each window model is held at its detailed version, and let go
        // the moment they switch off, when the far-away model's painted glass is what the building
        // should show again: held past the camera range, the pin left the hole with nothing in it
        // and the inside of the shell showing through (owner, the same day). Only a model whose
        // detailed version is the renderer the mod hides is held.
        private static void PinOutsideInWindowModels(OutsideInBuilding outsideInBuilding, bool pin)
        {
            if (!pin)
            {
                if (outsideInBuilding.PinnedWindowModels == null) return;
                foreach (var group in outsideInBuilding.PinnedWindowModels) if (group != null) group.ForceLOD(-1);
                outsideInBuilding.PinnedWindowModels = null;
                return;
            }
            if (outsideInBuilding.PinnedWindowModels != null || outsideInBuilding.PaneRenderers.Count == 0) return;
            outsideInBuilding.PinnedWindowModels = new List<LODGroup>();
            var seen = new HashSet<int>();
            foreach (var pane in outsideInBuilding.PaneRenderers)
            {
                if (pane == null) continue;
                var group = pane.GetComponentInParent<LODGroup>();
                if (group == null || !seen.Add(group.GetInstanceID())) continue;
                var lods = group.GetLODs();
                if (lods.Length < 2) continue;
                bool detailed = false;
                foreach (var renderer in lods[0].renderers) if (renderer != null && renderer.GetInstanceID() == pane.GetInstanceID()) { detailed = true; break; }
                if (!detailed) continue;
                group.ForceLOD(0);
                outsideInBuilding.PinnedWindowModels.Add(group);
            }
        }

        // ─── THE ROOM'S PAINTED OUTSIDE IS NOT DRAWN INTO A VIEW IN ───
        //
        // Every room carries a glowing sheet of "daylight" just outside its windows, so they look
        // bright from inside; it wears a material of the GLB_GlowExt family (BACKDROP_MATERIAL_PREFIX,
        // the same rule the window finder uses). Seen from outside at a steep angle, it showed as
        // bright white strips between the room window's bars: at the hangar with the per-pane and the
        // wall cameras alike, and gone with the two STR_AF_Hangar_Interior_Side_Window_Glow_Prefab
        // switched off (owner, 2026-09-26: "White is gone"). Switched off only while a view-in camera
        // renders, so the room keeps it for everything else.
        private static List<Renderer> OutsideInBackdrops(OutsideInBuilding outsideInBuilding)
        {
            if (outsideInBuilding.Backdrops != null) return outsideInBuilding.Backdrops;
            outsideInBuilding.Backdrops = new List<Renderer>();
            for (int index = 0; index < outsideInBuilding.Relayered.Count; index++)
            {
                var renderer = outsideInBuilding.Relayered[index];
                if (renderer == null) continue;
                var materials = renderer.sharedMaterials;
                for (int deepIndex = 0; deepIndex < materials.Length; deepIndex++)
                {
                    var material = materials[deepIndex];
                    if (material == null || !material.name.StartsWith(BACKDROP_MATERIAL_PREFIX)) continue;
                    outsideInBuilding.Backdrops.Add(renderer);
                    break;
                }
            }
            return outsideInBuilding.Backdrops;
        }

        // Switches off the enabled ones and remembers them in `off`, for SwitchBackOn.
        private static void SwitchOffForViewIn(List<Renderer> renderers, List<Renderer> off)
        {
            if (renderers == null) return;
            for (int index = 0; index < renderers.Count; index++)
            {
                var renderer = renderers[index];
                if (renderer != null && renderer.enabled) { renderer.enabled = false; off.Add(renderer); }
            }
        }

        private static void SwitchBackOn(List<Renderer> off)
        {
            for (int index = 0; index < off.Count; index++) if (off[index] != null) off[index].enabled = true;
            off.Clear();
        }

        private static OutsideInWallGrid EnsureOutsideInWallGrid(OutsideInBuilding outsideInBuilding, int index, ShellAperture shellAperture)
        {
            var grid = outsideInBuilding.WallGrids[index];
            if (grid != null && grid.Quad != null && !grid.Plain) return grid;
            if (grid != null)
            {
                if (grid.Mesh != null) Object.Destroy(grid.Mesh);
                if (grid.Quad != null) Object.Destroy(grid.Quad);
            }
            grid = new OutsideInWallGrid();
            // The pane's plane, exactly where RenderOutsideInPane puts its quad (recess is 0).
            float recess = Mathf.Max(OutsideInWindowRecess, 0f);
            Vector3 planeCenter = shellAperture.Center - shellAperture.Outward * recess;
            Vector3 corner = planeCenter - shellAperture.Right * (shellAperture.Width * 0.5f) - shellAperture.Up * (shellAperture.Height * 0.5f);
            grid.Mesh = BuildScreenGridMesh(corner, shellAperture.Right * shellAperture.Width, shellAperture.Up * shellAperture.Height, out grid.VertexXs, out grid.VertexYs, out grid.VertexZs, out grid.TextureCoordinates);
            grid.UVF = new float[grid.VertexXs.Length * 2];

            grid.Quad = new GameObject("SI_OutsideInWallGrid");
            grid.Quad.layer = WINDOW_PORTAL_QUAD_LAYER;
            grid.Quad.AddComponent<MeshFilter>().sharedMesh = grid.Mesh;
            grid.Renderer = grid.Quad.AddComponent<MeshRenderer>();
            grid.Renderer.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            grid.Renderer.receiveShadows = false;
            grid.Renderer.motionVectorGenerationMode = MotionVectorGenerationMode.Object;   // see EnsureOutsideInSlot
            grid.Renderer.enabled = false;
            outsideInBuilding.WallGrids[index] = grid;
            return grid;
        }

        // A hand-made group's room objects, by name: the name itself or one of its "(n)" clones.
        private static void FindOutsideInWallHiddenByName(OutsideInBuilding outsideInBuilding, OutsideInWallGroup group)
        {
            group.Hidden = new List<Renderer>();
            if (group.HideByName == null) return;
            for (int index = 0; index < outsideInBuilding.Relayered.Count; index++)
            {
                var renderer = outsideInBuilding.Relayered[index];
                if (renderer == null) continue;
                string name = renderer.gameObject.name;
                foreach (var wanted in group.HideByName)
                {
                    if (string.IsNullOrEmpty(wanted)) continue;
                    if (IsNameOrClone(name, wanted)) { group.Hidden.Add(renderer); break; }
                }
            }
            FindNearestCopyPieces(outsideInBuilding, group);
        }

        private static bool IsNameOrClone(string name, string wanted)
        {
            return name == wanted || (name.StartsWith(wanted) && name.Length > wanted.Length + 2 && name[wanted.Length] == ' ' && name[wanted.Length + 1] == '(');
        }

        // The hand-made group's NearestCopyOf: of the room pieces with that name (or its "(n)" copies),
        // the one whose middle is nearest the middle of the group's room glass. Its named children join
        // the group's hidden list; its named materials become slots cleared while the group renders.
        // The hangar's sides, 2026-09-27: each side's copy of STR_AF_Hangar_Interior_Side_Prefab,
        // whose window frames are its material GLB_MetalRed_A01 alone (all 1496 of that material's
        // triangles lie within 30 cm of a side window; LOG-2026-09-27 0927-06).
        private static void FindNearestCopyPieces(OutsideInBuilding outsideInBuilding, OutsideInWallGroup group)
        {
            group.ClearOn = null; group.ClearSlots = null;
            var hand = group.HandRow;
            if (hand == null || string.IsNullOrEmpty(hand.NearestCopyOf)) return;

            Vector3 glass = Vector3.zero; int counted = 0;
            foreach (int memberIndex in group.Members)
                if (memberIndex < outsideInBuilding.ApertureOpenings.Count) { glass += outsideInBuilding.ApertureOpenings[memberIndex].GlassCenter; counted++; }
            if (counted == 0) return;
            glass /= counted;

            Renderer copy = null; float best = float.MaxValue;
            for (int index = 0; index < outsideInBuilding.Relayered.Count; index++)
            {
                var renderer = outsideInBuilding.Relayered[index];
                if (renderer == null || !IsNameOrClone(renderer.gameObject.name, hand.NearestCopyOf)) continue;
                float squaredDistance = (renderer.bounds.center - glass).sqrMagnitude;
                if (squaredDistance < best) { best = squaredDistance; copy = renderer; }
            }
            if (copy == null)
            {
                ModLogger.Info($"[WALL-CAMERA-IN] {outsideInBuilding.InstanceId}: the room piece '{hand.NearestCopyOf}' was not found, so its frames will not be hidden.");
                return;
            }

            int children = 0;
            if (hand.NearestCopyHideChildren != null)
                for (int index = 0; index < outsideInBuilding.Relayered.Count; index++)
                {
                    var renderer = outsideInBuilding.Relayered[index];
                    if (renderer == null || renderer.transform.parent != copy.transform) continue;
                    foreach (var wanted in hand.NearestCopyHideChildren)
                        if (!string.IsNullOrEmpty(wanted) && IsNameOrClone(renderer.gameObject.name, wanted)) { group.Hidden.Add(renderer); children++; break; }
                }

            var slots = new List<int>();
            if (hand.NearestCopyClearMaterials != null)
            {
                var materials = copy.sharedMaterials;
                for (int slotIndex = 0; slotIndex < materials.Length; slotIndex++)
                {
                    if (materials[slotIndex] == null) continue;
                    foreach (var wanted in hand.NearestCopyClearMaterials)
                        if (!string.IsNullOrEmpty(wanted) && IsNameOrClone(materials[slotIndex].name, wanted)) { slots.Add(slotIndex); break; }
                }
            }
            if (slots.Count > 0 && outsideInBuilding.HiddenPaneMaterial != null) { group.ClearOn = copy; group.ClearSlots = slots.ToArray(); }
            ModLogger.Info($"[WALL-CAMERA-IN] {outsideInBuilding.InstanceId}: hand-made group ({string.Join(",", group.Members)}): nearest copy {copy.gameObject.name}, {children} of its pieces switched off and {(group.ClearOn != null ? slots.Count : 0)} of its materials drawn clear while it renders{(slots.Count > 0 && outsideInBuilding.HiddenPaneMaterial == null ? " (NOT cleared: the transparent material is missing)" : "")}.");
        }

        // Draws ClearOn with its ClearSlots transparent; returns what to put back, or null.
        private static Il2CppReferenceArray<Material> ClearNearestCopy(OutsideInBuilding outsideInBuilding, OutsideInWallGroup group)
        {
            if (group.ClearOn == null || group.ClearSlots == null || outsideInBuilding.HiddenPaneMaterial == null) return null;
            var saved = group.ClearOn.sharedMaterials;
            var swapped = new Material[saved.Length];
            for (int slotIndex = 0; slotIndex < saved.Length; slotIndex++) swapped[slotIndex] = saved[slotIndex];
            foreach (int slot in group.ClearSlots) if (slot < swapped.Length) swapped[slot] = outsideInBuilding.HiddenPaneMaterial;
            group.ClearOn.sharedMaterials = swapped;
            return saved;
        }

        // The room's pieces standing wholly on the viewer's side of any member's room window, near it.
        // KNOWN TO MISS A TURNED ROOM: Renderer.bounds is a world-axis box, and at the hangar (turned
        // about 30 degrees) every door object's box straddles its glass by meters while all of its
        // vertices stand in front of it (0926-28). A hand-made group names its objects instead.
        private static void FindOutsideInWallHidden(OutsideInBuilding outsideInBuilding, OutsideInWallGroup group)
        {
            group.Hidden = new List<Renderer>();
            Vector3 outward = group.RoomOutward;
            for (int index = 0; index < outsideInBuilding.Relayered.Count; index++)
            {
                var renderer = outsideInBuilding.Relayered[index];
                if (renderer == null) continue;
                Bounds bounds = renderer.bounds;
                float ext = Mathf.Abs(bounds.extents.x * outward.x) + Mathf.Abs(bounds.extents.y * outward.y) + Mathf.Abs(bounds.extents.z * outward.z);
                foreach (int memberIndex in group.Members)
                {
                    var shellAperture = OutsideInViewOf(outsideInBuilding.Apertures[memberIndex]);
                    Vector3 glass = shellAperture.Center + shellAperture.Delta;
                    if (Vector3.Dot(bounds.center - glass, outward) - ext <= 0.05f) continue;
                    if ((bounds.center - glass).magnitude > OUTSIDE_IN_WALL_HIDE_REACH) continue;
                    group.Hidden.Add(renderer);
                    break;
                }
            }
        }

        // ─── EVERY FRAME, IN THE MOD'S TICK: WHICH GROUPS GET A SLOT ───

        private static void BeginOutsideInWallFrame()
        {
            if (s_OutsideInSlotWallBuilding == null || s_OutsideInSlotWallBuilding.Length != s_OutsideInSlotCount)
            {
                s_OutsideInSlotWallBuilding = new OutsideInBuilding[s_OutsideInSlotCount];
                s_OutsideInSlotWallGroup = new int[s_OutsideInSlotCount];
            }
            for (int deepIndex = 0; deepIndex < s_OutsideInSlotWallGroup.Length; deepIndex++) { s_OutsideInSlotWallBuilding[deepIndex] = null; s_OutsideInSlotWallGroup[deepIndex] = -1; }
            s_OutsideInWallFrame = Time.frameCount;
        }

        // 1: the pane's group took this slot. 0: the pane is in a group but takes no slot (its group
        // has one already, or it is off screen, or the group cameras have failed). -1: not grouped,
        // the per-pane camera draws it.
        private static int ClaimOutsideInWallSlot(OutsideInBuilding outsideInBuilding, int index, int slot, bool wanted)
        {
            EnsureOutsideInWallGroups(outsideInBuilding);
            int groupIndex = outsideInBuilding.ApertureWallGroup[index];
            if (groupIndex < 0) return -1;
            var group = outsideInBuilding.WallGroups[groupIndex];
            if (group.Members.Count < 2) return -1;
            if (s_OutsideInWallFaulted || group.ClaimedFrame == Time.frameCount) return 0;
            if (!OutsideInPaneOnScreen(OutsideInViewOf(outsideInBuilding.Apertures[index]))) return 0;

            group.ClaimedFrame = Time.frameCount;
            HideOutsideInSlot(slot);
            s_OutsideInSlotWallBuilding[slot] = outsideInBuilding;
            s_OutsideInSlotWallGroup[slot] = groupIndex;
            // The group fades as one: every member takes the claiming pane's level and wish.
            float level = OutsideInPaneLevel(outsideInBuilding, index);
            while (outsideInBuilding.PaneLevel.Count < outsideInBuilding.Apertures.Count) outsideInBuilding.PaneLevel.Add(0f);
            foreach (int memberIndex in group.Members)
            {
                if (memberIndex < outsideInBuilding.WasDrawn.Count) outsideInBuilding.WasDrawn[memberIndex] = true;
                MarkOutsideInPaneDrawn(outsideInBuilding, memberIndex, wanted);
                outsideInBuilding.PaneLevel[memberIndex] = level;
            }
            if (OutsideInWallMode == 0 && !group.ScreenAligned)
            {
                // The plane camera draws now, in the tick, as the per-pane camera does; the late
                // postfix has nothing to do for this slot. A hand-made group is screen-aligned
                // whatever the mode and is drawn in the postfix instead.
                s_OutsideInSlotWallGroup[slot] = -1;
                s_OutsideInSlotWallBuilding[slot] = null;
                Camera main = GameManager.GetMainCamera();
                if (main != null) RenderOutsideInPlaneGroup(outsideInBuilding, group, slot, main, main.transform.position);
            }
            return 1;
        }

        // Leaves the visible part of the pane in s_WindowPortalPoly.
        private static bool OutsideInPaneOnScreen(ShellAperture shellAperture)
        {
            float recess = Mathf.Max(OutsideInWindowRecess, 0f);
            Vector3 planeCenter = shellAperture.Center - shellAperture.Outward * recess;
            Vector3 firstPoint = planeCenter - shellAperture.Right * (shellAperture.Width * 0.5f) - shellAperture.Up * (shellAperture.Height * 0.5f);
            s_WindowPortalPoly.Clear();
            s_WindowPortalPoly.Add(firstPoint);
            s_WindowPortalPoly.Add(firstPoint + shellAperture.Right * shellAperture.Width);
            s_WindowPortalPoly.Add(firstPoint + shellAperture.Right * shellAperture.Width + shellAperture.Up * shellAperture.Height);
            s_WindowPortalPoly.Add(firstPoint + shellAperture.Up * shellAperture.Height);
            for (int index = 0; index < s_WindowPortalPlanes.Length; index++)
            {
                ClipWindowPortalPolygon(s_WindowPortalPoly, s_WindowPortalPolyB, s_WindowPortalPlanes[index]);
                s_WindowPortalPoly.Clear();
                for (int deepIndex = 0; deepIndex < s_WindowPortalPolyB.Count; deepIndex++) s_WindowPortalPoly.Add(s_WindowPortalPolyB[deepIndex]);
                if (s_WindowPortalPoly.Count == 0) return false;
            }
            return s_WindowPortalPoly.Count >= 3;
        }

        // ─── EVERY FRAME, FROM THE POSTFIX ON vp_FPSCamera.LateUpdate: DRAW THEM ───

        internal static void TickOutsideInWallCameras()
        {
            // Last frame's grids off first, whatever happens below.
            for (int index = 0; index < s_OutsideInWallShown.Count; index++) if (s_OutsideInWallShown[index] != null) s_OutsideInWallShown[index].enabled = false;
            s_OutsideInWallShown.Clear();

            if (s_OutsideInWallFaulted || s_OutsideInWallFrame != Time.frameCount || s_OutsideInCams == null || s_OutsideInSlotWallGroup == null) return;
            var bound = s_OutsideIn;
            try
            {
                for (int slot = 0; slot < s_OutsideInSlotWallGroup.Length && slot < s_OutsideInSlotCount; slot++)
                {
                    var outsideInBuilding = s_OutsideInSlotWallBuilding[slot];
                    int groupIndex = s_OutsideInSlotWallGroup[slot];
                    if (outsideInBuilding == null || groupIndex < 0 || !outsideInBuilding.Borrowed || outsideInBuilding.WallGroups == null || groupIndex >= outsideInBuilding.WallGroups.Count || !s_OutsideInBuildings.Contains(outsideInBuilding)) continue;
                    BindOutsideIn(outsideInBuilding);
                    DrawOutsideInWallGroup(outsideInBuilding, outsideInBuilding.WallGroups[groupIndex], slot);
                }
            }
            catch (System.Exception exception)
            {
                s_OutsideInWallFaulted = true;
                for (int index = 0; index < s_OutsideInWallShown.Count; index++) if (s_OutsideInWallShown[index] != null) s_OutsideInWallShown[index].enabled = false;
                s_OutsideInWallShown.Clear();
                ModLogger.Warning($"[WALL-CAMERA-IN] The wall cameras for the views into rooms failed and are off until the game is restarted; those windows show the dark backing: {exception}");
            }
            finally { BindOutsideIn(bound); }
        }

        private static void DrawOutsideInWallGroup(OutsideInBuilding outsideInBuilding, OutsideInWallGroup group, int slot)
        {
            Camera main = GameManager.GetMainCamera();
            if (main == null) return;
            Vector3 eye = main.transform.position;
            Matrix4x4 view = main.worldToCameraMatrix, proj = main.projectionMatrix;
            Matrix4x4 viewProjection = proj * view;
            int screenWidth = Screen.width, screenHeight = Screen.height;

            // The screen rectangle round the members on screen.
            float minimumScreenX = float.MaxValue, maximumScreenX = float.MinValue, minimumScreenY = float.MaxValue, maximumScreenY = float.MinValue;
            s_OutsideInWallOnScreen.Clear();
            float nearestGlass = float.MaxValue;     // depth along the gaze of the nearest visible glass
            foreach (int memberIndex in group.Members)
            {
                var shellAperture = OutsideInViewOf(outsideInBuilding.Apertures[memberIndex]);
                if (Vector3.Dot(eye - shellAperture.Center, shellAperture.Outward) <= OUTSIDE_IN_MINIMUM_EYE_DISTANCE) continue;
                if (!OutsideInPaneOnScreen(shellAperture)) continue;
                s_OutsideInWallOnScreen.Add(memberIndex);
                for (int pointIndex = 0; pointIndex < s_WindowPortalPoly.Count; pointIndex++)
                {
                    Vector3 point = s_WindowPortalPoly[pointIndex];
                    Vector4 clip = viewProjection * new Vector4(point.x, point.y, point.z, 1f);
                    if (clip.w > 1e-5f && clip.w < nearestGlass) nearestGlass = clip.w;
                    if (clip.w <= 1e-5f) continue;
                    float screenX = (clip.x / clip.w * 0.5f + 0.5f) * screenWidth, screenY = (clip.y / clip.w * 0.5f + 0.5f) * screenHeight;
                    if (screenX < minimumScreenX) minimumScreenX = screenX; if (screenX > maximumScreenX) maximumScreenX = screenX;
                    if (screenY < minimumScreenY) minimumScreenY = screenY; if (screenY > maximumScreenY) maximumScreenY = screenY;
                }
            }
            if (s_OutsideInWallOnScreen.Count == 0 || maximumScreenX <= minimumScreenX || maximumScreenY <= minimumScreenY) return;

            int pixelLeft = Mathf.Max(0, Mathf.FloorToInt(minimumScreenX) - WALL_SCREEN_MARGIN), pixelBottom = Mathf.Max(0, Mathf.FloorToInt(minimumScreenY) - WALL_SCREEN_MARGIN);
            int pixelRight = Mathf.Min(screenWidth, Mathf.CeilToInt(maximumScreenX) + WALL_SCREEN_MARGIN), pixelTop = Mathf.Min(screenHeight, Mathf.CeilToInt(maximumScreenY) + WALL_SCREEN_MARGIN);
            if (pixelRight <= pixelLeft || pixelTop <= pixelBottom) return;

            var current = s_OutsideInTargets[slot];
            int textureWidth = WallTargetSize(pixelRight - pixelLeft, current != null ? current.width : 0);
            int textureHeight = WallTargetSize(pixelTop - pixelBottom, current != null ? current.height : 0);
            if (!EnsureOutsideInSlot(slot, main, textureWidth, textureHeight)) return;
            Camera camera = s_OutsideInCams[slot];
            var slotQuad = s_OutsideInQuads[slot];
            if (slotQuad != null) { var meshRenderer = slotQuad.GetComponent<MeshRenderer>(); if (meshRenderer != null) meshRenderer.enabled = false; }

            float clipLeft = pixelLeft / (float)screenWidth * 2f - 1f, clipRight = (pixelLeft + textureWidth) / (float)screenWidth * 2f - 1f;
            float clipBottom = pixelBottom / (float)screenHeight * 2f - 1f, clipTop = (pixelBottom + textureHeight) / (float)screenHeight * 2f - 1f;
            Matrix4x4 narrow = Matrix4x4.identity;
            narrow.m00 = 2f / (clipRight - clipLeft); narrow.m03 = -(clipLeft + clipRight) / (clipRight - clipLeft);
            narrow.m11 = 2f / (clipTop - clipBottom); narrow.m13 = -(clipBottom + clipTop) / (clipTop - clipBottom);

            Matrix4x4 map = group.BuildingToRoom;
            Vector3 roomEye = map.MultiplyPoint3x4(eye);
            Vector3 roomForward = map.MultiplyVector(main.transform.forward), roomUp = map.MultiplyVector(main.transform.up);
            camera.transform.SetPositionAndRotation(roomEye, Quaternion.LookRotation(roomForward, roomUp));
            // ORDER MATTERS: these reset an explicit projection matrix, so they go first.
            camera.fieldOfView = s_FrustumCapturedLate ? s_LateFieldOfView : main.fieldOfView;
            camera.aspect = main.aspect;
            camera.nearClipPlane = main.nearClipPlane;
            camera.farClipPlane = OUTSIDE_IN_FAR_CLIP;
            camera.worldToCameraMatrix = view * map.inverse;
            camera.projectionMatrix = narrow * (OutsideInWallCutAtGlass ? WithNearDistance(proj, nearestGlass - 0.005f, main.nearClipPlane) : proj);
            TellTaaHowViewMoves(camera, main, map.inverse);   // see ViewMotionVectors.cs

            foreach (int memberIndex in s_OutsideInWallOnScreen)
            {
                var grid = EnsureOutsideInWallGrid(outsideInBuilding, memberIndex, OutsideInViewOf(outsideInBuilding.Apertures[memberIndex]));
                WriteScreenGridUVs(grid.VertexXs, grid.VertexYs, grid.VertexZs, grid.UVF, grid.TextureCoordinates, viewProjection, screenWidth, screenHeight, pixelLeft, pixelBottom, textureWidth, textureHeight);
                grid.Mesh.uv = grid.TextureCoordinates;
                ApplyViewFade(grid.Renderer, slot, OutsideInPaneLevel(outsideInBuilding, memberIndex));
                grid.Renderer.enabled = true;
                s_OutsideInWallShown.Add(grid.Renderer);
                TellTaaWhichSheet(camera, grid.Renderer);
            }

            if (group.Hidden == null) { if (group.HideByName != null) FindOutsideInWallHiddenByName(outsideInBuilding, group); else FindOutsideInWallHidden(outsideInBuilding, group); }
            s_OutsideInWallSwitchedOff.Clear();
            var savedMode = RenderSettings.ambientMode;
            var savedLight = RenderSettings.ambientLight;
            Il2CppReferenceArray<Material> clearedFrom = null;
            try
            {
                SwitchOffForViewIn(group.Hidden, s_OutsideInWallSwitchedOff);
                SwitchOffForViewIn(OutsideInBackdrops(outsideInBuilding), s_OutsideInWallSwitchedOff);
                clearedFrom = ClearNearestCopy(outsideInBuilding, group);
                ApplyOutsideInAmbient(outsideInBuilding);
                camera.cullingMask = 1 << outsideInBuilding.Layer;
                camera.Render();
            }
            finally
            {
                RenderSettings.ambientMode = savedMode; RenderSettings.ambientLight = savedLight; RestoreOutsideInLightingStrength();
                if (clearedFrom != null && group.ClearOn != null) group.ClearOn.sharedMaterials = clearedFrom;
                SwitchBackOn(s_OutsideInWallSwitchedOff);
            }
        }
    }
}
