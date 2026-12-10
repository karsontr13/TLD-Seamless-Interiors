using Il2Cpp;
using MelonLoader;
using System.Collections.Generic;
using UnityEngine;

namespace SeamlessInteriors
{
    internal static class WindowPortals
    {
        // Frost and snow drift seen from inside a room.
        internal static void RegisterPreferences(MelonPreferences_Category category)
        {
            s_PrefInsideOutFrostStrength = category.CreateEntry<float>(
                "WindowFrostStrengthInside", 1f, "Frost Strength Inside",
                "0 to 1. Looking out at a bright snowfield, the same frost needs full strength to read.");
            ShowSnowSlabEntry = category.CreateEntry<bool>(
                "WindowSnowDrift", true, "Snow Drift In Window Frames",
                "Show the drift of snow sitting in a frosted window's frame, from both sides.");
        }

        // Window portals: draws the world from the shell's position onto a quad in each window opening, one Unity-driven camera and one full-resolution render target per slot, created on demand and capped.

        // Quads live on a layer the portal camera does not draw, so a window never renders another window; only objects this mod creates are moved onto it.
        internal const int WINDOW_PORTAL_QUAD_LAYER = 7;

        // Minimum eye-to-opening distance before a portal is drawn. Below this the off-axis
        // frustum degenerates and the near plane swallows the view.
        internal const float WINDOW_PORTAL_MINIMUM_EYE_DISTANCE = 0.05f;

        // Fallback distance outside the shell's glass where the view out starts; the real value is measured per window (MeasureShellFrameRelief).
        internal const float WINDOW_PORTAL_VIEW_STARTS_OUTSIDE_SHELL_GLASS = 0.04f;

        // The view starts this far before the frame's own outer face (negative = before), so that face is never in the plane.
        private const float WINDOW_PORTAL_VIEW_CLEARS_FRAME_BY = -0.0005f;

        // ...but past the casing's own face where nothing is hung on it; if something stands within WINDOW_PORTAL_VIEW_LOOKS_BEYOND_FRAME of the face, the plane goes halfway between the two.
        private const float WINDOW_PORTAL_VIEW_PAST_FRAME_BY = 0.0005f;
        private const float WINDOW_PORTAL_VIEW_LOOKS_BEYOND_FRAME = 0.005f;
        private const float WINDOW_PORTAL_VIEW_LOOKS_BESIDE_PANE = 0.6f;

        // Shared by the per-triangle shell measures, which use NoGarbageMath: Unity's vector math is far too slow there.
        private static Vector3 ShellWindowRight(Vector3 outward)
        {
            return NoGarbageMath.Normalized(NoGarbageMath.Cross(new Vector3(0f, 1f, 0f), NoGarbageMath.Neg(outward)));
        }

        private static Vector3 TriangleMiddle(Vector3 firstPoint, Vector3 secondPoint, Vector3 thirdPoint)
        {
            return new Vector3((firstPoint.x + secondPoint.x + thirdPoint.x) / 3f,
                               (firstPoint.y + secondPoint.y + thirdPoint.y) / 3f,
                               (firstPoint.z + secondPoint.z + thirdPoint.z) / 3f);
        }

        // False for a triangle too thin to have a direction.
        private static bool TryGetTriangleNormal(Vector3 firstPoint, Vector3 secondPoint, Vector3 thirdPoint, out Vector3 normal)
        {
            Vector3 cross = NoGarbageMath.Cross(NoGarbageMath.Sub(secondPoint, firstPoint), NoGarbageMath.Sub(thirdPoint, firstPoint));
            normal = NoGarbageMath.Normalized(cross);
            return NoGarbageMath.SquaredLength(cross) >= 1e-10f;
        }

        // The nearest corner of anything of the shell that stands just beyond the casing's face,
        // in front of the window or beside it; -1 when nothing does.
        private static float MeasureShellNextBeyondFrame(Vector3[] world, int[] triangles, Vector3 center, Vector3 outward, float width, float height, float relief)
        {
            if (world == null || triangles == null) return -1f;

            Vector3 right = ShellWindowRight(outward);
            float halfWidth = width * 0.5f + WINDOW_PORTAL_VIEW_LOOKS_BESIDE_PANE, halfHeight = height * 0.5f + 0.2f;
            float from = relief + 0.0001f, end = relief + WINDOW_PORTAL_VIEW_LOOKS_BEYOND_FRAME;
            float nearest = float.MaxValue;

            for (int index = 0; index + 2 < triangles.Length; index += 3)
            {
                Vector3 firstPoint = NoGarbageMath.Sub(world[triangles[index]], center);
                Vector3 secondPoint = NoGarbageMath.Sub(world[triangles[index + 1]], center);
                Vector3 thirdPoint = NoGarbageMath.Sub(world[triangles[index + 2]], center);
                Vector3 middle = TriangleMiddle(firstPoint, secondPoint, thirdPoint);
                if (System.Math.Abs(NoGarbageMath.Dot(middle, right)) > halfWidth || System.Math.Abs(middle.y) > halfHeight) continue;
                for (int cornerIndex = 0; cornerIndex < 3; cornerIndex++)
                {
                    float proud = NoGarbageMath.Dot(cornerIndex == 0 ? firstPoint : cornerIndex == 1 ? secondPoint : thirdPoint, outward);
                    if (proud > from && proud <= end && proud < nearest) nearest = proud;
                }
            }
            return nearest < float.MaxValue ? nearest : -1f;
        }

        // How far outside the shell's glass each opening's view out starts, by opening.
        internal static readonly List<float> s_WindowPortalViewStart = new List<float>();

        // How far a shell window's frame stands proud of its glass: the proudest outward face within 20 cm of the glass, counted only when at least four faces share its centimetre.
        private const float SHELL_FRAME_SEARCH_SIDE = 0.20f;
        private const float SHELL_FRAME_SEARCH_DEPTH = 0.15f;
        private const int SHELL_FRAME_MINIMUM_FACES = 4;

        private static float MeasureShellFrameRelief(Vector3[] world, int[] triangles, Vector3 center, Vector3 outward, float width, float height)
        {
            if (world == null || triangles == null) return -1f;

            Vector3 right = ShellWindowRight(outward);
            float halfWidth = width * 0.5f + SHELL_FRAME_SEARCH_SIDE;
            float halfHeight = height * 0.5f + SHELL_FRAME_SEARCH_SIDE;

            var facesAtCentimeters = new int[16];
            var proudestAtCentimeters = new float[16];

            for (int index = 0; index + 2 < triangles.Length; index += 3)
            {
                Vector3 firstPoint = world[triangles[index]], secondPoint = world[triangles[index + 1]], thirdPoint = world[triangles[index + 2]];

                Vector3 fromGlass = NoGarbageMath.Sub(TriangleMiddle(firstPoint, secondPoint, thirdPoint), center);
                if (System.Math.Abs(NoGarbageMath.Dot(fromGlass, right)) > halfWidth) continue;
                if (System.Math.Abs(fromGlass.y) > halfHeight) continue;

                float proud = NoGarbageMath.Dot(fromGlass, outward);
                if (proud < 0.003f || proud > SHELL_FRAME_SEARCH_DEPTH) continue;
                if (!TryGetTriangleNormal(firstPoint, secondPoint, thirdPoint, out Vector3 normal)) continue;
                if (NoGarbageMath.Dot(normal, outward) < 0.7f) continue;      // faces looking out of the building

                int centimeterIndex = System.Math.Min((int)(proud * 100f), facesAtCentimeters.Length - 1);
                facesAtCentimeters[centimeterIndex]++;
                if (proud > proudestAtCentimeters[centimeterIndex]) proudestAtCentimeters[centimeterIndex] = proud;
            }

            for (int centimeterIndex = facesAtCentimeters.Length - 1; centimeterIndex >= 0; centimeterIndex--)
                if (facesAtCentimeters[centimeterIndex] >= SHELL_FRAME_MINIMUM_FACES) return proudestAtCentimeters[centimeterIndex];
            return -1f;
        }

        // What is closed over the pane may stand nearer than the frame's face, so the view starts before the frame's face or the nearest inward-looking face over the pane, whichever comes first; -1 when none.
        private const float SHELL_COVER_SEARCH_FROM = 0.035f;
        private const float SHELL_COVER_PANE_SHARE = 0.45f;

        private static float MeasureShellCoverInwardFace(Vector3[] world, int[] triangles, Vector3 center, Vector3 outward, float width, float height, float noFurtherThan)
        {
            if (world == null || triangles == null) return -1f;

            Vector3 right = ShellWindowRight(outward);
            float halfWidth = width * SHELL_COVER_PANE_SHARE;
            float halfHeight = height * SHELL_COVER_PANE_SHARE;
            float nearest = float.MaxValue;

            for (int index = 0; index + 2 < triangles.Length; index += 3)
            {
                Vector3 firstPoint = world[triangles[index]], secondPoint = world[triangles[index + 1]], thirdPoint = world[triangles[index + 2]];

                Vector3 fromGlass = NoGarbageMath.Sub(TriangleMiddle(firstPoint, secondPoint, thirdPoint), center);
                if (System.Math.Abs(NoGarbageMath.Dot(fromGlass, right)) > halfWidth) continue;
                if (System.Math.Abs(fromGlass.y) > halfHeight) continue;

                float proud = System.Math.Min(NoGarbageMath.Dot(NoGarbageMath.Sub(firstPoint, center), outward),
                              System.Math.Min(NoGarbageMath.Dot(NoGarbageMath.Sub(secondPoint, center), outward),
                                              NoGarbageMath.Dot(NoGarbageMath.Sub(thirdPoint, center), outward)));
                if (proud < SHELL_COVER_SEARCH_FROM || proud > noFurtherThan) continue;
                if (!TryGetTriangleNormal(firstPoint, secondPoint, thirdPoint, out Vector3 normal)) continue;
                if (NoGarbageMath.Dot(normal, outward) > -0.7f) continue;     // faces looking INTO the building
                if (proud < nearest) nearest = proud;
            }

            return nearest < float.MaxValue ? nearest : -1f;
        }

        // The far plane is the player's, read every frame, since the game shortens it in bad weather.

        // The quad draws after the alpha-tested foliage (2450) and before the transparent queue (3000), so the window glass and frost draw in front of it.
        internal const int WINDOW_PORTAL_RENDER_QUEUE = 2600;

        // The views out of a room draw after the light absorbers (queue 3001, frost at 3002), since the absorbers would otherwise darken the view with the player's world.
        private const int WINDOW_VIEW_OUT_RENDER_QUEUE = 3001;
        internal const int WINDOW_VIEW_OUT_FROST_QUEUE = 3002;

        // The views' render targets are kept for two minutes after leaving so the next visit does not pay their first-draw cost again.
        private const float WINDOW_TARGETS_KEPT_SECONDS = 120f;
        private static RenderTexture[] s_KeptWindowTargets;
        private static float s_KeptWindowTargetsSince;

        internal static void TickKeptWindowTargets()
        {
            if (s_KeptWindowTargets == null) return;
            if (Time.realtimeSinceStartup - s_KeptWindowTargetsSince < WINDOW_TARGETS_KEPT_SECONDS) return;
            ReleaseKeptWindowTargets();
        }

        private static void ReleaseKeptWindowTargets()
        {
            if (s_KeptWindowTargets == null) return;
            foreach (var target in s_KeptWindowTargets)
            {
                if (target == null) continue;
                target.Release();
                Object.Destroy(target);
            }
            s_KeptWindowTargets = null;
        }

        // Smallest render target edge. Below this a portal costs nothing worth saving and starts
        // to shimmer as it resizes.
        private const int WINDOW_PORTAL_MINIMUM_TARGET = 128;

        // How far past the visible edge of an opening to render, as a fraction of its size.
        private const float WINDOW_PORTAL_SUBRECT_MARGIN = 0.03f;
        // One centimetre. Absolute on purpose: a fraction of the opening is what went wrong.
        private const float WINDOW_PORTAL_SUBRECT_MARGIN_FLOOR = 0.01f;

        // Largest interior-to-exterior pane separation still treated as a pairing; beyond it the building offset is used.
        private const float WINDOW_PORTAL_PAIR_MAXIMUM_DISTANCE = 4f;

        // How much a challenger must beat the incumbent by to take its slot, so the assignment stays stable under sub-centimetre jitter.
        internal const float WINDOW_PORTAL_HYSTERESIS = 1.25f;

        // A slot is one camera, its own full-resolution target and the material that reads it; separate targets because cameras sharing a render texture clear the whole thing.
        internal static Camera[] s_WindowPortalCams;
        internal static RenderTexture[] s_WindowPortalSlotTargets;
        internal static Material[] s_WindowPortalSlotMaterials;
        internal static int s_WindowPortalSlotCount;

        internal static string s_WindowPortalInstanceId = null;
        // The row's RoomGlassKeepsOwnMaterial for the building set up now: its glass is not frosted.
        internal static bool s_WindowPortalKeepsOwnGlass;
        internal static List<InteriorWindowOpening> s_WindowPortalOpenings = new List<InteriorWindowOpening>();
        internal static List<GameObject> s_WindowPortalQuads = new List<GameObject>();
        private static List<int> s_WindowPortalQuadTile = new List<int>();

        // Backdrops this mod switched off, with what they were, so they go back exactly as found.
        private static List<Renderer> s_WindowPortalHiddenBackdrops = new List<Renderer>();

        // And, in a parked room, the backdrops this mod switched ON: renderers it enabled and objects
        // it activated, each put back exactly as found at teardown. See ShowPaintedPanesInParkedRoom.
        private static readonly List<Renderer> s_WindowPortalShownBackdrops = new List<Renderer>();
        private static readonly List<GameObject> s_WindowPortalActivatedBackdrops = new List<GameObject>();

        // Which panes have been cleared of glass and frost, by opening index.
        private static List<bool> s_WindowPaneCleared = new List<bool>();

        // For each interior opening, the index of the shell window it paired with, or -1. That index
        // is the window's identity in the shared cleaned state (see WindowFrostState.cs).
        internal static readonly List<int> s_WindowPortalSpot = new List<int>();

        // For each interior opening, the world direction out of its paired building window, or zero when unpaired.
        internal static readonly List<Vector3> s_WindowPortalWorldOutward = new List<Vector3>();

        // Frost on the glass seen from inside: an uncleared pane shows its glass (with a mod-owned material) and optionally its snow slab, at a strength kept in a preference.
        private static MelonPreferences_Entry<float> s_PrefInsideOutFrostStrength;
        private static float InsideOutFrostStrength
        {
            get { return s_PrefInsideOutFrostStrength != null ? s_PrefInsideOutFrostStrength.Value : 1f; }
            set { if (s_PrefInsideOutFrostStrength != null) s_PrefInsideOutFrostStrength.Value = value; }
        }

        // The 3D snow slab sitting in the outer frame; opaque, so it hides the view where it has geometry; kept in a preference so a tuned value survives the session.
        internal static MelonPreferences_Entry<bool> ShowSnowSlabEntry { get; private set; }
        public static bool InsideOutShowSnowSlab
        {
            get { return ShowSnowSlabEntry != null ? ShowSnowSlabEntry.Value : true; }
            set { if (ShowSnowSlabEntry != null) ShowSnowSlabEntry.Value = value; }
        }

        private static Material s_WindowPortalFrostMaterial;
        private static bool s_WindowPortalSnowSlabApplied = true;
        private static readonly List<Renderer> s_WindowPortalFrostedGlass = new List<Renderer>();
        private static readonly List<Material[]> s_WindowPortalFrostedGlassSaved = new List<Material[]>();

        // The interior's windows are not where the shell's windows are, so each opening has its own delta to its paired exterior pane (from the s_ShellWindows table in ExteriorFireEffects.cs).
        internal static List<Vector3> s_WindowPortalDelta = new List<Vector3>();
        private static int s_WindowPortalPairedCount;

        // Scratch, reused every frame so the per-frame path allocates nothing.
        private static readonly List<int> s_WindowPortalVisible = new List<int>();
        private static readonly List<float> s_WindowPortalPriority = new List<float>();

        // Which openings held a slot last frame, so an incumbent can be given its margin. One
        // entry per opening, not per slot: an opening keeps its claim across a change of slot.
        private static readonly List<bool> s_WindowPortalWasDrawn = new List<bool>();
        internal static readonly Vector4[] s_WindowPortalPlanes = new Vector4[5];
        internal static readonly List<Vector3> s_WindowPortalPoly = new List<Vector3>(16);
        internal static readonly List<Vector3> s_WindowPortalPolyB = new List<Vector3>(16);

        // ─── THE PER-FRAME ENTRY POINT ───

        public static void TickWindowPortals()
        {
            if (SeamlessInteriorsMod.s_PrefEnableWindowPortals == null || !SeamlessInteriorsMod.s_PrefEnableWindowPortals.Value)
            {
                if (s_WindowPortalInstanceId != null) TeardownWindowPortals();
                TickPaintedPanesOnly();
                return;
            }
            if (s_PaintedPanesOnlyId != null) EndPaintedPanesOnly();

            SeamlessInteriorInstance instance = PlayerLocation.IsPlayerInside ? IndoorState.ResolveOccupiedInstance() : null;

            // Every frame: existence by LiveObjectCheck.IsAlive, since Unity's "==" leaves garbage (NoGarbageMath.cs).
            if (instance == null || !ModServices.LiveObjectCheck.IsAlive(instance.MasterInterior) || !ModServices.LiveObjectCheck.IsAlive(instance.ExteriorShell))
            {
                if (s_WindowPortalInstanceId != null) TeardownWindowPortals();
                return;
            }

            string instanceId = instance.Config.ResolvedInstanceId;
            // WindowWallCameras switched while inside: rebuilt next frame the other way, so the two
            // can be compared standing still (see WallCameras.cs).
            if (s_WindowPortalInstanceId == instanceId && s_WindowPortalCams != null && WallCameras.s_WallCamerasActive != WallCameras.WallCamerasWanted(instance))
            {
                TeardownWindowPortals();
                return;
            }
            if (s_WindowPortalInstanceId != instanceId)
            {
                TeardownWindowPortals();
                if (!SetupWindowPortals(instance, instanceId)) return;
            }

            // A room with no windows the mod can read has nothing to draw, so the lists are checked before use.
            if (s_WindowPortalCams == null || s_WindowPortalOpenings.Count == 0) return;

            Camera main = GameManager.GetMainCamera();
            // Not Camera.main: FPSCamera's Camera component is disabled and Camera.main returns only enabled cameras, but its transform and matrices are valid.
            if (!ModServices.LiveObjectCheck.IsAlive(main)) return;

            // Everything positional here (openings, quad vertices, paired deltas) is captured at setup and assumes the clone does not move afterwards.
            KeepParkedShellOn(instance);
            FollowWindowFrostLevers();
            BuildingToRoomSnow.TickGlassSnow();   // one window a frame, see WindowSnow.BuildingToRoom.cs
            // Wall cameras are placed from the postfix on vp_FPSCamera.LateUpdate, after the zoom.
            if (WallCameras.s_WallCamerasActive) return;
            RenderWindowPortals(main);
        }

        // The shell stays on while the player is inside a parked building so the window cameras see the porch, posts, roof snow and shadow; re-asserted every frame.
        private static void KeepParkedShellOn(SeamlessInteriorInstance instance)
        {
            if (instance == null || !ModServices.LiveObjectCheck.IsAlive(instance.ExteriorShell) || instance.Config == null) return;
            if (NoGarbageMath.SquaredLength(instance.Config.ParkOffset) < 9.99999944E-11f) return;   // Unity's "== Vector3.zero", on the fields
            if (!instance.ExteriorShell.activeSelf) instance.ExteriorShell.SetActive(true);
        }

        // ─── CHOOSING WHICH OPENINGS RENDER, AND DRAWING THEM ───

        private static void RenderWindowPortals(Camera main)
        {
            ParkedRoomShadow.RestoreParkedRoomShadow();      // the backstop
            ModServices.ParkedViewDistance.RestoreParkedViewDistance();
            WindowViewAmbient.RestoreWindowViewAmbient();
            IndoorMoonlight.RestoreIndoorMoonlight();
            Vector3 eye = main.transform.position;

            // Only when the late capture is not running: the tick sees the camera BEFORE the zoom
            // is applied, so building here would overwrite a correct frustum with a wrong one.
            if (!s_FrustumCapturedLate) BuildWindowPortalFrustum(main);

            s_WindowPortalVisible.Clear();
            s_WindowPortalPriority.Clear();

            for (int index = 0; index < s_WindowPortalOpenings.Count; index++)
            {
                var opening = s_WindowPortalOpenings[index];

                Vector3 corner = opening.PortalCenter
                               - opening.Right * (opening.Width * 0.5f)
                               - opening.Up * (opening.Height * 0.5f);

                // Is the eye on the inside of this window? A positive distance along Outward means looking out of it, which also rejects windows behind the player.
                float eyeDistance = Vector3.Dot(corner - eye, opening.Outward);
                if (eyeDistance <= WINDOW_PORTAL_MINIMUM_EYE_DISTANCE) continue;

                if (!IsWindowOpeningOnScreen(opening, corner)) continue;
                if (HiddenWindows.IsWindowBehindWalls(index, opening, main, eye)) continue;   // see HiddenWindows.cs

                // The pane's apparent size (foreshortened area over squared straight-line distance), used only to rank openings when more are visible than there are slots.
                float straight = Mathf.Max((opening.PortalCenter - eye).magnitude, 0.1f);
                float priority = (opening.Width * opening.Height) * (eyeDistance / straight) / (straight * straight);

                // An opening already drawing defends its slot, so equal-size panes do not swap the last slot on every wobble.
                if (index < s_WindowPortalWasDrawn.Count && s_WindowPortalWasDrawn[index])
                    priority *= WINDOW_PORTAL_HYSTERESIS;

                s_WindowPortalVisible.Add(index);
                s_WindowPortalPriority.Add(priority);
            }

            int drawCount = Mathf.Min(s_WindowPortalVisible.Count, s_WindowPortalSlotCount);

            // Partial selection sort: only the first drawCount entries need to be in order, and
            // the list is at most the number of windows in one building.
            for (int sortIndex = 0; sortIndex < drawCount; sortIndex++)
            {
                int best = sortIndex;
                for (int candidateIndex = sortIndex + 1; candidateIndex < s_WindowPortalVisible.Count; candidateIndex++)
                    if (s_WindowPortalPriority[candidateIndex] > s_WindowPortalPriority[best]) best = candidateIndex;
                if (best == sortIndex) continue;

                int swapIndex = s_WindowPortalVisible[sortIndex];
                s_WindowPortalVisible[sortIndex] = s_WindowPortalVisible[best];
                s_WindowPortalVisible[best] = swapIndex;

                float swapPriority = s_WindowPortalPriority[sortIndex];
                s_WindowPortalPriority[sortIndex] = s_WindowPortalPriority[best];
                s_WindowPortalPriority[best] = swapPriority;
            }

            // Everything not chosen is switched off first, so an opening that loses its tile this
            // frame cannot keep drawing another window's image.
            for (int index = 0; index < s_WindowPortalQuads.Count; index++)
            {
                bool chosen = false;
                for (int deepIndex = 0; deepIndex < drawCount; deepIndex++)
                    if (s_WindowPortalVisible[deepIndex] == index) { chosen = true; break; }

                if (!chosen && s_WindowPortalQuads[index] != null)
                {
                    var renderer = s_WindowPortalQuads[index].GetComponent<MeshRenderer>();
                    if (renderer != null) renderer.enabled = false;
                }
            }

            // Cameras with no opening this frame must stop rendering, or they keep drawing a full scene at their last projection.
            for (int deepIndex = drawCount; deepIndex < s_WindowPortalCams.Length; deepIndex++)
                if (s_WindowPortalCams[deepIndex] != null) s_WindowPortalCams[deepIndex].enabled = false;

            for (int deepIndex = 0; deepIndex < drawCount; deepIndex++)
                DrawOneWindowPortal(s_WindowPortalVisible[deepIndex], deepIndex, main, eye);

            // Record incumbency from the chosen set, since DrawOneWindowPortal can return early and such an opening should keep defending its slot.
            for (int index = 0; index < s_WindowPortalWasDrawn.Count; index++) s_WindowPortalWasDrawn[index] = false;
            for (int deepIndex = 0; deepIndex < drawCount; deepIndex++)
            {
                int index = s_WindowPortalVisible[deepIndex];
                if (index >= 0 && index < s_WindowPortalWasDrawn.Count) s_WindowPortalWasDrawn[index] = true;
            }
        }

        internal static void DrawOneWindowPortal(int openingIndex, int slot, Camera main, Vector3 eye)
        {
            var opening = s_WindowPortalOpenings[openingIndex];
            GameObject quad = s_WindowPortalQuads[openingIndex];
            if (quad == null) return;

            // The quads are no longer switched off after a load made inside; the scenery-hiding list excludes them (IsOwnPortalObject in Environment.cs).

            Vector3 right = opening.Right;
            Vector3 up = opening.Up;
            Vector3 outward = opening.Outward;

            // Only the part of the opening that is on screen is rendered, clipped against the main camera's frustum with a small safety margin.
            float visibleLeft, visibleRight, visibleBottom, visibleTop;
            if (!TryComputeVisibleSubRectangle(opening, eye, out visibleLeft, out visibleRight, out visibleBottom, out visibleTop)) return;

            Vector3 firstPoint = opening.PortalCenter
                       - right * (opening.Width * 0.5f)
                       - up * (opening.Height * 0.5f);

            Vector3 otherFirstPoint = firstPoint + right * visibleLeft + up * visibleBottom;
            Vector3 secondPoint = firstPoint + right * visibleRight + up * visibleBottom;
            Vector3 thirdPoint = firstPoint + right * visibleLeft + up * visibleTop;
            Vector3 fourthPoint = firstPoint + right * visibleRight + up * visibleTop;

            Vector3 firstVector = otherFirstPoint - eye;
            Vector3 secondVector = secondPoint - eye;
            Vector3 thirdVector = thirdPoint - eye;

            float near = Vector3.Dot(firstVector, outward);
            if (near <= WINDOW_PORTAL_MINIMUM_EYE_DISTANCE) return;

            // Kooima off-axis frustum. The near plane IS the opening plane, so nothing between the
            // player and the window is drawn and the view lines up with the hole exactly.
            float left = Vector3.Dot(right, firstVector);
            float rightExtent = Vector3.Dot(right, secondVector);
            float bottom = Vector3.Dot(up, firstVector);
            float top = Vector3.Dot(up, thirdVector);

            int targetWidth, targetHeight;
            ComputeWindowPortalPixelSize(otherFirstPoint, secondPoint, thirdPoint, main, out targetWidth, out targetHeight);
            if (!EnsureWindowPortalSlot(slot, main, targetWidth, targetHeight)) return;
            Camera camera = s_WindowPortalCams[slot];
            ModServices.WindowViewFog.UseWindowViewFogPass(camera, slot, main);   // see WindowViewFog.cs
            ModServices.WindowViewFog.SharePlayerBuffersWith(camera, slot, main);   // see WindowViewFog.cs

            // The quad covers the sub-rectangle, and the target covers exactly the same cone, so
            // the UVs stay 0..1 and only the corners move.
            var filter = quad.GetComponent<MeshFilter>();
            if (filter != null && filter.sharedMesh != null)
                // A window that is not a rectangle shows the picture only inside its glass's outline.
                ModServices.ShapedViews.WriteViewSurface(filter.sharedMesh, firstPoint, right, up, visibleLeft, visibleRight, visibleBottom, visibleTop, opening.Outline);

            // The virtual eye is placed so the player stands in the same relation to the exterior pane as to the interior one, using the per-opening delta.
            float viewStart = openingIndex < s_WindowPortalViewStart.Count
                            ? s_WindowPortalViewStart[openingIndex]
                            : WINDOW_PORTAL_VIEW_STARTS_OUTSIDE_SHELL_GLASS;
            camera.transform.position = eye + s_WindowPortalDelta[openingIndex] + outward * viewStart;
            camera.transform.rotation = Quaternion.LookRotation(outward, up);
            camera.nearClipPlane = near;
            camera.farClipPlane = main.farClipPlane;

            // Field of view must agree with the projection, because Unity picks LODs from fieldOfView; the player's field of view captured after the zoom is used, set before the projection matrix.
            float frustumHeight = top - bottom;
            float frustumWidth = rightExtent - left;
            if (frustumHeight > 0.0001f && frustumWidth > 0.0001f)
            {
                camera.fieldOfView = s_FrustumCapturedLate ? s_LateFieldOfView : main.fieldOfView;
                camera.aspect = frustumWidth / frustumHeight;
            }

            camera.projectionMatrix = Matrix4x4.Frustum(left, rightExtent, bottom, top,
                                                     near, main.farClipPlane);

            // No Render() call: Unity draws this camera itself later in the frame; the eye was carried by a plain shift, so the way back is the same shift undone.
            ModServices.ViewMotionVectors.TellTaaHowViewMoves(camera, main, Matrix4x4.Translate(eye - camera.transform.position));   // see ViewMotionVectors.cs
            camera.enabled = true;

            var quadRenderer = quad.GetComponent<MeshRenderer>();
            if (quadRenderer == null) return;
            ModServices.ViewMotionVectors.TellTaaWhichSheet(camera, quadRenderer);

            // Point the quad at the slot it was given this frame, since openings change slots as the priority order shifts.
            if (s_WindowPortalQuadTile[openingIndex] != slot)
            {
                quadRenderer.sharedMaterial = s_WindowPortalSlotMaterials[slot];
                s_WindowPortalQuadTile[openingIndex] = slot;
            }

            quadRenderer.enabled = true;
        }

        // Is any of this opening on screen? Clipped against the main camera's frustum rather than estimated.
        internal static bool IsWindowOpeningOnScreen(InteriorWindowOpening opening, Vector3 corner)
        {
            // Arithmetic on the fields: Unity's own Vector3 operators each leave garbage (NoGarbageMath.cs).
            Vector3 across = NoGarbageMath.Scale(opening.Right, opening.Width), up = NoGarbageMath.Scale(opening.Up, opening.Height);
            s_WindowPortalPoly.Clear();
            s_WindowPortalPoly.Add(corner);
            s_WindowPortalPoly.Add(NoGarbageMath.Add(corner, across));
            s_WindowPortalPoly.Add(NoGarbageMath.Add(NoGarbageMath.Add(corner, across), up));
            s_WindowPortalPoly.Add(NoGarbageMath.Add(corner, up));

            for (int planeIndex = 0; planeIndex < s_WindowPortalPlanes.Length; planeIndex++)
            {
                ClipWindowPortalPolygon(s_WindowPortalPoly, s_WindowPortalPolyB, s_WindowPortalPlanes[planeIndex]);

                s_WindowPortalPoly.Clear();
                for (int innerIndex = 0; innerIndex < s_WindowPortalPolyB.Count; innerIndex++) s_WindowPortalPoly.Add(s_WindowPortalPolyB[innerIndex]);

                if (s_WindowPortalPoly.Count == 0) return false;
            }

            return s_WindowPortalPoly.Count >= 3;
        }

        // Left, right, bottom, top and near planes extracted from the view-projection matrix; far is omitted, and the planes are captured after the zoom (see PortalFrustumPatch.cs).
        internal static bool s_FrustumCapturedLate;
        internal static Matrix4x4 s_LateViewProjection = Matrix4x4.identity;
        internal static float s_LateFieldOfView = 60f;

        // Where a world point lands on screen according to the frustum actually rendered (captured after the zoom).
        private static Vector3 LateViewportPoint(Camera main, Vector3 world)
        {
            if (!s_FrustumCapturedLate) return main.WorldToViewportPoint(world);

            Vector4 clip = s_LateViewProjection * new Vector4(world.x, world.y, world.z, 1f);
            if (Mathf.Abs(clip.w) < 1e-6f) return new Vector3(0f, 0f, -1f);
            return new Vector3(clip.x / clip.w * 0.5f + 0.5f,
                               clip.y / clip.w * 0.5f + 0.5f,
                               clip.w);                       // w > 0 means in front, as viewport.z is used
        }

        // Called from a Harmony postfix on vp_FPSCamera.LateUpdate, where the player's zoom lands, so the captured planes match what the camera renders.
        internal static void CaptureMainCameraFrustumLate()
        {
            var main = GameManager.GetMainCamera();
            if (main == null) return;
            // The same matrix the planes came from; everything that asks where something is on screen must use it.
            s_LateViewProjection = NoGarbageMath.Mul(main.projectionMatrix, main.worldToCameraMatrix);
            BuildWindowPortalFrustum(s_LateViewProjection);
            // The window cameras pick LOD from this. Read in the mod's own tick instead, it was the
            // unzoomed value on 5 frames in 6 and everything with a LOD flickered.
            s_LateFieldOfView = main.fieldOfView;
            s_FrustumCapturedLate = true;
        }

        internal static void BuildWindowPortalFrustum(Camera main)
        {
            BuildWindowPortalFrustum(NoGarbageMath.Mul(main.projectionMatrix, main.worldToCameraMatrix));
        }

        private static void BuildWindowPortalFrustum(Matrix4x4 viewProjection)
        {
            Vector4 firstRow = NoGarbageMath.Row(viewProjection, 0);
            Vector4 secondRow = NoGarbageMath.Row(viewProjection, 1);
            Vector4 thirdRow = NoGarbageMath.Row(viewProjection, 2);
            Vector4 fourthRow = NoGarbageMath.Row(viewProjection, 3);

            s_WindowPortalPlanes[0] = NoGarbageMath.Add4(fourthRow, firstRow);
            s_WindowPortalPlanes[1] = NoGarbageMath.Sub4(fourthRow, firstRow);
            s_WindowPortalPlanes[2] = NoGarbageMath.Add4(fourthRow, secondRow);
            s_WindowPortalPlanes[3] = NoGarbageMath.Sub4(fourthRow, secondRow);
            s_WindowPortalPlanes[4] = NoGarbageMath.Add4(fourthRow, thirdRow);
        }

        // Sutherland-Hodgman against one plane. Writes into `result` rather than allocating, so
        // this can run for every window of every building every frame.
        internal static void ClipWindowPortalPolygon(List<Vector3> polygon, List<Vector3> result, Vector4 plane)
        {
            result.Clear();
            int count = polygon.Count;
            if (count == 0) return;

            for (int index = 0; index < count; index++)
            {
                Vector3 currentPoint = polygon[index];
                Vector3 nextPoint = polygon[(index + 1) % count];

                float currentDistance = plane.x * currentPoint.x + plane.y * currentPoint.y + plane.z * currentPoint.z + plane.w;
                float nextDistance = plane.x * nextPoint.x + plane.y * nextPoint.y + plane.z * nextPoint.z + plane.w;

                if (currentDistance >= 0f) result.Add(currentPoint);
                if ((currentDistance >= 0f) != (nextDistance >= 0f))
                {
                    float crossingFraction = currentDistance / (currentDistance - nextDistance);
                    result.Add(NoGarbageMath.AddScaled(currentPoint, NoGarbageMath.Sub(nextPoint, currentPoint), crossingFraction));
                }
            }
        }

        // Pairs each interior opening with its exterior pane and stores the translation between them; falls back to the building-wide delta, plus any hand-set view-out offset.
        private static Vector3 ViewOutOffset(string shellName, int roomWindow, Vector3 outward)
        {
            BuildingWindowOverride row;
            if (!BuildingWindowOverrides.TryGetBuildingWindowOverride(shellName, out row) || row.ViewOutOffsets == null) return Vector3.zero;
            outward.y = 0f;
            if (outward.sqrMagnitude < 1e-6f) return Vector3.zero;
            outward.Normalize();
            Vector3 right = Vector3.Cross(Vector3.up, outward).normalized;   // the right hand of someone inside looking out
            foreach (var roomWindowViewOut in row.ViewOutOffsets)
                if (roomWindowViewOut != null && roomWindowViewOut.RoomWindow == roomWindow)
                    return right * (roomWindowViewOut.RightCentimeters / 100f) + Vector3.up * (roomWindowViewOut.UpCentimeters / 100f) + outward * (roomWindowViewOut.OutCentimeters / 100f);
            return Vector3.zero;
        }

        private static void PairWindowOpeningsToShell(SeamlessInteriorInstance instance, Vector3 buildingDelta)
        {
            s_WindowPortalDelta.Clear();
            s_WindowPortalPairedCount = 0;

            for (int index = 0; index < s_WindowPortalOpenings.Count; index++) s_WindowPortalDelta.Add(buildingDelta);

            s_WindowPortalSpot.Clear();
            for (int index = 0; index < s_WindowPortalOpenings.Count; index++) s_WindowPortalSpot.Add(-1);

            s_WindowPortalWorldOutward.Clear();
            for (int index = 0; index < s_WindowPortalOpenings.Count; index++) s_WindowPortalWorldOutward.Add(Vector3.zero);

            s_WindowPortalViewStart.Clear();
            for (int index = 0; index < s_WindowPortalOpenings.Count; index++) s_WindowPortalViewStart.Add(WINDOW_PORTAL_VIEW_STARTS_OUTSIDE_SHELL_GLASS);

            WindowSpot[] spots;
            string shellName = instance.Config.ExteriorShellPrefabName;
            if (string.IsNullOrEmpty(shellName) || !ShellWindows.TryGetShellWindows(instance, out spots)) return;
            if (instance.ExteriorShell == null) return;

            Transform shell = instance.ExteriorShell.transform;
            var taken = new bool[spots.Length];

            // The shell's mesh, once, for measuring each paired window's frame below.
            Vector3[] shellWorld; int[] shellTriangles;
            bool shellReadable = OutsideInPortals.TryGetShellWorldMesh(instance, out shellWorld, out shellTriangles);
            var viewStartReport = new System.Text.StringBuilder();

            PairRoomOpeningsWithShellSpots(spots, shell, buildingDelta, shellName, instance, out List<Vector3> fitShellCenters, out List<Vector3> fitShellOutward, out Vector3 fitSlide, out bool fitted, out int[] roomToShell);

            for (int index = 0; index < s_WindowPortalOpenings.Count; index++)
            {
                var opening = s_WindowPortalOpenings[index];

                int best = fitted ? roomToShell[index] : -1;
                if (best < 0)
                {
                    // A room window with no pane on the building takes the slide the paired windows agree on; fitSlide runs from the building's window to the room's, hence the minus.
                    if (fitted) s_WindowPortalDelta[index] = buildingDelta - fitSlide + ViewOutOffset(shellName, index, opening.Outward);
                    continue;
                }

                taken[best] = true;
                Vector3 pairedWorld = shell.TransformPoint(new Vector3(spots[best].X, spots[best].Y, spots[best].Z));

                Vector3 viewWorld = WidenToDoubleWindow(pairedWorld, opening, spots, best, fitShellOutward, roomToShell, fitShellCenters, taken);
                // A hand move applies to a paired window as well; no row moved one before.
                s_WindowPortalDelta[index] = viewWorld - opening.UnpushedPortalCenter + ViewOutOffset(shellName, index, opening.Outward);
                s_WindowPortalSpot[index] = best;
                s_WindowPortalWorldOutward[index] = fitShellOutward[best];
                s_WindowPortalPairedCount++;

                MeasureViewStart(shellReadable, shell, spots, best, shellWorld, shellTriangles, pairedWorld, index, viewStartReport);
            }

            if (ModLogger.IsVerbose)
                ModLogger.Info($"[WINPORTAL] {shellName}: how far each window's frame stands out from its glass, in cm: {viewStartReport}(? = could not be measured, 4.0 used). The view out of each window starts half a millimeter PAST that (halfway to anything hung just beyond it), or half a millimeter short of a shutter closed nearer than the frame, shown in brackets.");

            if (ModLogger.IsVerbose)
                ModLogger.Info($"[WINPORTAL] {shellName}: {s_WindowPortalPairedCount} of {s_WindowPortalOpenings.Count} room windows matched to a window on the outside of the building.");

            AlignViewStartsInWallGroups(spots);

            // (see WindowOpenings.cs)
            WindowOpenings.LogWallGroupOffsets(shellName, s_WindowPortalOpenings, s_WindowPortalDelta);
        }

        // Pairs the room's windows with the building's windows, hand-set pairs included.
        private static void PairRoomOpeningsWithShellSpots(WindowSpot[] spots, Transform shell, Vector3 buildingDelta, string shellName, SeamlessInteriorInstance instance, out List<Vector3> fitShellCenters, out List<Vector3> fitShellOutward, out Vector3 fitSlide, out bool fitted, out int[] roomToShell)
        {
            // The whole building's windows are paired at once, with the same fit the view from outside uses (WindowPairing.cs).
            fitShellCenters = new List<Vector3>(spots.Length); fitShellOutward = new List<Vector3>(spots.Length);
            for (int spotIndex = 0; spotIndex < spots.Length; spotIndex++)
            {
                fitShellCenters.Add(shell.TransformPoint(new Vector3(spots[spotIndex].X, spots[spotIndex].Y, spots[spotIndex].Z)));
                fitShellOutward.Add(shell.TransformDirection(new Vector3(spots[spotIndex].NormalX, 0f, spots[spotIndex].NormalZ)).normalized);
            }
            var fitRoomCenters = new List<Vector3>(s_WindowPortalOpenings.Count); var fitRoomOutward = new List<Vector3>(s_WindowPortalOpenings.Count);
            for (int index = 0; index < s_WindowPortalOpenings.Count; index++)
            {
                // Where this interior pane would be if the building were standing on its shell.
                fitRoomCenters.Add(s_WindowPortalOpenings[index].UnpushedPortalCenter + buildingDelta);
                fitRoomOutward.Add(s_WindowPortalOpenings[index].Outward);
            }
            // Views out only (InteriorWindowOpening.ViewOutOnly) are left out of the fit, so they cannot take a
            // building window from a real one; unpaired, they look out from where the pairs agree the room stands.
            var fitRooms = new List<int>(s_WindowPortalOpenings.Count);
            var fitOnlyCenters = new List<Vector3>(s_WindowPortalOpenings.Count); var fitOnlyOutward = new List<Vector3>(s_WindowPortalOpenings.Count);
            for (int index = 0; index < s_WindowPortalOpenings.Count; index++)
            {
                if (s_WindowPortalOpenings[index].ViewOutOnly) continue;
                fitRooms.Add(index); fitOnlyCenters.Add(fitRoomCenters[index]); fitOnlyOutward.Add(fitRoomOutward[index]);
            }
            int[] fitOnlyToShell; 
            BuildingWindowOverride pairRow;
            fitted = BuildingWindowOverrides.TryGetBuildingWindowOverride(shellName, out pairRow) && !float.IsNaN(pairRow.PairInPlaceWithinCentimeters)
                ? WindowPairing.PairWindowsInPlace(fitOnlyCenters, fitOnlyOutward, fitShellCenters, fitShellOutward, pairRow.PairInPlaceWithinCentimeters / 100f, out fitOnlyToShell, out fitSlide)
                : ModServices.WindowPairing.FitWindowPattern(fitOnlyCenters, fitOnlyOutward, fitShellCenters, fitShellOutward, out fitOnlyToShell, out fitSlide);
            roomToShell = new int[s_WindowPortalOpenings.Count];
            for (int index = 0; index < roomToShell.Length; index++) roomToShell[index] = -1;
            if (fitted && fitOnlyToShell != null) for (int deepIndex = 0; deepIndex < fitRooms.Count && deepIndex < fitOnlyToShell.Length; deepIndex++) roomToShell[fitRooms[deepIndex]] = fitOnlyToShell[deepIndex];

            // The building's hand pairing, when it has one, so the views out pair as the views in do
            // (BuildingWindowOverride.PairedRoomWindows). Barn A's reached only the views in at first.
            var handShellToRoom = new int[spots.Length];
            for (int spotIndex = 0; spotIndex < handShellToRoom.Length; spotIndex++) handShellToRoom[spotIndex] = -1;
            if (fitted) for (int index = 0; index < roomToShell.Length; index++) if (roomToShell[index] >= 0) handShellToRoom[roomToShell[index]] = index;
            if (OutsideInPortals.ApplyHandPairs(shellName, instance.Config.ResolvedInstanceId, handShellToRoom, s_WindowPortalOpenings.Count))
            {
                if (roomToShell == null || roomToShell.Length != s_WindowPortalOpenings.Count) roomToShell = new int[s_WindowPortalOpenings.Count];
                for (int index = 0; index < roomToShell.Length; index++) roomToShell[index] = -1;
                for (int spotIndex = 0; spotIndex < handShellToRoom.Length; spotIndex++) if (handShellToRoom[spotIndex] >= 0) roomToShell[handShellToRoom[spotIndex]] = spotIndex;
                Vector3 handSlide;
                if (WindowPairing.MeanSlideOf(fitRoomCenters, fitShellCenters, roomToShell, out handSlide)) { fitSlide = handSlide; fitted = true; }
            }
        }

        // One wide room window over two building panes looks out through their shared middle.
        private static Vector3 WidenToDoubleWindow(Vector3 pairedWorld, InteriorWindowOpening opening, WindowSpot[] spots, int best, List<Vector3> fitShellOutward, int[] roomToShell, List<Vector3> fitShellCenters, bool[] taken)
        {
            // A double window: one wide room window and two panes outside; the room window is carried onto the middle of the two panes.
            Vector3 viewWorld = pairedWorld;
            if (opening.Width > spots[best].Width * OutsideInPortals.DOUBLE_WINDOW_ROOM_WIDER_BY)
            {
                Vector3 outwardHere = fitShellOutward[best];
                Vector3 rightHere = Vector3.Cross(Vector3.up, -outwardHere).normalized;
                int partner = -1; float bestMiss = OutsideInPortals.DOUBLE_WINDOW_WIDTH_AGREES_WITHIN;
                for (int spotIndex = 0; spotIndex < spots.Length; spotIndex++)
                {
                    if (spotIndex == best) continue;
                    bool pairedElsewhere = false;
                    for (int roomIndex = 0; roomIndex < roomToShell.Length && !pairedElsewhere; roomIndex++) pairedElsewhere = roomToShell[roomIndex] == spotIndex;
                    if (pairedElsewhere) continue;
                    if (Vector3.Dot(fitShellOutward[spotIndex], outwardHere) < 0.999f) continue;
                    Vector3 between = fitShellCenters[spotIndex] - pairedWorld;
                    if (Mathf.Abs(Vector3.Dot(between, outwardHere)) > OutsideInPortals.DOUBLE_WINDOW_SAME_PLANE || Mathf.Abs(between.y) > OutsideInPortals.DOUBLE_WINDOW_SAME_PLANE) continue;
                    float miss = Mathf.Abs(Mathf.Abs(Vector3.Dot(between, rightHere)) + (spots[best].Width + spots[spotIndex].Width) * 0.5f - opening.Width);
                    if (miss >= bestMiss) continue;
                    bestMiss = miss; partner = spotIndex;
                }
                if (partner >= 0)
                {
                    float across = Vector3.Dot(fitShellCenters[partner] - pairedWorld, rightHere);
                    float left = Mathf.Min(-spots[best].Width * 0.5f, across - spots[partner].Width * 0.5f);
                    float right = Mathf.Max(spots[best].Width * 0.5f, across + spots[partner].Width * 0.5f);
                    viewWorld = pairedWorld + rightHere * ((left + right) * 0.5f);
                    taken[partner] = true;
                }
            }
            return viewWorld;
        }

        // How far in front of the glass the view out starts, past the building's frame.
        private static void MeasureViewStart(bool shellReadable, Transform shell, WindowSpot[] spots, int best, Vector3[] shellWorld, int[] shellTriangles, Vector3 pairedWorld, int index, System.Text.StringBuilder viewStartReport)
        {
            if (shellReadable)
            {
                Vector3 pairedOutward = shell.TransformDirection(new Vector3(spots[best].NormalX, 0f, spots[best].NormalZ)).normalized;
                float relief = MeasureShellFrameRelief(shellWorld, shellTriangles, pairedWorld, pairedOutward, spots[best].Width, spots[best].Height);
                float cover = relief > 0f
                            ? MeasureShellCoverInwardFace(shellWorld, shellTriangles, pairedWorld, pairedOutward, spots[best].Width, spots[best].Height, relief)
                            : -1f;
                if (relief > 0f && cover > 0f) s_WindowPortalViewStart[index] = cover + WINDOW_PORTAL_VIEW_CLEARS_FRAME_BY;
                else if (relief > 0f)
                {
                    float start = relief + WINDOW_PORTAL_VIEW_PAST_FRAME_BY;
                    float next = MeasureShellNextBeyondFrame(shellWorld, shellTriangles, pairedWorld, pairedOutward, spots[best].Width, spots[best].Height, relief);
                    if (next > 0f && next - start < WINDOW_PORTAL_VIEW_PAST_FRAME_BY) start = relief + (next - relief) * 0.5f;
                    s_WindowPortalViewStart[index] = start;
                }
                viewStartReport.Append(relief > 0f ? (cover > 0f ? $"{relief * 100f:F1}(shutter {cover * 100f:F1}) " : $"{relief * 100f:F1} ") : "? ");
            }
        }

        // The windows of one wall group start their views at the same depth.
        private static void AlignViewStartsInWallGroups(WindowSpot[] spots)
        {
            // The windows of one wall group look out past the outermost of their building panes, so every member's view starts where the group's outermost pane does.
            for (int wallGroupNumber = 1; ; wallGroupNumber++)
            {
                float outermost = float.MinValue; int members = 0;
                for (int innerIndex = 0; innerIndex < s_WindowPortalOpenings.Count; innerIndex++)
                {
                    if (s_WindowPortalOpenings[innerIndex].WallGroup != wallGroupNumber || s_WindowPortalSpot[innerIndex] < 0) continue;
                    var spot = spots[s_WindowPortalSpot[innerIndex]];
                    float depth = spot.X * spot.NormalX + spot.Z * spot.NormalZ;
                    if (depth > outermost) outermost = depth;
                    members++;
                }
                if (members == 0) break;
                for (int innerIndex = 0; innerIndex < s_WindowPortalOpenings.Count; innerIndex++)
                {
                    if (s_WindowPortalOpenings[innerIndex].WallGroup != wallGroupNumber || s_WindowPortalSpot[innerIndex] < 0) continue;
                    var spot = spots[s_WindowPortalSpot[innerIndex]];
                    s_WindowPortalViewStart[innerIndex] += outermost - (spot.X * spot.NormalX + spot.Z * spot.NormalZ);
                }
            }
        }

        // Clearing a pane: SetWindowPaneCleared switches off the renderers of one window's glass and frost (not the objects, which carry colliders).

        private static int WindowPaneCount
        {
            get { return s_WindowPortalOpenings.Count; }
        }

        public static bool IsWindowPaneCleared(int openingIndex)
        {
            if (openingIndex < 0 || openingIndex >= s_WindowPaneCleared.Count) return false;
            return s_WindowPaneCleared[openingIndex];
        }

        public static void SetWindowPaneCleared(int openingIndex, bool cleared)
        {
            if (openingIndex < 0 || openingIndex >= s_WindowPortalOpenings.Count) return;
            if (openingIndex >= s_WindowPaneCleared.Count) return;
            // With the cover layers a cleaned pane frosts over again, and wiping it again restarts its clock.
            if (s_WindowPaneCleared[openingIndex] == cleared && !(cleared && CoverLayers.WindowCoverLayers)) return;

            // Through the shared state when this opening has a shell window, so the outside of the
            // same window follows. WindowFrostState.SetWindowCleaned comes back here through ApplyWindowPane.
            int window = openingIndex < s_WindowPortalSpot.Count ? s_WindowPortalSpot[openingIndex] : -1;
            // Without one, through the room window's own record, so it is still there next entry.
            if (window >= 0 && s_WindowPortalInstanceId != null) WindowFrostState.SetWindowCleaned(s_WindowPortalInstanceId, window, cleared);
            else if (s_WindowPortalInstanceId != null) WindowFrostState.SetRoomWindowCleaned(s_WindowPortalInstanceId, openingIndex, cleared);
            else ApplyWindowPane(openingIndex, cleared);

            if (ModLogger.IsVerbose)
                ModLogger.Info($"[WINPORTAL] window {openingIndex}: glass and snow {((cleared ? "removed." : "put back."))}");
        }

        // Does the work, unconditionally and without touching the shared state. Setup uses this to
        // bring a pane to the state it already has on record.
        internal static void ApplyWindowPane(int openingIndex, bool cleared)
        {
            if (openingIndex < 0 || openingIndex >= s_WindowPortalOpenings.Count) return;
            if (openingIndex >= s_WindowPaneCleared.Count) return;

            var opening = s_WindowPortalOpenings[openingIndex];
            // The cover layers draw the window instead of the painted frost (CoverLayers.cs).
            if (CoverLayers.WindowCoverLayers)
            {
                SetGlassShown(opening.Glass, false);
                s_WindowPaneCleared[openingIndex] = cleared;
                CoverLayers.MarkWindowCoverDirty();
                return;
            }
            SetGlassShown(opening.Glass, !cleared);
            SetRenderersEnabled(opening.Frost, !cleared && InsideOutShowSnowSlab);
            if (!cleared && !s_WindowPortalKeepsOwnGlass) GiveGlassTheFrostMaterial(opening.Glass);
            s_WindowPaneCleared[openingIndex] = cleared;
        }

        // A renderer holding frame and glass (the post office door) stays on when cleared: only its
        // glass slots go clear, so the frame stays. Glass-only renderers are switched off as before.
        private static Material s_WindowPortalClearGlassMaterial;

        internal static void SetGlassShown(List<Renderer> glass, bool shown)
        {
            if (glass == null) return;
            for (int index = 0; index < glass.Count; index++)
            {
                var renderer = glass[index];
                if (renderer == null) continue;
                Material[] current = renderer.sharedMaterials;
                if (!IsGlassSharingItsObject(current)) { renderer.enabled = shown; continue; }
                renderer.enabled = true;
                if (shown) continue;            // GiveGlassTheFrostMaterial frosts the glass slots again
                if (s_WindowPortalClearGlassMaterial == null)
                {
                    Shader shader = Shader.Find("Legacy Shaders/Transparent/Diffuse");
                    if (shader == null) { renderer.enabled = false; continue; }
                    s_WindowPortalClearGlassMaterial = new Material(shader);
                    s_WindowPortalClearGlassMaterial.name = "SeamlessInteriors_ClearGlass";
                    s_WindowPortalClearGlassMaterial.color = new Color(1f, 1f, 1f, 0f);
                }
                for (int deepIndex = 0; deepIndex < current.Length; deepIndex++) if (IsGlassSlot(current[deepIndex])) current[deepIndex] = s_WindowPortalClearGlassMaterial;
                renderer.sharedMaterials = current;
            }
        }

        private static bool IsGlassSlot(Material material)
        {
            if (material == null) return false;
            if (material == s_WindowPortalFrostMaterial || material == s_WindowPortalClearGlassMaterial) return true;
            return material.name.StartsWith(WindowOpenings.GLASS_MATERIAL_PREFIX) || material.name.StartsWith(WindowOpenings.MANY_PANE_GLASS_MATERIAL_PREFIX) || IsWindowGlassMaterial(material);
        }

        private static bool HasFrameSlot(Material[] slots)
        {
            for (int deepIndex = 0; deepIndex < slots.Length; deepIndex++) if (slots[deepIndex] != null && !IsGlassSlot(slots[deepIndex])) return true;
            return false;
        }

        internal static void SetRenderersEnabled(List<Renderer> renderers, bool enabled)
        {
            if (renderers == null) return;
            for (int index = 0; index < renderers.Count; index++)
            {
                // Unity's overloaded == is what detects a destroyed native object here, which a
                // renderer belonging to a clone being torn down may well be.
                if (renderers[index] == null) continue;
                // Glass that shares its object with something else is never switched off: that would take
                // the door with it. Such a pane stays as it is when its window is cleaned.
                if (!enabled)
                {
                    Material[] asMade = renderers[index].sharedMaterials;
                    int frostedAt = s_WindowPortalFrostedGlass.IndexOf(renderers[index]);
                    if (frostedAt >= 0 && frostedAt < s_WindowPortalFrostedGlassSaved.Count) asMade = s_WindowPortalFrostedGlassSaved[frostedAt];
                    if (IsGlassSharingItsObject(asMade)) continue;
                }
                renderers[index].enabled = enabled;
            }
        }

        // Every pane, which is what a panel row or a preference wants. The per-pane call above is
        // what an interaction wants.
        private static void SetAllWindowPanesCleared(bool cleared)
        {
            WindowFrostState.SetAllWindowsCleaned(cleared);
        }

        private static bool AreAllWindowPanesCleared()
        {
            if (s_WindowPaneCleared.Count == 0) return false;
            for (int index = 0; index < s_WindowPaneCleared.Count; index++) if (!s_WindowPaneCleared[index]) return false;
            return true;
        }

        // A pane of glass for an opening that has none: one flat pane wearing the material of a real pane of the same house, with that pane's frost laid over it whole, turned and squashed to fit.
        private static readonly List<GameObject> s_WindowPortalMadeGlass = new List<GameObject>();
        private const float MADE_GLASS_PAST_THE_RIM = 0.025f;
        private const float MADE_GLASS_DOWN = 0.001f;
        private const float MADE_GLASS_INTO_THE_ROOM = 0.006f;      // in front of the picture of the outdoors, which stands on the glass plane

        private static Renderer MakeGlassForAnOpeningWithNone(InteriorWindowOpening opening, List<InteriorWindowOpening> all)
        {
            // The largest plain four-corner pane of this room is used as the model for the made pane.
            MeshRenderer pane = null; Vector3 paneOutward = Vector3.zero; float largest = 0f;
            Vector3[] paneWorld = null; Vector2[] paneTextureCoordinate = null; Vector3 paneNormal = Vector3.zero;
            for (int openingIndex = 0; openingIndex < all.Count; openingIndex++)
            {
                if (all[openingIndex].Glass == null) continue;
                for (int glassIndex = 0; glassIndex < all[openingIndex].Glass.Count; glassIndex++)
                {
                    var candidate = all[openingIndex].Glass[glassIndex] as MeshRenderer;
                    var filter = candidate == null ? null : candidate.GetComponent<MeshFilter>();
                    if (filter == null || filter.sharedMesh == null || !filter.sharedMesh.isReadable || filter.sharedMesh.vertexCount != 4) continue;
                    Vector3[] local = filter.sharedMesh.vertices; Vector2[] localTextureCoordinates = filter.sharedMesh.uv;
                    if (localTextureCoordinates == null || localTextureCoordinates.Length != 4) continue;
                    var world = new Vector3[4]; float low = float.MaxValue, high = float.MinValue;
                    for (int cornerIndex = 0; cornerIndex < 4; cornerIndex++) { world[cornerIndex] = candidate.transform.TransformPoint(local[cornerIndex]); low = Mathf.Min(low, world[cornerIndex].y); high = Mathf.Max(high, world[cornerIndex].y); }
                    float wide = 0f;
                    for (int cornerIndex = 1; cornerIndex < 4; cornerIndex++) { Vector3 flatOffset = world[cornerIndex] - world[0]; flatOffset.y = 0f; wide = Mathf.Max(wide, flatOffset.magnitude); }
                    if (wide < 0.05f || high - low < 0.05f) continue;
                    float area = (high - low) * wide;
                    if (area <= largest + 0.0001f) continue;                                           // the first of equals, so the choice does not wander
                    largest = area; pane = candidate; paneOutward = all[openingIndex].Outward; paneWorld = world; paneTextureCoordinate = localTextureCoordinates;
                    Vector3[] normals = filter.sharedMesh.normals;
                    paneNormal = normals != null && normals.Length > 0 ? candidate.transform.TransformDirection(normals[0]).normalized : -all[openingIndex].Outward;
                }
            }
            if (pane == null) return null;

            // The pane's place on the frost sheet, by its corners as they stand in the world.
            Vector3 paneMiddle = (paneWorld[0] + paneWorld[1] + paneWorld[2] + paneWorld[3]) * 0.25f;
            Vector3 paneAlong = Vector3.Cross(Vector3.up, new Vector3(paneOutward.x, 0f, paneOutward.z).normalized).normalized;
            Vector2 bottomLeft = paneTextureCoordinate[0], bottomRight = paneTextureCoordinate[0], topLeft = paneTextureCoordinate[0];
            float paneWidth = 0f, paneLow = float.MaxValue, paneHigh = float.MinValue;
            for (int cornerIndex = 0; cornerIndex < 4; cornerIndex++)
            {
                bool low = paneWorld[cornerIndex].y < paneMiddle.y;
                bool left = Vector3.Dot(paneWorld[cornerIndex] - paneMiddle, paneAlong) < 0f;
                if (low && left) bottomLeft = paneTextureCoordinate[cornerIndex];
                if (low && !left) bottomRight = paneTextureCoordinate[cornerIndex];
                if (!low && left) topLeft = paneTextureCoordinate[cornerIndex];
                paneWidth = Mathf.Max(paneWidth, Mathf.Abs(Vector3.Dot(paneWorld[cornerIndex] - paneMiddle, paneAlong)) * 2f);
                paneLow = Mathf.Min(paneLow, paneWorld[cornerIndex].y); paneHigh = Mathf.Max(paneHigh, paneWorld[cornerIndex].y);
            }
            float paneHeight = paneHigh - paneLow;

            float holeWidth = opening.GlassWidth > 0.01f ? opening.GlassWidth : opening.Width;
            float holeHeight = opening.GlassHeight > 0.01f ? opening.GlassHeight : opening.Height;
            float width = holeWidth + 2f * MADE_GLASS_PAST_THE_RIM, height = holeHeight + 2f * MADE_GLASS_PAST_THE_RIM;
            Vector3 middle = opening.GlassCenter - opening.Outward * MADE_GLASS_INTO_THE_ROOM - opening.Up * MADE_GLASS_DOWN;

            // On its side when the opening lies the other way from the pane: the pane's UP then runs
            // along the opening's width, its bottom at the opening's left.
            bool onItsSide = (holeWidth > holeHeight) != (paneWidth > paneHeight);
            Vector2 acrossStep = bottomRight - bottomLeft, upStep = topLeft - bottomLeft;
            Vector2 textureCoordinateBottomLeft = bottomLeft;
            Vector2 textureCoordinateBottomRight = onItsSide ? bottomLeft + upStep : bottomLeft + acrossStep;
            Vector2 textureCoordinateTopLeft = onItsSide ? bottomLeft + acrossStep : bottomLeft + upStep;
            Vector2 textureCoordinateTopRight = bottomLeft + acrossStep + upStep;

            Vector3 lit = opening.Outward * (Vector3.Dot(paneNormal, paneOutward) >= 0f ? 1f : -1f);
            var mesh = new Mesh();
            mesh.name = "SeamlessInteriors_MadeGlassMesh";
            mesh.vertices = new Vector3[]
            {
                middle - opening.Right * (width * 0.5f) - opening.Up * (height * 0.5f),
                middle + opening.Right * (width * 0.5f) - opening.Up * (height * 0.5f),
                middle - opening.Right * (width * 0.5f) + opening.Up * (height * 0.5f),
                middle + opening.Right * (width * 0.5f) + opening.Up * (height * 0.5f),
            };
            mesh.uv = new Vector2[] { textureCoordinateBottomLeft, textureCoordinateBottomRight, textureCoordinateTopLeft, textureCoordinateTopRight };
            mesh.normals = new Vector3[] { lit, lit, lit, lit };
            mesh.triangles = new int[] { 0, 2, 1, 1, 2, 3, 0, 1, 2, 1, 3, 2 };      // seen from both sides, lit by the normals above
            mesh.RecalculateBounds();

            // World-space corners on an identity transform, under the pane's own parent so it goes
            // where the room goes. The name keeps it off the author's list of scenery to hide.
            var made = new GameObject("SeamlessInteriors_MadeGlass");
            made.layer = pane.gameObject.layer;
            made.transform.SetParent(pane.transform.parent, true);
            made.AddComponent<MeshFilter>().sharedMesh = mesh;
            var renderer = made.AddComponent<MeshRenderer>();
            renderer.sharedMaterials = pane.sharedMaterials;
            renderer.shadowCastingMode = pane.shadowCastingMode;
            renderer.receiveShadows = pane.receiveShadows;
            renderer.lightProbeUsage = pane.lightProbeUsage;
            renderer.reflectionProbeUsage = pane.reflectionProbeUsage;

            if (ModLogger.IsVerbose)
                ModLogger.Info($"[WINPORTAL] A pane of glass made for an opening with none: {holeWidth * 100f:F0} x {holeHeight * 100f:F0} cm, wearing the frost of '{pane.gameObject.name}' ({paneWidth * 100f:F0} x {paneHeight * 100f:F0} cm) {(onItsSide ? "turned on its side" : "upright")}.");
            return renderer;
        }

        private static bool IsWindowGlassMaterial(Material material)
        {
            return material != null && material.name.IndexOf("WindowGlass", System.StringComparison.Ordinal) >= 0;
        }

        // Window glass in some slots and something else in others: the glass is part of a larger object.
        private static bool IsGlassSharingItsObject(Material[] materials)
        {
            if (materials == null) return false;
            bool glass = false, other = false;
            for (int deepIndex = 0; deepIndex < materials.Length; deepIndex++) { if (IsGlassSlot(materials[deepIndex])) glass = true; else if (materials[deepIndex] != null) other = true; }
            return glass && other;
        }

        internal static void GiveGlassTheFrostMaterial(List<Renderer> glass)
        {
            if (glass == null) return;

            for (int index = 0; index < glass.Count; index++)
            {
                var renderer = glass[index];
                if (renderer == null) continue;
                // Glass that shares its object with something else: only the glass slots are given the frost.
                bool mixed = IsGlassSharingItsObject(renderer.sharedMaterials);
                if (s_WindowPortalFrostedGlass.Contains(renderer))
                {
                    // Back from cleared: its glass slots wear the frost again.
                    if (!mixed || s_WindowPortalFrostMaterial == null) continue;
                    Material[] again = renderer.sharedMaterials;
                    for (int deepIndex = 0; deepIndex < again.Length; deepIndex++) if (IsGlassSlot(again[deepIndex])) again[deepIndex] = s_WindowPortalFrostMaterial;
                    renderer.sharedMaterials = again;
                    continue;
                }

                Material[] current = renderer.sharedMaterials;
                if (current == null || current.Length == 0 || current[0] == null) continue;
                int source = 0;
                if (mixed) for (int deepIndex = 0; deepIndex < current.Length; deepIndex++) if (IsGlassSlot(current[deepIndex])) { source = deepIndex; break; }

                if (s_WindowPortalFrostMaterial == null)
                {
                    Shader shader = Shader.Find("Legacy Shaders/Transparent/Diffuse");
                    if (shader == null || current[source].mainTexture == null) return;

                    s_WindowPortalFrostMaterial = new Material(shader);
                    s_WindowPortalFrostMaterial.name = "SeamlessInteriors_FrostedGlassInside";
                    s_WindowPortalFrostMaterial.mainTexture = current[source].mainTexture;
                    s_WindowPortalFrostMaterial.mainTextureScale = current[source].mainTextureScale;
                    s_WindowPortalFrostMaterial.mainTextureOffset = current[source].mainTextureOffset;
                    s_WindowPortalFrostMaterial.renderQueue = WINDOW_VIEW_OUT_FROST_QUEUE;   // after the view
                    s_WindowPortalFrostMaterial.color = new Color(1f, 1f, 1f, Mathf.Clamp01(InsideOutFrostStrength));
                }

                // Frame and glass in one renderer: only the glass slots wear the frost.
                var frosted = new Material[current.Length];
                for (int deepIndex = 0; deepIndex < frosted.Length; deepIndex++) frosted[deepIndex] = !mixed || IsGlassSlot(current[deepIndex]) ? s_WindowPortalFrostMaterial : current[deepIndex];

                s_WindowPortalFrostedGlass.Add(renderer);
                s_WindowPortalFrostedGlassSaved.Add(current);
                renderer.sharedMaterials = frosted;
            }
        }

        // The levers are public fields a panel can write at any moment, so they are followed
        // rather than read once.
        private static void FollowWindowFrostLevers()
        {
            if (s_WindowPortalFrostMaterial != null)
            {
                float strength = Mathf.Clamp01(InsideOutFrostStrength);
                if (s_WindowPortalFrostMaterial.color.a != strength)
                    s_WindowPortalFrostMaterial.color = new Color(1f, 1f, 1f, strength);
            }

            if (s_WindowPortalSnowSlabApplied == InsideOutShowSnowSlab) return;
            s_WindowPortalSnowSlabApplied = InsideOutShowSnowSlab;
            if (CoverLayers.WindowCoverLayers) { CoverLayers.MarkWindowCoverDirty(); return; }
            for (int index = 0; index < s_WindowPaneCleared.Count && index < s_WindowPortalOpenings.Count; index++)
                if (!s_WindowPaneCleared[index]) SetRenderersEnabled(s_WindowPortalOpenings[index].Frost, InsideOutShowSnowSlab);
        }

        // ─── SETUP AND TEARDOWN ───

        private static bool SetupWindowPortals(SeamlessInteriorInstance instance, string instanceId)
        {
            var openings = WindowOpenings.FindInteriorWindowOpenings(instance);
            if (openings.Count == 0)
            {
                // Remembered anyway, so a building with no readable windows is not re-scanned
                // every single frame the player stands in it.
                s_WindowPortalInstanceId = instanceId;
                return false;
            }

            WallCameras.s_WallCamerasActive = WallCameras.WallCamerasWanted(instance);
            s_WindowPortalSlotCount = Mathf.Max(1, SeamlessInteriorsMod.s_PrefWindowPortalLimit.Value);
            s_WindowPortalCams = new Camera[s_WindowPortalSlotCount];
            s_WindowPortalSlotTargets = new RenderTexture[s_WindowPortalSlotCount];
            if (s_KeptWindowTargets != null)
            {
                // Taken back from the last visit; a wrong size is replaced by EnsureWindowPortalSlot.
                for (int index = 0; index < s_KeptWindowTargets.Length; index++)
                {
                    var kept = s_KeptWindowTargets[index];
                    if (kept == null) continue;
                    if (index < s_WindowPortalSlotCount) s_WindowPortalSlotTargets[index] = kept;
                    else { kept.Release(); Object.Destroy(kept); }
                }
                s_KeptWindowTargets = null;
            }
            s_WindowPortalSlotMaterials = new Material[s_WindowPortalSlotCount];

            s_WindowPortalOpenings.Clear();
            s_WindowPortalQuads.Clear();
            s_WindowPortalQuadTile.Clear();
            s_WindowPortalHiddenBackdrops.Clear();
            s_WindowPaneCleared.Clear();
            s_WindowPortalWasDrawn.Clear();
            // Before anything measures its glass.
            HallWindows.SquareHallWindows(openings);

            for (int index = 0; index < openings.Count; index++)
            {
                var opening = openings[index];
                // An opening with no glass of its own gets a made pane, so it wears frost and can be wiped like its neighbours.
                if (opening.Glass != null && opening.Glass.Count == 0)
                {
                    Renderer made = MakeGlassForAnOpeningWithNone(opening, openings);
                    if (made != null) { opening.Glass.Add(made); s_WindowPortalMadeGlass.Add(made.gameObject); }
                }
                s_WindowPortalOpenings.Add(opening);
                s_WindowPortalQuads.Add(WallCameras.s_WallCamerasActive ? WallCameras.CreateWallQuad(opening) : CreateWindowPortalQuad(opening));
                s_WindowPortalQuadTile.Add(-1);
                s_WindowPaneCleared.Add(false);
                s_WindowPortalWasDrawn.Add(false);

                // A room standing where its building does keeps the old rule (the painted fake exterior comes off); a parked room does the opposite. activeInHierarchy is checked as well as enabled.
                var backdrop = opening.Backdrop;
                if (instance.Config.ParkOffset == Vector3.zero
                    && backdrop != null && backdrop.gameObject.activeInHierarchy && backdrop.enabled)
                {
                    backdrop.enabled = false;
                    s_WindowPortalHiddenBackdrops.Add(backdrop);
                }
            }
            if (instance.Config.ParkOffset != Vector3.zero) ShowPaintedPanesInParkedRoom(instance, openings);
            HideRoomObjectsByRow(instance);

            // Pair each opening with the exterior pane it stands for, so every window renders from where that window actually is; needs the openings list, so it runs after the loop above.
            PairWindowOpeningsToShell(instance,
                Environment.ShellPosition(instance) - instance.MasterInterior.transform.position);
            if (WallCameras.s_WallCamerasActive) WallCameras.BuildWallGroups(instanceId);

            // Each pane starts in the state its window has on record (matching the outside); an untouched window falls back to the preference, and one with no window outside uses its own record.
            s_WindowPortalSnowSlabApplied = InsideOutShowSnowSlab;
            BuildingWindowOverride glassRow;
            s_WindowPortalKeepsOwnGlass = BuildingWindowOverrides.TryGetBuildingWindowOverride(instance.Config.ExteriorShellPrefabName, out glassRow) && glassRow.RoomGlassKeepsOwnMaterial;
            for (int index = 0; index < s_WindowPortalOpenings.Count; index++)
                ApplyWindowPane(index, WindowFrostState.IsRoomPaneCleaned(instanceId, index));

            s_WindowPortalInstanceId = instanceId;
            ParkedRoomShadow.BeginHidingParkedRoomShadow(instance);
            ModServices.ParkedViewDistance.BeginLimitingParkedViewDistance(instance);
            HiddenWindows.BeginSkippingHiddenWindows(instance, s_WindowPortalOpenings.Count);
            WindowViewAmbient.BeginWindowViewAmbient();       // see WindowViewAmbient.cs
            IndoorMoonlight.BeginIndoorMoonlight();
            BuildingToRoomSnow.QueueGlassSnow(instance, instanceId);   // see WindowSnow.BuildingToRoom.cs

            if (ModLogger.IsVerbose)
                ModLogger.Info($"[WINPORTAL] {instanceId}: {openings.Count} window views out of the room ready, at most {s_WindowPortalSlotCount} drawn at once.");

            return true;
        }

        // Portal size: matches the opening's footprint on screen in power-of-two sizes, so walking toward a window does not reallocate the render texture every frame. Below: the visible part of an opening in its own (u, v) coordinates, false when none is on screen.
        private static bool TryComputeVisibleSubRectangle(InteriorWindowOpening opening, Vector3 eye,
                                                     out float visibleLeft, out float visibleRight, out float visibleBottom, out float visibleTop)
        {
            visibleLeft = 0f; visibleRight = opening.Width; visibleBottom = 0f; visibleTop = opening.Height;

            Vector3 corner = opening.PortalCenter
                           - opening.Right * (opening.Width * 0.5f)
                           - opening.Up * (opening.Height * 0.5f);

            s_WindowPortalPoly.Clear();
            s_WindowPortalPoly.Add(corner);
            s_WindowPortalPoly.Add(corner + opening.Right * opening.Width);
            s_WindowPortalPoly.Add(corner + opening.Right * opening.Width + opening.Up * opening.Height);
            s_WindowPortalPoly.Add(corner + opening.Up * opening.Height);

            for (int planeIndex = 0; planeIndex < s_WindowPortalPlanes.Length; planeIndex++)
            {
                ClipWindowPortalPolygon(s_WindowPortalPoly, s_WindowPortalPolyB, s_WindowPortalPlanes[planeIndex]);
                s_WindowPortalPoly.Clear();
                for (int innerIndex = 0; innerIndex < s_WindowPortalPolyB.Count; innerIndex++) s_WindowPortalPoly.Add(s_WindowPortalPolyB[innerIndex]);
                if (s_WindowPortalPoly.Count == 0) return false;
            }
            if (s_WindowPortalPoly.Count < 3) return false;

            float minimumRight = float.MaxValue, maximumRight = float.MinValue;
            float minimumUp = float.MaxValue, maximumUp = float.MinValue;
            for (int index = 0; index < s_WindowPortalPoly.Count; index++)
            {
                Vector3 cornerOffset = s_WindowPortalPoly[index] - corner;
                float rightCoordinate = Vector3.Dot(cornerOffset, opening.Right);
                float upCoordinate = Vector3.Dot(cornerOffset, opening.Up);
                if (rightCoordinate < minimumRight) minimumRight = rightCoordinate;
                if (rightCoordinate > maximumRight) maximumRight = rightCoordinate;
                if (upCoordinate < minimumUp) minimumUp = upCoordinate;
                if (upCoordinate > maximumUp) maximumUp = upCoordinate;
            }

            // Margin is a fraction of the visible slice (with an absolute floor), since a margin of the whole opening could exceed the slice it pads.
            float marginRight = Mathf.Max((maximumRight - minimumRight) * WINDOW_PORTAL_SUBRECT_MARGIN, WINDOW_PORTAL_SUBRECT_MARGIN_FLOOR);
            float marginUp = Mathf.Max((maximumUp - minimumUp) * WINDOW_PORTAL_SUBRECT_MARGIN, WINDOW_PORTAL_SUBRECT_MARGIN_FLOOR);

            visibleLeft = Mathf.Clamp(minimumRight - marginRight, 0f, opening.Width);
            visibleRight = Mathf.Clamp(maximumRight + marginRight, 0f, opening.Width);
            visibleBottom = Mathf.Clamp(minimumUp - marginUp, 0f, opening.Height);
            visibleTop = Mathf.Clamp(maximumUp + marginUp, 0f, opening.Height);

            return (visibleRight - visibleLeft) > 0.005f && (visibleTop - visibleBottom) > 0.005f;
        }

        internal static void ComputeWindowPortalPixelSize(Vector3 firstPoint, Vector3 secondPoint, Vector3 thirdPoint, Camera main,
                                                         out int width, out int height)
        {
            float minimumX = float.MaxValue, maximumX = float.MinValue;
            float minimumY = float.MaxValue, maximumY = float.MinValue;

            Vector3 fourthPoint = secondPoint + (thirdPoint - firstPoint);
            for (int index = 0; index < 4; index++)
            {
                Vector3 point = (index == 0) ? firstPoint : (index == 1) ? secondPoint : (index == 2) ? thirdPoint : fourthPoint;
                Vector3 viewport = LateViewportPoint(main, point);

                // A corner behind the eye projects to a meaningless point; treat it as covering the whole axis, which can only ask for more resolution.
                if (viewport.z <= 0f) { minimumX = 0f; maximumX = 1f; minimumY = 0f; maximumY = 1f; break; }

                if (viewport.x < minimumX) minimumX = viewport.x;
                if (viewport.x > maximumX) maximumX = viewport.x;
                if (viewport.y < minimumY) minimumY = viewport.y;
                if (viewport.y > maximumY) maximumY = viewport.y;
            }

            // Only the part on screen needs pixels.
            minimumX = Mathf.Clamp01(minimumX); maximumX = Mathf.Clamp01(maximumX);
            minimumY = Mathf.Clamp01(minimumY); maximumY = Mathf.Clamp01(maximumY);

            float scale = Mathf.Clamp(SeamlessInteriorsMod.s_PrefWindowPortalResolutionScale.Value, 0.1f, 1f);
            width = RoundUpToPowerOfTwo(Mathf.RoundToInt((maximumX - minimumX) * Screen.width * scale));
            height = RoundUpToPowerOfTwo(Mathf.RoundToInt((maximumY - minimumY) * Screen.height * scale));

            // Never larger than the screen: past that there are no display pixels to carry it.
            width = Mathf.Clamp(width, WINDOW_PORTAL_MINIMUM_TARGET, Mathf.Max(WINDOW_PORTAL_MINIMUM_TARGET, Screen.width));
            height = Mathf.Clamp(height, WINDOW_PORTAL_MINIMUM_TARGET, Mathf.Max(WINDOW_PORTAL_MINIMUM_TARGET, Screen.height));
        }

        private static int RoundUpToPowerOfTwo(int value)
        {
            int result = WINDOW_PORTAL_MINIMUM_TARGET;
            while (result < value) result <<= 1;
            return result;
        }

        // Builds slot `slot` the first time it is needed and rebuilds its target when the needed size changes; false means that opening goes undrawn this frame.
        internal static bool EnsureWindowPortalSlot(int slot, Camera main, int width, int height)
        {
            if (slot < 0 || slot >= s_WindowPortalSlotCount) return false;

            // Every frame per drawn slot: existence by LiveObjectCheck.IsAlive and identity by native pointer, since
            // Unity's "==" and "!=" each leave garbage (NoGarbageMath.cs).
            var target = s_WindowPortalSlotTargets[slot];
            if (ModServices.LiveObjectCheck.IsAlive(target) && (target.width != width || target.height != height))
            {
                // The player changed resolution or windowed mode. Drop the stale target rather
                // than keeping a portal at the old pixel count for the rest of the session.
                if (s_WindowPortalCams[slot] != null) s_WindowPortalCams[slot].targetTexture = null;
                target.Release();
                Object.Destroy(target);
                s_WindowPortalSlotTargets[slot] = null;
                target = null;
            }

            if (!ModServices.LiveObjectCheck.IsAlive(target))
            {
                // HDR is required (an LDR target double-tonemaps); alpha is not, so the packed float format is preferred.
                RenderTextureFormat format =
                    SystemInfo.SupportsRenderTextureFormat(RenderTextureFormat.RGB111110Float)
                        ? RenderTextureFormat.RGB111110Float
                        : RenderTextureFormat.ARGBHalf;

                target = new RenderTexture(width, height, 24, format);
                target.name = "SI_WindowPortalTarget" + slot;
                if (!target.Create())
                {
                    Object.Destroy(target);
                    return false;
                }
                // Kept across a visit (see WINDOW_TARGETS_KEPT_SECONDS), so a region load must not
                // unload it; the mod releases it itself.
                target.hideFlags |= HideFlags.DontUnloadUnusedAsset;
                s_WindowPortalSlotTargets[slot] = target;
            }

            // Outside the block above: a target taken back from the last visit needs its material
            // too, and the material is made per visit.
            if (!ModServices.LiveObjectCheck.IsAlive(s_WindowPortalSlotMaterials[slot]))
            {
                var material = new Material(Shader.Find("Unlit/Texture"));
                material.renderQueue = WINDOW_VIEW_OUT_RENDER_QUEUE;
                s_WindowPortalSlotMaterials[slot] = material;
            }
            var shownTexture = s_WindowPortalSlotMaterials[slot].mainTexture;
            if ((object)shownTexture == null || shownTexture.Pointer != target.Pointer) s_WindowPortalSlotMaterials[slot].mainTexture = target;

            var camera = s_WindowPortalCams[slot];
            if (!ModServices.LiveObjectCheck.IsAlive(camera))
            {
                var cameraObject = new GameObject("SI_WindowPortalCamera" + slot);
                camera = cameraObject.AddComponent<Camera>();

                // A copy of the player's camera, changing only what the view needs; rendering path, fog and the player's world-drawing buffers are in WindowViewFog.cs.
                if (main != null)
                {
                    camera.CopyFrom(main);
                    camera.targetTexture = null;
                    camera.ResetWorldToCameraMatrix();
                    camera.ResetProjectionMatrix();
                    camera.ResetCullingMatrix();
                    camera.cullingMask = main.cullingMask & ~(1 << WINDOW_PORTAL_QUAD_LAYER);   // not the window sheets themselves
                }
                else
                {
                    camera.clearFlags = CameraClearFlags.Skybox;
                    camera.allowHDR = true;              // LDR here double-tonemaps and blows out
                }

                // ENABLED, and rendered by Unity rather than by us. A negative depth puts it
                // before the player's view. Each slot gets its own depth so the order is defined.
                camera.enabled = false;
                camera.depth = -50f - slot;
                camera.useOcclusionCulling = false;  // baked for the player's viewpoint, wrong from here

                s_WindowPortalCams[slot] = camera;
            }

            var cameraTarget = camera.targetTexture;
            if ((object)cameraTarget == null || cameraTarget.Pointer != target.Pointer) camera.targetTexture = target;
            return true;
        }

        // Room objects the building's row switches off while the room is set up (RoomObjectsHidden), held off every frame because something later switches them on again.
        private static readonly List<Renderer> s_RowHiddenRoomObjects = new List<Renderer>();

        internal static void KeepRowHiddenRoomObjectsOff()
        {
            for (int index = s_RowHiddenRoomObjects.Count - 1; index >= 0; index--)
            {
                var renderer = s_RowHiddenRoomObjects[index];
                if (!ModServices.LiveObjectCheck.IsAlive(renderer)) { s_RowHiddenRoomObjects.RemoveAt(index); continue; }
                renderer.enabled = false;   // the setter leaves no garbage; reading "enabled" first did
            }
        }

        private static void HideRoomObjectsByRow(SeamlessInteriorInstance instance)
        {
            s_RowHiddenRoomObjects.Clear();
            BuildingWindowOverride row;
            if (instance == null || instance.Config == null || instance.MasterInterior == null
                || !BuildingWindowOverrides.TryGetBuildingWindowOverride(instance.Config.ExteriorShellPrefabName, out row) || row.RoomObjectsHidden == null) return;
            int hidden = 0;
            foreach (var renderer in instance.MasterInterior.GetComponentsInChildren<Renderer>(true))
            {
                if (renderer == null || !renderer.enabled || System.Array.IndexOf(row.RoomObjectsHidden, renderer.gameObject.name) < 0) continue;
                renderer.enabled = false;
                s_WindowPortalHiddenBackdrops.Add(renderer);
                s_RowHiddenRoomObjects.Add(renderer);
                hidden++;
            }
            if (ModLogger.IsVerbose)
                ModLogger.Info($"[WINPORTAL] {instance.Config.InstanceId}: {hidden} room objects hidden by the building's row.");
        }

        // A window with no view shows the game's painted pane: every backdrop stays on and a drawn view's quad covers its own through depth, so undrawn windows show the painting.
        private static void ShowPaintedPanesInParkedRoom(SeamlessInteriorInstance instance, List<InteriorWindowOpening> openings)
        {
            HashSet<string> disableSet = instance.Config.DisableSet;
            var seen = new HashSet<int>();
            int shown = 0, left = 0;
            for (int index = 0; index < openings.Count; index++)
            {
                var backdrop = openings[index].Backdrop;
                if (backdrop == null || !seen.Add(backdrop.GetInstanceID())) continue;

                var toActivate = new List<GameObject>();
                bool blocked = false;
                for (Transform transform = backdrop.transform; transform != null; transform = transform.parent)
                {
                    if (transform.gameObject.activeSelf) continue;
                    if (transform != backdrop.transform && !disableSet.Contains(transform.name)) { blocked = true; break; }
                    toActivate.Add(transform.gameObject);
                }
                if (blocked) { left++; continue; }

                // Outermost first, so each object comes on under a parent that is already on.
                for (int deepIndex = toActivate.Count - 1; deepIndex >= 0; deepIndex--)
                {
                    toActivate[deepIndex].SetActive(true);
                    s_WindowPortalActivatedBackdrops.Add(toActivate[deepIndex]);
                }
                if (!backdrop.enabled)
                {
                    backdrop.enabled = true;
                    s_WindowPortalShownBackdrops.Add(backdrop);
                }
                shown++;
            }

            if (ModLogger.IsVerbose || left > 0)
                ModLogger.Info($"[WINPORTAL] {instance.Config.ResolvedInstanceId}: windows with no view show the game's painted pane: {shown} painted backdrops on{((left > 0 ? $", {left} left off because they sit under an object switched off for some other reason." : "."))}");
        }

        // SEE THROUGH WINDOWS OFF: no views, but a parked room still needs its painted panes, or its
        // windows show the world 40-80 m up.
        private static string s_PaintedPanesOnlyId;

        private static void TickPaintedPanesOnly()
        {
            SeamlessInteriorInstance instance = PlayerLocation.IsPlayerInside ? IndoorState.ResolveOccupiedInstance() : null;
            string instanceId = instance != null && instance.MasterInterior != null && instance.Config != null
                        && instance.Config.ParkOffset != Vector3.zero ? instance.Config.ResolvedInstanceId : null;
            if (instanceId == s_PaintedPanesOnlyId) return;
            EndPaintedPanesOnly();
            if (instanceId == null) return;
            s_PaintedPanesOnlyId = instanceId;
            ShowPaintedPanesInParkedRoom(instance, WindowOpenings.FindInteriorWindowOpenings(instance));
        }

        private static void EndPaintedPanesOnly()
        {
            RestoreShownBackdrops();
            s_PaintedPanesOnlyId = null;
        }

        // Puts back what ShowPaintedPanesInParkedRoom switched on.
        private static void RestoreShownBackdrops()
        {
            for (int index = 0; index < s_WindowPortalShownBackdrops.Count; index++)
                if (s_WindowPortalShownBackdrops[index] != null) s_WindowPortalShownBackdrops[index].enabled = false;
            s_WindowPortalShownBackdrops.Clear();
            // Innermost first, the reverse of the order they were switched on in.
            for (int index = s_WindowPortalActivatedBackdrops.Count - 1; index >= 0; index--)
                if (s_WindowPortalActivatedBackdrops[index] != null) s_WindowPortalActivatedBackdrops[index].SetActive(false);
            s_WindowPortalActivatedBackdrops.Clear();
        }

        internal static GameObject CreateWindowPortalQuad(InteriorWindowOpening opening)
        {
            var quad = new GameObject("SI_WindowPortalQuad");
            quad.layer = WINDOW_PORTAL_QUAD_LAYER;

            // Vertices are world space with the object left at the origin, so the quad needs no
            // transform maintenance and cannot drift from the opening it belongs to.
            Vector3 firstPoint = opening.PortalCenter
                       - opening.Right * (opening.Width * 0.5f)
                       - opening.Up * (opening.Height * 0.5f);
            Vector3 secondPoint = firstPoint + opening.Right * opening.Width;
            Vector3 thirdPoint = firstPoint + opening.Up * opening.Height;
            Vector3 fourthPoint = secondPoint + (thirdPoint - firstPoint);

            var mesh = new Mesh();
            mesh.vertices = new Vector3[] { firstPoint, thirdPoint, fourthPoint, secondPoint };
            // The whole target belongs to this quad while it holds a slot, so the UVs are the full
            // range and never change. They were per-tile while the targets were shared.
            mesh.uv = new Vector2[]
            {
                new Vector2(0f, 0f),
                new Vector2(0f, 1f),
                new Vector2(1f, 1f),
                new Vector2(1f, 0f)
            };
            mesh.triangles = new int[] { 0, 1, 2, 0, 2, 3 };
            // A shaped pane (Coastal House E's gable window) is drawn in its own outline: the square showed past the frame.
            var outline = ShapedGlassOutline(opening);
            if (outline != null)
            {
                var vertices = new Vector3[outline.Count];
                var uvs = new Vector2[outline.Count];
                var order = new int[outline.Count];
                // The outline is about the glass's centre; the quad's about its own, out on the view's plane.
                Vector3 shift = opening.PortalCenter - opening.GlassCenter;
                float shiftRight = Vector3.Dot(shift, opening.Right), shiftUp = Vector3.Dot(shift, opening.Up);
                for (int index = 0; index < outline.Count; index++)
                {
                    float rightCoordinate = outline[index].x - shiftRight, upCoordinate = outline[index].y - shiftUp;
                    vertices[index] = opening.PortalCenter + opening.Right * rightCoordinate + opening.Up * upCoordinate;
                    uvs[index] = new Vector2(Mathf.Clamp01(rightCoordinate / opening.Width + 0.5f), Mathf.Clamp01(upCoordinate / opening.Height + 0.5f));
                    order[index] = index;
                }
                // Facing the room, as the quad's own winding does.
                for (int index = 0; index + 2 < order.Length; index += 3)
                    if (Vector3.Dot(Vector3.Cross(vertices[index + 1] - vertices[index], vertices[index + 2] - vertices[index]), Vector3.Cross(thirdPoint - firstPoint, fourthPoint - firstPoint)) < 0f) { order[index + 1] = index + 2; order[index + 2] = index + 1; }
                mesh.vertices = vertices;
                mesh.uv = uvs;
                mesh.triangles = order;
            }
            mesh.RecalculateNormals();
            mesh.RecalculateBounds();

            var filter = quad.AddComponent<MeshFilter>();
            filter.sharedMesh = mesh;

            var renderer = quad.AddComponent<MeshRenderer>();
            // No material yet: it gets the material of whichever slot it is given, per frame.
            renderer.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            renderer.receiveShadows = false;
            renderer.enabled = false;

            return quad;
        }

        // The window's glass as triangles (across, up from its centre) when it is not a rectangle: less than this
        // share of its bounding box. Null for an ordinary pane.
        private const float SHAPED_GLASS_SHARE = 0.92f;

        internal static List<Vector2> ShapedGlassOutline(InteriorWindowOpening opening)
        {
            var meshFilter = opening.PaneRoot != null ? opening.PaneRoot.GetComponent<MeshFilter>() : null;
            if (meshFilter == null || meshFilter.sharedMesh == null || !meshFilter.sharedMesh.isReadable || opening.GlassWidth < 0.05f || opening.GlassHeight < 0.05f) return null;
            var world = WindowSashes.WorldVerts(meshFilter);
            int[] triangles = meshFilter.sharedMesh.triangles;
            Vector3 glassCenter = opening.GlassCenter, rightDirection = opening.Right, upDirection = opening.Up, outwardDirection = opening.Outward;
            float halfWidth = opening.GlassWidth * 0.5f + 0.02f, halfHeight = opening.GlassHeight * 0.5f + 0.02f;
            var points = new List<Vector2>();
            for (int triangleStart = 0; triangleStart + 2 < triangles.Length; triangleStart += 3)
            {
                var trianglePoints = new Vector2[3];
                bool own = true;
                for (int deepIndex = 0; deepIndex < 3 && own; deepIndex++)
                {
                    Vector3 cornerOffset = world[triangles[triangleStart + deepIndex]] - glassCenter;
                    trianglePoints[deepIndex] = new Vector2(Vector3.Dot(cornerOffset, rightDirection), Vector3.Dot(cornerOffset, upDirection));
                    own = Mathf.Abs(Vector3.Dot(cornerOffset, outwardDirection)) < 0.03f && Mathf.Abs(trianglePoints[deepIndex].x) < halfWidth && Mathf.Abs(trianglePoints[deepIndex].y) < halfHeight;
                }
                if (own) points.AddRange(trianglePoints);
            }
            if (points.Count == 0) return null;
            // Judged by the glass's outline, so panes split by bars still count as one rectangle.
            float minimumX = float.MaxValue, maximumX = float.MinValue, minimumY = float.MaxValue, maximumY = float.MinValue;
            foreach (var point in points) { minimumX = Mathf.Min(minimumX, point.x); maximumX = Mathf.Max(maximumX, point.x); minimumY = Mathf.Min(minimumY, point.y); maximumY = Mathf.Max(maximumY, point.y); }
            float box = (maximumX - minimumX) * (maximumY - minimumY);
            if (box <= 0f) return null;
            return HullArea(points) / box < SHAPED_GLASS_SHARE ? points : null;
        }

        // The convex outline's area (monotone chain).
        private static float HullArea(List<Vector2> points)
        {
            var sorted = new List<Vector2>(points);
            sorted.Sort((first, second) => first.x != second.x ? first.x.CompareTo(second.x) : first.y.CompareTo(second.y));
            var hull = new List<Vector2>();
            for (int pass = 0; pass < 2; pass++)
            {
                int start = hull.Count;
                for (int innerIndex = 0; innerIndex < sorted.Count; innerIndex++)
                {
                    var point = sorted[pass == 0 ? innerIndex : sorted.Count - 1 - innerIndex];
                    while (hull.Count >= start + 2)
                    {
                        Vector2 hullPrevious = hull[hull.Count - 2], hullLast = hull[hull.Count - 1];
                        if ((hullLast.x - hullPrevious.x) * (point.y - hullPrevious.y) - (hullLast.y - hullPrevious.y) * (point.x - hullPrevious.x) > 0f) break;
                        hull.RemoveAt(hull.Count - 1);
                    }
                    hull.Add(point);
                }
                hull.RemoveAt(hull.Count - 1);
            }
            float area = 0f;
            for (int index = 0; index < hull.Count; index++)
            {
                Vector2 currentPoint = hull[index], nextPoint = hull[(index + 1) % hull.Count];
                area += currentPoint.x * nextPoint.y - nextPoint.x * currentPoint.y;
            }
            return Mathf.Abs(area) * 0.5f;
        }

        // Frost mask for a shaped pane (null for an ordinary one): (x, y) over the cover, centred on `centre` from the glass centre.
        // Plain floats, each triangle trying only the pixels in its own box, because this runs while a window is built.
        [System.Runtime.CompilerServices.MethodImpl(CoverLayers.CoverOptimised)]
        internal static float[] ShapedGlassFrostMask(InteriorWindowOpening opening, int size, float centreAcross, float centreUp, float width, float height, bool mirrored)
        {
            var outline = ShapedGlassOutline(opening);
            if (outline == null) return null;
            var mask = new float[size * size];
            // A mirrored mask's columns run the other way across.
            float acrossStep = mirrored ? -width : width;
            for (int cornerIndex = 0; cornerIndex + 2 < outline.Count; cornerIndex += 3)
            {
                Vector2 firstCorner = outline[cornerIndex], secondCorner = outline[cornerIndex + 1], thirdCorner = outline[cornerIndex + 2];
                int firstColumn, lastColumn, firstRow, lastRow;
                MaskPixelRange(System.Math.Min(firstCorner.x, System.Math.Min(secondCorner.x, thirdCorner.x)), System.Math.Max(firstCorner.x, System.Math.Max(secondCorner.x, thirdCorner.x)),
                               centreAcross, acrossStep, size, out firstColumn, out lastColumn);
                MaskPixelRange(System.Math.Min(firstCorner.y, System.Math.Min(secondCorner.y, thirdCorner.y)), System.Math.Max(firstCorner.y, System.Math.Max(secondCorner.y, thirdCorner.y)),
                               centreUp, height, size, out firstRow, out lastRow);
                for (int rowIndex = firstRow; rowIndex <= lastRow; rowIndex++)
                {
                    float upCoordinate = centreUp + ((rowIndex + 0.5f) / size - 0.5f) * height;
                    for (int columnIndex = firstColumn; columnIndex <= lastColumn; columnIndex++)
                    {
                        float acrossCoordinate = centreAcross + ((columnIndex + 0.5f) / size - 0.5f) * acrossStep;
                        int pixel = rowIndex * size + columnIndex;
                        if (mask[pixel] == 0f && InTriangle(acrossCoordinate, upCoordinate, firstCorner, secondCorner, thirdCorner)) mask[pixel] = 1f;
                    }
                }
            }
            return mask;
        }

        // The pixels whose centres can lie between two coordinates, with one spare on each side against rounding.
        private static void MaskPixelRange(float lowest, float highest, float centre, float step, int size, out int firstPixel, out int lastPixel)
        {
            double atLowest = ((lowest - centre) / (double)step + 0.5) * size - 0.5;
            double atHighest = ((highest - centre) / (double)step + 0.5) * size - 0.5;
            firstPixel = (int)System.Math.Max(0.0, System.Math.Floor(System.Math.Min(atLowest, atHighest)) - 1.0);
            lastPixel = (int)System.Math.Min(size - 1.0, System.Math.Ceiling(System.Math.Max(atLowest, atHighest)) + 1.0);
        }

        // The outline's top at this across, or `none` where it does not reach.
        internal static float OutlineTop(List<Vector2> outline, float acrossCoordinate, float none)
        {
            float top = float.MinValue;
            for (int deepIndex = 0; deepIndex + 2 < outline.Count; deepIndex += 3)
                for (int edgeIndex = 0; edgeIndex < 3; edgeIndex++)
                {
                    Vector2 edgeStart = outline[deepIndex + edgeIndex], edgeEnd = outline[deepIndex + (edgeIndex + 1) % 3];
                    if ((acrossCoordinate < edgeStart.x && acrossCoordinate < edgeEnd.x) || (acrossCoordinate > edgeStart.x && acrossCoordinate > edgeEnd.x)) continue;
                    float edgeTop = Mathf.Abs(edgeEnd.x - edgeStart.x) < 1e-5f ? Mathf.Max(edgeStart.y, edgeEnd.y) : Mathf.Lerp(edgeStart.y, edgeEnd.y, (acrossCoordinate - edgeStart.x) / (edgeEnd.x - edgeStart.x));
                    top = Mathf.Max(top, edgeTop);
                }
            return top == float.MinValue ? none : top;
        }

        [System.Runtime.CompilerServices.MethodImpl(CoverLayers.CoverOptimised)]
        private static bool InTriangle(float pointAcross, float pointUp, Vector2 firstCorner, Vector2 secondCorner, Vector2 thirdCorner)
        {
            float firstSide = (pointAcross - secondCorner.x) * (firstCorner.y - secondCorner.y) - (firstCorner.x - secondCorner.x) * (pointUp - secondCorner.y);
            float secondSide = (pointAcross - thirdCorner.x) * (secondCorner.y - thirdCorner.y) - (secondCorner.x - thirdCorner.x) * (pointUp - thirdCorner.y);
            float thirdSide = (pointAcross - firstCorner.x) * (thirdCorner.y - firstCorner.y) - (thirdCorner.x - firstCorner.x) * (pointUp - firstCorner.y);
            bool negative = firstSide < 0f || secondSide < 0f || thirdSide < 0f, positive = firstSide > 0f || secondSide > 0f || thirdSide > 0f;
            return !(negative && positive);
        }

        // A room is copied from another room and the copy takes whatever the first is wearing, so the views are taken down before the copy is made and set up again on the next frame.
        private static void ReleaseRoomBeforeItIsCopied(GameObject room)
        {
            string wearerId = s_WindowPortalInstanceId ?? s_PaintedPanesOnlyId;
            if (room == null || wearerId == null) return;

            SeamlessInteriorInstance wearer;
            if (ModServices.InteriorRegistry.ActiveInteriors.TryGetValue(wearerId, out wearer)
                && wearer != null && wearer.MasterInterior != room) return;

            if (ModLogger.IsVerbose)
                ModLogger.Info($"[WINPORTAL] {s_WindowPortalInstanceId}: the views out of the windows were taken down before the room is copied, so the copy gets the room's own glass.");
            TeardownWindowPortals();
        }

        // One teardown step: a failure is logged and the next step still runs.
        private static void RunTeardownStep(string stepName, System.Action step)
        {
            try { step(); }
            catch (System.Exception exception) { ModLogger.ErrorOnce($"[WINPORTAL] Teardown step {stepName} failed", exception); }
        }

        private static void TeardownWindowPortals()
        {
            // Each cleanup step stands alone, so one failure does not abandon the rest and leave a half-removed portal system.

            RunTeardownStep(nameof(ParkedRoomShadow.EndHidingParkedRoomShadow), ParkedRoomShadow.EndHidingParkedRoomShadow);
            RunTeardownStep(nameof(ModServices.ParkedViewDistance.EndLimitingParkedViewDistance), ModServices.ParkedViewDistance.EndLimitingParkedViewDistance);
            RunTeardownStep(nameof(HiddenWindows.EndSkippingHiddenWindows), HiddenWindows.EndSkippingHiddenWindows);
            RunTeardownStep(nameof(WindowViewAmbient.EndWindowViewAmbient), WindowViewAmbient.EndWindowViewAmbient);
            RunTeardownStep(nameof(IndoorMoonlight.EndIndoorMoonlight), IndoorMoonlight.EndIndoorMoonlight);
            RunTeardownStep(nameof(WallCameras.TeardownWallCameras), WallCameras.TeardownWallCameras);
            RunTeardownStep(nameof(ModServices.ViewMotionVectors.TeardownViewMotion), ModServices.ViewMotionVectors.TeardownViewMotion);
            RunTeardownStep(nameof(BuildingToRoomSnow.TeardownGlassSnow), BuildingToRoomSnow.TeardownGlassSnow);
            RunTeardownStep(nameof(CoverLayers.TeardownWindowCoverLayers), CoverLayers.TeardownWindowCoverLayers);

            s_RowHiddenRoomObjects.Clear();   // before the list below switches them back on
            for (int index = 0; index < s_WindowPortalHiddenBackdrops.Count; index++)
            {
                var backdrop = s_WindowPortalHiddenBackdrops[index];
                // Unity's overloaded == detects a destroyed native object, so a null-reference check is not used: the clone may be torn down with backdrops still listed.
                if (backdrop != null) backdrop.enabled = true;
            }
            s_WindowPortalHiddenBackdrops.Clear();

            RestoreShownBackdrops();
            s_PaintedPanesOnlyId = null;
            s_WindowPortalWasDrawn.Clear();

            RemoveWindowPortalGlass();

            // Put the glass and frost back on every pane, not only the cleared ones, since the clone outlives the portal system and the snow slab lever can hide slabs on uncleared panes.
            for (int index = 0; index < s_WindowPortalOpenings.Count; index++)
            {
                SetRenderersEnabled(s_WindowPortalOpenings[index].Glass, true);
                SetRenderersEnabled(s_WindowPortalOpenings[index].Frost, true);
            }
            s_WindowPortalSnowSlabApplied = true;
            s_WindowPaneCleared.Clear();
            s_WindowPortalSpot.Clear();
            s_WindowPortalWorldOutward.Clear();
            s_WindowPortalViewStart.Clear();
            s_WindowPortalDelta.Clear();
            s_WindowPortalPairedCount = 0;

            DestroyWindowPortalRenderObjects();

            s_WindowPortalSlotCount = 0;
            s_WindowPortalInstanceId = null;
            s_WindowPortalKeepsOwnGlass = false;
        }

        // Gives the room's glass its own material back and destroys the made panes.
        private static void RemoveWindowPortalGlass()
        {
            // The glass gets its own material back first. The clone outlives the portal system, so a
            // pane left wearing ours would keep a destroyed material for the rest of the save.
            for (int index = 0; index < s_WindowPortalFrostedGlass.Count && index < s_WindowPortalFrostedGlassSaved.Count; index++)
            {
                var glassRenderer = s_WindowPortalFrostedGlass[index];
                if (glassRenderer != null) glassRenderer.sharedMaterials = s_WindowPortalFrostedGlassSaved[index];
            }
            s_WindowPortalFrostedGlass.Clear();
            s_WindowPortalFrostedGlassSaved.Clear();
            if (s_WindowPortalFrostMaterial != null) Object.Destroy(s_WindowPortalFrostMaterial);
            s_WindowPortalFrostMaterial = null;

            // The panes made for openings with no glass are ours, and go with the views.
            for (int index = 0; index < s_WindowPortalMadeGlass.Count; index++)
            {
                var made = s_WindowPortalMadeGlass[index];
                if (made == null) continue;
                var madeFilter = made.GetComponent<MeshFilter>();
                if (madeFilter != null && madeFilter.sharedMesh != null) Object.Destroy(madeFilter.sharedMesh);
                Object.Destroy(made);
            }
            s_WindowPortalMadeGlass.Clear();
        }

        // Destroys the view quads, cameras and materials, keeping the targets for the next visit.
        private static void DestroyWindowPortalRenderObjects()
        {
            for (int index = 0; index < s_WindowPortalQuads.Count; index++)
            {
                var quad = s_WindowPortalQuads[index];
                if (quad == null) continue;

                var filter = quad.GetComponent<MeshFilter>();
                if (filter != null && filter.sharedMesh != null) Object.Destroy(filter.sharedMesh);
                Object.Destroy(quad);
            }
            s_WindowPortalQuads.Clear();
            s_WindowPortalQuadTile.Clear();
            s_WindowPortalOpenings.Clear();

            if (s_WindowPortalCams != null)
            {
                for (int index = 0; index < s_WindowPortalCams.Length; index++)
                {
                    var camera = s_WindowPortalCams[index];
                    if (camera == null) continue;
                    // Clear targetTexture before destroying the camera, to avoid the "RenderTexture in use" warning.
                    camera.targetTexture = null;
                    Object.Destroy(camera.gameObject);
                }
                s_WindowPortalCams = null;
            }

            if (s_WindowPortalSlotTargets != null)
            {
                // Kept for the next visit, not released: see WINDOW_TARGETS_KEPT_SECONDS. The
                // cameras above were already pointed away from them.
                ReleaseKeptWindowTargets();
                s_KeptWindowTargets = s_WindowPortalSlotTargets;
                s_KeptWindowTargetsSince = Time.realtimeSinceStartup;
                s_WindowPortalSlotTargets = null;
            }

            if (s_WindowPortalSlotMaterials != null)
            {
                for (int index = 0; index < s_WindowPortalSlotMaterials.Length; index++)
                    if (s_WindowPortalSlotMaterials[index] != null) Object.Destroy(s_WindowPortalSlotMaterials[index]);
                s_WindowPortalSlotMaterials = null;
            }
        }
    }
}
