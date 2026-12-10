using MelonLoader;
using System.Collections.Generic;
using UnityEngine;

namespace SeamlessInteriors
{
    internal static class HallWindows
    {
        // Community Hall windows: the lower three panes tilt in as hoppers and the upper middle one swings in as a casement, after the frame is squared.

        private const string HALL_FRAMES = "STR_CommunityHallA_Interior_WinDoors_Prefab";
        private static readonly string[] HALL_GLASS_MODELS = { "STR_CommunityHallA_GlassWin" };
        // The casement's open state is kept as its room window plus this.
        internal const int CASEMENT_STATE = 1000;
        private const float HOPPER_ANGLE = 35f, CASEMENT_ANGLE = 80f;
        private const float HINGED_SASH_DEPTH = 0.034f;
        // The strip on the hinge jamb: this far into the jamb, this far out over the opening.
        private const float HINGE_STRIP_TUCK = 0.006f, HINGE_STRIP_WIDTH = 0.02f;

        internal static void SetSashMaterial(WindowSash sash, Material material)
        {
            sash.GameObject.GetComponent<MeshRenderer>().sharedMaterial = material;
            if (sash.HingeStrip != null) sash.HingeStrip.GetComponent<MeshRenderer>().sharedMaterial = material;
        }
        // The hall's window parts, across its 1.67 m: mullions within these of the middle, the transom in this band.
        private const float HALL_MULLION_NEAR = 0.19f, HALL_MULLION_FAR = 0.42f;
        private const float HALL_TRANSOM_LOW = -0.37f, HALL_TRANSOM_HIGH = -0.17f;

        internal static bool IsHallWindow(InteriorWindowOpening opening) { return WindowSashes.IsWindowModel(opening, HALL_GLASS_MODELS); }

        // ─── SQUARING THE FRAME ───

        // Squaring a hall's frames the first time is slow, so a template is squared behind the loading screen.
        // Buildings copied from it get the squared meshes.
        internal static void PrepareTemplateHallWindows(InteriorConfig config, string baseName)
        {
            if (SeamlessInteriorsMod.s_PrefEnableWindowPortals == null || !SeamlessInteriorsMod.s_PrefEnableWindowPortals.Value) return;
            GameObject template;
            if (!Environment.s_PristineTemplates.TryGetValue(baseName, out template) || template == null || !HasHallGlass(template)) return;

            try
            {
                var startedAt = System.Diagnostics.Stopwatch.StartNew();
                var openings = WindowOpenings.FindInteriorWindowOpenings(new SeamlessInteriorInstance(config) { MasterInterior = template });
                WindowOpenings.s_WindowOpeningsFound.Remove(template.GetInstanceID());
                SquareHallWindows(openings);
                ModLogger.Info($"[HALL-WINDOW] {baseName}: the hall windows were prepared on the template in {startedAt.Elapsed.TotalMilliseconds:F0} ms.");
            }
            catch (System.Exception exception)
            {
                ModLogger.ErrorOnce($"[HALL-WINDOW] {baseName}: the template's windows could not be prepared", exception);
            }
        }

        private static bool HasHallGlass(GameObject root)
        {
            foreach (var child in root.GetComponentsInChildren<Transform>(true))
                if (WindowSashes.StartsWithModel(child.name, HALL_GLASS_MODELS)) return true;
            return false;
        }

        // Before the room's covers measure its glass. The frame becomes a readable copy read from the GPU; the
        // glass a copy of its own. Each window's mullions and transom are then made straight, even and symmetric.
        internal static void SquareHallWindows(List<InteriorWindowOpening> openings)
        {
            try
            {
                MeshFilter glassMeshFilter = null;
                var hall = new List<InteriorWindowOpening>();
                foreach (var interiorWindowOpening in openings)
                    if (interiorWindowOpening.PaneRoot != null && IsHallWindow(interiorWindowOpening)) { hall.Add(interiorWindowOpening); if (glassMeshFilter == null) glassMeshFilter = interiorWindowOpening.PaneRoot.GetComponent<MeshFilter>(); }
                if (hall.Count == 0 || glassMeshFilter == null || glassMeshFilter.sharedMesh == null || !glassMeshFilter.sharedMesh.isReadable) return;
                MeshFilter frameMeshFilter = FindHallFrames(glassMeshFilter.transform);
                if (frameMeshFilter == null || frameMeshFilter.sharedMesh == null) return;
                long stepStart = PerfProbe.Begin();
                if (!frameMeshFilter.sharedMesh.isReadable)
                {
                    var renderer = frameMeshFilter.GetComponent<MeshRenderer>();
                    var copy = MeshReadback.ReadableCopyFromGpu(frameMeshFilter.sharedMesh, renderer != null ? renderer.sharedMaterials.Length : 1);
                    if (copy == null)
                    {
                        ModLogger.Warning("[HALL-WINDOW] The frame could not be copied from the GPU.");
                        return;
                    }
                    frameMeshFilter.sharedMesh = copy;
                    stepStart = PerfProbe.Step("hall-frame-gpu-copy", stepStart);
                }
                if (!glassMeshFilter.sharedMesh.name.EndsWith("_SI"))
                {
                    var copy = Object.Instantiate(glassMeshFilter.sharedMesh);
                    copy.name = glassMeshFilter.sharedMesh.name + "_SI";
                    glassMeshFilter.sharedMesh = copy;
                }

                var frameWorld = WindowSashes.WorldVerts(frameMeshFilter);
                var glassWorld = WindowSashes.WorldVerts(glassMeshFilter);
                // Plain arrays: the game's array type is copied on the way into a call, and the changes were lost.
                Vector3[] frameLocal = frameMeshFilter.sharedMesh.vertices;
                Vector3[] glassLocal = glassMeshFilter.sharedMesh.vertices;
                var toFrame = frameMeshFilter.transform.worldToLocalMatrix;
                var toGlass = glassMeshFilter.transform.worldToLocalMatrix;
                int moved = 0;
                int[] frameTris = frameMeshFilter.sharedMesh.triangles;
                Vector2[] frameTextureCoordinate = frameMeshFilter.sharedMesh.uv;
                var caps = new List<MullionCap>();
                foreach (var interiorWindowOpening in hall)
                {
                    MeshFilter unused;
                    List<Vector4> lower, upper;
                    if (HallPanes(interiorWindowOpening, out unused, out lower, out upper) && lower.Count == 2)
                        moved += SquareNarrowWindow(interiorWindowOpening.GlassCenter, interiorWindowOpening.Right, interiorWindowOpening.Up, interiorWindowOpening.Outward, interiorWindowOpening.GlassWidth, interiorWindowOpening.GlassHeight,
                            new[] { frameWorld, glassWorld }, new[] { frameLocal, glassLocal }, new[] { toFrame, toGlass },
                            new[] { frameTris, null }, new[] { frameTextureCoordinate, null }, (set, index) => set == 1, NARROW_UPPER_GLASS_IN, caps, null);
                    else moved += SquareHallWindow(interiorWindowOpening, frameWorld, glassWorld, frameLocal, glassLocal, toFrame, toGlass);
                }
                frameMeshFilter.sharedMesh.vertices = frameLocal;
                frameMeshFilter.sharedMesh.uv = frameTextureCoordinate;
                AddMullionCaps(frameMeshFilter, caps, hall[0].Up);
                frameMeshFilter.sharedMesh.RecalculateBounds();
                glassMeshFilter.sharedMesh.vertices = glassLocal;
                glassMeshFilter.sharedMesh.RecalculateBounds();
                PerfProbe.Step("hall-squaring", stepStart);
                if (ModLogger.IsVerbose)
                    ModLogger.Info($"[HALL-WINDOW] {hall.Count} windows squared, {moved} points moved.");
            }
            catch (System.Exception exception)
            {
                ModLogger.ErrorOnce("[HALL-WINDOW] Could not square the windows", exception);
            }
        }

        // The building's own window frames, seen from outside, are squared like the room's, on copies so the scene's meshes stay the game's.
        private const string HALL_SHELL_WINDOWS = "STR_CommunityHallWindowsA_LOD";

        internal static void SquareHallShell(SeamlessInteriorInstance instance, List<ShellAperture> apertures, List<int> roomWindows, List<InteriorWindowOpening> roomOpenings)
        {
            try
            {
                if (instance == null || instance.ExteriorShell == null) return;
                var big = new List<int>();
                var narrow = new List<int>();
                for (int apertureIndex = 0; apertureIndex < apertures.Count && apertureIndex < roomWindows.Count; apertureIndex++)
                {
                    int room = roomWindows[apertureIndex];
                    if (room < 0 || room >= roomOpenings.Count || !IsHallWindow(roomOpenings[room])) continue;
                    MeshFilter glassMeshFilter;
                    List<Vector4> lower, upper;
                    if (HallPanes(roomOpenings[room], out glassMeshFilter, out lower, out upper)) (lower.Count == 2 ? narrow : big).Add(apertureIndex);
                }
                if (big.Count == 0 && narrow.Count == 0) return;
                int moved = 0;
                foreach (var meshFilter in instance.ExteriorShell.GetComponentsInChildren<MeshFilter>(true))
                {
                    if (!meshFilter.name.StartsWith(HALL_SHELL_WINDOWS) || meshFilter.sharedMesh == null || !meshFilter.sharedMesh.isReadable) continue;
                    if (!meshFilter.sharedMesh.name.EndsWith("_SI"))
                    {
                        var copy = Object.Instantiate(meshFilter.sharedMesh);
                        copy.name = meshFilter.sharedMesh.name + "_SI";
                        meshFilter.sharedMesh = copy;
                    }
                    var world = WindowSashes.WorldVerts(meshFilter);
                    Vector3[] local = meshFilter.sharedMesh.vertices;
                    var toLocal = meshFilter.transform.worldToLocalMatrix;
                    foreach (int apertureIndex in big)
                    {
                        var aperture = apertures[apertureIndex];
                        moved += SquareWindowGrid(aperture.Center, aperture.Right, aperture.Up, aperture.Outward * -1f, aperture.Width, aperture.Height,
                                                  new[] { world }, new[] { local }, new[] { toLocal });
                    }
                    // The narrow ones lose their upper mullion outside too; only the meshes with their own frame faces.
                    var caps = new List<MullionCap>();
                    Vector2[] textureCoordinates = meshFilter.sharedMesh.uv;
                    if (narrow.Count > 0 && textureCoordinates.Length == local.Length)
                    {
                        int[] triangles = meshFilter.sharedMesh.GetTriangles(0);
                        // The glass sheet: its upper panes meet on the middle, so the frost painted from it outside
                        // runs across where the mullion stood.
                        var glass = new HashSet<int>();
                        if (meshFilter.sharedMesh.subMeshCount > 1) foreach (int index in meshFilter.sharedMesh.GetTriangles(1)) glass.Add(index);
                        bool isLodZero = meshFilter.name.EndsWith("LOD0");
                        foreach (int apertureIndex in narrow)
                        {
                            var aperture = apertures[apertureIndex];
                            var pieces = isLodZero ? new List<MullionPiece>() : null;
                            moved += SquareNarrowWindow(aperture.Center, aperture.Right, aperture.Up, aperture.Outward * -1f, aperture.Width, aperture.Height,
                                new[] { world }, new[] { local }, new[] { toLocal }, new[] { triangles }, new[] { textureCoordinates }, (set, index) => glass.Contains(index), 0f, caps, pieces);
                            if (pieces != null && pieces.Count > 0) AddMullionTop(meshFilter, pieces[0], apertureIndex, MullionTopKey(instance, apertureIndex));
                        }
                        meshFilter.sharedMesh.uv = textureCoordinates;
                    }
                    meshFilter.sharedMesh.vertices = local;
                    meshFilter.sharedMesh.RecalculateBounds();
                    if (meshFilter.name.EndsWith("LOD0")) AddMullionCaps(meshFilter, caps, Vector3.up);
                    // Squared before (the building seen again): its tops were made then.
                    if (meshFilter.name.EndsWith("LOD0"))
                        foreach (int apertureIndex in narrow)
                        {
                            var made = meshFilter.transform.Find(MULLION_TOP + apertureIndex);
                            if (made != null) s_HallMullionTops[MullionTopKey(instance, apertureIndex)] = made.gameObject;
                        }
                }
                if (ModLogger.IsVerbose)
                    ModLogger.Info($"[HALL-WINDOW] {big.Count + narrow.Count} windows squared on the shell, {moved} points moved.");
            }
            catch (System.Exception exception)
            {
                ModLogger.ErrorOnce("[HALL-WINDOW] Could not square the shell's windows", exception);
            }
        }

        private static MeshFilter FindHallFrames(Transform near)
        {
            foreach (var meshFilter in near.root.GetComponentsInChildren<MeshFilter>(true)) if (meshFilter.name == HALL_FRAMES) return meshFilter;
            return null;
        }

        private static int SquareHallWindow(InteriorWindowOpening opening, Vector3[] frameWorld, Vector3[] glassWorld,
                                            Vector3[] frameLocal, Vector3[] glassLocal, Matrix4x4 toFrame, Matrix4x4 toGlass)
        {
            return SquareWindowGrid(opening.GlassCenter, opening.Right, opening.Up, opening.Outward, opening.GlassWidth, opening.GlassHeight,
                new[] { frameWorld, glassWorld }, new[] { frameLocal, glassLocal }, new[] { toFrame, toGlass });
        }

        // The three-column window at c: O points to the side its frame faces are on (into the room inside, out of
        // the building for the shell's), width and height its glass's. Points of each mesh set are moved in local.
        private static int SquareWindowGrid(Vector3 center, Vector3 rightDirection, Vector3 upDirection, Vector3 outwardDirection, float width, float height,
                                            Vector3[][] worlds, Vector3[][] locals, Matrix4x4[] toLocals)
        {
            float halfWidth = width * 0.5f + 0.05f, halfHeight = height * 0.5f + 0.08f;
            var pts = new List<HallPoint>();
            for (int set = 0; set < worlds.Length; set++)
            {
                var world = worlds[set];
                for (int innerIndex = 0; innerIndex < world.Length; innerIndex++)
                {
                    Vector3 cornerOffset = world[innerIndex] - center;
                    float rightCoordinate = Vector3.Dot(cornerOffset, rightDirection), upCoordinate = Vector3.Dot(cornerOffset, upDirection), outwardCoordinate = Vector3.Dot(cornerOffset, outwardDirection);
                    if (Mathf.Abs(rightCoordinate) < halfWidth && Mathf.Abs(upCoordinate) < halfHeight && outwardCoordinate > -0.09f && outwardCoordinate < 0.035f)
                        pts.Add(new HallPoint { Set = set, Index = innerIndex, Right = rightCoordinate, Up = upCoordinate, Outward = outwardCoordinate });
                }
            }
            float middleHeight = height * 0.5f + 0.04f;
            System.Func<HallPoint, bool> inLeft = hallPoint => hallPoint.Right > -HALL_MULLION_FAR && hallPoint.Right < -HALL_MULLION_NEAR && Mathf.Abs(hallPoint.Up) < middleHeight;
            System.Func<HallPoint, bool> inRight = hallPoint => hallPoint.Right > HALL_MULLION_NEAR && hallPoint.Right < HALL_MULLION_FAR && Mathf.Abs(hallPoint.Up) < middleHeight;
            System.Func<HallPoint, bool> inTransom = hallPoint => hallPoint.Up > HALL_TRANSOM_LOW && hallPoint.Up < HALL_TRANSOM_HIGH && Mathf.Abs(hallPoint.Right) < halfWidth;

            Vector2 left = FitCentreLine(pts, inLeft, true), right = FitCentreLine(pts, inRight, true), transom = FitCentreLine(pts, inTransom, false);
            if (float.IsNaN(left.x) || float.IsNaN(right.x) || float.IsNaN(transom.x)) return 0;
            // Mullions mirrored about their own middle; the transom level where it crosses that middle.
            float middle = (left.x + right.x) * 0.5f, half = (right.x - left.x) * 0.5f;
            float leftAt = middle - half, rightAt = middle + half, transomAt = transom.x + transom.y * middle;

            // One width for each face of a part, the same on both mullions.
            var mullionSides = new Dictionary<string, Vector2>();
            var transomSides = new Dictionary<string, Vector2>();
            foreach (var hallPoint in pts)
            {
                if (inLeft(hallPoint) || inRight(hallPoint))
                {
                    bool isLeft = inLeft(hallPoint);
                    Vector2 line = isLeft ? left : right;
                    float off = hallPoint.Right - (line.x + line.y * hallPoint.Up);
                    bool inner = isLeft ? off > 0f : off < 0f;
                    Add(mullionSides, Layer(hallPoint.Outward) + (inner ? "in" : "out"), Mathf.Abs(off));
                }
                if (inTransom(hallPoint))
                {
                    float off = hallPoint.Up - (transom.x + transom.y * hallPoint.Right);
                    Add(transomSides, Layer(hallPoint.Outward) + (off > 0f ? "+" : "-"), off);
                }
            }

            int moved = 0;
            foreach (var hallPoint in pts)
            {
                float rightCoordinate = hallPoint.Right, upCoordinate = hallPoint.Up;
                if (inLeft(hallPoint) || inRight(hallPoint))
                {
                    bool isLeft = inLeft(hallPoint);
                    Vector2 line = isLeft ? left : right;
                    float off = hallPoint.Right - (line.x + line.y * hallPoint.Up);
                    bool inner = isLeft ? off > 0f : off < 0f;
                    Vector2 side = mullionSides[Layer(hallPoint.Outward) + (inner ? "in" : "out")];
                    float faceWidth = side.x / side.y;
                    rightCoordinate = isLeft ? leftAt + (inner ? faceWidth : -faceWidth) : rightAt + (inner ? -faceWidth : faceWidth);
                }
                if (inTransom(hallPoint))
                {
                    float off = hallPoint.Up - (transom.x + transom.y * hallPoint.Right);
                    Vector2 side = transomSides[Layer(hallPoint.Outward) + (off > 0f ? "+" : "-")];
                    upCoordinate = transomAt + side.x / side.y;
                }
                if (rightCoordinate == hallPoint.Right && upCoordinate == hallPoint.Up) continue;
                Vector3 world = center + rightDirection * rightCoordinate + upDirection * upCoordinate + outwardDirection * hallPoint.Outward;
                locals[hallPoint.Set][hallPoint.Index] = toLocals[hallPoint.Set].MultiplyPoint3x4(world);
                moved++;
            }
            return moved;
        }

        // The narrow windows: two columns under a transom; the upper pair open as French casements and the mullion ends at the transom.
        private const float NARROW_MULLION_REACH = 0.25f, NARROW_MULLION_ZONE = 0.11f, NARROW_TRANSOM_LOW = -0.33f, NARROW_TRANSOM_HIGH = -0.11f;
        // The glass's inner edges from the middle: under the mullion below, under the meeting stiles above.
        private const float NARROW_LOWER_GLASS_IN = 0.045f, NARROW_UPPER_GLASS_IN = 0.033f;
        // How far each pane reaches past the middle: after the inset the meeting stiles stand 1.6 mm apart.
        private const float NARROW_MEETING_REACH = 0.0012f;
        // Two cover panes count as one row when their edges agree this closely; the narrow pair's glass stands this far apart at most.
        private const float NARROW_PAIR_ROW_TOLERANCE = 0.02f, NARROW_PAIR_MAXIMUM_GAP = 0.1f;

        // The narrow window's upper casements meet on the middle with no mullion, so their snow bank is one piece across the gap.
        internal static void JoinNarrowHallUpperPanes(List<float[]> panes)
        {
            if (panes == null || panes.Count < 2) return;
            float highestTop = float.MinValue;
            foreach (var pane in panes) highestTop = Mathf.Max(highestTop, pane[3]);
            int firstIndex = -1, secondIndex = -1, topRowCount = 0;
            for (int index = 0; index < panes.Count; index++)
            {
                if (highestTop - panes[index][3] > NARROW_PAIR_ROW_TOLERANCE) continue;
                topRowCount++;
                if (firstIndex < 0) firstIndex = index; else secondIndex = index;
            }
            // The wide windows have three panes on top, each under its own mullions.
            if (topRowCount != 2) return;
            float[] leftPane = panes[firstIndex], rightPane = panes[secondIndex];
            if (leftPane[0] > rightPane[0]) { leftPane = panes[secondIndex]; rightPane = panes[firstIndex]; }
            float gapBetween = rightPane[0] - leftPane[1];
            if (gapBetween < 0f || gapBetween > NARROW_PAIR_MAXIMUM_GAP || Mathf.Abs(leftPane[2] - rightPane[2]) > NARROW_PAIR_ROW_TOLERANCE) return;
            leftPane[1] = rightPane[1];
            leftPane[2] = Mathf.Min(leftPane[2], rightPane[2]);
            leftPane[3] = Mathf.Max(leftPane[3], rightPane[3]);
            leftPane[4] = Mathf.Max(leftPane[4], rightPane[4]);
            panes.Remove(rightPane);
        }

        internal const string MULLION_TOP = "SI_MullionTop_";
        // By the building's window: the upper mullion shown outside while its casements are shut.
        internal static readonly Dictionary<string, GameObject> s_HallMullionTops = new Dictionary<string, GameObject>();
        internal static string MullionTopKey(SeamlessInteriorInstance instance, int aperture)
        {
            return (instance != null && instance.ExteriorShell != null ? instance.ExteriorShell.GetInstanceID() : 0) + ":" + aperture;
        }

        private static void AddMullionTop(MeshFilter shellMeshFilter, MullionPiece piece, int aperture, string key)
        {
            Transform transform = shellMeshFilter.transform;
            var old = transform.Find(MULLION_TOP + aperture);
            if (old != null) { s_HallMullionTops[key] = old.gameObject; return; }
            var shellRenderer = shellMeshFilter.GetComponent<MeshRenderer>();
            if (shellRenderer == null) return;
            var vertices = new Vector3[piece.World.Count];
            var triangles = new int[vertices.Length];
            for (int index = 0; index < vertices.Length; index++) { vertices[index] = transform.InverseTransformPoint(piece.World[index]); triangles[index] = index; }
            var mesh = new Mesh { name = "SI_MullionTop" };
            mesh.vertices = vertices;
            mesh.uv = piece.Uv.ToArray();
            Vector2[] secondTextureCoordinates = shellMeshFilter.sharedMesh.uv2;
            if (secondTextureCoordinates.Length > 0) { var lit = new Vector2[vertices.Length]; for (int index = 0; index < lit.Length; index++) lit[index] = secondTextureCoordinates[piece.Vertex < secondTextureCoordinates.Length ? piece.Vertex : 0]; mesh.uv2 = lit; }
            mesh.triangles = triangles;
            mesh.RecalculateNormals();
            mesh.RecalculateBounds();
            var gameObject = new GameObject(MULLION_TOP + aperture);
            gameObject.layer = shellMeshFilter.gameObject.layer;
            gameObject.transform.SetParent(transform, false);
            gameObject.AddComponent<MeshFilter>().sharedMesh = mesh;
            var renderer = gameObject.AddComponent<MeshRenderer>();
            renderer.sharedMaterial = shellRenderer.sharedMaterial;
            renderer.lightProbeUsage = shellRenderer.lightProbeUsage;
            renderer.lightmapIndex = shellRenderer.lightmapIndex;
            renderer.lightmapScaleOffset = shellRenderer.lightmapScaleOffset;
            s_HallMullionTops[key] = gameObject;
        }

        // Every frame from the open windows' tick: the top stands while the window's casements are shut.
        internal static void ShowMullionTop(SeamlessInteriorInstance instance, int aperture, bool shut)
        {
            GameObject top;
            if (s_HallMullionTops.TryGetValue(MullionTopKey(instance, aperture), out top) && top != null && top.activeSelf != shut) top.SetActive(shut);
        }

        // Squares the mullion on the window's middle and levels the transom; the mullion's upper part is taken down
        // to the transom's top, its texture kept to scale, and the cut end is given to caps.
        private static int SquareNarrowWindow(Vector3 center, Vector3 rightDirection, Vector3 upDirection, Vector3 outwardDirection, float width, float height,
                                              Vector3[][] worlds, Vector3[][] locals, Matrix4x4[] toLocals, int[][] triangles, Vector2[][] uvs,
                                              System.Func<int, int, bool> isGlass, float upperGlassIn, List<MullionCap> caps, List<MullionPiece> pieces)
        {
            CollectNarrowWindowPoints(width, height, worlds, center, rightDirection, upDirection, outwardDirection, out List<HallPoint> pts, out Dictionary<int, int>[] hoursByWindow);
            CollectMullionTriangles(worlds, triangles, hoursByWindow, pts, isGlass, out HashSet<int> tall, out List<int> tallTris);
            Vector2 mid = FitMullionCentreLine(tall, pts);
            System.Func<HallPoint, bool> inMid = hallPoint => Mathf.Abs(hallPoint.Right - (mid.x + mid.y * hallPoint.Up)) < NARROW_MULLION_ZONE;
            System.Func<HallPoint, bool> inTransom = hallPoint => hallPoint.Up > NARROW_TRANSOM_LOW && hallPoint.Up < NARROW_TRANSOM_HIGH;
            System.Func<HallPoint, bool> frameMid = hallPoint => !isGlass(hallPoint.Set, hallPoint.Index) && inMid(hallPoint);
            Vector2 transom = FitCentreLine(pts, inTransom, false);
            if (float.IsNaN(transom.x)) return 0;
            float transomAt = transom.x;

            var mullionSides = new Dictionary<string, Vector2>();
            var transomSides = new Dictionary<string, Vector2>();
            foreach (var hallPoint in pts)
            {
                if (frameMid(hallPoint)) Add(mullionSides, Layer(hallPoint.Outward), Mathf.Abs(hallPoint.Right - (mid.x + mid.y * hallPoint.Up)));
                if (inTransom(hallPoint)) { float off = hallPoint.Up - (transom.x + transom.y * hallPoint.Right); Add(transomSides, Layer(hallPoint.Outward) + (off > 0f ? "+" : "-"), off); }
            }
            // The transom's top face: its highest layer.
            float top = 0f;
            foreach (var pair in transomSides) if (pair.Key.EndsWith("+")) top = Mathf.Max(top, pair.Value.x / pair.Value.y);
            float transomTop = transomAt + top;

            SquarePoints(pts, inMid, mid, isGlass, transomAt, upperGlassIn, mullionSides, inTransom, transom, transomSides, tall, transomTop, out float[] newRightCoordinates, out float[] newUpCoordinates);

            Dictionary<int, int> partner = FindMullionPartners(tallTris, pts, mid, transomAt);
            System.Func<int, Vector2> textureCoordinateAtTransom = index =>
            {
                var hallPoint = pts[index];
                var textureCoordinates = uvs[hallPoint.Set];
                int innerIndex;
                if (textureCoordinates == null || !partner.TryGetValue(index, out innerIndex)) return textureCoordinates != null ? textureCoordinates[hallPoint.Index] : Vector2.zero;
                var otherHallPoint = pts[innerIndex];
                float share = (transomTop - otherHallPoint.Up) / (hallPoint.Up - otherHallPoint.Up);
                return Vector2.Lerp(textureCoordinates[otherHallPoint.Index], textureCoordinates[hallPoint.Index], share);
            };

            KeepPieceAboveTransom(pieces, tallTris, uvs, pts, transomAt, center, rightDirection, newRightCoordinates, upDirection, transomTop, outwardDirection, partner, textureCoordinateAtTransom);

            CapShortenedMullion(tall, pts, transomAt, textureCoordinateAtTransom, uvs, tallTris, newRightCoordinates, center, rightDirection, upDirection, transomTop, outwardDirection, caps);

            int moved = 0;
            for (int index = 0; index < pts.Count; index++)
            {
                var hallPoint = pts[index];
                if (newRightCoordinates[index] == hallPoint.Right && newUpCoordinates[index] == hallPoint.Up) continue;
                locals[hallPoint.Set][hallPoint.Index] = toLocals[hallPoint.Set].MultiplyPoint3x4(center + rightDirection * newRightCoordinates[index] + upDirection * newUpCoordinates[index] + outwardDirection * hallPoint.Outward);
                moved++;
            }
            return moved;
        }

        // The corners of every mesh that lie in this window's space, with their window coordinates.
        private static void CollectNarrowWindowPoints(float width, float height, Vector3[][] worlds, Vector3 center, Vector3 rightDirection, Vector3 upDirection, Vector3 outwardDirection, out List<HallPoint> pts, out Dictionary<int, int>[] hoursByWindow)
        {
            float halfWidth = width * 0.5f + 0.05f, halfHeight = height * 0.5f + 0.1f;
            pts = new List<HallPoint>();
            hoursByWindow = new Dictionary<int, int>[worlds.Length];
            for (int set = 0; set < worlds.Length; set++)
            {
                hoursByWindow[set] = new Dictionary<int, int>();
                var world = worlds[set];
                for (int innerIndex = 0; innerIndex < world.Length; innerIndex++)
                {
                    Vector3 cornerOffset = world[innerIndex] - center;
                    float rightCoordinate = Vector3.Dot(cornerOffset, rightDirection), upCoordinate = Vector3.Dot(cornerOffset, upDirection), outwardCoordinate = Vector3.Dot(cornerOffset, outwardDirection);
                    if (Mathf.Abs(rightCoordinate) < halfWidth && Mathf.Abs(upCoordinate) < halfHeight && outwardCoordinate > -0.12f && outwardCoordinate < 0.06f)
                    {
                        hoursByWindow[set][innerIndex] = pts.Count;
                        pts.Add(new HallPoint { Set = set, Index = innerIndex, Right = rightCoordinate, Up = upCoordinate, Outward = outwardCoordinate });
                    }
                }
            }
        }

        // The long triangles near the middle, which make up the mullion.
        private static void CollectMullionTriangles(Vector3[][] worlds, int[][] triangles, Dictionary<int, int>[] hoursByWindow, List<HallPoint> pts, System.Func<int, int, bool> isGlass, out HashSet<int> tall, out List<int> tallTris)
        {
            // The mullion: its long triangles near the middle. Some lean 8 cm and widen as they rise (window 2), so
            // its centre line is taken from its own ends, not from the window's middle.
            tall = new HashSet<int>();
            tallTris = new List<int>();
            for (int set = 0; set < worlds.Length; set++)
            {
                if (triangles[set] == null) continue;
                var triangleIndices = triangles[set];
                for (int deepIndex = 0; deepIndex + 2 < triangleIndices.Length; deepIndex += 3)
                {
                    int firstPointIndex, secondPointIndex, thirdPointIndex;
                    if (!hoursByWindow[set].TryGetValue(triangleIndices[deepIndex], out firstPointIndex) || !hoursByWindow[set].TryGetValue(triangleIndices[deepIndex + 1], out secondPointIndex) || !hoursByWindow[set].TryGetValue(triangleIndices[deepIndex + 2], out thirdPointIndex)) continue;
                    var firstHallPoint = pts[firstPointIndex]; var secondHallPoint = pts[secondPointIndex]; var thirdHallPoint = pts[thirdPointIndex];
                    if (Mathf.Abs(firstHallPoint.Right) > NARROW_MULLION_REACH || Mathf.Abs(secondHallPoint.Right) > NARROW_MULLION_REACH || Mathf.Abs(thirdHallPoint.Right) > NARROW_MULLION_REACH) continue;
                    if (Mathf.Max(firstHallPoint.Up, Mathf.Max(secondHallPoint.Up, thirdHallPoint.Up)) - Mathf.Min(firstHallPoint.Up, Mathf.Min(secondHallPoint.Up, thirdHallPoint.Up)) < 1f) continue;
                    if (isGlass(set, triangleIndices[deepIndex]) || isGlass(set, triangleIndices[deepIndex + 1]) || isGlass(set, triangleIndices[deepIndex + 2])) continue;
                    tall.Add(firstPointIndex); tall.Add(secondPointIndex); tall.Add(thirdPointIndex);
                    tallTris.Add(firstPointIndex); tallTris.Add(secondPointIndex); tallTris.Add(thirdPointIndex);
                }
            }
        }

        // The mullion's centre line, taken from its lower and upper ends.
        private static Vector2 FitMullionCentreLine(HashSet<int> tall, List<HallPoint> pts)
        {
            // Already shortened (the room is squared again when seen from outside): it stands straight on the middle.
            Vector2 mid = Vector2.zero;
            if (tall.Count > 0)
            {
                float lowerMinimum = float.MaxValue, lowerMaximum = float.MinValue, upperMinimum = float.MaxValue, upperMaximum = float.MinValue, lowerUpSum = 0f, upperUpSum = 0f, lowerCount = 0f, upperCount = 0f;
                foreach (int index in tall)
                {
                    var hallPoint = pts[index];
                    if (hallPoint.Up < 0f) { lowerMinimum = Mathf.Min(lowerMinimum, hallPoint.Right); lowerMaximum = Mathf.Max(lowerMaximum, hallPoint.Right); lowerUpSum += hallPoint.Up; lowerCount++; }
                    else { upperMinimum = Mathf.Min(upperMinimum, hallPoint.Right); upperMaximum = Mathf.Max(upperMaximum, hallPoint.Right); upperUpSum += hallPoint.Up; upperCount++; }
                }
                if (lowerCount > 0f && upperCount > 0f)
                {
                    float lowerCenter = (lowerMinimum + lowerMaximum) * 0.5f, upperCenter = (upperMinimum + upperMaximum) * 0.5f;
                    lowerUpSum /= lowerCount; upperUpSum /= upperCount;
                    mid.y = (upperCenter - lowerCenter) / (upperUpSum - lowerUpSum);
                    mid.x = lowerCenter - mid.y * lowerUpSum;
                }
            }
            return mid;
        }

        // Moves mullion and transom points onto their squared positions.
        private static void SquarePoints(List<HallPoint> pts, System.Func<HallPoint, bool> inMid, Vector2 mid, System.Func<int, int, bool> isGlass, float transomAt, float upperGlassIn, Dictionary<string, Vector2> mullionSides, System.Func<HallPoint, bool> inTransom, Vector2 transom, Dictionary<string, Vector2> transomSides, HashSet<int> tall, float transomTop, out float[] newRightCoordinates, out float[] newUpCoordinates)
        {
            newRightCoordinates = new float[pts.Count];
            newUpCoordinates = new float[pts.Count];
            for (int index = 0; index < pts.Count; index++)
            {
                var hallPoint = pts[index];
                float rightCoordinate = hallPoint.Right, upCoordinate = hallPoint.Up;
                if (inMid(hallPoint))
                {
                    float side = hallPoint.Right - (mid.x + mid.y * hallPoint.Up) < 0f ? -1f : 1f;
                    if (isGlass(hallPoint.Set, hallPoint.Index)) rightCoordinate = side * (hallPoint.Up > transomAt ? upperGlassIn : NARROW_LOWER_GLASS_IN);
                    else { Vector2 sideSum = mullionSides[Layer(hallPoint.Outward)]; rightCoordinate = side * sideSum.x / sideSum.y; }
                }
                if (inTransom(hallPoint))
                {
                    float off = hallPoint.Up - (transom.x + transom.y * hallPoint.Right);
                    Vector2 side = transomSides[Layer(hallPoint.Outward) + (off > 0f ? "+" : "-")];
                    upCoordinate = transomAt + side.x / side.y;
                }
                if (tall.Contains(index) && hallPoint.Up > transomAt) upCoordinate = transomTop;
                newRightCoordinates[index] = rightCoordinate; newUpCoordinates[index] = upCoordinate;
            }
        }

        // Each mullion point's partner at the other end of its long edge.
        private static Dictionary<int, int> FindMullionPartners(List<int> tallTris, List<HallPoint> pts, Vector2 mid, float transomAt)
        {
            // Each mullion point's partner along its long edge: same depth, same offset from the (leaning) centre line.
            var partner = new Dictionary<int, int>();
            for (int deepIndex = 0; deepIndex + 2 < tallTris.Count; deepIndex += 3)
                for (int cornerInTriangle = 0; cornerInTriangle < 3; cornerInTriangle++)
                {
                    int index = tallTris[deepIndex + cornerInTriangle];
                    if (partner.ContainsKey(index)) continue;
                    var hallPoint = pts[index];
                    float offP = hallPoint.Right - (mid.x + mid.y * hallPoint.Up);
                    for (int otherCornerInTriangle = 0; otherCornerInTriangle < 3; otherCornerInTriangle++)
                    {
                        var otherHallPoint = pts[tallTris[deepIndex + otherCornerInTriangle]];
                        if ((otherHallPoint.Up > transomAt) == (hallPoint.Up > transomAt) || Mathf.Abs(otherHallPoint.Outward - hallPoint.Outward) > 0.005f || Mathf.Abs(otherHallPoint.Right - (mid.x + mid.y * otherHallPoint.Up) - offP) > 0.02f) continue;
                        partner[index] = tallTris[deepIndex + otherCornerInTriangle];
                        break;
                    }
                }
            return partner;
        }

        // Keeps the mullion above the transom as a piece of its own.
        private static void KeepPieceAboveTransom(List<MullionPiece> pieces, List<int> tallTris, Vector2[][] uvs, List<HallPoint> pts, float transomAt, Vector3 center, Vector3 rightDirection, float[] newRightCoordinates, Vector3 upDirection, float transomTop, Vector3 outwardDirection, Dictionary<int, int> partner, System.Func<int, Vector2> textureCoordinateAtTransom)
        {
            // The part above the transom, kept as a piece of its own and shown while the casements are shut, since from outside the frame needs its mullion.
            if (pieces != null && tallTris.Count > 0 && uvs[pts[tallTris[0]].Set] != null)
            {
                var piece = new MullionPiece { Vertex = pts[tallTris[0]].Index };
                for (int deepIndex = 0; deepIndex < tallTris.Count; deepIndex++)
                {
                    int index = tallTris[deepIndex];
                    var hallPoint = pts[index];
                    bool up = hallPoint.Up > transomAt;
                    int innerIndex;
                    piece.World.Add(center + rightDirection * newRightCoordinates[index] + upDirection * (up ? hallPoint.Up : transomTop) + outwardDirection * hallPoint.Outward);
                    piece.Uv.Add(up ? uvs[hallPoint.Set][hallPoint.Index] : (partner.TryGetValue(index, out innerIndex) ? textureCoordinateAtTransom(innerIndex) : uvs[hallPoint.Set][hallPoint.Index]));
                }
                pieces.Add(piece);
            }
        }

        // Gives the shortened faces their texture and closes the cut end.
        private static void CapShortenedMullion(HashSet<int> tall, List<HallPoint> pts, float transomAt, System.Func<int, Vector2> textureCoordinateAtTransom, Vector2[][] uvs, List<int> tallTris, float[] newRightCoordinates, Vector3 center, Vector3 rightDirection, Vector3 upDirection, float transomTop, Vector3 outwardDirection, List<MullionCap> caps)
        {
            // The shortened faces keep their texture's scale: each top point's mapping is taken back along its edge.
            var cap = new MullionCap();
            var capKeys = new HashSet<string>();
            var newTextureCoordinate = new Dictionary<int, Vector2>();
            foreach (int index in tall) if (pts[index].Up > transomAt) newTextureCoordinate[index] = textureCoordinateAtTransom(index);
            foreach (var pair in newTextureCoordinate) { var hallPoint = pts[pair.Key]; if (uvs[hallPoint.Set] != null) uvs[hallPoint.Set][hallPoint.Index] = pair.Value; }
            for (int deepIndex = 0; deepIndex < tallTris.Count; deepIndex++)
            {
                int index = tallTris[deepIndex];
                var hallPoint = pts[index];
                if (hallPoint.Up <= transomAt) continue;
                string key = Mathf.RoundToInt(newRightCoordinates[index] * 1000f) + "|" + Mathf.RoundToInt(hallPoint.Outward * 1000f);
                if (capKeys.Add(key)) { cap.World.Add(center + rightDirection * newRightCoordinates[index] + upDirection * transomTop + outwardDirection * hallPoint.Outward); if (cap.Vertex < 0) cap.Vertex = hallPoint.Index; }
            }
            if (cap.World.Count >= 3) caps.Add(cap);
        }

        // A lid on each shortened mullion, lit and textured as the frame round it.
        private static void AddMullionCaps(MeshFilter frameMeshFilter, List<MullionCap> caps, Vector3 up)
        {
            if (caps.Count == 0) return;
            var frameRenderer = frameMeshFilter.GetComponent<MeshRenderer>();
            if (frameRenderer == null) return;
            Vector2[] textureCoordinates = frameMeshFilter.sharedMesh.uv;
            Vector2[] secondTextureCoordinates = frameMeshFilter.sharedMesh.uv2;
            Transform transform = frameMeshFilter.transform;
            for (int capIndex = 0; capIndex < caps.Count; capIndex++)
            {
                var cap = caps[capIndex];
                string name = "SI_MullionCap_" + capIndex;
                if (transform.Find(name) != null) continue;
                Vector3 centre = Vector3.zero;
                foreach (var worldPoint in cap.World) centre += worldPoint;
                centre /= cap.World.Count;
                // Round the middle, seen from above.
                Vector3 radialDirection = Vector3.ProjectOnPlane(cap.World[0] - centre, up).normalized, tangentDirection = Vector3.Cross(up, radialDirection);
                cap.World.Sort((firstPoint, secondPoint) => Mathf.Atan2(Vector3.Dot(firstPoint - centre, tangentDirection), Vector3.Dot(firstPoint - centre, radialDirection))
                                         .CompareTo(Mathf.Atan2(Vector3.Dot(secondPoint - centre, tangentDirection), Vector3.Dot(secondPoint - centre, radialDirection))));
                var vertices = new Vector3[cap.World.Count + 1];
                vertices[0] = transform.InverseTransformPoint(centre);
                for (int innerIndex = 0; innerIndex < cap.World.Count; innerIndex++) vertices[innerIndex + 1] = transform.InverseTransformPoint(cap.World[innerIndex]);
                var triangle = new List<int>();
                for (int innerIndex = 0; innerIndex < cap.World.Count; innerIndex++)
                {
                    int firstIndex = innerIndex + 1, secondIndex = (innerIndex + 1) % cap.World.Count + 1;
                    Vector3 normal = Vector3.Cross(cap.World[secondIndex - 1] - centre, cap.World[firstIndex - 1] - centre);
                    if (Vector3.Dot(normal, up) >= 0f) { triangle.Add(0); triangle.Add(secondIndex); triangle.Add(firstIndex); }
                    else { triangle.Add(0); triangle.Add(firstIndex); triangle.Add(secondIndex); }
                }
                var mesh = new Mesh { name = "SI_MullionCap" };
                mesh.vertices = vertices;
                var capTextureCoordinate = new Vector2[vertices.Length];
                var capTextureCoordinate2 = new Vector2[vertices.Length];
                for (int innerIndex = 0; innerIndex < vertices.Length; innerIndex++)
                {
                    if (cap.Vertex >= 0 && cap.Vertex < textureCoordinates.Length) capTextureCoordinate[innerIndex] = textureCoordinates[cap.Vertex];
                    if (cap.Vertex >= 0 && cap.Vertex < secondTextureCoordinates.Length) capTextureCoordinate2[innerIndex] = secondTextureCoordinates[cap.Vertex];
                }
                mesh.uv = capTextureCoordinate;
                if (secondTextureCoordinates.Length > 0) mesh.uv2 = capTextureCoordinate2;
                mesh.triangles = triangle.ToArray();
                mesh.RecalculateNormals();
                mesh.RecalculateBounds();
                var gameObject = new GameObject(name);
                gameObject.layer = frameMeshFilter.gameObject.layer;
                gameObject.transform.SetParent(transform, false);
                gameObject.AddComponent<MeshFilter>().sharedMesh = mesh;
                var renderer = gameObject.AddComponent<MeshRenderer>();
                renderer.sharedMaterial = frameRenderer.sharedMaterial;
                renderer.lightProbeUsage = frameRenderer.lightProbeUsage;
                renderer.lightmapIndex = frameRenderer.lightmapIndex;
                renderer.lightmapScaleOffset = frameRenderer.lightmapScaleOffset;
                renderer.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            }
        }

        // Depth layers a centimetre apart; the glass and the frame's faces on its plane are one.
        private static string Layer(float outwardCoordinate) { return ((int)Mathf.Round(outwardCoordinate * 100f) + 0).ToString() + "|"; }

        private static void Add(Dictionary<string, Vector2> sums, string key, float value)
        {
            Vector2 runningTotal;
            sums.TryGetValue(key, out runningTotal);
            sums[key] = new Vector2(runningTotal.x + value, runningTotal.y + 1f);
        }

        // The part's centre line, across = a + b * along, through the middle of its extent at each level along it.
        private static Vector2 FitCentreLine(List<HallPoint> pts, System.Func<HallPoint, bool> inPart, bool vertical)
        {
            var levels = new Dictionary<int, Vector2>();
            foreach (var hallPoint in pts)
            {
                if (!inPart(hallPoint)) continue;
                float along = vertical ? hallPoint.Up : hallPoint.Right, across = vertical ? hallPoint.Right : hallPoint.Up;
                int key = Mathf.RoundToInt(along * 200f);
                Vector2 span;
                if (!levels.TryGetValue(key, out span)) span = new Vector2(float.MaxValue, float.MinValue);
                levels[key] = new Vector2(Mathf.Min(span.x, across), Mathf.Max(span.y, across));
            }
            double coordinateSum = 0, valueSum = 0, sxx = 0, sxy = 0;
            int sampleCount = 0;
            foreach (var pair in levels)
            {
                if (pair.Value.y - pair.Value.x < 0.05f) continue;   // one side only
                double coordinate = pair.Key / 200.0, centreValue = (pair.Value.x + pair.Value.y) * 0.5;
                coordinateSum += coordinate; valueSum += centreValue; sxx += coordinate * coordinate; sxy += coordinate * centreValue; sampleCount++;
            }
            if (sampleCount < 2) return new Vector2(float.NaN, 0f);
            double slope = (sampleCount * sxy - coordinateSum * valueSum) / (sampleCount * sxx - coordinateSum * coordinateSum);
            return new Vector2((float)((valueSum - slope * coordinateSum) / sampleCount), (float)slope);
        }

        // ─── THE PANES ───

        // The window's panes on the (squared) glass, as (left, right, bottom, top) from its centre; lower row
        // and upper row, each left to right. Pane triangles share a plane and pair into rectangles.
        private static bool HallPanes(InteriorWindowOpening opening, out MeshFilter glassMeshFilter, out List<Vector4> lower, out List<Vector4> upper)
        {
            lower = new List<Vector4>(); upper = new List<Vector4>();
            glassMeshFilter = opening.PaneRoot != null ? opening.PaneRoot.GetComponent<MeshFilter>() : null;
            if (glassMeshFilter == null || glassMeshFilter.sharedMesh == null || !glassMeshFilter.sharedMesh.isReadable) return false;
            var mesh = WindowSashes.OriginalGlassMesh(glassMeshFilter.sharedMesh);
            var world = WindowSashes.WorldVerts(glassMeshFilter);
            var triangles = SharedGlassBaseTriangles(mesh);
            Vector3 glassCenter = opening.GlassCenter, rightDirection = opening.Right, upDirection = opening.Up, outwardDirection = opening.Outward;
            float halfWidth = opening.GlassWidth * 0.5f + 0.05f, halfHeight = opening.GlassHeight * 0.5f + 0.05f;
            var rectangles = new List<Vector4>();
            for (int triangleStart = 0; triangleStart + 2 < triangles.Length; triangleStart += 3)
            {
                float minimumRight = float.MaxValue, maximumRight = float.MinValue, minimumUp = float.MaxValue, maximumUp = float.MinValue;
                bool own = true;
                for (int deepIndex = 0; deepIndex < 3; deepIndex++)
                {
                    Vector3 cornerOffset = world[triangles[triangleStart + deepIndex]] - glassCenter;
                    float rightCoordinate = Vector3.Dot(cornerOffset, rightDirection), upCoordinate = Vector3.Dot(cornerOffset, upDirection);
                    if (Mathf.Abs(Vector3.Dot(cornerOffset, outwardDirection)) > 0.03f || Mathf.Abs(rightCoordinate) > halfWidth || Mathf.Abs(upCoordinate) > halfHeight) { own = false; break; }
                    minimumRight = Mathf.Min(minimumRight, rightCoordinate); maximumRight = Mathf.Max(maximumRight, rightCoordinate); minimumUp = Mathf.Min(minimumUp, upCoordinate); maximumUp = Mathf.Max(maximumUp, upCoordinate);
                }
                if (!own) continue;
                var box = new Vector4(minimumRight, maximumRight, minimumUp, maximumUp);
                bool merged = false;
                for (int innerIndex = 0; innerIndex < rectangles.Count; innerIndex++)
                {
                    var existingRectangle = rectangles[innerIndex];
                    // Two halves of one pane share most of their box.
                    // 10 cm: window 6's glass is skewed and its halves differ by 6.
                    if (Mathf.Abs(existingRectangle.x - box.x) < 0.1f && Mathf.Abs(existingRectangle.y - box.y) < 0.1f && Mathf.Abs(existingRectangle.z - box.z) < 0.1f && Mathf.Abs(existingRectangle.w - box.w) < 0.1f)
                    { rectangles[innerIndex] = new Vector4(Mathf.Min(existingRectangle.x, box.x), Mathf.Max(existingRectangle.y, box.y), Mathf.Min(existingRectangle.z, box.z), Mathf.Max(existingRectangle.w, box.w)); merged = true; break; }
                }
                if (!merged) rectangles.Add(box);
            }
            // Six panes on the wide windows, four on the narrow ones (two columns).
            if (rectangles.Count != 6 && rectangles.Count != 4) return false;
            int row = rectangles.Count / 2;
            rectangles.Sort((firstRectangle, secondRectangle) => firstRectangle.z.CompareTo(secondRectangle.z));
            for (int index = 0; index < rectangles.Count; index++) (index < row ? lower : upper).Add(rectangles[index]);
            lower.Sort((firstRectangle, secondRectangle) => firstRectangle.x.CompareTo(secondRectangle.x));
            upper.Sort((firstRectangle, secondRectangle) => firstRectangle.x.CompareTo(secondRectangle.x));
            float lowTop = float.MinValue, highBottom = float.MaxValue;
            foreach (var rectangle in lower) lowTop = Mathf.Max(lowTop, rectangle.w);
            foreach (var rectangle in upper) highBottom = Mathf.Min(highBottom, rectangle.z);
            return lowTop < highBottom;
        }

        // The glass triangles (starts in the list) inside any of these rects.
        private static HashSet<int> GlassTrianglesIn(MeshFilter glassMeshFilter, InteriorWindowOpening opening, List<Vector4> rectangles)
        {
            var found = new HashSet<int>();
            var world = WindowSashes.WorldVerts(glassMeshFilter);
            var triangles = SharedGlassBaseTriangles(WindowSashes.OriginalGlassMesh(glassMeshFilter.sharedMesh));
            Vector3 glassCenter = opening.GlassCenter, rightDirection = opening.Right, upDirection = opening.Up, outwardDirection = opening.Outward;
            for (int triangleStart = 0; triangleStart + 2 < triangles.Length; triangleStart += 3)
            {
                Vector3 mid = (world[triangles[triangleStart]] + world[triangles[triangleStart + 1]] + world[triangles[triangleStart + 2]]) / 3f - glassCenter;
                float rightCoordinate = Vector3.Dot(mid, rightDirection), upCoordinate = Vector3.Dot(mid, upDirection);
                if (Mathf.Abs(Vector3.Dot(mid, outwardDirection)) > 0.03f) continue;
                foreach (var rectangle in rectangles) if (rightCoordinate > rectangle.x && rightCoordinate < rectangle.y && upCoordinate > rectangle.z && upCoordinate < rectangle.w) { found.Add(triangleStart); break; }
            }
            return found;
        }

        // ─── THE HINGED SASHES ───

        internal static List<WindowSash> BuildHallSashes(InteriorWindowOpening opening, int index, out string why)
        {
            WindowSashes.BeginSashVertexCache();
            try { return BuildHingedSashesForModel(opening, index, out why); }
            finally { WindowSashes.EndSashVertexCache(); }
        }

        private static List<WindowSash> BuildHingedSashesForModel(InteriorWindowOpening opening, int index, out string why)
        {
            why = null;
            if (GarageWindows.IsGarageWindow(opening)) return GarageWindows.BuildGarageSashes(opening, index, out why);
            if (SingleCasements.IsSingleCasementWindow(opening)) return SingleCasements.BuildSingleCasement(opening, index, out why);
            if (SingleCasements.IsRadarUpperCasement(opening)) return SingleCasements.BuildRadarCasement(opening, index, out why);
            MeshFilter glassMeshFilter;
            List<Vector4> lower, upper;
            if (!HallPanes(opening, out glassMeshFilter, out lower, out upper)) { why = "its panes could not be read"; return null; }
            var frameMeshFilter = FindHallFrames(opening.PaneRoot);
            if (frameMeshFilter == null || frameMeshFilter.sharedMesh == null || !frameMeshFilter.sharedMesh.isReadable) { why = "no readable frame"; return null; }
            // The left mullion stands between the lower row's first and second panes; the bars take their texture from
            // its face low down, where the atlas is the frame's wood (it holds glass and other parts beside it).
            float mullionLeft = lower[0].y, mullionRight = lower[1].x, mullionBottom = lower[0].z;
            var sashes = new List<WindowSash>();
            if (lower.Count == 2)
            {
                // The narrow window's upper pair, meeting on the middle where the mullion stood; one hold opens both.
                var left = new Vector4(upper[0].x, NARROW_MEETING_REACH, upper[0].z, upper[0].w);
                var right = new Vector4(-NARROW_MEETING_REACH, upper[1].y, upper[1].z, upper[1].w);
                var leftSash = BuildHingedSash(opening, index, index + CASEMENT_STATE, new List<Vector4> { left }, true, false, glassMeshFilter, frameMeshFilter, mullionLeft, mullionRight, mullionBottom);
                if (leftSash != null) sashes.Add(leftSash);
                var rightSash = BuildHingedSash(opening, index, index + CASEMENT_STATE, new List<Vector4> { right }, true, true, glassMeshFilter, frameMeshFilter, mullionLeft, mullionRight, mullionBottom);
                if (rightSash != null) sashes.Add(rightSash);
                if (sashes.Count == 0) why = "no sash could be built";
                return sashes;
            }
            var hopper = BuildHingedSash(opening, index, index, lower, false, false, glassMeshFilter, frameMeshFilter, mullionLeft, mullionRight, mullionBottom);
            if (hopper != null) sashes.Add(hopper);
            var casement = BuildHingedSash(opening, index, index + CASEMENT_STATE, new List<Vector4> { upper[1] }, true, false, glassMeshFilter, frameMeshFilter, mullionLeft, mullionRight, mullionBottom);
            if (casement != null) sashes.Add(casement);
            if (sashes.Count == 0) why = "no sash could be built";
            return sashes;
        }

        // A sash over the given panes, hinged on their bottom edge (tilting in) or on a side (swinging in).
        internal static WindowSash BuildHingedSash(InteriorWindowOpening opening, int index, int state, List<Vector4> panes, bool side, bool hingeRight,
                                                  MeshFilter glassMeshFilter, MeshFilter frameMeshFilter, float mullionLeft, float mullionRight, float mullionBottom, float bar = WindowSashes.SASH_BAR, float barSpan = GarageWindows.GARAGE_BAR_SPAN)
        {
            Transform paneRoot = opening.PaneRoot;
            string name = "SI_Sash_" + state + (hingeRight ? "R" : "");
            if (paneRoot.Find(name) != null) return null;
            Vector3 origin = opening.GlassCenter, rightDirection = opening.Right, upDirection = opening.Up, outwardDirection = opening.Outward;
            float frontOutward = -WindowSashes.SASH_DEPTH_GAP, backOutward = frontOutward - HINGED_SASH_DEPTH;
            var bays = new float[panes.Count * 2];
            float minimumUp = float.MaxValue, maximumUp = float.MinValue;
            for (int innerIndex = 0; innerIndex < panes.Count; innerIndex++)
            {
                bays[innerIndex * 2] = panes[innerIndex].x + WindowSashes.SASH_INSET; bays[innerIndex * 2 + 1] = panes[innerIndex].y - WindowSashes.SASH_INSET;
                minimumUp = Mathf.Min(minimumUp, panes[innerIndex].z); maximumUp = Mathf.Max(maximumUp, panes[innerIndex].w);
            }
            minimumUp += WindowSashes.SASH_INSET; maximumUp -= WindowSashes.SASH_INSET;

            var sash = new WindowSash
            {
                Opening = index, StateId = state, PaneRoot = paneRoot, Up = upDirection, Right = rightDirection, Outward = outwardDirection, SharedGlass = true,
                Bays = bays, EdgeLeft = bays[0], EdgeRight = bays[bays.Length - 1], EdgeBottom = minimumUp, RailTop = maximumUp,
                Seam = maximumUp - 0.001f, Slide = maximumUp - minimumUp, SashMid = (backOutward + frontOutward) * 0.5f,
                HingeAngle = side ? CASEMENT_ANGLE : HOPPER_ANGLE,
            };
            // The hinge on the room face, turning the free edge into the room.
            Vector3 hinge = side ? origin + rightDirection * (hingeRight ? bays[bays.Length - 1] : bays[0]) + outwardDirection * backOutward : origin + upDirection * minimumUp + outwardDirection * backOutward;
            Vector3 axis = side ? upDirection : rightDirection;
            Vector3 free = side ? (hingeRight ? -rightDirection : rightDirection) : upDirection;
            if (Vector3.Dot(Quaternion.AngleAxis(10f, axis) * free, outwardDirection) > 0f) axis = -axis;
            sash.HingeLocal = paneRoot.InverseTransformPoint(hinge);
            sash.HingeAxisLocal = paneRoot.InverseTransformDirection(axis);

            sash.GameObject = new GameObject(name);
            sash.GameObject.layer = frameMeshFilter.gameObject.layer;
            sash.GameObject.transform.SetParent(paneRoot, false);
            sash.SashMesh = BuildSegmentedSashMesh(paneRoot, origin, rightDirection, upDirection, outwardDirection, bays, minimumUp, maximumUp, backOutward, frontOutward, bar);
            // Textured from the left mullion's face, its middle half: the transom's strip is narrow and edged with
            // painted lines, which streaked the bars.
            LayBarFacesOnFrame(sash.SashMesh, paneRoot, frameMeshFilter, origin, rightDirection, upDirection, outwardDirection, mullionLeft + 0.02f, mullionBottom + 0.06f, bar != WindowSashes.SASH_BAR ? barSpan : 0f);
            sash.GameObject.AddComponent<MeshFilter>().sharedMesh = sash.SashMesh;
            var frameRenderer = frameMeshFilter.GetComponent<MeshRenderer>();
            var sashRenderer = sash.GameObject.AddComponent<MeshRenderer>();
            sashRenderer.sharedMaterial = frameRenderer.sharedMaterial;
            sashRenderer.lightProbeUsage = frameRenderer.lightProbeUsage;

            // A strip on the hinge jamb, where the turned sash leaves it, so no sliver of the view shows there; shut, it lies inside the sash.
            {
                var barVertices = new List<Vector3>(); var barTextureCoordinates = new List<Vector2>(); var stris = new List<int>();
                float edge = side ? (hingeRight ? bays[bays.Length - 1] : bays[0]) : minimumUp;
                float into = side && hingeRight ? -1f : 1f;
                float stripStart = edge - HINGE_STRIP_TUCK * into, stripEnd = edge + HINGE_STRIP_WIDTH * into;
                float lowerBound = Mathf.Min(stripStart, stripEnd), upperBound = Mathf.Max(stripStart, stripEnd);
                if (side) WindowSashes.AddSashBar(barVertices, barTextureCoordinates, stris, lowerBound, upperBound, minimumUp, maximumUp, backOutward + 0.002f, -0.001f);
                else WindowSashes.AddSashBar(barVertices, barTextureCoordinates, stris, bays[0], bays[bays.Length - 1], lowerBound, upperBound, backOutward + 0.002f, -0.001f);
                var local = new Vector3[barVertices.Count];
                for (int innerIndex = 0; innerIndex < local.Length; innerIndex++) local[innerIndex] = paneRoot.InverseTransformPoint(origin + rightDirection * barVertices[innerIndex].x + upDirection * barVertices[innerIndex].y + outwardDirection * barVertices[innerIndex].z);
                WindowSashes.WindSashFaces(local, stris);
                var stripMesh = new Mesh { name = "SI_HingeStrip" };
                stripMesh.vertices = local;
                stripMesh.uv = barTextureCoordinates.ToArray();
                stripMesh.triangles = stris.ToArray();
                stripMesh.RecalculateNormals();
                stripMesh.RecalculateBounds();
                LayBarFacesOnFrame(stripMesh, paneRoot, frameMeshFilter, origin, rightDirection, upDirection, outwardDirection, mullionLeft + 0.02f, mullionBottom + 0.06f, bar != WindowSashes.SASH_BAR ? barSpan : 0f);
                sash.HingeStrip = new GameObject("SI_HingeStrip");
                sash.HingeStrip.layer = sash.GameObject.layer;
                sash.HingeStrip.transform.SetParent(paneRoot, false);
                sash.HingeStrip.AddComponent<MeshFilter>().sharedMesh = stripMesh;
                var stripRenderer = sash.HingeStrip.AddComponent<MeshRenderer>();
                stripRenderer.sharedMaterial = frameRenderer.sharedMaterial;
                stripRenderer.lightProbeUsage = frameRenderer.lightProbeUsage;
            }

            // Its panes' glass rides on it; the shared glass gives those triangles up.
            sash.GlassMf = glassMeshFilter;
            sash.GlassRenderer = glassMeshFilter.GetComponent<MeshRenderer>();
            var own = GlassTrianglesIn(glassMeshFilter, opening, panes);
            var baseMesh = WindowSashes.OriginalGlassMesh(glassMeshFilter.sharedMesh);
            var baseTris = SharedGlassBaseTriangles(baseMesh);
            var ownTris = new List<int>();
            foreach (int triangleStart in own) { ownTris.Add(baseTris[triangleStart]); ownTris.Add(baseTris[triangleStart + 1]); ownTris.Add(baseTris[triangleStart + 2]); }
            sash.GlassLower = Object.Instantiate(baseMesh);
            sash.GlassLower.triangles = ownTris.ToArray();
            HideSharedGlass(glassMeshFilter.sharedMesh, sash, own);
            var lowGlassGameObject = new GameObject("SI_SashGlass");
            lowGlassGameObject.layer = glassMeshFilter.gameObject.layer;
            lowGlassGameObject.transform.SetParent(sash.GameObject.transform, false);
            lowGlassGameObject.transform.position = glassMeshFilter.transform.position + outwardDirection * sash.SashMid;
            lowGlassGameObject.transform.rotation = glassMeshFilter.transform.rotation;
            lowGlassGameObject.transform.localScale = glassMeshFilter.transform.localScale;
            lowGlassGameObject.AddComponent<MeshFilter>().sharedMesh = sash.GlassLower;
            sash.LowGlass = lowGlassGameObject.AddComponent<MeshRenderer>();
            sash.HingedPanes = panes;
            WindowSashes.FollowGlass(sash);
            return sash;
        }

        // Each face of each bar laid on the frame's face from (a0, b0), along it and across it by the face's own
        // size: wrapping the texture across a narrow strip tore it inside faces.
        private static void LayBarFacesOnFrame(Mesh sashMesh, Transform paneRoot, MeshFilter frameMeshFilter, Vector3 origin, Vector3 firstAxis, Vector3 secondAxis, Vector3 outwardDirection, float firstAxisStart, float secondAxisStart, float span = 0f)
        {
            var frame = new FrameFaces(frameMeshFilter, origin, firstAxis, secondAxis, outwardDirection);
            int triangle;
            Vector2 baseTextureCoordinate = Vector2.zero, perSecondAxis = Vector2.zero, perFirstAxis = Vector2.zero;
            // Taken from one face: where the sample's step across reached the next face, the texture jumped and
            // streaked the bars. The point moves along until it holds.
            foreach (float shift in new[] { 0f, -0.02f, 0.02f, -0.04f, 0.04f, -0.06f, 0.06f })
            {
                int centerTriangle, alongTriangle, acrossTriangle;
                Vector2 baseSample = frame.TextureCoordinateAt(new Vector2(firstAxisStart + shift, secondAxisStart), Vector2.zero, out centerTriangle);
                Vector2 alongSecondAxis = (frame.TextureCoordinateAt(new Vector2(firstAxisStart + shift, secondAxisStart + 0.3f), baseSample, out alongTriangle) - baseSample) / 0.3f;
                Vector2 acrossFirstAxis = (frame.TextureCoordinateAt(new Vector2(firstAxisStart + shift + 0.03f, secondAxisStart), baseSample, out acrossTriangle) - baseSample) / 0.03f;
                bool sane = centerTriangle >= 0 && alongTriangle >= 0 && acrossTriangle >= 0 && acrossFirstAxis.magnitude < 5f * Mathf.Max(alongSecondAxis.magnitude, 0.1f);
                if (shift == 0f || sane) { baseTextureCoordinate = baseSample; perSecondAxis = alongSecondAxis; perFirstAxis = acrossFirstAxis; }
                if (sane) break;
            }
            var local = sashMesh.vertices;
            var world = new Vector3[local.Length];
            for (int index = 0; index < local.Length; index++) world[index] = paneRoot.TransformPoint(local[index]) - origin;
            var textureCoordinates = new Vector2[local.Length];
            // Continuous: each piece starts where the one before it ended, wrapped within the mullion's clear lower part, and
            // whole: a wrap inside a piece stretched it.
            float lowestFirst = float.MaxValue, lowestSecond = float.MaxValue;
            for (int index = 0; index < world.Length; index++) { lowestFirst = Mathf.Min(lowestFirst, Vector3.Dot(world[index], firstAxis)); lowestSecond = Mathf.Min(lowestSecond, Vector3.Dot(world[index], secondAxis)); }
            // 24 points a box, 4 a face; a box runs along whichever of A and B it is longer in.
            for (int bar = 0; bar * 24 < local.Length; bar++)
            {
                float firstGroupMinimum = float.MaxValue, firstGroupMaximum = float.MinValue, secondGroupMinimum = float.MaxValue, secondGroupMaximum = float.MinValue;
                for (int innerIndex = bar * 24; innerIndex < bar * 24 + 24; innerIndex++)
                {
                    float firstAxisValue = Vector3.Dot(world[innerIndex], firstAxis), secondAxisValue = Vector3.Dot(world[innerIndex], secondAxis);
                    firstGroupMinimum = Mathf.Min(firstGroupMinimum, firstAxisValue); firstGroupMaximum = Mathf.Max(firstGroupMaximum, firstAxisValue); secondGroupMinimum = Mathf.Min(secondGroupMinimum, secondAxisValue); secondGroupMaximum = Mathf.Max(secondGroupMaximum, secondAxisValue);
                }
                bool alongA = firstGroupMaximum - firstGroupMinimum > secondGroupMaximum - secondGroupMinimum;
                Vector3 along = alongA ? firstAxis : secondAxis, cross = alongA ? secondAxis : firstAxis;
                float lowerBound = alongA ? firstGroupMinimum : secondGroupMinimum;
                if (span > 0f)
                {
                    float pieceLength = alongA ? firstGroupMaximum - firstGroupMinimum : secondGroupMaximum - secondGroupMinimum;
                    float start = (lowerBound - (alongA ? lowestFirst : lowestSecond)) % span;
                    if (start + pieceLength > span) start = Mathf.Max(span - pieceLength, 0f);
                    lowerBound -= start;
                }
                for (int faceIndex = 0; faceIndex < 6; faceIndex++)
                {
                    int faceStart = bar * 24 + faceIndex * 4;
                    float firstMinimum = float.MaxValue, firstMaximum = float.MinValue, thirdMinimum = float.MaxValue, thirdMaximum = float.MinValue, depthMinimum = float.MaxValue;
                    for (int cornerIndex = 0; cornerIndex < 4; cornerIndex++)
                    {
                        float alongValue = Vector3.Dot(world[faceStart + cornerIndex], along), crossValue = Vector3.Dot(world[faceStart + cornerIndex], cross);
                        firstMinimum = Mathf.Min(firstMinimum, alongValue); firstMaximum = Mathf.Max(firstMaximum, alongValue); thirdMinimum = Mathf.Min(thirdMinimum, crossValue); thirdMaximum = Mathf.Max(thirdMaximum, crossValue);
                        depthMinimum = Mathf.Min(depthMinimum, Vector3.Dot(world[faceStart + cornerIndex], outwardDirection));
                    }
                    bool alongVaries = firstMaximum - firstMinimum > 0.001f, crossVaries = thirdMaximum - thirdMinimum > 0.001f;
                    for (int cornerIndex = 0; cornerIndex < 4; cornerIndex++)
                    {
                        Vector3 corner = world[faceStart + cornerIndex];
                        float alongDistance, crossDistance;
                        if (alongVaries) { alongDistance = Vector3.Dot(corner, along) - lowerBound; crossDistance = crossVaries ? Vector3.Dot(corner, cross) - thirdMinimum : Vector3.Dot(corner, outwardDirection) - depthMinimum; }
                        else { alongDistance = Vector3.Dot(corner, cross) - thirdMinimum; crossDistance = Vector3.Dot(corner, outwardDirection) - depthMinimum; }
                        textureCoordinates[faceStart + cornerIndex] = baseTextureCoordinate + perSecondAxis * alongDistance + perFirstAxis * crossDistance;
                    }
                }
            }
            sashMesh.uv = textureCoordinates;
        }

        // BuildSashMesh's bars, each cut into lengths of at most HINGED_BAR_PIECE: a piece's texture then stays on
        // the stretch of the frame's it is taken from.
        private const float HINGED_BAR_PIECE = 0.2f;

        private static Mesh BuildSegmentedSashMesh(Transform paneRoot, Vector3 origin, Vector3 rightDirection, Vector3 upDirection, Vector3 outwardDirection,
                                                   float[] bays, float minimumUp, float maximumUp, float backOutward, float frontOutward, float barWidth = WindowSashes.SASH_BAR)
        {
            var vertices = new List<Vector3>();
            var uvs = new List<Vector2>();
            var triangles = new List<int>();
            float thickness = barWidth;
            System.Action<float, float, float, float, bool> bar = (startRight, endRight, startUp, endUp, alongR) =>
            {
                float from = alongR ? startRight : startUp, end = alongR ? endRight : endUp;
                int pieces = Mathf.Max(1, Mathf.CeilToInt((end - from) / HINGED_BAR_PIECE));
                for (int pieceIndex = 0; pieceIndex < pieces; pieceIndex++)
                {
                    float pieceStart = Mathf.Lerp(from, end, pieceIndex / (float)pieces), pieceEnd = Mathf.Lerp(from, end, (pieceIndex + 1) / (float)pieces);
                    if (alongR) WindowSashes.AddSashBar(vertices, uvs, triangles, pieceStart, pieceEnd, startUp, endUp, backOutward, frontOutward);
                    else WindowSashes.AddSashBar(vertices, uvs, triangles, startRight, endRight, pieceStart, pieceEnd, backOutward, frontOutward);
                }
            };
            for (int bayIndex = 0; bayIndex + 1 < bays.Length; bayIndex += 2)
            {
                float bayStart = bays[bayIndex], bayEnd = bays[bayIndex + 1];
                bar(bayStart + thickness, bayEnd - thickness, minimumUp, minimumUp + thickness, true);
                bar(bayStart + thickness, bayEnd - thickness, maximumUp - thickness, maximumUp, true);
                bar(bayStart, bayStart + thickness, minimumUp, maximumUp, false);
                bar(bayEnd - thickness, bayEnd, minimumUp, maximumUp, false);
            }
            var local = new Vector3[vertices.Count];
            for (int index = 0; index < local.Length; index++)
                local[index] = paneRoot.InverseTransformPoint(origin + rightDirection * vertices[index].x + upDirection * vertices[index].y + outwardDirection * vertices[index].z);
            WindowSashes.WindSashFaces(local, triangles);
            var mesh = new Mesh { name = "SI_Sash" };
            mesh.vertices = local;
            mesh.uv = uvs.ToArray();
            mesh.triangles = triangles.ToArray();
            mesh.RecalculateNormals();
            mesh.RecalculateBounds();
            return mesh;
        }

        // Turned about its hinge by its share of the way open.
        internal static void PlaceHingedSash(WindowSash sash, float shown)
        {
            Transform paneRoot = sash.PaneRoot;
            Vector3 hinge = paneRoot.TransformPoint(sash.HingeLocal), axis = paneRoot.TransformDirection(sash.HingeAxisLocal);
            Quaternion turn = Quaternion.AngleAxis(sash.HingeAngle * shown, axis);
            sash.GameObject.transform.position = hinge + turn * (paneRoot.position - hinge);
            sash.GameObject.transform.rotation = turn * paneRoot.rotation;
        }

        // ─── THE SHARED GLASS ───
        // One mesh holds the whole hall's glass: each sash takes its panes' triangles out of it while it stands.

        private static readonly Dictionary<Mesh, SharedGlassCut> s_SharedGlassCuts = new Dictionary<Mesh, SharedGlassCut>();

        internal static int[] SharedGlassBaseTriangles(Mesh mesh)
        {
            SharedGlassCut cut;
            if (s_SharedGlassCuts.TryGetValue(mesh, out cut)) return cut.Base;
            int[] all = mesh.triangles;
            return all;
        }

        private static void HideSharedGlass(Mesh mesh, WindowSash sash, HashSet<int> triangles)
        {
            SharedGlassCut cut;
            if (!s_SharedGlassCuts.TryGetValue(mesh, out cut)) { cut = new SharedGlassCut { Base = mesh.triangles }; s_SharedGlassCuts[mesh] = cut; }
            cut.Hidden[sash] = triangles;
            ApplySharedGlass(mesh, cut);
        }

        internal static void ShowSharedGlass(WindowSash sash)
        {
            Mesh done = null;
            foreach (var pair in s_SharedGlassCuts)
            {
                if (!pair.Value.Hidden.Remove(sash)) continue;
                if (pair.Key != null) ApplySharedGlass(pair.Key, pair.Value);
                if (pair.Value.Hidden.Count == 0) done = pair.Key;
                break;
            }
            if (done != null) s_SharedGlassCuts.Remove(done);
        }

        private static void ApplySharedGlass(Mesh mesh, SharedGlassCut cut)
        {
            var kept = new List<int>(cut.Base.Length);
            for (int triangleStart = 0; triangleStart + 2 < cut.Base.Length; triangleStart += 3)
            {
                bool hidden = false;
                foreach (var set in cut.Hidden.Values) if (set.Contains(triangleStart)) { hidden = true; break; }
                if (!hidden) { kept.Add(cut.Base[triangleStart]); kept.Add(cut.Base[triangleStart + 1]); kept.Add(cut.Base[triangleStart + 2]); }
            }
            mesh.triangles = kept.ToArray();
        }

        // ─── THE FROST ───
        // The window's frost quad is cut round its moving panes; each sash carries its panes' part.

        // The window's first hinged sash cuts the frost for all of them (the narrow windows have no hopper).
        internal static bool IsFirstHingedSash(WindowSash sash)
        {
            foreach (var windowSash in WindowSashes.s_WindowSashes) if (windowSash.HingedPanes != null && windowSash.Opening == sash.Opening) return windowSash == sash;
            return false;
        }

        internal static void FollowHallFrost(WindowSash hopper)
        {
            GameObject frost = null;
            WindowCoverLayer layer = null;
            if (CoverLayers.WindowCoverLayers && hopper.Opening < CoverLayers.s_CoverLayers.Count) layer = CoverLayers.s_CoverLayers[hopper.Opening];
            if (layer != null) frost = layer.FrostGameObject;
            WindowSash casement = null;
            foreach (var windowSash in WindowSashes.s_WindowSashes) if (windowSash != hopper && windowSash.Opening == hopper.Opening && windowSash.HingedPanes != null) casement = windowSash;

            if (frost != hopper.TrackedFrost)
            {
                WindowSashes.DropSashFrost(hopper);
                if (casement != null) WindowSashes.DropSashFrost(casement);
                hopper.TrackedFrost = frost;
                if (frost != null) SplitHallFrost(hopper, casement, layer);
            }
            foreach (var windowSash in new[] { hopper, casement })
                if (windowSash != null && windowSash.LowFrost != null && frost != null && windowSash.LowFrost.activeSelf != frost.activeSelf) windowSash.LowFrost.SetActive(frost.activeSelf);
        }

        private static void SplitHallFrost(WindowSash hopper, WindowSash casement, WindowCoverLayer layer)
        {
            var meshFilter = layer.FrostGameObject.GetComponent<MeshFilter>();
            if (meshFilter == null || meshFilter.sharedMesh == null) return;
            var opening = WindowPortals.s_WindowPortalOpenings[hopper.Opening];
            Vector3 origin = opening.GlassCenter, upDirection = opening.Up, rightDirection = opening.Right, outwardDirection = opening.Outward;
            var vertices = WindowSashes.CopyVerts(meshFilter.sharedMesh);
            var baseTextureCoordinates = meshFilter.sharedMesh.uv;
            if (vertices.Length != 4 || baseTextureCoordinates.Length != 4) return;
            Transform transform = meshFilter.transform;
            var upCoordinates = new float[4];
            var rightCoordinates = new float[4];
            float depth = 0f;
            for (int index = 0; index < 4; index++) { Vector3 cornerOffset = transform.TransformPoint(vertices[index]) - origin; upCoordinates[index] = Vector3.Dot(cornerOffset, upDirection); rightCoordinates[index] = Vector3.Dot(cornerOffset, rightDirection); depth += Vector3.Dot(cornerOffset, outwardDirection) * 0.25f; }
            float firstMinimum = Mathf.Min(Mathf.Min(upCoordinates[0], upCoordinates[1]), Mathf.Min(upCoordinates[2], upCoordinates[3])), firstMaximum = Mathf.Max(Mathf.Max(upCoordinates[0], upCoordinates[1]), Mathf.Max(upCoordinates[2], upCoordinates[3]));
            float secondMinimum = Mathf.Min(Mathf.Min(rightCoordinates[0], rightCoordinates[1]), Mathf.Min(rightCoordinates[2], rightCoordinates[3])), secondMaximum = Mathf.Max(Mathf.Max(rightCoordinates[0], rightCoordinates[1]), Mathf.Max(rightCoordinates[2], rightCoordinates[3]));
            if (firstMaximum - firstMinimum < 0.05f || secondMaximum - secondMinimum < 0.05f) return;

            var moving = new List<KeyValuePair<WindowSash, Vector4>>();
            foreach (var windowSash in new[] { hopper, casement })
                if (windowSash != null && windowSash.HingedPanes != null) foreach (var pane in windowSash.HingedPanes) moving.Add(new KeyValuePair<WindowSash, Vector4>(windowSash, pane));
            // The cells between every pane edge; each is fixed or one sash's.
            var firstCuts = new List<float> { firstMinimum, firstMaximum };
            var secondCuts = new List<float> { secondMinimum, secondMaximum };
            foreach (var pair in moving)
            {
                firstCuts.Add(Mathf.Clamp(pair.Value.z, firstMinimum, firstMaximum)); firstCuts.Add(Mathf.Clamp(pair.Value.w, firstMinimum, firstMaximum));
                secondCuts.Add(Mathf.Clamp(pair.Value.x, secondMinimum, secondMaximum)); secondCuts.Add(Mathf.Clamp(pair.Value.y, secondMinimum, secondMaximum));
            }
            firstCuts.Sort(); secondCuts.Sort();
            var fixedPart = new FrostCells();
            var parts = new Dictionary<WindowSash, FrostCells>();
            var ownTris = meshFilter.sharedMesh.triangles;
            for (int index = 0; index + 1 < firstCuts.Count; index++)
                for (int innerIndex = 0; innerIndex + 1 < secondCuts.Count; innerIndex++)
                {
                    float upStart = firstCuts[index], upEnd = firstCuts[index + 1], rightStart = secondCuts[innerIndex], rightEnd = secondCuts[innerIndex + 1];
                    if (upEnd - upStart < 0.001f || rightEnd - rightStart < 0.001f) continue;
                    float upMiddle = (upStart + upEnd) * 0.5f, rightMiddle = (rightStart + rightEnd) * 0.5f;
                    WindowSash owner = null;
                    foreach (var pair in moving) if (rightMiddle > pair.Value.x && rightMiddle < pair.Value.y && upMiddle > pair.Value.z && upMiddle < pair.Value.w) { owner = pair.Key; break; }
                    FrostCells cells;
                    if (owner == null) cells = fixedPart;
                    else if (!parts.TryGetValue(owner, out cells)) { cells = new FrostCells(); parts[owner] = cells; }
                    int first = cells.Points.Count;
                    for (int deepIndex = 0; deepIndex < 4; deepIndex++)
                    {
                        float upSnapped = upCoordinates[deepIndex] - firstMinimum < firstMaximum - upCoordinates[deepIndex] ? upStart : upEnd, rightSnapped = rightCoordinates[deepIndex] - secondMinimum < secondMaximum - rightCoordinates[deepIndex] ? rightStart : rightEnd;
                        cells.Points.Add(new Vector3(upSnapped, rightSnapped, 0f));
                        cells.Uvs.Add(WindowSashes.QuadTextureCoordinate(upCoordinates, rightCoordinates, baseTextureCoordinates, firstMinimum, firstMaximum, secondMinimum, secondMaximum, upSnapped, rightSnapped));
                    }
                    foreach (int deepIndex in ownTris) cells.Tris.Add(first + deepIndex);
                }

            // The fixed part stays on the cover's own quad, in its plane.
            hopper.FrostOwn = meshFilter.sharedMesh;
            hopper.FrostUpper = fixedPart.ToMesh(point => transform.InverseTransformPoint(origin + upDirection * point.x + rightDirection * point.y + outwardDirection * depth));
            meshFilter.sharedMesh = hopper.FrostUpper;
            // Each sash's part on the sash, in its plane, in the window object's space as the sash is when shut.
            foreach (var pair in parts)
            {
                var windowSash = pair.Key;
                Transform paneRoot = windowSash.PaneRoot;
                windowSash.FrostLower = pair.Value.ToMesh(point => paneRoot.InverseTransformPoint(origin + upDirection * point.x + rightDirection * point.y + outwardDirection * windowSash.SashMid));
                windowSash.LowFrost = new GameObject("SI_SashFrost");
                windowSash.LowFrost.transform.SetParent(windowSash.GameObject.transform, false);
                windowSash.LowFrost.AddComponent<MeshFilter>().sharedMesh = windowSash.FrostLower;
                var renderer = windowSash.LowFrost.AddComponent<MeshRenderer>();
                renderer.sharedMaterial = layer.FrostMaterial;
                renderer.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
                renderer.receiveShadows = false;
            }
        }

        // Seen from outside: the borrowed room gets both the hopper and the casement turned as their states say, and the building's cover loses the cells of open panes.

        internal static bool KeepOutsideHallSashes(string instanceId, int roomWindow, InteriorWindowOpening opening, out bool waitingForBuildTurn)
        {
            waitingForBuildTurn = false;
            OutsideSash kept = null;
            foreach (var held in WindowSashes.s_OutsideSashes)
                if (held.InstanceId == instanceId && held.RoomWindow == roomWindow) { kept = held; break; }
            if (kept == null)
            {
                kept = new OutsideSash { InstanceId = instanceId, RoomWindow = roomWindow, RetryAt = WindowSashes.FirstOutsideSashAttemptTime(opening, roomWindow) };
                WindowSashes.s_OutsideSashes.Add(kept);
            }
            kept.Wanted = true;
            if (kept.Sash == null && Time.realtimeSinceStartup >= kept.RetryAt)
            {
                if (!WindowSashes.TryTakeOutsideSashBuildTurn()) { waitingForBuildTurn = true; return false; }
                string failureReason;
                var builtSashes = BuildHallSashes(opening, roomWindow, out failureReason);
                if (builtSashes != null && builtSashes.Count > 0)
                {
                    kept.Sash = builtSashes[0];
                    kept.Extra = builtSashes;
                    WindowSashes.ForgetOutsideSashFailures(opening, roomWindow);
                }
                else kept.RetryAt = WindowSashes.NextOutsideSashAttemptTime(instanceId, opening, roomWindow, failureReason);
            }
            if (kept.Extra == null) return false;
            foreach (var windowSash in kept.Extra)
            {
                if (windowSash.GameObject == null) continue;
                float target = WindowSashes.IsRoomWindowOpen(instanceId, WindowSashes.StateOf(windowSash)) ? 1f : 0f;
                if (windowSash.Shown != target) { windowSash.Shown = target; WindowSashes.PlaceSash(windowSash); }
            }
            return true;
        }

        internal static void TeardownOutsideSash(OutsideSash held)
        {
            if (held.Extra != null) foreach (var windowSash in held.Extra) WindowSashes.TeardownSash(windowSash);
            else if (held.Sash != null) WindowSashes.TeardownSash(held.Sash);
            held.Extra = null;
            held.Sash = null;
        }

        // An open sash carries its panes' part of the cover cut from the building, so it reads as glass from outside
        //.
        internal static void KeepHallSashCovers(string instanceId, int roomWindow, WindowCoverLayer layer, InteriorWindowOpening opening)
        {
            OutsideSash kept = null;
            foreach (var held in WindowSashes.s_OutsideSashes)
                if (held.InstanceId == instanceId && held.RoomWindow == roomWindow) { kept = held; break; }
            if (kept == null || kept.Extra == null) return;
            OutsideOpenCut cut;
            int mask = WindowSashes.s_OutsideOpenCuts.TryGetValue(layer, out cut) ? cut.Mask : 0;
            if (kept.CoverFor != layer.FrostGameObject || kept.CoverMask != mask)
            {
                DropHallSashCovers(kept);
                if (mask != 0) MakeHallSashCovers(kept, layer, cut, opening);
                kept.CoverFor = layer.FrostGameObject;
                kept.CoverMask = mask;
            }
            if (kept.HallCovers != null)
                foreach (var gameObject in kept.HallCovers)
                    if (gameObject != null && gameObject.activeSelf != layer.FrostGameObject.activeSelf) gameObject.SetActive(layer.FrostGameObject.activeSelf);
        }

        private static void MakeHallSashCovers(OutsideSash held, WindowCoverLayer layer, OutsideOpenCut cut, InteriorWindowOpening opening)
        {
            if (cut.Own == null || layer.Panes == null) return;
            Vector3[] vertices = WindowSashes.CopyVerts(cut.Own);
            Vector2[] baseTextureCoordinates = cut.Own.uv;
            if (vertices.Length != 4 || baseTextureCoordinates.Length != 4) return;
            int[] quadTris = cut.Own.triangles;
            Transform transform = layer.FrostGameObject.transform;
            var upCoordinates = new float[4];
            var rightCoordinates = new float[4];
            for (int index = 0; index < 4; index++) { Vector3 cornerOffset = transform.TransformPoint(vertices[index]) - layer.Center; upCoordinates[index] = Vector3.Dot(cornerOffset, layer.Up); rightCoordinates[index] = Vector3.Dot(cornerOffset, layer.Right); }
            float firstMinimum = Mathf.Min(Mathf.Min(upCoordinates[0], upCoordinates[1]), Mathf.Min(upCoordinates[2], upCoordinates[3])), firstMaximum = Mathf.Max(Mathf.Max(upCoordinates[0], upCoordinates[1]), Mathf.Max(upCoordinates[2], upCoordinates[3]));
            float secondMinimum = Mathf.Min(Mathf.Min(rightCoordinates[0], rightCoordinates[1]), Mathf.Min(rightCoordinates[2], rightCoordinates[3])), secondMaximum = Mathf.Max(Mathf.Max(rightCoordinates[0], rightCoordinates[1]), Mathf.Max(rightCoordinates[2], rightCoordinates[3]));
            if (firstMaximum - firstMinimum < 0.05f || secondMaximum - secondMinimum < 0.05f) return;

            held.HallCovers = new List<GameObject>();
            held.HallCoverMeshes = new List<Mesh>();
            Vector3 origin = opening.GlassCenter, rightDirection = opening.Right, upDirection = opening.Up, outwardDirection = opening.Outward;
            foreach (var windowSash in held.Extra)
            {
                if (windowSash.GameObject == null || windowSash.HingedPanes == null) continue;
                bool casement = WindowSashes.StateOf(windowSash) >= CASEMENT_STATE;
                if ((cut.Mask & (casement ? 2 : 1)) == 0) continue;
                var cells = new FrostCells();
                Transform paneRoot = windowSash.PaneRoot;
                foreach (var pane in windowSash.HingedPanes)
                {
                    // The same place on the building's cover: the hall's room and building windows measure alike, and
                    // the narrow ones' upper glass outside is one sheet now.
                    var match = new[] { pane.x, pane.y, pane.z, pane.w };
                    int first = cells.Points.Count;
                    for (int deepIndex = 0; deepIndex < 4; deepIndex++)
                    {
                        bool low = upCoordinates[deepIndex] - firstMinimum < firstMaximum - upCoordinates[deepIndex], left = rightCoordinates[deepIndex] - secondMinimum < secondMaximum - rightCoordinates[deepIndex];
                        cells.Points.Add(new Vector3(low ? pane.z : pane.w, left ? pane.x : pane.y, 0f));
                        cells.Uvs.Add(WindowSashes.QuadTextureCoordinate(upCoordinates, rightCoordinates, baseTextureCoordinates, firstMinimum, firstMaximum, secondMinimum, secondMaximum, low ? match[2] : match[3], left ? match[0] : match[1]));
                    }
                    foreach (int deepIndex in quadTris) cells.Tris.Add(first + deepIndex);
                }
                if (cells.Points.Count == 0) continue;
                float depth = windowSash.SashMid + WindowSashes.SASH_COVER_PROUD;
                var mesh = cells.ToMesh(point => paneRoot.InverseTransformPoint(origin + upDirection * point.x + rightDirection * point.y + outwardDirection * depth));
                var gameObject = new GameObject("SI_SashCover");
                gameObject.layer = windowSash.GameObject.layer;
                gameObject.transform.SetParent(windowSash.GameObject.transform, false);
                gameObject.AddComponent<MeshFilter>().sharedMesh = mesh;
                var renderer = gameObject.AddComponent<MeshRenderer>();
                renderer.sharedMaterial = layer.FrostMaterial;
                renderer.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
                renderer.receiveShadows = false;
                held.HallCovers.Add(gameObject);
                held.HallCoverMeshes.Add(mesh);
            }
        }

        internal static void DropHallSashCovers(OutsideSash held)
        {
            if (held.HallCovers != null) foreach (var gameObject in held.HallCovers) if (gameObject != null) Object.Destroy(gameObject);
            if (held.HallCoverMeshes != null) foreach (var mesh in held.HallCoverMeshes) if (mesh != null) Object.Destroy(mesh);
            held.HallCovers = null; held.HallCoverMeshes = null; held.CoverMask = 0;
        }

        // The cover quad without the cells of its lower row (mask 1, the hoppers) and its upper middle pane (mask 2;
        // on a narrow window the whole upper row, the strip between its panes with it).
        internal static void CutHallOutsideFrost(WindowCoverLayer layer, int mask, bool whole = false, bool upper = false)
        {
            if (layer.Panes == null || (layer.Panes.Count < 2 && !whole && !upper)) return;
            var meshFilter = layer.FrostGameObject.GetComponent<MeshFilter>();
            if (meshFilter == null || meshFilter.sharedMesh == null) return;
            var vertices = WindowSashes.CopyVerts(meshFilter.sharedMesh);
            var baseTextureCoordinates = meshFilter.sharedMesh.uv;
            if (vertices.Length != 4 || baseTextureCoordinates.Length != 4) return;
            // Panes: (left, right, bottom, top, lower row 1/0) about the layer's centre.
            var open = new List<Vector4>();
            float[] upperMiddle = null;
            foreach (var pane in layer.Panes)
            {
                if (pane.Length < 4) return;
                bool lowerRow = pane.Length > 4 ? pane[4] > 0.5f : pane[3] < 0f;
                if (lowerRow && (mask & 1) != 0) open.Add(new Vector4(pane[0], pane[1], pane[2], pane[3]));
                if (!lowerRow && (upperMiddle == null || Mathf.Abs(pane[0] + pane[1]) < Mathf.Abs(upperMiddle[0] + upperMiddle[1]))) upperMiddle = pane;
            }
            // The narrow windows: two upper panes, or one where the building's glass now meets on the middle.
            int upperCount = 0;
            foreach (var pane in layer.Panes) if (!(pane.Length > 4 ? pane[4] > 0.5f : pane[3] < 0f)) upperCount++;
            if ((mask & 2) != 0 && upperCount < 3)
            {
                var row = new Vector4(float.MaxValue, float.MinValue, float.MaxValue, float.MinValue);
                foreach (var pane in layer.Panes)
                    if (!(pane.Length > 4 ? pane[4] > 0.5f : pane[3] < 0f)) row = new Vector4(Mathf.Min(row.x, pane[0]), Mathf.Max(row.y, pane[1]), Mathf.Min(row.z, pane[2]), Mathf.Max(row.w, pane[3]));
                // Out to the cover's sides and top: the panes stop short of them and left a frosted rim.
                if (row.x < row.y) open.Add(new Vector4(float.MinValue, float.MaxValue, row.z, float.MaxValue));
            }
            else if ((mask & 2) != 0 && upperMiddle != null) open.Add(new Vector4(upperMiddle[0], upperMiddle[1], upperMiddle[2], upperMiddle[3]));
            // The garage's pair opens the whole window.
            if (whole) { open.Clear(); open.Add(new Vector4(float.MinValue, float.MaxValue, float.MinValue, float.MaxValue)); }
            // The radar station's upper casement: everything above its lower pane.
            if (upper)
            {
                float above = float.MinValue;
                foreach (var pane in layer.Panes) if (pane.Length > 4 ? pane[4] > 0.5f : pane[3] < 0f) above = Mathf.Max(above, pane[3]);
                open.Clear();
                open.Add(new Vector4(float.MinValue, float.MaxValue, above, float.MaxValue));
            }
            if (open.Count == 0) return;

            Transform transform = meshFilter.transform;
            Vector3 origin = layer.Center, upDirection = layer.Up, rightDirection = layer.Right;
            var upCoordinates = new float[4];
            var rightCoordinates = new float[4];
            var depth = new float[4];
            Vector3 outwardDirection = Vector3.Cross(rightDirection, upDirection).normalized;
            for (int index = 0; index < 4; index++) { Vector3 cornerOffset = transform.TransformPoint(vertices[index]) - origin; upCoordinates[index] = Vector3.Dot(cornerOffset, upDirection); rightCoordinates[index] = Vector3.Dot(cornerOffset, rightDirection); depth[index] = Vector3.Dot(cornerOffset, outwardDirection); }
            float firstMinimum = Mathf.Min(Mathf.Min(upCoordinates[0], upCoordinates[1]), Mathf.Min(upCoordinates[2], upCoordinates[3])), firstMaximum = Mathf.Max(Mathf.Max(upCoordinates[0], upCoordinates[1]), Mathf.Max(upCoordinates[2], upCoordinates[3]));
            float secondMinimum = Mathf.Min(Mathf.Min(rightCoordinates[0], rightCoordinates[1]), Mathf.Min(rightCoordinates[2], rightCoordinates[3])), secondMaximum = Mathf.Max(Mathf.Max(rightCoordinates[0], rightCoordinates[1]), Mathf.Max(rightCoordinates[2], rightCoordinates[3]));
            float plane = (depth[0] + depth[1] + depth[2] + depth[3]) * 0.25f;
            var firstCuts = new List<float> { firstMinimum, firstMaximum };
            var secondCuts = new List<float> { secondMinimum, secondMaximum };
            foreach (var openArea in open)
            {
                firstCuts.Add(Mathf.Clamp(openArea.z, firstMinimum, firstMaximum)); firstCuts.Add(Mathf.Clamp(openArea.w, firstMinimum, firstMaximum));
                secondCuts.Add(Mathf.Clamp(openArea.x, secondMinimum, secondMaximum)); secondCuts.Add(Mathf.Clamp(openArea.y, secondMinimum, secondMaximum));
            }
            firstCuts.Sort(); secondCuts.Sort();
            var kept = new FrostCells();
            var ownTris = meshFilter.sharedMesh.triangles;
            for (int index = 0; index + 1 < firstCuts.Count; index++)
                for (int innerIndex = 0; innerIndex + 1 < secondCuts.Count; innerIndex++)
                {
                    float upStart = firstCuts[index], upEnd = firstCuts[index + 1], rightStart = secondCuts[innerIndex], rightEnd = secondCuts[innerIndex + 1];
                    if (upEnd - upStart < 0.001f || rightEnd - rightStart < 0.001f) continue;
                    float upMiddle = (upStart + upEnd) * 0.5f, rightMiddle = (rightStart + rightEnd) * 0.5f;
                    bool gone = false;
                    foreach (var openArea in open) if (rightMiddle > openArea.x && rightMiddle < openArea.y && upMiddle > openArea.z && upMiddle < openArea.w) { gone = true; break; }
                    if (gone) continue;
                    int first = kept.Points.Count;
                    for (int deepIndex = 0; deepIndex < 4; deepIndex++)
                    {
                        float upSnapped = upCoordinates[deepIndex] - firstMinimum < firstMaximum - upCoordinates[deepIndex] ? upStart : upEnd, rightSnapped = rightCoordinates[deepIndex] - secondMinimum < secondMaximum - rightCoordinates[deepIndex] ? rightStart : rightEnd;
                        kept.Points.Add(new Vector3(upSnapped, rightSnapped, 0f));
                        kept.Uvs.Add(WindowSashes.QuadTextureCoordinate(upCoordinates, rightCoordinates, baseTextureCoordinates, firstMinimum, firstMaximum, secondMinimum, secondMaximum, upSnapped, rightSnapped));
                    }
                    foreach (int deepIndex in ownTris) kept.Tris.Add(first + deepIndex);
                }
            var cut = new OutsideOpenCut { Frost = layer.FrostGameObject, Own = meshFilter.sharedMesh, Mask = mask };
            cut.Cut = kept.ToMesh(point => transform.InverseTransformPoint(origin + upDirection * point.x + rightDirection * point.y + outwardDirection * plane));
            meshFilter.sharedMesh = cut.Cut;
            WindowSashes.s_OutsideOpenCuts[layer] = cut;
        }

        // A sash's own target stands this far in front of the window's, so the crosshair finds it first.
        private const float HALL_SASH_TARGET_GAP = 0.01f;

        // The low row's hold target over its panes, in front of the window's own; on the narrow window it only cleans.
        internal static void AddHallLowRowTarget(int index)
        {
            var opening = WindowPortals.s_WindowPortalOpenings[index];
            MeshFilter glassMeshFilter;
            List<Vector4> lower, upper;
            if (!HallPanes(opening, out glassMeshFilter, out lower, out upper) || lower.Count == 0) return;
            float left = float.MaxValue, right = float.MinValue, bottom = float.MaxValue, top = float.MinValue;
            foreach (var pane in lower)
            {
                left = Mathf.Min(left, pane.x); right = Mathf.Max(right, pane.y);
                bottom = Mathf.Min(bottom, pane.z); top = Mathf.Max(top, pane.w);
            }
            Vector3 centre = opening.GlassCenter + opening.Right * ((left + right) * 0.5f) + opening.Up * ((bottom + top) * 0.5f)
                           - opening.Outward * (WindowClearing.CLEAN_TARGET_PROUD + WindowClearing.CLEAN_TARGET_DEPTH + HALL_SASH_TARGET_GAP);
            WindowClearing.AddCleanTarget(true, index, centre, opening.Outward, opening.Up, right - left, top - bottom);
        }

        // The casement's hold target, in front of the window's own over its pane.
        internal static void AddHallCasementTarget(int index)
        {
            var opening = WindowPortals.s_WindowPortalOpenings[index];
            MeshFilter glassMeshFilter;
            List<Vector4> lower, upper;
            if (!HallPanes(opening, out glassMeshFilter, out lower, out upper)) return;
            // The narrow window's pair is held as one, over both its upper panes.
            var pane = upper.Count == 2 ? new Vector4(upper[0].x, upper[1].y, Mathf.Min(upper[0].z, upper[1].z), Mathf.Max(upper[0].w, upper[1].w)) : upper[1];
            Vector3 centre = opening.GlassCenter + opening.Right * ((pane.x + pane.y) * 0.5f) + opening.Up * ((pane.z + pane.w) * 0.5f)
                           - opening.Outward * (WindowClearing.CLEAN_TARGET_PROUD + WindowClearing.CLEAN_TARGET_DEPTH + HALL_SASH_TARGET_GAP);
            var target = WindowClearing.AddCleanTarget(true, index, centre, opening.Outward, opening.Up, pane.y - pane.x, pane.w - pane.z);
            if (target != null) target.StateId = index + CASEMENT_STATE;
        }
    }
}
