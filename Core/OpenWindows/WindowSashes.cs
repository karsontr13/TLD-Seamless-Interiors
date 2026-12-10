using Il2Cpp;
using MelonLoader;
using System.Collections.Generic;
using UnityEngine;

namespace SeamlessInteriors
{
    internal static class WindowSashes
    {
        // Opening a window: sash-model windows open and close by holding interact on the glass; the lower sash is built here from the frame's measure and slides up, and the glass and frost are cut at the meeting rail.

        private const float SASH_SLIDE_SECONDS = 1.2f;
        internal const float SASH_BAR = 0.045f, SASH_TOP_RAIL = 0.06f, SASH_RAIL_OVER_SEAM = 0.05f;
        // Off the frame's faces: coplanar faces flickered at the jambs, sill and corners.
        internal const float SASH_INSET = 0.002f, SASH_DEPTH_GAP = 0.006f;
        // Rides up this share of the lower half's height.
        internal const float SASH_SLIDE_SHARE = 0.95f;
        // 3 cm clear of the glass edge; 6 mm still showed a strip from below.
        internal const float SASH_GLASS_INTO_RAIL = 0.03f;
        // The farmhouse WindowC frame read 4 cm out on both sides.
        internal const float SASH_EDGE_OFF_GLASS = 0.035f;
        // The frame's room-side trim strip in GLB_WoodWallNatural_C01_Flat, so the sash matches its colour.
        private const float SASH_TEXTURE_ORIGIN_X = 0.25f, SASH_TEXTURE_ORIGIN_Y = 0.303f, SASH_TEXTURE_PER_METRE = 0.27f;
        internal const float SASH_OPEN_HOLD_SECONDS = 1f;
        // The cleaned-glass cover on a raised sash, seen from outside: just outward of its glass.
        internal const float SASH_COVER_PROUD = 0.004f;

        internal static readonly List<WindowSash> s_WindowSashes = new List<WindowSash>();
        private static string s_WindowSashesKey;
        // The first room window not yet looked at for a sash under that key.
        private static int s_NextSashRoomWindow;
        private static bool s_WindowSashesFailed;

        // Room windows standing open, by building. Written with the window record at the game's save.
        internal static readonly Dictionary<string, HashSet<int>> s_RoomWindowOpen = new Dictionary<string, HashSet<int>>();

        public static bool IsRoomWindowOpen(string instanceId, int roomWindow)
        {
            if (instanceId == null || roomWindow < 0) return false;
            WindowFrostState.EnsureWindowStateLoaded(instanceId);
            HashSet<int> open;
            return s_RoomWindowOpen.TryGetValue(instanceId, out open) && open.Contains(roomWindow);
        }

        public static void SetRoomWindowOpen(string instanceId, int roomWindow, bool open)
        {
            if (instanceId == null || roomWindow < 0) return;
            WindowFrostState.EnsureWindowStateLoaded(instanceId);
            HashSet<int> set;
            if (!s_RoomWindowOpen.TryGetValue(instanceId, out set)) { set = new HashSet<int>(); s_RoomWindowOpen[instanceId] = set; }
            if (open) set.Add(roomWindow); else set.Remove(roomWindow);
#if SI_MULTIPLAYER
            SharedWindows.ShareWindowChange(SharedWindows.SHARED_ROOM_WINDOW_OPEN, instanceId, roomWindow, open);
#endif
        }

        // A sash for this room window of the room the player is in, or null.
        internal static WindowSash SashOf(int opening)
        {
            for (int index = 0; index < s_WindowSashes.Count; index++) if (s_WindowSashes[index].Opening == opening) return s_WindowSashes[index];
            return null;
        }

        private static bool IsSashOpen(int opening) { return SashOf(opening) != null && IsRoomWindowOpen(WindowPortals.s_WindowPortalInstanceId, opening); }

        internal static int StateOf(WindowSash sash) { return sash.StateId >= 0 ? sash.StateId : sash.Opening; }

        // Any of the window's sashes open: the hall's casement is its own state.
        internal static bool IsAnySashOpen(int opening)
        {
            foreach (var sash in s_WindowSashes) if (sash.Opening == opening && IsRoomWindowOpen(WindowPortals.s_WindowPortalInstanceId, StateOf(sash))) return true;
            return false;
        }

        internal static WindowSash SashOfState(int state)
        {
            for (int index = 0; index < s_WindowSashes.Count; index++) if (StateOf(s_WindowSashes[index]) == state) return s_WindowSashes[index];
            return null;
        }

        // Every frame from OnUpdate, after the cover layers.
        internal static void TickWindowSashes()
        {
            if (s_WindowSashesFailed) return;
            try
            {
                // Turned off in the settings, the sashes go and every window stays shut.
                string key = WindowPortals.s_WindowPortalInstanceId == null || !SeamlessInteriorsMod.OpenableWindows ? null : WindowPortals.s_WindowPortalInstanceId + ":" + WindowPortals.s_WindowPortalOpenings.Count;
                // The cover layers measure the game's own window, so the sash waits until they are built and steps aside while they are rebuilt.
                if (key != null && CoverLayers.WindowCoverLayers && (CoverLayers.s_CoverLayersInstance != WindowPortals.s_WindowPortalInstanceId || CoverLayers.s_CoverLayersBuilt < CoverLayers.s_CoverLayers.Count))
                    key = null;
                // Nor while the view from outside still wears its resized copy of this room's frames.
                if (key != null && OutsideInHoldsFrames(WindowPortals.s_WindowPortalInstanceId)) key = null;
                // Nor while the raised sash made for that view still stands in the room.
                if (key != null && OutsideSashes.HasOutsideSashes(WindowPortals.s_WindowPortalInstanceId)) key = null;
                if (key != s_WindowSashesKey)
                {
                    TeardownWindowSashes();
                    s_WindowSashesKey = key;
                }
                if (s_WindowSashesKey != null) BuildNextWindowSash();

                float now = Time.realtimeSinceStartup;
                for (int index = 0; index < s_WindowSashes.Count; index++)
                {
                    var sash = s_WindowSashes[index];
                    if (!ModServices.LiveObjectCheck.IsAlive(sash.GameObject) || !ModServices.LiveObjectCheck.IsAlive(sash.PaneRoot)) { s_WindowSashesKey = null; return; }   // gone with its scene
                    // A hinged pair's frost is cut by its first sash for both.
                    if (sash.HingedPanes == null) FollowFrostLayer(sash);
                    else if (HallWindows.IsFirstHingedSash(sash)) HallWindows.FollowHallFrost(sash);
                    FollowGlass(sash);
                    SlideSash(sash, IsRoomWindowOpen(WindowPortals.s_WindowPortalInstanceId, StateOf(sash)) ? 1f : 0f, now);
                }
            }
            catch (System.Exception exception)
            {
                s_WindowSashesFailed = true;
                try { TeardownWindowSashes(); } catch (System.Exception cleanupException) { ModLogger.ErrorOnce("[WINDOW-SASH] TeardownWindowSashes failed", cleanupException); }
                ModLogger.ErrorOnce("[WINDOW-SASH] Turned off after an error", exception);
            }
        }

        // One window's sashes a frame: a whole room's in one frame stalled the entry for 100-240 ms.
        private static void BuildNextWindowSash()
        {
            if (s_NextSashRoomWindow >= WindowPortals.s_WindowPortalOpenings.Count) return;
            SeamlessInteriorInstance instance;
            if (!ModServices.InteriorRegistry.ActiveInteriors.TryGetValue(WindowPortals.s_WindowPortalInstanceId, out instance) || instance == null) return;
            BuildingWindowOverride row;
            if (!BuildingWindowOverrides.TryGetBuildingWindowOverride(instance.Config.ExteriorShellPrefabName, out row)) row = null;

            while (s_NextSashRoomWindow < WindowPortals.s_WindowPortalOpenings.Count)
            {
                int roomWindow = s_NextSashRoomWindow++;
                if (!IsOpenableWindow(row, roomWindow, WindowPortals.s_WindowPortalOpenings[roomWindow])) continue;
                BuildRoomWindowSashes(roomWindow);
                break;
            }
            if (ModLogger.IsVerbose && s_NextSashRoomWindow >= WindowPortals.s_WindowPortalOpenings.Count)
                ModLogger.Info($"[WINDOW-SASH] {WindowPortals.s_WindowPortalInstanceId}: {s_WindowSashes.Count} openable windows.");
        }

        private static void BuildRoomWindowSashes(int roomWindow)
        {
            string why;
            if (GarageWindows.IsHingedWindow(WindowPortals.s_WindowPortalOpenings[roomWindow]))
            {
                var hinged = HallWindows.BuildHallSashes(WindowPortals.s_WindowPortalOpenings[roomWindow], roomWindow, out why);
                if (hinged != null) s_WindowSashes.AddRange(hinged);
                if (why != null)
                    ModLogger.Warning($"[WINDOW-SASH] {WindowPortals.s_WindowPortalInstanceId}: room window {roomWindow} got no sash: {why}");
                return;
            }
            var sash = BuildSash(WindowPortals.s_WindowPortalOpenings[roomWindow], roomWindow, true, out why);
            if (sash == null) ModLogger.Warning($"[WINDOW-SASH] {WindowPortals.s_WindowPortalInstanceId}: room window {roomWindow} got no sash: {why}");
            else s_WindowSashes.Add(sash);
        }

        // The frame: the window's widest mesh that is not glass, frost or snow and is not deeper than a frame.
        internal static MeshFilter FindSashFrame(InteriorWindowOpening opening)
        {
            MeshFilter best = null;
            float bestArea = 0f;
            // Trapper's frame is the window object itself, 30 cm deep, with a flat painted view behind it.
            for (int childIndex = -1; childIndex < opening.PaneRoot.childCount; childIndex++)
            {
                var child = childIndex < 0 ? opening.PaneRoot : opening.PaneRoot.GetChild(childIndex);
                var meshFilter = child.GetComponent<MeshFilter>();
                var renderer = child.GetComponent<MeshRenderer>();
                if (meshFilter == null || renderer == null || meshFilter.sharedMesh == null || !meshFilter.sharedMesh.isReadable) continue;
                if (opening.Glass != null && opening.Glass.Contains(renderer)) continue;
                if (opening.Frost != null && opening.Frost.Contains(renderer)) continue;
                // A "_Shadow" child is the glass again in black, for shadows (farmhouse parlour).
                if (opening.Backdrop == renderer || child.name.Contains("Snow") || child.name.Contains("Shadow")) continue;
                // Measured on the mesh: a world box of a window on a slanted wall is far deeper than the window.
                var worldVertices = WorldVerts(meshFilter);
                float depth = ExtentAlong(worldVertices, opening.Outward);
                if (depth > 0.35f || depth < 0.01f) continue;
                float area = ExtentAlong(worldVertices, opening.Right) * ExtentAlong(worldVertices, opening.Up);
                if (area > bestArea) { bestArea = area; best = meshFilter; }
            }
            return best;
        }

        private static float ExtentAlong(Vector3[] worldVertices, Vector3 axis)
        {
            float lowerBound = float.MaxValue, upperBound = float.MinValue;
            for (int index = 0; index < worldVertices.Length; index++)
            {
                float distance = NoGarbageMath.Dot(worldVertices[index], axis);
                lowerBound = System.Math.Min(lowerBound, distance); upperBound = System.Math.Max(upperBound, distance);
            }
            return upperBound - lowerBound;
        }

        internal static Vector3[] CopyVerts(Mesh mesh)
        {
            var source = mesh.vertices;
            var copiedVertices = new Vector3[source.Length];
            for (int index = 0; index < copiedVertices.Length; index++) copiedVertices[index] = source[index];
            return copiedVertices;
        }

        // Keeps each mesh's world vertices while one window's sashes are being built.
        internal static void BeginSashVertexCache() => s_SashBuildWorldVertices = new Dictionary<int, CachedWorldVertices>();

        internal static void EndSashVertexCache() => s_SashBuildWorldVertices = null;

        internal static WindowSash BuildSash(InteriorWindowOpening opening, int index, bool cutFrame, out string why)
        {
            BeginSashVertexCache();
            try { return BuildSashForModel(opening, index, cutFrame, out why); }
            finally { EndSashVertexCache(); }
        }

        private static WindowSash BuildSashForModel(InteriorWindowOpening opening, int index, bool cutFrame, out string why)
        {
            if (IsSlideRightWindowModel(opening)) return BuildPaneSash(opening, index, false, out why);
            if (IsWindowModel(opening, PANE_SLIDE_UP_WINDOW_MODELS)) return BuildPaneSash(opening, index, true, out why);
            if (IsWindowModel(opening, GLASS_ONLY_SLIDE_UP_MODELS)) return BuildGlassOnlySash(opening, index, out why);
            return SlideUpSashes.BuildSlideUpSash(opening, index, cutFrame, out why);
        }

        // Glass-only window objects: the lower pane rides up on a sash on the room side without cutting the walls; unreadable glass is cut from a GPU copy.
        private static WindowSash BuildGlassOnlySash(InteriorWindowOpening opening, int index, out string why)
        {
            why = null;
            Transform paneRoot = opening.PaneRoot;
            if (paneRoot == null) { why = "no window object"; return null; }
            if (paneRoot.Find("SI_Sash") != null) { why = "already has one"; return null; }
            MeshRenderer glassRenderer = opening.Glass != null && opening.Glass.Count > 0 ? opening.Glass[0] as MeshRenderer : null;
            MeshFilter glassMeshFilter = glassRenderer != null ? glassRenderer.GetComponent<MeshFilter>() : null;
            if (glassMeshFilter == null || glassMeshFilter.sharedMesh == null) { why = "no glass"; return null; }
            Mesh own = glassMeshFilter.sharedMesh;
            Mesh source = own.isReadable ? own : MeshReadback.ReadableCopyFromGpu(own, 1);
            if (source == null) { why = "glass could not be read"; return null; }

            try
            {
                Vector3 origin = opening.GlassCenter, rightDirection = opening.Right, upDirection = opening.Up, outwardDirection = opening.Outward;
                var vertices = source.vertices;
                var triangles = source.triangles;
                var spans = new List<Vector2>();
                float minimumRight = float.MaxValue, maximumRight = float.MinValue;
                for (int innerIndex = 0; innerIndex + 2 < triangles.Length; innerIndex += 3)
                {
                    float lowerBound = float.MaxValue, upperBound = float.MinValue;
                    for (int cornerIndex = 0; cornerIndex < 3; cornerIndex++)
                    {
                        Vector3 cornerOffset = glassMeshFilter.transform.TransformPoint(vertices[triangles[innerIndex + cornerIndex]]) - origin;
                        float upCoordinate = Vector3.Dot(cornerOffset, upDirection), rightCoordinate = Vector3.Dot(cornerOffset, rightDirection);
                        lowerBound = Mathf.Min(lowerBound, upCoordinate); upperBound = Mathf.Max(upperBound, upCoordinate);
                        minimumRight = Mathf.Min(minimumRight, rightCoordinate); maximumRight = Mathf.Max(maximumRight, rightCoordinate);
                    }
                    spans.Add(new Vector2(lowerBound, upperBound));
                }
                if (spans.Count == 0) { why = "no glass triangles"; return null; }
                spans.Sort((first, second) => first.x.CompareTo(second.x));
                // The seam: where the lower pane's top meets the next pane's bottom, a gap or edge to edge.
                float bottom = spans[0].x, reached = spans[0].y, seam = float.NaN, top = float.MinValue;
                foreach (var span in spans) top = Mathf.Max(top, span.y);
                foreach (var span in spans)
                {
                    if (float.IsNaN(seam) && span.x >= reached - GLASS_ONLY_SEAM_TOUCH && span.x - bottom > 0.15f && top - span.x > 0.15f) seam = span.x;
                    reached = Mathf.Max(reached, span.y);
                }
                if (float.IsNaN(seam)) { why = "not two panes"; return null; }
                float seamShare = (seam - bottom) / Mathf.Max(top - bottom, 0.01f);

                // The frame's look: the room's walls round the window, which hold it.
                MeshRenderer walls = null; float wallsSize = 0f;
                if (paneRoot.parent != null)
                    foreach (var meshRenderer in paneRoot.parent.GetComponentsInChildren<MeshRenderer>(true))
                    {
                        if (meshRenderer == glassRenderer || meshRenderer.transform.IsChildOf(paneRoot) || meshRenderer.sharedMaterial == null || !meshRenderer.bounds.Contains(origin)) continue;
                        float size = meshRenderer.bounds.size.sqrMagnitude;
                        if (size > wallsSize) { wallsSize = size; walls = meshRenderer; }
                    }
                if (walls == null) { why = "no walls round the window"; return null; }

                const float OVER = 0.03f;
                var sash = new WindowSash { Opening = index, PaneRoot = paneRoot, Up = upDirection, Right = rightDirection, Outward = outwardDirection, Seam = seam, SeamShare = seamShare };
                float frontOffset = -GLASS_ONLY_SASH_IN, backOffset = frontOffset - 0.024f;
                sash.SashMid = (backOffset + frontOffset) * 0.5f;
                sash.EdgeLeft = minimumRight - OVER; sash.EdgeRight = maximumRight + OVER; sash.EdgeBottom = bottom - OVER;
                sash.RailTop = seam + OVER;
                // Up until its bottom rail meets the seam.
                sash.Slide = seam - sash.EdgeBottom;

                sash.GameObject = new GameObject("SI_Sash");
                sash.GameObject.layer = walls.gameObject.layer;
                sash.GameObject.transform.SetParent(paneRoot, false);
                sash.SashMesh = BuildSashMesh(paneRoot, origin, rightDirection, upDirection, outwardDirection, sash.EdgeLeft, sash.EdgeRight, sash.EdgeBottom, sash.RailTop, backOffset, frontOffset);
                sash.GameObject.AddComponent<MeshFilter>().sharedMesh = sash.SashMesh;
                var sashRenderer = sash.GameObject.AddComponent<MeshRenderer>();
                sashRenderer.sharedMaterial = walls.sharedMaterial;
                sashRenderer.lightProbeUsage = walls.lightProbeUsage;

                sash.GlassMf = glassMeshFilter;
                sash.GlassRenderer = glassRenderer;
                sash.GlassOwn = own;
                sash.GlassUpper = SlideUpSashes.CutMeshAtSeam(source, glassMeshFilter.transform, origin, upDirection, seam, true);
                sash.GlassLower = SlideUpSashes.CutMeshAtSeam(source, glassMeshFilter.transform, origin, upDirection, seam, false);
                SlideUpSashes.KeepInsideSash(sash.GlassLower, glassMeshFilter.transform, origin, rightDirection, upDirection, sash);
                glassMeshFilter.sharedMesh = sash.GlassUpper;
                var lowGlassGameObject = new GameObject("SI_SashGlass");
                lowGlassGameObject.layer = glassMeshFilter.gameObject.layer;
                lowGlassGameObject.transform.SetParent(sash.GameObject.transform, false);
                lowGlassGameObject.transform.position = glassMeshFilter.transform.position + outwardDirection * sash.SashMid;
                lowGlassGameObject.transform.rotation = glassMeshFilter.transform.rotation;
                lowGlassGameObject.transform.localScale = glassMeshFilter.transform.localScale;
                lowGlassGameObject.AddComponent<MeshFilter>().sharedMesh = sash.GlassLower;
                sash.LowGlass = lowGlassGameObject.AddComponent<MeshRenderer>();
                FollowGlass(sash);
                return sash;
            }
            finally
            {
                if (source != own) Object.Destroy(source);
            }
        }

        // Windows with a pane per sash and the frame in the building's window mesh: the pane goes on a sash sliding in front of the frame's face; A is the slide direction, B across it.
        private static WindowSash BuildPaneSash(InteriorWindowOpening opening, int index, bool up, out string why)
        {
            why = null;
            Transform paneRoot = opening.PaneRoot;
            if (paneRoot == null) { why = "no window object"; return null; }
            if (paneRoot.Find("SI_Sash") != null) { why = "already has one"; return null; }
            MeshRenderer glassRenderer = null;
            MeshFilter glassMeshFilter = null;
            if (opening.Glass != null)
                foreach (var renderer in opening.Glass)
                {
                    var meshFilter = renderer != null ? renderer.GetComponent<MeshFilter>() : null;
                    if (meshFilter != null && meshFilter.sharedMesh != null && meshFilter.sharedMesh.isReadable) { glassRenderer = renderer as MeshRenderer; glassMeshFilter = meshFilter; break; }
                }
            if (glassMeshFilter == null || glassRenderer == null) { why = "no readable glass"; return null; }

            Vector3 origin = opening.GlassCenter, firstAxis = up ? opening.Up : opening.Right, secondAxis = up ? opening.Right : opening.Up, outwardDirection = opening.Outward;
            // The panes: the widest stretch across the window that no glass triangle covers is the post.
            var glassVerts = CopyVerts(glassMeshFilter.sharedMesh);
            var across = new float[glassVerts.Length];
            float glassBottom = float.MaxValue, glassTop = float.MinValue;
            for (int innerIndex = 0; innerIndex < glassVerts.Length; innerIndex++)
            {
                Vector3 cornerOffset = glassMeshFilter.transform.TransformPoint(glassVerts[innerIndex]) - origin;
                across[innerIndex] = Vector3.Dot(cornerOffset, firstAxis);
                float heightCoordinate = Vector3.Dot(cornerOffset, secondAxis);
                glassBottom = Mathf.Min(glassBottom, heightCoordinate); glassTop = Mathf.Max(glassTop, heightCoordinate);
            }
            var spans = new List<Vector2>();
            var triangles = glassMeshFilter.sharedMesh.triangles;
            for (int innerIndex = 0; innerIndex + 2 < triangles.Length; innerIndex += 3)
            {
                float firstAcross = across[triangles[innerIndex]], secondAcross = across[triangles[innerIndex + 1]], thirdAcross = across[triangles[innerIndex + 2]];
                spans.Add(new Vector2(Mathf.Min(firstAcross, Mathf.Min(secondAcross, thirdAcross)), Mathf.Max(firstAcross, Mathf.Max(secondAcross, thirdAcross))));
            }
            if (spans.Count == 0) { why = "no glass triangles"; return null; }
            spans.Sort((first, second) => first.x.CompareTo(second.x));
            float glassLeft = spans[0].x, glassRight = spans[0].y, postLeft = 0f, postRight = 0f;
            foreach (var span in spans)
            {
                if (span.x > glassRight && span.x - glassRight > postRight - postLeft) { postLeft = glassRight; postRight = span.x; }
                glassRight = Mathf.Max(glassRight, span.y);
            }
            if (postRight - postLeft < 0.02f || postLeft - glassLeft < 0.2f || glassRight - postRight < 0.2f) { why = "not two panes"; return null; }
            float seam = (postLeft + postRight) * 0.5f;

            if (!TryFindPostFace(paneRoot, glassMeshFilter, new SashAxes { Origin = origin, First = firstAxis, Second = secondAxis, Outward = outwardDirection }, postLeft, postRight, glassBottom, glassTop, ref why, seam, out MeshFilter frameMeshFilter, out float face, out Vector2 frameTextureCoordinate)) return null;

            // Over the frame round the moving pane by a few centimetres, so no gap shows at its edges.
            const float OVER = 0.03f;
            var sash = new WindowSash { Opening = index, PaneRoot = paneRoot, Up = firstAxis, Right = secondAxis, Outward = outwardDirection, Seam = seam };
            float frontOffset = face - SASH_DEPTH_GAP, backOffset = frontOffset - 0.024f;
            sash.SashMid = (backOffset + frontOffset) * 0.5f;
            sash.EdgeLeft = glassBottom - OVER; sash.EdgeRight = glassTop + OVER; sash.EdgeBottom = glassLeft - OVER;
            sash.RailTop = postLeft + OVER;
            // Its back edge stops at the post, clear of the pane it opens.
            sash.Slide = postLeft - sash.EdgeBottom;

            sash.GameObject = new GameObject("SI_Sash");
            sash.GameObject.layer = frameMeshFilter.gameObject.layer;
            sash.GameObject.transform.SetParent(paneRoot, false);
            sash.SashMesh = BuildSashMesh(paneRoot, origin, secondAxis, firstAxis, outwardDirection, sash.EdgeLeft, sash.EdgeRight, sash.EdgeBottom, sash.RailTop, backOffset, frontOffset);
            // Each bar is laid on the post's face as the frame textures it, along and across, so it carries the
            // frame's grain and wear: one point was a flat colour, and one line of it streaked.
            LayBarsOnFrame(sash.SashMesh, paneRoot, frameMeshFilter, new SashAxes { Origin = origin, First = firstAxis, Second = secondAxis, Outward = outwardDirection }, postLeft, postRight, sash.EdgeLeft + 0.04f, frameTextureCoordinate);
            sash.GameObject.AddComponent<MeshFilter>().sharedMesh = sash.SashMesh;
            var frameRenderer = frameMeshFilter.GetComponent<MeshRenderer>();
            var sashRenderer = sash.GameObject.AddComponent<MeshRenderer>();
            sashRenderer.sharedMaterial = frameRenderer.sharedMaterial;
            sashRenderer.lightProbeUsage = frameRenderer.lightProbeUsage;

            HangMovingPaneOnSash(sash, glassMeshFilter, glassRenderer, new SashAxes { Origin = origin, First = firstAxis, Second = secondAxis, Outward = outwardDirection }, seam);
            return sash;
        }

        // The frame's room face on the post between the panes and its texture spot.
        private static bool TryFindPostFace(Transform paneRoot, MeshFilter glassMeshFilter, SashAxes axes, float postLeft, float postRight, float glassBottom, float glassTop, ref string why, float seam, out MeshFilter frameMeshFilter, out float face, out Vector2 frameTextureCoordinate)
        {
            frameMeshFilter = default;
            face = default;
            frameTextureCoordinate = default;
            // The frame's room face on the post, and its material and colour there.
            frameMeshFilter = null;
            face = float.MaxValue;
            frameTextureCoordinate = Vector2.zero;
            if (paneRoot.parent != null)
                foreach (var meshFilter in paneRoot.parent.GetComponentsInChildren<MeshFilter>(true))
                {
                    if (meshFilter == glassMeshFilter || meshFilter.transform.IsChildOf(paneRoot) || meshFilter.sharedMesh == null || !meshFilter.sharedMesh.isReadable || meshFilter.name.StartsWith("SI_") || meshFilter.name.Contains("Glass")) continue;
                    var renderer = meshFilter.GetComponent<MeshRenderer>();
                    if (renderer == null || !renderer.bounds.Contains(axes.Origin)) continue;
                    var worldVertices = WorldVerts(meshFilter);
                    Vector2[] uvs = meshFilter.sharedMesh.uv;
                    for (int innerIndex = 0; innerIndex < worldVertices.Length; innerIndex++)
                    {
                        Vector3 cornerOffset = NoGarbageMath.Sub(worldVertices[innerIndex], axes.Origin);
                        float acrossCoordinate = NoGarbageMath.Dot(cornerOffset, axes.First), heightCoordinate = NoGarbageMath.Dot(cornerOffset, axes.Second), depthCoordinate = NoGarbageMath.Dot(cornerOffset, axes.Outward);
                        if (acrossCoordinate < postLeft - 0.005f || acrossCoordinate > postRight + 0.005f || heightCoordinate < glassBottom - 0.02f || heightCoordinate > glassTop + 0.02f || depthCoordinate > 0.01f || depthCoordinate < -0.15f) continue;
                        if (depthCoordinate < face) { face = depthCoordinate; frameMeshFilter = meshFilter; frameTextureCoordinate = innerIndex < uvs.Length ? uvs[innerIndex] : Vector2.zero; }
                    }
                }
            if (frameMeshFilter == null) { why = "no frame post between the panes"; return false; }
            // A corner's colour lay on the texture's dark outline; the post's middle is the frame's.
            frameTextureCoordinate = FaceTextureCoordinateAt(frameMeshFilter, axes, new Vector2(seam, (glassBottom + glassTop) * 0.5f), frameTextureCoordinate);
            return true;
        }

        // Splits the glass at the seam and puts the moving pane on the sash.
        private static void HangMovingPaneOnSash(WindowSash sash, MeshFilter glassMeshFilter, MeshRenderer glassRenderer, SashAxes axes, float seam)
        {
            sash.GlassMf = glassMeshFilter;
            sash.GlassRenderer = glassRenderer;
            sash.GlassOwn = glassMeshFilter.sharedMesh;
            sash.GlassUpper = SlideUpSashes.CutMeshAtSeam(sash.GlassOwn, glassMeshFilter.transform, axes.Origin, axes.First, seam, true);
            sash.GlassLower = SlideUpSashes.CutMeshAtSeam(sash.GlassOwn, glassMeshFilter.transform, axes.Origin, axes.First, seam, false);
            SlideUpSashes.KeepInsideSash(sash.GlassLower, glassMeshFilter.transform, axes.Origin, axes.Second, axes.First, sash);
            glassMeshFilter.sharedMesh = sash.GlassUpper;
            var lowGlassGameObject = new GameObject("SI_SashGlass");
            lowGlassGameObject.layer = glassMeshFilter.gameObject.layer;
            lowGlassGameObject.transform.SetParent(sash.GameObject.transform, false);
            lowGlassGameObject.transform.position = glassMeshFilter.transform.position + axes.Outward * sash.SashMid;
            lowGlassGameObject.transform.rotation = glassMeshFilter.transform.rotation;
            lowGlassGameObject.transform.localScale = glassMeshFilter.transform.localScale;
            lowGlassGameObject.AddComponent<MeshFilter>().sharedMesh = sash.GlassLower;
            sash.LowGlass = lowGlassGameObject.AddComponent<MeshRenderer>();
            FollowGlass(sash);
        }

        // Each bar is laid on the frame's face using the frame's own texture coordinates so it carries the frame's grain and wear.
        // Returns the frame's faces it read, so a caller that needs them again does not read the mesh twice.
        internal static FrameFaces LayBarsOnFrame(Mesh sashMesh, Transform paneRoot, MeshFilter frameMeshFilter, SashAxes axes, float postLow, float postHigh, float secondAxisStart, Vector2 fallback)
        {
            var frame = new FrameFaces(frameMeshFilter, axes.Origin, axes.First, axes.Second, axes.Outward);
            float postIn = postLow + 0.005f;
            int triangle;
            Vector2 originTextureCoordinate = frame.TextureCoordinateAt(new Vector2(postIn, secondAxisStart), fallback, out triangle);
            Vector2 perSecondAxis = (frame.TextureCoordinateAt(new Vector2(postIn, secondAxisStart + 0.3f), originTextureCoordinate, out triangle) - originTextureCoordinate) / 0.3f;
            Vector2 perFirstAxis = (frame.TextureCoordinateAt(new Vector2(postIn + 0.02f, secondAxisStart), originTextureCoordinate, out triangle) - originTextureCoordinate) / 0.02f;
            float postSpan = Mathf.Max(postHigh - postLow - 0.01f, 0.005f);
            var local = sashMesh.vertices;
            var barTextureCoordinate = new Vector2[local.Length];
            // BuildSashMesh: 24 points a bar; the two rails first (along B), then the two stiles (along A).
            for (int bar = 0; bar * 24 < local.Length; bar++)
            {
                Vector3 along = bar < 2 ? axes.Second : axes.First, crossAxis = bar < 2 ? axes.First : axes.Second;
                float lowestAlong = float.MaxValue, lowestAcross = float.MaxValue;
                for (int innerIndex = bar * 24; innerIndex < bar * 24 + 24; innerIndex++)
                {
                    Vector3 cornerOffset = paneRoot.TransformPoint(local[innerIndex]) - axes.Origin;
                    lowestAlong = Mathf.Min(lowestAlong, Vector3.Dot(cornerOffset, along));
                    lowestAcross = Mathf.Min(lowestAcross, Vector3.Dot(cornerOffset, crossAxis) + Vector3.Dot(cornerOffset, axes.Outward));
                }
                for (int innerIndex = bar * 24; innerIndex < bar * 24 + 24; innerIndex++)
                {
                    Vector3 cornerOffset = paneRoot.TransformPoint(local[innerIndex]) - axes.Origin;
                    // A face spans the bar's length and one of its width or depth; the other is fixed on it.
                    float alongDistance = Vector3.Dot(cornerOffset, along) - lowestAlong, crossDistance = Vector3.Dot(cornerOffset, crossAxis) + Vector3.Dot(cornerOffset, axes.Outward) - lowestAcross;
                    barTextureCoordinate[innerIndex] = originTextureCoordinate + perSecondAxis * alongDistance + perFirstAxis * Mathf.Repeat(crossDistance, postSpan);
                }
            }
            sashMesh.uv = barTextureCoordinate;
            return frame;
        }

        // World points already worked out for the sash being built; null outside a build, where meshes may change. Read only.
        private static Dictionary<int, CachedWorldVertices> s_SashBuildWorldVertices;

        internal static Vector3[] WorldVerts(MeshFilter meshFilter)
        {
            Mesh mesh = meshFilter.sharedMesh;
            Matrix4x4 localToWorld = meshFilter.transform.localToWorldMatrix;
            if (s_SashBuildWorldVertices == null) return ComputeWorldVertices(mesh, localToWorld);

            int meshId = mesh.GetInstanceID();
            CachedWorldVertices cached;
            if (s_SashBuildWorldVertices.TryGetValue(meshId, out cached) && cached.LocalToWorld == localToWorld) return cached.Points;
            Vector3[] points = ComputeWorldVertices(mesh, localToWorld);
            s_SashBuildWorldVertices[meshId] = new CachedWorldVertices { LocalToWorld = localToWorld, Points = points };
            return points;
        }

        // A mesh's points in world space, worked out here from its matrix: one engine call a point froze the game
        // on a house's whole interior mesh (12 000 points, Grey Mother's).
        private static Vector3[] ComputeWorldVertices(Mesh mesh, Matrix4x4 localToWorld)
        {
            var localVertices = mesh.vertices;
            int vertexCount = localVertices.Length;
            var worldVertices = new Vector3[vertexCount];
            for (int index = 0; index < vertexCount; index++)
            {
                Vector3 localVertex = localVertices[index];
                float vertexX = localVertex.x, vertexY = localVertex.y, vertexZ = localVertex.z;
                Vector3 worldVertex = default(Vector3);
                worldVertex.x = localToWorld.m00 * vertexX + localToWorld.m01 * vertexY + localToWorld.m02 * vertexZ + localToWorld.m03;
                worldVertex.y = localToWorld.m10 * vertexX + localToWorld.m11 * vertexY + localToWorld.m12 * vertexZ + localToWorld.m13;
                worldVertex.z = localToWorld.m20 * vertexX + localToWorld.m21 * vertexY + localToWorld.m22 * vertexZ + localToWorld.m23;
                worldVertices[index] = worldVertex;
            }
            return worldVertices;
        }

        // The texture point on the room-most face of the mesh at (a, b), or fallback when no face lies there.
        private static Vector2 FaceTextureCoordinateAt(MeshFilter meshFilter, SashAxes axes, Vector2 point, Vector2 fallback)
        {
            int triangle;
            return new FrameFaces(meshFilter, axes.Origin, axes.First, axes.Second, axes.Outward).TextureCoordinateAt(point, fallback, out triangle);
        }

        private static Mesh BuildSashMesh(Transform paneRoot, Vector3 origin, Vector3 rightDirection, Vector3 upDirection, Vector3 outwardDirection,
                                          float leftEdge, float rightEdge, float bottomEdge, float topEdge, float backOffset, float frontOffset)
        {
            return BuildSashMesh(paneRoot, origin, rightDirection, upDirection, outwardDirection, new[] { leftEdge, rightEdge }, bottomEdge, topEdge, backOffset, frontOffset);
        }

        internal static Mesh BuildSashMesh(Transform paneRoot, Vector3 origin, Vector3 rightDirection, Vector3 upDirection, Vector3 outwardDirection,
                                          float[] bays, float bottomEdge, float topEdge, float backOffset, float frontOffset)
        {
            var vertices = new List<Vector3>();
            var uvs = new List<Vector2>();
            var triangles = new List<int>();
            float barWidth = SASH_BAR;
            for (int bayIndex = 0; bayIndex + 1 < bays.Length; bayIndex += 2)
            {
                float leftEdge = bays[bayIndex], rightEdge = bays[bayIndex + 1];
                AddSashBar(vertices, uvs, triangles, leftEdge + barWidth, rightEdge - barWidth, bottomEdge, bottomEdge + barWidth, backOffset, frontOffset);
                AddSashBar(vertices, uvs, triangles, leftEdge + barWidth, rightEdge - barWidth, topEdge - SASH_TOP_RAIL, topEdge, backOffset, frontOffset);
                AddSashBar(vertices, uvs, triangles, leftEdge, leftEdge + barWidth, bottomEdge, topEdge, backOffset, frontOffset);
                AddSashBar(vertices, uvs, triangles, rightEdge - barWidth, rightEdge, bottomEdge, topEdge, backOffset, frontOffset);
            }

            var local = new Vector3[vertices.Count];
            for (int index = 0; index < local.Length; index++)
                local[index] = paneRoot.InverseTransformPoint(origin + rightDirection * vertices[index].x + upDirection * vertices[index].y + outwardDirection * vertices[index].z);
            WindSashFaces(local, triangles);
            var mesh = new Mesh { name = "SI_Sash" };
            mesh.vertices = local;
            mesh.uv = uvs.ToArray();
            mesh.triangles = triangles.ToArray();
            mesh.RecalculateNormals();
            mesh.RecalculateBounds();
            return mesh;
        }

        // One box in (right, up, out), grain along its long side.
        internal static void AddSashBar(List<Vector3> vertices, List<Vector2> uvs, List<int> triangles,
                                       float leftEdge, float rightEdge, float bottomEdge, float topEdge, float backOffset, float frontOffset)
        {
            var boxCorners = new Vector3[8];
            for (int index = 0; index < 8; index++) boxCorners[index] = new Vector3((index & 1) == 0 ? leftEdge : rightEdge, (index & 2) == 0 ? bottomEdge : topEdge, (index & 4) == 0 ? backOffset : frontOffset);
            int longAxis = topEdge - bottomEdge > rightEdge - leftEdge ? 1 : 0;
            int[][] faces = { new[] { 0, 2, 6, 4 }, new[] { 1, 5, 7, 3 }, new[] { 0, 4, 5, 1 }, new[] { 2, 3, 7, 6 }, new[] { 0, 1, 3, 2 }, new[] { 4, 6, 7, 5 } };
            int[] faceAxis = { 0, 0, 1, 1, 2, 2 };
            for (int faceIndex = 0; faceIndex < 6; faceIndex++)
            {
                int firstVertexIndex = vertices.Count;
                int normalAxis = faceAxis[faceIndex];
                int firstTextureAxis = normalAxis == longAxis ? (normalAxis == 1 ? 0 : 1) : longAxis;
                int secondTextureAxis = 3 - normalAxis - firstTextureAxis;
                for (int deepIndex = 0; deepIndex < 4; deepIndex++)
                {
                    Vector3 cornerPoint = boxCorners[faces[faceIndex][deepIndex]];
                    vertices.Add(cornerPoint);
                    Vector3 cornerOffset = cornerPoint - boxCorners[0];
                    uvs.Add(new Vector2(SASH_TEXTURE_ORIGIN_X + SASH_TEXTURE_PER_METRE * cornerOffset[firstTextureAxis], SASH_TEXTURE_ORIGIN_Y + SASH_TEXTURE_PER_METRE * cornerOffset[secondTextureAxis]));
                }
                // Wound once the points are in the mesh's own space (WindSashFaces).
                triangles.Add(firstVertexIndex); triangles.Add(firstVertexIndex + 1); triangles.Add(firstVertexIndex + 2); triangles.Add(firstVertexIndex); triangles.Add(firstVertexIndex + 2); triangles.Add(firstVertexIndex + 3);
            }
        }

        // Each face turned to face away from its bar's middle; both windings at once made the normals cancel (black).
        internal static void WindSashFaces(Vector3[] vertices, List<int> triangles)
        {
            for (int barStart = 0; barStart < vertices.Length; barStart += 24)
            {
                Vector3 mid = Vector3.zero;
                for (int innerIndex = 0; innerIndex < 24; innerIndex++) mid += vertices[barStart + innerIndex];
                mid /= 24f;
                for (int faceIndex = 0; faceIndex < 6; faceIndex++)
                {
                    int faceStart = barStart + faceIndex * 4, triangleStart = (barStart / 24) * 36 + faceIndex * 6;
                    Vector3 faceNormal = Vector3.Cross(vertices[faceStart + 1] - vertices[faceStart], vertices[faceStart + 2] - vertices[faceStart]);
                    Vector3 faceCenter = (vertices[faceStart] + vertices[faceStart + 1] + vertices[faceStart + 2] + vertices[faceStart + 3]) * 0.25f;
                    if (Vector3.Dot(faceNormal, faceCenter - mid) > 0f) continue;
                    triangles[triangleStart + 1] = faceStart + 2; triangles[triangleStart + 2] = faceStart + 1;
                    triangles[triangleStart + 4] = faceStart + 3; triangles[triangleStart + 5] = faceStart + 2;
                }
            }
        }

        // The lower pane's glass shows when the game's glass does, in the material it has.
        internal static void FollowGlass(WindowSash sash)
        {
            // Every frame per sash: Unity's null tests and != leave garbage (NoGarbageMath.cs).
            if (!ModServices.LiveObjectCheck.IsAlive(sash.LowGlass) || !ModServices.LiveObjectCheck.IsAlive(sash.GlassRenderer)) return;
            bool shown = sash.GlassRenderer.enabled && !sash.NoGameGlass;
            if (sash.LowGlass.enabled != shown) sash.LowGlass.enabled = shown;
            var gameMaterial = sash.GlassRenderer.sharedMaterial;
            if (!NoGarbageMath.SameObject(sash.LowGlass.sharedMaterial, gameMaterial)) sash.LowGlass.sharedMaterial = gameMaterial;
        }

        // The cover layer's frost quad is cut at the seam once it exists, and again whenever it is remade.
        private static void FollowFrostLayer(WindowSash sash)
        {
            GameObject frost = null;
            WindowCoverLayer layer = null;
            if (CoverLayers.WindowCoverLayers && sash.Opening < CoverLayers.s_CoverLayers.Count && sash.Opening < WindowPortals.s_WindowPortalOpenings.Count) layer = CoverLayers.s_CoverLayers[sash.Opening];
            if (layer != null) frost = layer.FrostGameObject;

            // Every frame per sash: Unity's null tests and != leave garbage (NoGarbageMath.cs).
            bool frostAlive = ModServices.LiveObjectCheck.IsAlive(frost);
            if (!NoGarbageMath.SameObject(frost, sash.TrackedFrost))
            {
                DropSashFrost(sash);
                sash.TrackedFrost = frost;
                if (frostAlive) SplitSashFrost(sash, layer);
            }
            if (ModServices.LiveObjectCheck.IsAlive(sash.LowFrost) && frostAlive)
            {
                bool frostActive = frost.activeSelf;
                if (sash.LowFrost.activeSelf != frostActive) sash.LowFrost.SetActive(frostActive);
            }
        }

        private static void SplitSashFrost(WindowSash sash, WindowCoverLayer layer)
        {
            var meshFilter = layer.FrostGameObject.GetComponent<MeshFilter>();
            if (meshFilter == null || meshFilter.sharedMesh == null) return;
            var opening = WindowPortals.s_WindowPortalOpenings[sash.Opening];
            // Along the sash's own axes: its Up is the way it slides, for a side slider the window's right.
            Vector3 origin = opening.GlassCenter, firstAxis = sash.Up, secondAxis = sash.Right, outwardDirection = opening.Outward;
            // A rectangle in world space; each corner is kept in its place in the quad, so the faces keep their winding.
            var localVertices = CopyVerts(meshFilter.sharedMesh);
            if (localVertices.Length != 4) return;
            Transform transform = meshFilter.transform;
            var originalTextureCoordinates = meshFilter.sharedMesh.uv;
            if (originalTextureCoordinates.Length != 4) return;
            var firstCoordinates = new float[4];
            var secondCoordinates = new float[4];
            for (int index = 0; index < 4; index++) { Vector3 cornerOffset = transform.TransformPoint(localVertices[index]) - origin; firstCoordinates[index] = Vector3.Dot(cornerOffset, firstAxis); secondCoordinates[index] = Vector3.Dot(cornerOffset, secondAxis); }
            float firstMinimum = Mathf.Min(Mathf.Min(firstCoordinates[0], firstCoordinates[1]), Mathf.Min(firstCoordinates[2], firstCoordinates[3])), firstMaximum = Mathf.Max(Mathf.Max(firstCoordinates[0], firstCoordinates[1]), Mathf.Max(firstCoordinates[2], firstCoordinates[3]));
            float secondMinimum = Mathf.Min(Mathf.Min(secondCoordinates[0], secondCoordinates[1]), Mathf.Min(secondCoordinates[2], secondCoordinates[3])), secondMaximum = Mathf.Max(Mathf.Max(secondCoordinates[0], secondCoordinates[1]), Mathf.Max(secondCoordinates[2], secondCoordinates[3]));
            if (firstMaximum - firstMinimum < 0.05f || secondMaximum - secondMinimum < 0.05f) return;
            float seamFraction = (sash.Seam - firstMinimum) / (firstMaximum - firstMinimum);
            if (seamFraction <= 0.01f || seamFraction >= 0.99f) return;

            // The upper part starts at the rail's top: from the seam it lay over the rail, hidden by the shut
            // sash's top rail, and showed below the raised one.
            float upperBottom = Mathf.Max(sash.Seam, sash.RailTop);
            sash.FrostOwn = meshFilter.sharedMesh;
            sash.FrostUpper = Object.Instantiate(sash.FrostOwn);
            var up = new Vector3[4];
            var textureCoordinateUp = new Vector2[4];
            for (int index = 0; index < 4; index++)
            {
                float clampedFirst = Mathf.Max(firstCoordinates[index], upperBottom);
                up[index] = transform.InverseTransformPoint(origin + firstAxis * clampedFirst + secondAxis * secondCoordinates[index] + outwardDirection * Vector3.Dot(transform.TransformPoint(localVertices[index]) - origin, outwardDirection));
                textureCoordinateUp[index] = QuadTextureCoordinate(firstCoordinates, secondCoordinates, originalTextureCoordinates, firstMinimum, firstMaximum, secondMinimum, secondMaximum, clampedFirst, secondCoordinates[index]);
            }
            sash.FrostUpper.vertices = up;
            sash.FrostUpper.uv = textureCoordinateUp;
            sash.FrostUpper.RecalculateBounds();
            meshFilter.sharedMesh = sash.FrostUpper;

            // The lower half on the sash, at the sash's depth, cut to the sash's edges: wider or lower, its
            // rim showed past the sash and moved with it.
            float left = Mathf.Max(secondMinimum, sash.EdgeLeft), right = Mathf.Min(secondMaximum, sash.EdgeRight), bottom = Mathf.Max(firstMinimum, sash.EdgeBottom);
            // A side slider's sash ends short of the seam, at the post.
            float top = Mathf.Min(sash.Seam, sash.RailTop);
            if (right - left < 0.05f || top - bottom < 0.05f) return;
            Transform sashTransform = sash.GameObject.transform;
            Vector3 plane = origin + outwardDirection * sash.SashMid;
            // One quad a bay, so a double window's post shows no frost between its sashes.
            var spans = sash.Bays ?? new[] { left, right };
            var ownTris = sash.FrostOwn.triangles;
            var ownNormals = sash.FrostOwn.normals;
            var ownColors = sash.FrostOwn.colors;
            var ownTangents = sash.FrostOwn.tangents;
            var low = new List<Vector3>();
            var textureCoordinateLow = new List<Vector2>();
            var lowNormals = new List<Vector3>();
            var lowColors = new List<Color>();
            var lowTangents = new List<Vector4>();
            var lowTris = new List<int>();
            for (int spanIndex = 0; spanIndex + 1 < spans.Length; spanIndex += 2)
            {
                float spanLeft = Mathf.Max(left, spans[spanIndex]), spanRight = Mathf.Min(right, spans[spanIndex + 1]);
                if (spanRight - spanLeft < 0.05f) continue;
                int first = low.Count;
                for (int innerIndex = 0; innerIndex < 4; innerIndex++)
                {
                    float edgeFirst = firstCoordinates[innerIndex] - firstMinimum < firstMaximum - firstCoordinates[innerIndex] ? bottom : top, rightValue = secondCoordinates[innerIndex] - secondMinimum < secondMaximum - secondCoordinates[innerIndex] ? spanLeft : spanRight;
                    low.Add(sashTransform.InverseTransformPoint(plane + firstAxis * edgeFirst + secondAxis * rightValue));
                    textureCoordinateLow.Add(QuadTextureCoordinate(firstCoordinates, secondCoordinates, originalTextureCoordinates, firstMinimum, firstMaximum, secondMinimum, secondMaximum, edgeFirst, rightValue));
                    if (ownNormals.Length == 4) lowNormals.Add(ownNormals[innerIndex]);
                    if (ownColors.Length == 4) lowColors.Add(ownColors[innerIndex]);
                    if (ownTangents.Length == 4) lowTangents.Add(ownTangents[innerIndex]);
                }
                foreach (int deepIndex in ownTris) lowTris.Add(first + deepIndex);
            }
            if (low.Count == 0) return;
            sash.FrostLower = new Mesh { name = "SI_SashFrost" };
            sash.FrostLower.vertices = low.ToArray();
            sash.FrostLower.uv = textureCoordinateLow.ToArray();
            if (lowNormals.Count == low.Count) sash.FrostLower.normals = lowNormals.ToArray();
            if (lowColors.Count == low.Count) sash.FrostLower.colors = lowColors.ToArray();
            if (lowTangents.Count == low.Count) sash.FrostLower.tangents = lowTangents.ToArray();
            sash.FrostLower.triangles = lowTris.ToArray();
            sash.FrostLower.RecalculateBounds();

            sash.LowFrost = new GameObject("SI_SashFrost");
            sash.LowFrost.transform.SetParent(sashTransform, false);
            sash.LowFrost.AddComponent<MeshFilter>().sharedMesh = sash.FrostLower;
            var renderer = sash.LowFrost.AddComponent<MeshRenderer>();
            renderer.sharedMaterial = layer.FrostMaterial;
            renderer.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            renderer.receiveShadows = false;
        }

        // The texture point at (a, b) of a rectangle quad, from its four corners' points.
        internal static Vector2 QuadTextureCoordinate(float[] firstCoordinates, float[] secondCoordinates, Vector2[] cornerTextureCoordinates, float firstMinimum, float firstMaximum, float secondMinimum, float secondMaximum, float firstTarget, float secondTarget)
        {
            float firstFraction = (firstTarget - firstMinimum) / (firstMaximum - firstMinimum), secondFraction = (secondTarget - secondMinimum) / (secondMaximum - secondMinimum);
            Vector2 textureCoordinateLowLow = Vector2.zero, textureCoordinateHighLow = Vector2.zero, textureCoordinateLowHigh = Vector2.zero, textureCoordinateHighHigh = Vector2.zero;
            for (int index = 0; index < 4; index++)
            {
                bool highFirst = firstCoordinates[index] - firstMinimum > firstMaximum - firstCoordinates[index], highSecond = secondCoordinates[index] - secondMinimum > secondMaximum - secondCoordinates[index];
                if (!highFirst && !highSecond) textureCoordinateLowLow = cornerTextureCoordinates[index]; else if (highFirst && !highSecond) textureCoordinateHighLow = cornerTextureCoordinates[index]; else if (!highFirst) textureCoordinateLowHigh = cornerTextureCoordinates[index]; else textureCoordinateHighHigh = cornerTextureCoordinates[index];
            }
            return Vector2.Lerp(Vector2.Lerp(textureCoordinateLowLow, textureCoordinateHighLow, firstFraction), Vector2.Lerp(textureCoordinateLowHigh, textureCoordinateHighHigh, firstFraction), secondFraction);
        }

        internal static void DropSashFrost(WindowSash sash)
        {
            if (sash.TrackedFrost != null && sash.FrostOwn != null)
            {
                var meshFilter = sash.TrackedFrost.GetComponent<MeshFilter>();
                if (meshFilter != null && meshFilter.sharedMesh == sash.FrostUpper) meshFilter.sharedMesh = sash.FrostOwn;
            }
            if (sash.LowFrost != null) Object.Destroy(sash.LowFrost);
            if (sash.FrostUpper != null) Object.Destroy(sash.FrostUpper);
            if (sash.FrostLower != null) Object.Destroy(sash.FrostLower);
            sash.LowFrost = null; sash.FrostUpper = null; sash.FrostLower = null; sash.FrostOwn = null; sash.TrackedFrost = null;
        }

        // Eased over SASH_SLIDE_SECONDS; the first frame after building takes the state as it is.
        private static void SlideSash(WindowSash sash, float target, float now)
        {
            if (sash.Shown < 0f) { sash.Shown = target; PlaceSash(sash); return; }
            if (sash.AnimStart < 0f)
            {
                if (sash.Shown == target) return;
                sash.AnimFrom = sash.Shown;
                sash.AnimStart = now;
            }
            float slideProgress = Mathf.Clamp01((now - sash.AnimStart) / SASH_SLIDE_SECONDS);
            slideProgress = slideProgress * slideProgress * (3f - 2f * slideProgress);
            sash.Shown = Mathf.Lerp(sash.AnimFrom, target, slideProgress);
            if (slideProgress >= 1f) { sash.Shown = target; sash.AnimStart = -1f; }
            PlaceSash(sash);
        }

        internal static void PlaceSash(WindowSash sash)
        {
            if (sash.HingedPanes != null) { HallWindows.PlaceHingedSash(sash, sash.Shown); return; }
            sash.GameObject.transform.localPosition = sash.PaneRoot.InverseTransformVector(sash.Up * (sash.Slide * sash.Shown));
        }

        // The interact hold on an openable window's target lands here.
        internal static void ToggleWindowOpen(int opening, GameObject soundAt)
        {
            // state: the room window, or the hall casement's own (room window + HallWindows.CASEMENT_STATE).
            if (SashOfState(opening) == null || WindowPortals.s_WindowPortalInstanceId == null) return;
            bool open = !IsRoomWindowOpen(WindowPortals.s_WindowPortalInstanceId, opening);
            SetRoomWindowOpen(WindowPortals.s_WindowPortalInstanceId, opening, open);
            try { if (soundAt != null) GameAudioManager.PlaySound(open ? "Play_SndMechDoorWoodOpen1" : "Play_SndMechDoorWoodClose1", soundAt); } catch (System.Exception exception) { ModLogger.ErrorOnce("[WINDOW-SASH] GameAudioManager.PlaySound failed", exception); }
            ModLogger.Info($"[WINDOW-SASH] {WindowPortals.s_WindowPortalInstanceId}: room window {opening} {((open ? "opened." : "closed."))}");
        }

        // Window models that are upward-sliding sash windows, matched on the window object or a child of it so LOD names count.
        private static readonly string[] SLIDE_UP_WINDOW_MODELS =
        {
            "OBJ_LakeCabinWindowA", "OBJ_LakeCabinWindowB", "Obj_WindowCabinA2", "STR_FarmHouseWindowA", "STR_FarmHouseWindowB", "STR_FarmHouseWindowC",
            "STR_FarmHouseWindowDoubleA", "STR_FarmHouseWindowDoubleB", "STR_FarmHouseParlourRoomWindowGlass",
            "STR_CoastalHouseHWindowsGlass", "STR_GreyMothersHouseInt",
        };

        // Two panes side by side; the left one slides right.
        private static readonly string[] SLIDE_RIGHT_WINDOW_MODELS = { "STR_GlassPane_Single" };
        // Two panes one over the other, a pane per sash; the lower one slides up.
        private static readonly string[] PANE_SLIDE_UP_WINDOW_MODELS = { "STR_GlassPaneVertical_Single" };
        // Glass-only windows whose frame is the room's walls; see BuildGlassOnlySash.
        private static readonly string[] GLASS_ONLY_SLIDE_UP_MODELS = { "STR_LighthouseB_IntWindow" };
        // Panes this close count as meeting edge to edge; the sash stands this far into the room off the glass.
        private const float GLASS_ONLY_SEAM_TOUCH = 0.003f, GLASS_ONLY_SASH_IN = 0.01f;

        private static bool IsSlideUpWindowModel(InteriorWindowOpening opening) { return IsWindowModel(opening, SLIDE_UP_WINDOW_MODELS); }
        private static bool IsSlideRightWindowModel(InteriorWindowOpening opening) { return IsWindowModel(opening, SLIDE_RIGHT_WINDOW_MODELS); }

        // Reading a name from the game allocates, and these are asked about every window every frame.
        private static readonly Dictionary<int, string[]> s_WindowModelNames = new Dictionary<int, string[]>();

        internal static bool IsWindowModel(InteriorWindowOpening opening, string[] models)
        {
            var paneRoot = opening.PaneRoot;
            if (!ModServices.LiveObjectCheck.IsAlive(paneRoot)) return false;

            int paneId = paneRoot.GetInstanceID();
            string[] names;
            if (!s_WindowModelNames.TryGetValue(paneId, out names))
            {
                names = ReadWindowModelNames(paneRoot);
                s_WindowModelNames[paneId] = names;
            }

            for (int index = 0; index < names.Length; index++)
                if (StartsWithModel(names[index], models)) return true;
            return false;
        }

        // The pane's own name, its group's and its children's, any of which may carry the model.
        private static string[] ReadWindowModelNames(Transform paneRoot)
        {
            var names = new List<string> { paneRoot.name };
            // Coastal House H and Grey Mother's number their panes (Object022, GlassPane029); their group carries the model.
            if (paneRoot.parent != null) names.Add(paneRoot.parent.name);
            for (int childIndex = 0; childIndex < paneRoot.childCount; childIndex++) names.Add(paneRoot.GetChild(childIndex).name);
            return names.ToArray();
        }

        internal static bool StartsWithModel(string name, string[] models)
        {
            foreach (var model in models)
                if (name.StartsWith(model, System.StringComparison.OrdinalIgnoreCase)
                    && (name.Length == model.Length || !char.IsLetterOrDigit(name[model.Length]))) return true;
            return false;
        }

        // By its model, or listed in the building's row (row may be null).
        internal static bool IsOpenableWindow(BuildingWindowOverride row, int roomWindow, InteriorWindowOpening opening)
        {
            if (opening.ViewOutOnly) return false;
            if (IsSlideUpWindowModel(opening) || IsSlideRightWindowModel(opening) || IsWindowModel(opening, PANE_SLIDE_UP_WINDOW_MODELS)
                || IsWindowModel(opening, GLASS_ONLY_SLIDE_UP_MODELS) || GarageWindows.IsHingedWindow(opening)) return true;
            if (row == null || row.OpenableWindows == null) return false;
            foreach (var entry in row.OpenableWindows) if (entry != null && entry.RoomWindow == roomWindow) return true;
            return false;
        }

        private static bool OutsideInHoldsFrames(string instanceId)
        {
            foreach (var outsideInBuilding in OutsideInBuildings.s_OutsideInBuildings)
                if (outsideInBuilding != null && outsideInBuilding.InstanceId == instanceId && outsideInBuilding.ResizedFrames.Count > 0) return true;
            return false;
        }

        // Everything the game's window had is given back: frame, glass and frost meshes.
        private static void TeardownWindowSashes()
        {
            foreach (var sash in s_WindowSashes) TeardownSash(sash);
            s_WindowSashes.Clear();
            s_WindowSashesKey = null;
            s_NextSashRoomWindow = 0;
        }

        internal static void TeardownSash(WindowSash sash)
        {
            try
            {
                // The view from outside resized the cut frame on the way out and keeps it to give back:
                // it gets the game's own mesh instead, or it would give back a destroyed one.
                if (sash.FrameCut != null)
                    foreach (var outsideInBuilding in OutsideInBuildings.s_OutsideInBuildings)
                        if (outsideInBuilding != null)
                            for (int innerIndex = 0; innerIndex < outsideInBuilding.ResizedFrameOriginals.Count; innerIndex++)
                                if (outsideInBuilding.ResizedFrameOriginals[innerIndex] == sash.FrameCut) outsideInBuilding.ResizedFrameOriginals[innerIndex] = sash.FrameOwn;
                DropSashFrost(sash);
                if (sash.FrameMf != null && sash.FrameMf.sharedMesh == sash.FrameCut) sash.FrameMf.sharedMesh = sash.FrameOwn;
                if (sash.GlassMf != null && sash.GlassMf.sharedMesh == sash.GlassUpper) sash.GlassMf.sharedMesh = sash.GlassOwn;
                // Renamed first: Destroy waits for the frame's end, and a sash built the same frame looks for the name.
                if (sash.GameObject != null) { sash.GameObject.name = "SI_Sash_Gone"; Object.Destroy(sash.GameObject); }
                if (sash.SashMesh != null) Object.Destroy(sash.SashMesh);
                if (sash.FrameCut != null) Object.Destroy(sash.FrameCut);
                if (sash.GlassUpper != null) Object.Destroy(sash.GlassUpper);
                if (sash.GlassLower != null) Object.Destroy(sash.GlassLower);
                if (sash.SharedGlass) HallWindows.ShowSharedGlass(sash);
                GarageWindows.ShowFrameTriangles(sash);
                if (sash.HingeStrip != null) { var stripFilter = sash.HingeStrip.GetComponent<MeshFilter>(); if (stripFilter != null && stripFilter.sharedMesh != null) Object.Destroy(stripFilter.sharedMesh); Object.Destroy(sash.HingeStrip); }
            }
            catch (System.Exception exception) { ModLogger.ErrorOnce("[WINDOW-SASH] Destroying a sash's parts failed", exception); }
        }
    }
}
