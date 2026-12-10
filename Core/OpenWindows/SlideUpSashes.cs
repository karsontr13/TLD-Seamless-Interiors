using Il2Cpp;
using MelonLoader;
using System.Collections.Generic;
using UnityEngine;

namespace SeamlessInteriors
{
    // Builds the moving part of a window that slides up.
    internal static class SlideUpSashes
    {
        // cutFrame: the frame's rail gives up its room half so the sash can pass it. Off for the view from
        // outside, which resizes that frame itself; the raised sash's bottom rail then sits inside the rail.
        internal static WindowSash BuildSlideUpSash(InteriorWindowOpening opening, int index, bool cutFrame, out string why)
        {
            why = null;
            Transform paneRoot = opening.PaneRoot;
            if (paneRoot == null) { why = "no window object"; return null; }

            Vector3 origin = opening.GlassCenter, rightDirection = opening.Right, upDirection = opening.Up, outwardDirection = opening.Outward;
            if (!FindSlideUpGlass(opening, out MeshFilter glassMeshFilter, out MeshRenderer glassRenderer, out MeshFilter upperGlassMeshFilter, out float paneGapLow, out float paneGapHigh, out why)) return null;
            // A bay window may share one glass mesh and one frame mesh; each window takes its own part.
            var glassSource = OriginalGlassMesh(glassMeshFilter.sharedMesh);
            // Shared glass leaves the window's plane; reach is only set when the glass has a width.
            float reach = opening.GlassWidth > 0.05f ? opening.GlassWidth * 0.5f + 0.1f : float.MaxValue;
            bool sharedGlass = false;
            foreach (var vertex in glassSource.vertices)
                if (System.Math.Abs(NoGarbageMath.Dot(NoGarbageMath.Sub(glassMeshFilter.transform.TransformPoint(vertex), origin), outwardDirection)) > 0.03f) { sharedGlass = true; break; }
            if (sharedGlass && reach == float.MaxValue) { why = "glass shared with other windows, and no width to part it"; return null; }
            string sashName = sharedGlass ? "SI_Sash_" + index : "SI_Sash";
            if (paneRoot.Find(sashName) != null) { why = "already has one"; return null; }
            var frameMeshFilter = WindowSashes.FindSashFrame(opening);
            bool frameBeside = false;
            if (frameMeshFilter == null) { frameMeshFilter = FindFrameBeside(opening, reach); frameBeside = frameMeshFilter != null; }
            if (frameMeshFilter == null) { why = "no frame mesh"; return null; }

            // The meeting rail: the glass is two panes, and the seam is the height between them.
            var glassVerts = OwnGlassVerts(glassSource, glassMeshFilter.transform, origin, rightDirection, outwardDirection, sharedGlass ? reach : float.MaxValue);
            if (glassVerts.Length < 4) { why = "no glass of its own"; return null; }
            float seam = FindPaneSeam(opening, glassVerts, glassMeshFilter, upperGlassMeshFilter, out float lowest, out float highest);
            if (float.IsNaN(seam)) { why = "the glass is one pane"; return null; }

            var world = WindowSashes.WorldVerts(frameMeshFilter);
            // The opening inside the frame, from its room face, leaving out the rail round the seam.
            MeasureFrameOpening(opening, world, frameBeside, seam, out bool[] near, out float roomFace, out float left, out float right, out float bottom);
            float[] bays = FitSidesToGlass(opening, glassMeshFilter, glassVerts, sharedGlass, reach, lowest, ref left, ref right, ref bottom);
            if (left == float.MinValue || right == float.MaxValue || bottom == float.MinValue || right - left < 0.2f || seam - bottom < 0.2f)
            { why = "the frame's opening could not be read"; return null; }

            // The frame's own meeting rail says where the seam is, more reliably than the glass does.
            ReadMeetingRail(opening, world, near, bays, left, right, seam, out float railLow, out float railHigh);
            // Two panes of their own: the rail is the gap between them.
            if (upperGlassMeshFilter != null) { railLow = paneGapLow; railHigh = paneGapHigh; }
            float sashTop = seam + WindowSashes.SASH_RAIL_OVER_SEAM;
            if (railLow < railHigh) { seam = (railLow + railHigh) * 0.5f; sashTop = railHigh; }
            // A bay's sides are where its rail meets the jamb or post, so the sash does not stand in them.
            if (bays != null)
            {
                NarrowBaysToRail(opening, world, near, bays, seam);
                left = bays[0]; right = bays[bays.Length - 1];
            }
            if (roomFace > -2f * WindowSashes.SASH_DEPTH_GAP - 0.02f) { why = "no room for a sash between the frame's face and the glass"; return null; }

            var sash = new WindowSash { Opening = index, PaneRoot = paneRoot, Up = upDirection, Right = rightDirection, Outward = outwardDirection, Seam = seam };
            float backOffset = roomFace + WindowSashes.SASH_DEPTH_GAP, frontOffset = -WindowSashes.SASH_DEPTH_GAP;
            // A double window's frame has no faces behind its rail, so its sashes stand in front of the rail between the jambs; so does a sash whose frame is beside the glass.
            if (bays != null || frameBeside)
            {
                float railFace = FindRailFace(opening, world, near, bays, left, right, seam);
                // On a flat frame face the sash stands proud of it.
                frontOffset = railFace - WindowSashes.SASH_DEPTH_GAP;
                backOffset = frontOffset - 0.024f;
                cutFrame = false;
            }
            sash.SashMid = (backOffset + frontOffset) * 0.5f;
            sash.Slide = (seam - bottom) * WindowSashes.SASH_SLIDE_SHARE;
            // The sash goes up until the glass's bottom edge is behind the rail.
            if (railLow < railHigh) sash.Slide = System.Math.Min(System.Math.Max(sash.Slide, railLow + WindowSashes.SASH_GLASS_INTO_RAIL - lowest), seam - bottom + 0.03f);
            // A shorter upper pane must not let the sash run past the head.
            sash.Slide = System.Math.Min(sash.Slide, highest - WindowSashes.SASH_GLASS_INTO_RAIL - sashTop);

            // The frame's rail keeps its outer half, so the sash passes it on the room side.
            if (cutFrame)
            {
                CutFrameRail(opening, sash, frameMeshFilter, world, near, bays, left, right, seam);
            }

            sash.GameObject = new GameObject(sashName);
            sash.GameObject.layer = frameMeshFilter.gameObject.layer;
            sash.GameObject.transform.SetParent(paneRoot, false);
            sash.RailTop = sashTop;
            sash.EdgeLeft = left + WindowSashes.SASH_INSET; sash.EdgeRight = right - WindowSashes.SASH_INSET; sash.EdgeBottom = bottom + WindowSashes.SASH_INSET;
            if (bays != null)
            {
                sash.Bays = new float[bays.Length];
                for (int bayIndex = 0; bayIndex < bays.Length; bayIndex += 2) { sash.Bays[bayIndex] = bays[bayIndex] + WindowSashes.SASH_INSET; sash.Bays[bayIndex + 1] = bays[bayIndex + 1] - WindowSashes.SASH_INSET; }
            }
            AddSashBars(opening, sash, frameMeshFilter, frameBeside, left, right, seam, sashTop, railLow, railHigh, backOffset, frontOffset);

            // The glass: its upper pane stays, its lower pane rides on the sash.
            HangLowerPaneOnSash(opening, sash, glassMeshFilter, glassRenderer, glassSource, sharedGlass, reach, seam);

            return sash;
        }

        // Picks the glass a sash is cut from; with two stacked panes, the lower one and the gap between them.
        private static bool FindSlideUpGlass(InteriorWindowOpening opening, out MeshFilter glassMeshFilter, out MeshRenderer glassRenderer, out MeshFilter upperGlassMeshFilter, out float paneGapLow, out float paneGapHigh, out string why)
        {
            why = null;
            Vector3 origin = opening.GlassCenter, upDirection = opening.Up;
            glassRenderer = null;
            glassMeshFilter = null;
            upperGlassMeshFilter = null;
            paneGapLow = 0f;
            paneGapHigh = 0f;
            if (opening.Glass != null)
                foreach (var renderer in opening.Glass)
                {
                    var meshFilter = renderer != null ? renderer.GetComponent<MeshFilter>() : null;
                    if (meshFilter != null && meshFilter.sharedMesh != null && meshFilter.sharedMesh.isReadable) { glassRenderer = renderer as MeshRenderer; glassMeshFilter = meshFilter; break; }
                }
            if (glassMeshFilter == null || glassRenderer == null) { why = "no readable glass"; return false; }

            // Two panes as separate glass objects, one over the other: the lower one rides on the sash.
            if (opening.Glass != null && opening.Glass.Count >= 2)
            {
                MeshFilter low = null, high = null;
                float lowTop = float.MaxValue, highBottom = float.MinValue;
                foreach (var renderer in opening.Glass)
                {
                    var meshFilter = renderer != null ? renderer.GetComponent<MeshFilter>() : null;
                    if (meshFilter == null || meshFilter.sharedMesh == null || !meshFilter.sharedMesh.isReadable) continue;
                    float lowerBound = float.MaxValue, upperBound = float.MinValue;
                    foreach (var vertex in meshFilter.sharedMesh.vertices) { float upCoordinate = NoGarbageMath.Dot(NoGarbageMath.Sub(meshFilter.transform.TransformPoint(vertex), origin), upDirection); lowerBound = System.Math.Min(lowerBound, upCoordinate); upperBound = System.Math.Max(upperBound, upCoordinate); }
                    if (upperBound < 0.02f && (low == null || upperBound < lowTop)) { low = meshFilter; lowTop = upperBound; }
                    else if (lowerBound > -0.02f && (high == null || lowerBound > highBottom)) { high = meshFilter; highBottom = lowerBound; }
                }
                if (low != null && high != null)
                {
                    glassMeshFilter = low; glassRenderer = low.GetComponent<MeshRenderer>(); upperGlassMeshFilter = high;
                    paneGapLow = lowTop; paneGapHigh = highBottom;
                    if (glassRenderer == null) { why = "no readable glass"; return false; }
                }
            }
            return true;
        }

        // The height where the two panes meet, nearest the middle, and the glass's lowest and highest points; NaN with one pane.
        private static float FindPaneSeam(InteriorWindowOpening opening, Vector3[] glassVerts, MeshFilter glassMeshFilter, MeshFilter upperGlassMeshFilter, out float lowest, out float highest)
        {
            Vector3 origin = opening.GlassCenter, upDirection = opening.Up;
            var heights = new List<float>();
            foreach (var vertex in glassVerts) heights.Add(NoGarbageMath.Dot(NoGarbageMath.Sub(glassMeshFilter.transform.TransformPoint(vertex), origin), upDirection));
            if (upperGlassMeshFilter != null)
                foreach (var vertex in upperGlassMeshFilter.sharedMesh.vertices) heights.Add(NoGarbageMath.Dot(NoGarbageMath.Sub(upperGlassMeshFilter.transform.TransformPoint(vertex), origin), upDirection));
            heights.Sort();
            lowest = heights[0];
            highest = heights[heights.Count - 1];
            float seam = float.NaN;
            foreach (float height in heights)
                if (height > lowest + 0.05f && height < highest - 0.05f && (float.IsNaN(seam) || System.Math.Abs(height) < System.Math.Abs(seam))) seam = height;
            return seam;
        }

        // Reads this window's frame points, its room face and the opening inside it.
        private static void MeasureFrameOpening(InteriorWindowOpening opening, Vector3[] world, bool frameBeside, float seam, out bool[] near, out float roomFace, out float left, out float right, out float bottom)
        {
            Vector3 origin = opening.GlassCenter, rightDirection = opening.Right, upDirection = opening.Up, outwardDirection = opening.Outward;
            roomFace = float.MaxValue;
            // A frame beside the glass may hold other windows' frames too: only this window's part counts.
            near = new bool[world.Length];
            for (int innerIndex = 0; innerIndex < world.Length; innerIndex++)
            {
                near[innerIndex] = !frameBeside || IsNearOpening(NoGarbageMath.Sub(world[innerIndex], origin), opening, rightDirection, upDirection, outwardDirection);
                if (near[innerIndex]) roomFace = System.Math.Min(roomFace, NoGarbageMath.Dot(NoGarbageMath.Sub(world[innerIndex], origin), outwardDirection));
            }
            left = float.MinValue;
            right = float.MaxValue;
            bottom = float.MinValue;
            for (int innerIndex = 0; innerIndex < world.Length; innerIndex++)
            {
                if (!near[innerIndex]) continue;
                Vector3 cornerOffset = NoGarbageMath.Sub(world[innerIndex], origin);
                float depthCoordinate = NoGarbageMath.Dot(cornerOffset, outwardDirection), rightCoordinate = NoGarbageMath.Dot(cornerOffset, rightDirection), upCoordinate = NoGarbageMath.Dot(cornerOffset, upDirection);
                if (depthCoordinate > roomFace + 0.01f || System.Math.Abs(upCoordinate - seam) < 0.1f) continue;
                if (rightCoordinate < 0f) left = System.Math.Max(left, rightCoordinate); else right = System.Math.Min(right, rightCoordinate);
                if (upCoordinate < seam) bottom = System.Math.Max(bottom, upCoordinate);
            }
        }

        // Takes edges the frame read badly from the glass instead; returns the bays of a double window, or null.
        private static float[] FitSidesToGlass(InteriorWindowOpening opening, MeshFilter glassMeshFilter, Vector3[] glassVerts, bool sharedGlass, float reach, float lowest, ref float left, ref float right, ref float bottom)
        {
            Vector3 origin = opening.GlassCenter, rightDirection = opening.Right, outwardDirection = opening.Outward;
            // A frame's room-most points can stand on one side only, so an edge more than a few centimetres off the glass's own is taken from the glass instead.
            float glassLeft = float.MaxValue, glassRight = float.MinValue;
            foreach (var vertex in glassVerts)
            {
                float rightCoordinate = NoGarbageMath.Dot(NoGarbageMath.Sub(glassMeshFilter.transform.TransformPoint(vertex), origin), rightDirection);
                glassLeft = System.Math.Min(glassLeft, rightCoordinate); glassRight = System.Math.Max(glassRight, rightCoordinate);
            }
            // A double window has two bays with a post between: each is a sash, with the glass's own sides.
            float[] bays = GlassBays(glassMeshFilter, origin, rightDirection, outwardDirection, sharedGlass ? reach : float.MaxValue);
            if (bays != null) { left = glassLeft; right = glassRight; }
            if (left == float.MinValue || System.Math.Abs(left - glassLeft) > WindowSashes.SASH_EDGE_OFF_GLASS) left = glassLeft;
            if (right == float.MaxValue || System.Math.Abs(right - glassRight) > WindowSashes.SASH_EDGE_OFF_GLASS) right = glassRight;
            if (bottom == float.MinValue || System.Math.Abs(bottom - lowest) > WindowSashes.SASH_EDGE_OFF_GLASS) bottom = lowest;
            // The sides stand alike round the glass.
            float outsideLeft = glassLeft - left, outsideRight = right - glassRight;
            if (System.Math.Abs(outsideLeft - outsideRight) > 0.02f) { if (outsideLeft > outsideRight) left = glassLeft - outsideRight; else right = glassRight + outsideLeft; }
            return bays;
        }

        // The lowest and highest points of the frame's rail round the seam.
        private static void ReadMeetingRail(InteriorWindowOpening opening, Vector3[] world, bool[] near, float[] bays, float left, float right, float seam, out float railLow, out float railHigh)
        {
            Vector3 origin = opening.GlassCenter, rightDirection = opening.Right, upDirection = opening.Up, outwardDirection = opening.Outward;
            railLow = float.MaxValue;
            railHigh = float.MinValue;
            for (int innerIndex = 0; innerIndex < world.Length; innerIndex++)
            {
                if (!near[innerIndex]) continue;
                Vector3 cornerOffset = NoGarbageMath.Sub(world[innerIndex], origin);
                float rightCoordinate = NoGarbageMath.Dot(cornerOffset, rightDirection), upCoordinate = NoGarbageMath.Dot(cornerOffset, upDirection);
                // The rail runs into the jambs; only the room side is read, as outer trim can be ragged.
                if (NoGarbageMath.Dot(cornerOffset, outwardDirection) >= 0f || !InBays(rightCoordinate, bays, left, right, 0.1f) || System.Math.Abs(upCoordinate - seam) > 0.15f) continue;
                railLow = System.Math.Min(railLow, upCoordinate); railHigh = System.Math.Max(railHigh, upCoordinate);
            }
        }

        // Narrows each bay's sides to where its rail meets the jamb or post.
        private static void NarrowBaysToRail(InteriorWindowOpening opening, Vector3[] world, bool[] near, float[] bays, float seam)
        {
            Vector3 origin = opening.GlassCenter, rightDirection = opening.Right, upDirection = opening.Up, outwardDirection = opening.Outward;
            for (int bayIndex = 0; bayIndex < bays.Length; bayIndex += 2)
            {
                float lowerBound = float.MaxValue, upperBound = float.MinValue;
                for (int innerIndex = 0; innerIndex < world.Length; innerIndex++)
                {
                    if (!near[innerIndex]) continue;
                    Vector3 cornerOffset = NoGarbageMath.Sub(world[innerIndex], origin);
                    float rightCoordinate = NoGarbageMath.Dot(cornerOffset, rightDirection), upCoordinate = NoGarbageMath.Dot(cornerOffset, upDirection);
                    if (NoGarbageMath.Dot(cornerOffset, outwardDirection) >= 0f || System.Math.Abs(upCoordinate - seam) > 0.1f || rightCoordinate < bays[bayIndex] - 0.03f || rightCoordinate > bays[bayIndex + 1] + 0.03f) continue;
                    lowerBound = System.Math.Min(lowerBound, rightCoordinate); upperBound = System.Math.Max(upperBound, rightCoordinate);
                }
                if (lowerBound > bays[bayIndex] && lowerBound - bays[bayIndex] < WindowSashes.SASH_EDGE_OFF_GLASS) bays[bayIndex] = lowerBound;
                if (upperBound < bays[bayIndex + 1] && bays[bayIndex + 1] - upperBound < WindowSashes.SASH_EDGE_OFF_GLASS) bays[bayIndex + 1] = upperBound;
            }
        }

        // How far into the room the frame's rail stands.
        private static float FindRailFace(InteriorWindowOpening opening, Vector3[] world, bool[] near, float[] bays, float left, float right, float seam)
        {
            Vector3 origin = opening.GlassCenter, rightDirection = opening.Right, upDirection = opening.Up, outwardDirection = opening.Outward;
            float railFace = 0f;
            for (int innerIndex = 0; innerIndex < world.Length; innerIndex++)
            {
                if (!near[innerIndex]) continue;
                Vector3 cornerOffset = NoGarbageMath.Sub(world[innerIndex], origin);
                if (System.Math.Abs(NoGarbageMath.Dot(cornerOffset, upDirection) - seam) < 0.1f && InBays(NoGarbageMath.Dot(cornerOffset, rightDirection), bays, left, right, 0.01f))
                    railFace = System.Math.Min(railFace, NoGarbageMath.Dot(cornerOffset, outwardDirection));
            }
            return railFace;
        }

        // Cuts the room-side half out of the frame's rail, so the sash can pass it.
        private static void CutFrameRail(InteriorWindowOpening opening, WindowSash sash, MeshFilter frameMeshFilter, Vector3[] world, bool[] near, float[] bays, float left, float right, float seam)
        {
            Vector3 origin = opening.GlassCenter, rightDirection = opening.Right, upDirection = opening.Up, outwardDirection = opening.Outward;
            var frameTransform = frameMeshFilter.transform;
            sash.FrameMf = frameMeshFilter;
            sash.FrameOwn = frameMeshFilter.sharedMesh;
            sash.FrameCut = Object.Instantiate(sash.FrameOwn);
            var frameVertices = WindowSashes.CopyVerts(sash.FrameOwn);
            for (int innerIndex = 0; innerIndex < world.Length; innerIndex++)
            {
                if (!near[innerIndex]) continue;
                Vector3 cornerOffset = NoGarbageMath.Sub(world[innerIndex], origin);
                float depthCoordinate = NoGarbageMath.Dot(cornerOffset, outwardDirection), rightCoordinate = NoGarbageMath.Dot(cornerOffset, rightDirection), upCoordinate = NoGarbageMath.Dot(cornerOffset, upDirection);
                // A double window's bays end at the jambs already: its cut stays inside them.
                if (depthCoordinate >= 0f || System.Math.Abs(upCoordinate - seam) >= 0.1f || !InBays(rightCoordinate, bays, left, right, bays != null ? 0.01f : 0.1f)) continue;
                frameVertices[innerIndex] = frameTransform.InverseTransformPoint(NoGarbageMath.AddScaled(world[innerIndex], outwardDirection, -depthCoordinate));
            }
            sash.FrameCut.vertices = frameVertices;
            sash.FrameCut.RecalculateBounds();
            frameMeshFilter.sharedMesh = sash.FrameCut;
        }

        // Builds the sash's bars and gives them the frame's material.
        private static void AddSashBars(InteriorWindowOpening opening, WindowSash sash, MeshFilter frameMeshFilter, bool frameBeside, float left, float right, float seam, float sashTop, float railLow, float railHigh, float backOffset, float frontOffset)
        {
            Vector3 origin = opening.GlassCenter, rightDirection = opening.Right, upDirection = opening.Up, outwardDirection = opening.Outward;
            Transform paneRoot = opening.PaneRoot;
            sash.SashMesh = WindowSashes.BuildSashMesh(paneRoot, origin, rightDirection, upDirection, outwardDirection, sash.Bays ?? new[] { sash.EdgeLeft, sash.EdgeRight }, sash.EdgeBottom, sashTop, backOffset, frontOffset);
            var frameRenderer = frameMeshFilter.GetComponent<MeshRenderer>();
            var sashMaterial = frameRenderer.sharedMaterial;
            // A frame beside the glass gives its own texture and the material of the part the rail is in.
            if (frameBeside && railLow < railHigh)
            {
                var faces = WindowSashes.LayBarsOnFrame(sash.SashMesh, paneRoot, frameMeshFilter, new SashAxes { Origin = origin, First = upDirection, Second = rightDirection, Outward = outwardDirection }, railLow, railHigh, left + 0.04f, Vector2.zero);
                int triangle;
                faces.TextureCoordinateAt(new Vector2(seam, (left + right) * 0.5f), Vector2.zero, out triangle);
                sashMaterial = faces.MaterialOf(triangle, frameRenderer, sashMaterial);
            }
            sash.GameObject.AddComponent<MeshFilter>().sharedMesh = sash.SashMesh;
            var sashRenderer = sash.GameObject.AddComponent<MeshRenderer>();
            sashRenderer.sharedMaterial = sashMaterial;
            if (frameBeside) sashRenderer.lightProbeUsage = frameRenderer.lightProbeUsage;
        }

        // Splits the glass at the seam: the upper pane stays, the lower one rides on the sash.
        private static void HangLowerPaneOnSash(InteriorWindowOpening opening, WindowSash sash, MeshFilter glassMeshFilter, MeshRenderer glassRenderer, Mesh glassSource, bool sharedGlass, float reach, float seam)
        {
            Vector3 origin = opening.GlassCenter, rightDirection = opening.Right, upDirection = opening.Up, outwardDirection = opening.Outward;
            sash.GlassMf = glassMeshFilter;
            sash.GlassRenderer = glassRenderer;
            sash.GlassOwn = glassSource;
            sash.GlassUpper = CutMeshAtSeam(sash.GlassOwn, glassMeshFilter.transform, origin, upDirection, seam, true);
            sash.GlassLower = CutMeshAtSeam(sash.GlassOwn, glassMeshFilter.transform, origin, upDirection, seam, false);
            // The glass runs on into the frame; on the sash it would show past it as the sash moves.
            KeepInsideSash(sash.GlassLower, glassMeshFilter.transform, origin, rightDirection, upDirection, sash);
            if (sharedGlass) KeepOwnTriangles(sash.GlassLower, glassSource, glassMeshFilter.transform, origin, rightDirection, outwardDirection, reach);
            glassMeshFilter.sharedMesh = sash.GlassUpper;
            var lowGlassGameObject = new GameObject("SI_SashGlass");
            lowGlassGameObject.layer = glassMeshFilter.gameObject.layer;
            lowGlassGameObject.transform.SetParent(sash.GameObject.transform, false);
            lowGlassGameObject.transform.position = glassMeshFilter.transform.position + outwardDirection * sash.SashMid;
            lowGlassGameObject.transform.rotation = glassMeshFilter.transform.rotation;
            lowGlassGameObject.transform.localScale = glassMeshFilter.transform.localScale;
            lowGlassGameObject.AddComponent<MeshFilter>().sharedMesh = sash.GlassLower;
            sash.LowGlass = lowGlassGameObject.AddComponent<MeshRenderer>();
            WindowSashes.FollowGlass(sash);
        }

        // A copy of the mesh with every point on the wrong side of the seam brought onto it.
        internal static void KeepInsideSash(Mesh mesh, Transform transform, Vector3 origin, Vector3 right, Vector3 up, WindowSash sash)
        {
            var localVertices = WindowSashes.CopyVerts(mesh);
            for (int index = 0; index < localVertices.Length; index++)
            {
                Vector3 worldPoint = transform.TransformPoint(localVertices[index]);
                float rightCoordinate = Vector3.Dot(worldPoint - origin, right), upCoordinate = Vector3.Dot(worldPoint - origin, up);
                float clampedRight = Mathf.Clamp(rightCoordinate, sash.EdgeLeft, sash.EdgeRight), clampedUp = Mathf.Max(upCoordinate, sash.EdgeBottom);
                if (clampedRight != rightCoordinate || clampedUp != upCoordinate) localVertices[index] = transform.InverseTransformPoint(worldPoint + right * (clampedRight - rightCoordinate) + up * (clampedUp - upCoordinate));
            }
            mesh.vertices = localVertices;
            mesh.RecalculateBounds();
        }

        internal static Mesh CutMeshAtSeam(Mesh own, Transform transform, Vector3 origin, Vector3 up, float seam, bool keepUpper)
        {
            var mesh = Object.Instantiate(own);
            var localVertices = WindowSashes.CopyVerts(own);
            for (int index = 0; index < localVertices.Length; index++)
            {
                Vector3 worldPoint = transform.TransformPoint(localVertices[index]);
                float upCoordinate = Vector3.Dot(worldPoint - origin, up);
                if (keepUpper ? upCoordinate < seam : upCoordinate > seam) localVertices[index] = transform.InverseTransformPoint(worldPoint + up * (seam - upCoordinate));
            }
            mesh.vertices = localVertices;
            mesh.RecalculateBounds();
            return mesh;
        }

        // Four bars round the lower pane: rails between the stiles, so no faces overlap at the corners.
        // The game's glass mesh, when a sash of a window sharing it has swapped in its cut copy.
        internal static Mesh OriginalGlassMesh(Mesh current)
        {
            foreach (var windowSash in WindowSashes.s_WindowSashes) if (windowSash.GlassUpper == current && windowSash.GlassOwn != null) return windowSash.GlassOwn;
            foreach (var held in OutsideSashes.s_OutsideSashes) if (held.Sash != null && held.Sash.GlassUpper == current && held.Sash.GlassOwn != null) return held.Sash.GlassOwn;
            return current;
        }

        private static bool IsOwnGlassPoint(Vector3 fromCentre, Vector3 rightDirection, Vector3 outwardDirection, float reach)
        {
            return Mathf.Abs(Vector3.Dot(fromCentre, rightDirection)) <= reach && Mathf.Abs(Vector3.Dot(fromCentre, outwardDirection)) <= 0.03f;
        }

        // The glass mesh's points (its own space) on this window's plane and within reach across it.
        private static Vector3[] OwnGlassVerts(Mesh mesh, Transform transform, Vector3 origin, Vector3 rightDirection, Vector3 outwardDirection, float reach)
        {
            var own = new List<Vector3>();
            foreach (var vertex in mesh.vertices) if (reach == float.MaxValue || IsOwnGlassPoint(transform.TransformPoint(vertex) - origin, rightDirection, outwardDirection, reach)) own.Add(vertex);
            return own.ToArray();
        }

        // Drops the triangles of the other windows sharing the glass.
        private static void KeepOwnTriangles(Mesh mesh, Mesh source, Transform transform, Vector3 origin, Vector3 rightDirection, Vector3 outwardDirection, float reach)
        {
            var sourceVertices = source.vertices;
            var triangles = mesh.triangles;
            var kept = new List<int>();
            for (int index = 0; index + 2 < triangles.Length; index += 3)
            {
                bool own = true;
                for (int deepIndex = 0; deepIndex < 3; deepIndex++) if (!IsOwnGlassPoint(transform.TransformPoint(sourceVertices[triangles[index + deepIndex]]) - origin, rightDirection, outwardDirection, reach)) own = false;
                if (own) { kept.Add(triangles[index]); kept.Add(triangles[index + 1]); kept.Add(triangles[index + 2]); }
            }
            mesh.triangles = kept.ToArray();
        }

        private static bool IsNearOpening(Vector3 fromCentre, InteriorWindowOpening opening, Vector3 rightDirection, Vector3 upDirection, Vector3 outwardDirection)
        {
            float outwardCoordinate = NoGarbageMath.Dot(fromCentre, outwardDirection);
            return System.Math.Abs(NoGarbageMath.Dot(fromCentre, rightDirection)) <= opening.GlassWidth * 0.5f + 0.15f
                && System.Math.Abs(NoGarbageMath.Dot(fromCentre, upDirection)) <= opening.GlassHeight * 0.5f + 0.2f && outwardCoordinate > -0.25f && outwardCoordinate < 0.1f;
        }

        // A frame mesh beside the glass, not under the window object: the one with the most points round
        // this window (the farmhouse parlour bay's frames are one mesh for its three windows).
        private static MeshFilter FindFrameBeside(InteriorWindowOpening opening, float reach)
        {
            var paneRoot = opening.PaneRoot;
            if (paneRoot == null || paneRoot.parent == null) return null;
            MeshFilter best = null;
            int bestCount = 7;
            Vector3 origin = opening.GlassCenter, rightDirection = opening.Right, upDirection = opening.Up, outwardDirection = opening.Outward;
            // Beside the window object, beside the group holding the house's glass (Coastal House H), or the
            // group itself (Grey Mother's: the house's interior mesh holds the frames, its panes under it).
            var candidates = new List<Transform> { paneRoot.parent };
            var places = paneRoot.parent.parent != null ? new[] { paneRoot.parent, paneRoot.parent.parent } : new[] { paneRoot.parent };
            foreach (var place in places)
                for (int childIndex = 0; childIndex < place.childCount; childIndex++) if (place.GetChild(childIndex) != paneRoot.parent) candidates.Add(place.GetChild(childIndex));
            foreach (var child in candidates)
                {
                    if (child == paneRoot || child.name.Contains("Glass") || child.name.Contains("Glow") || child.name.Contains("Shadow")
                        || child.name.Contains("Walls") || child.name.StartsWith("SI_")) continue;
                    var meshFilter = child.GetComponent<MeshFilter>();
                    var renderer = child.GetComponent<MeshRenderer>();
                    if (meshFilter == null || meshFilter.sharedMesh == null || !meshFilter.sharedMesh.isReadable || renderer == null) continue;
                    if (opening.Glass != null && opening.Glass.Contains(renderer)) continue;
                    int count = 0;
                    foreach (var worldVertex in WindowSashes.WorldVerts(meshFilter)) if (IsNearOpening(NoGarbageMath.Sub(worldVertex, origin), opening, rightDirection, upDirection, outwardDirection)) count++;
                    if (count > bestCount) { bestCount = count; best = meshFilter; }
                }
            return best;
        }

        // True when r is on a sash: within a bay, or between left and right for one sash, give or take margin.
        internal static bool InBays(float acrossCoordinate, float[] bays, float left, float right, float margin)
        {
            if (bays == null) return acrossCoordinate >= left - margin && acrossCoordinate <= right + margin;
            // The margin reaches into the jambs only; the posts between bays keep their shape (they were notched).
            for (int bayIndex = 0; bayIndex < bays.Length; bayIndex += 2)
            {
                float lowerBound = bays[bayIndex] - (bayIndex == 0 ? margin : 0.01f), upperBound = bays[bayIndex + 1] + (bayIndex + 2 >= bays.Length ? margin : 0.01f);
                if (acrossCoordinate >= lowerBound && acrossCoordinate <= upperBound) return true;
            }
            return false;
        }

        // The stretches across the window that glass covers, as left/right pairs when two or more are separated by a post of at least 5 cm; otherwise null.
        private static float[] GlassBays(MeshFilter glassMeshFilter, Vector3 origin, Vector3 rightDirection, Vector3 outwardDirection, float reach)
        {
            var vertices = OriginalGlassMesh(glassMeshFilter.sharedMesh).vertices;
            var across = new float[vertices.Length];
            var own = new bool[vertices.Length];
            for (int index = 0; index < vertices.Length; index++)
            {
                Vector3 cornerOffset = glassMeshFilter.transform.TransformPoint(vertices[index]) - origin;
                across[index] = Vector3.Dot(cornerOffset, rightDirection);
                own[index] = Mathf.Abs(across[index]) <= reach && Mathf.Abs(Vector3.Dot(cornerOffset, outwardDirection)) <= 0.03f;
            }
            var spans = new List<Vector2>();
            var triangles = OriginalGlassMesh(glassMeshFilter.sharedMesh).triangles;
            for (int index = 0; index + 2 < triangles.Length; index += 3)
            {
                if (!own[triangles[index]] || !own[triangles[index + 1]] || !own[triangles[index + 2]]) continue;
                float firstAcross = across[triangles[index]], secondAcross = across[triangles[index + 1]], thirdAcross = across[triangles[index + 2]];
                spans.Add(new Vector2(Mathf.Min(firstAcross, Mathf.Min(secondAcross, thirdAcross)), Mathf.Max(firstAcross, Mathf.Max(secondAcross, thirdAcross))));
            }
            if (spans.Count == 0) return null;
            spans.Sort((first, second) => first.x.CompareTo(second.x));
            var bays = new List<float> { spans[0].x, spans[0].y };
            foreach (var span in spans)
            {
                if (span.x > bays[bays.Count - 1] + 0.05f) { bays.Add(span.x); bays.Add(span.y); }
                else bays[bays.Count - 1] = Mathf.Max(bays[bays.Count - 1], span.y);
            }
            return bays.Count >= 4 ? bays.ToArray() : null;
        }
    }
}
