using MelonLoader;
using System.Collections.Generic;
using UnityEngine;

namespace SeamlessInteriors
{
    internal static class HallWindows
    {
        // Community Hall windows: the lower three panes tilt in as hoppers and the upper middle one swings in as a casement, after the frame is squared.

        internal const string HALL_FRAMES = "STR_CommunityHallA_Interior_WinDoors_Prefab";
        internal static readonly string[] HALL_GLASS_MODELS = { "STR_CommunityHallA_GlassWin" };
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
        internal const float HALL_MULLION_NEAR = 0.19f, HALL_MULLION_FAR = 0.42f;
        internal const float HALL_TRANSOM_LOW = -0.37f, HALL_TRANSOM_HIGH = -0.17f;

        internal static bool IsHallWindow(InteriorWindowOpening opening) { return WindowSashes.IsWindowModel(opening, HALL_GLASS_MODELS); }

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
            if (!HallWindowSquaring.HallPanes(opening, out glassMeshFilter, out lower, out upper)) { why = "its panes could not be read"; return null; }
            var frameMeshFilter = HallWindowSquaring.FindHallFrames(opening.PaneRoot);
            if (frameMeshFilter == null || frameMeshFilter.sharedMesh == null || !frameMeshFilter.sharedMesh.isReadable) { why = "no readable frame"; return null; }
            // The left mullion stands between the lower row's first and second panes; the bars take their texture from
            // its face low down, where the atlas is the frame's wood (it holds glass and other parts beside it).
            float mullionLeft = lower[0].y, mullionRight = lower[1].x, mullionBottom = lower[0].z;
            var sashes = new List<WindowSash>();
            if (lower.Count == 2)
            {
                // The narrow window's upper pair, meeting on the middle where the mullion stood; one hold opens both.
                var left = new Vector4(upper[0].x, HallWindowSquaring.NARROW_MEETING_REACH, upper[0].z, upper[0].w);
                var right = new Vector4(-HallWindowSquaring.NARROW_MEETING_REACH, upper[1].y, upper[1].z, upper[1].w);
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
            LayBarFacesOnFrame(sash.SashMesh, paneRoot, frameMeshFilter, new SashAxes { Origin = origin, First = rightDirection, Second = upDirection, Outward = outwardDirection }, mullionLeft + 0.02f, mullionBottom + 0.06f, bar != WindowSashes.SASH_BAR ? barSpan : 0f);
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
                LayBarFacesOnFrame(stripMesh, paneRoot, frameMeshFilter, new SashAxes { Origin = origin, First = rightDirection, Second = upDirection, Outward = outwardDirection }, mullionLeft + 0.02f, mullionBottom + 0.06f, bar != WindowSashes.SASH_BAR ? barSpan : 0f);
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
            var own = HallWindowSquaring.GlassTrianglesIn(glassMeshFilter, opening, panes);
            var baseMesh = SlideUpSashes.OriginalGlassMesh(glassMeshFilter.sharedMesh);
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
        private static void LayBarFacesOnFrame(Mesh sashMesh, Transform paneRoot, MeshFilter frameMeshFilter, SashAxes axes, float firstAxisStart, float secondAxisStart, float span = 0f)
        {
            var frame = new FrameFaces(frameMeshFilter, axes.Origin, axes.First, axes.Second, axes.Outward);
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
            for (int index = 0; index < local.Length; index++) world[index] = paneRoot.TransformPoint(local[index]) - axes.Origin;
            var textureCoordinates = new Vector2[local.Length];
            // Continuous: each piece starts where the one before it ended, wrapped within the mullion's clear lower part, and
            // whole: a wrap inside a piece stretched it.
            float lowestFirst = float.MaxValue, lowestSecond = float.MaxValue;
            for (int index = 0; index < world.Length; index++) { lowestFirst = Mathf.Min(lowestFirst, Vector3.Dot(world[index], axes.First)); lowestSecond = Mathf.Min(lowestSecond, Vector3.Dot(world[index], axes.Second)); }
            // 24 points a box, 4 a face; a box runs along whichever of A and B it is longer in.
            for (int bar = 0; bar * 24 < local.Length; bar++)
            {
                float firstGroupMinimum = float.MaxValue, firstGroupMaximum = float.MinValue, secondGroupMinimum = float.MaxValue, secondGroupMaximum = float.MinValue;
                for (int innerIndex = bar * 24; innerIndex < bar * 24 + 24; innerIndex++)
                {
                    float firstAxisValue = Vector3.Dot(world[innerIndex], axes.First), secondAxisValue = Vector3.Dot(world[innerIndex], axes.Second);
                    firstGroupMinimum = Mathf.Min(firstGroupMinimum, firstAxisValue); firstGroupMaximum = Mathf.Max(firstGroupMaximum, firstAxisValue); secondGroupMinimum = Mathf.Min(secondGroupMinimum, secondAxisValue); secondGroupMaximum = Mathf.Max(secondGroupMaximum, secondAxisValue);
                }
                bool alongA = firstGroupMaximum - firstGroupMinimum > secondGroupMaximum - secondGroupMinimum;
                Vector3 along = alongA ? axes.First : axes.Second, cross = alongA ? axes.Second : axes.First;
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
                        depthMinimum = Mathf.Min(depthMinimum, Vector3.Dot(world[faceStart + cornerIndex], axes.Outward));
                    }
                    bool alongVaries = firstMaximum - firstMinimum > 0.001f, crossVaries = thirdMaximum - thirdMinimum > 0.001f;
                    for (int cornerIndex = 0; cornerIndex < 4; cornerIndex++)
                    {
                        Vector3 corner = world[faceStart + cornerIndex];
                        float alongDistance, crossDistance;
                        if (alongVaries) { alongDistance = Vector3.Dot(corner, along) - lowerBound; crossDistance = crossVaries ? Vector3.Dot(corner, cross) - thirdMinimum : Vector3.Dot(corner, axes.Outward) - depthMinimum; }
                        else { alongDistance = Vector3.Dot(corner, cross) - thirdMinimum; crossDistance = Vector3.Dot(corner, axes.Outward) - depthMinimum; }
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
            foreach (var held in OutsideSashes.s_OutsideSashes)
                if (held.InstanceId == instanceId && held.RoomWindow == roomWindow) { kept = held; break; }
            if (kept == null)
            {
                kept = new OutsideSash { InstanceId = instanceId, RoomWindow = roomWindow, RetryAt = OutsideSashes.FirstOutsideSashAttemptTime(opening, roomWindow) };
                OutsideSashes.s_OutsideSashes.Add(kept);
            }
            kept.Wanted = true;
            if (kept.Sash == null && Time.realtimeSinceStartup >= kept.RetryAt)
            {
                if (!OutsideSashes.TryTakeOutsideSashBuildTurn()) { waitingForBuildTurn = true; return false; }
                string failureReason;
                var builtSashes = BuildHallSashes(opening, roomWindow, out failureReason);
                if (builtSashes != null && builtSashes.Count > 0)
                {
                    kept.Sash = builtSashes[0];
                    kept.Extra = builtSashes;
                    OutsideSashes.ForgetOutsideSashFailures(opening, roomWindow);
                }
                else kept.RetryAt = OutsideSashes.NextOutsideSashAttemptTime(instanceId, opening, roomWindow, failureReason);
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
            foreach (var held in OutsideSashes.s_OutsideSashes)
                if (held.InstanceId == instanceId && held.RoomWindow == roomWindow) { kept = held; break; }
            if (kept == null || kept.Extra == null) return;
            OutsideOpenCut cut;
            int mask = OutsideSashes.s_OutsideOpenCuts.TryGetValue(layer, out cut) ? cut.Mask : 0;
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
            OutsideSashes.s_OutsideOpenCuts[layer] = cut;
        }

        // A sash's own target stands this far in front of the window's, so the crosshair finds it first.
        private const float HALL_SASH_TARGET_GAP = 0.01f;

        // The low row's hold target over its panes, in front of the window's own; on the narrow window it only cleans.
        internal static void AddHallLowRowTarget(int index)
        {
            var opening = WindowPortals.s_WindowPortalOpenings[index];
            MeshFilter glassMeshFilter;
            List<Vector4> lower, upper;
            if (!HallWindowSquaring.HallPanes(opening, out glassMeshFilter, out lower, out upper) || lower.Count == 0) return;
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
            if (!HallWindowSquaring.HallPanes(opening, out glassMeshFilter, out lower, out upper)) return;
            // The narrow window's pair is held as one, over both its upper panes.
            var pane = upper.Count == 2 ? new Vector4(upper[0].x, upper[1].y, Mathf.Min(upper[0].z, upper[1].z), Mathf.Max(upper[0].w, upper[1].w)) : upper[1];
            Vector3 centre = opening.GlassCenter + opening.Right * ((pane.x + pane.y) * 0.5f) + opening.Up * ((pane.z + pane.w) * 0.5f)
                           - opening.Outward * (WindowClearing.CLEAN_TARGET_PROUD + WindowClearing.CLEAN_TARGET_DEPTH + HALL_SASH_TARGET_GAP);
            var target = WindowClearing.AddCleanTarget(true, index, centre, opening.Outward, opening.Up, pane.y - pane.x, pane.w - pane.z);
            if (target != null) target.StateId = index + CASEMENT_STATE;
        }
    }
}
