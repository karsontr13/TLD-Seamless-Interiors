using Il2Cpp;
using MelonLoader;
using System.Collections.Generic;
using UnityEngine;

namespace SeamlessInteriors
{
    // The sill, snow, bar caps and hidden panes around a view into a room.
    internal static class OutsideInRecess
    {
        // ─── THE RECESSED WINDOW ───

        // Deeper than any face the snow measures accept, the sill ledge included.
        private const float RECESS_NEAR_DEPTH = 1f;

        private static int s_OutsideInLiftedSnowCount;

        private static int s_OutsideInLiftedBarCount;

        private static void BuildOutsideInRecessObjects(SeamlessInteriorInstance instance)
        {
            BeginOutsideInRecessObjects();
            for (int apertureIndex = 0; apertureIndex < OutsideInPortals.s_OutsideInApertures.Count; apertureIndex++)
                BuildOutsideInRecessWindow(instance, apertureIndex);
            ReportLiftedWindowSnow(instance);
        }

        // Clears the old recess objects and makes what every window of the building shares.
        internal static void BeginOutsideInRecessObjects()
        {
            DestroyOutsideInRecessObjects();
            s_OutsideInLiftedSnowCount = 0;
            s_OutsideInLiftedBarCount = 0;

            Shader backingShader = Shader.Find("Unlit/Texture");
            if (backingShader != null)
            {
                OutsideInPortals.s_OutsideInBackingMaterial = new Material(backingShader);
                OutsideInPortals.s_OutsideInBackingMaterial.name = "SeamlessInteriors_WindowBacking";
                OutsideInPortals.s_OutsideInBackingMaterial.hideFlags = HideFlags.DontUnloadUnusedAsset;
                OutsideInRendering.EnsureOutsideInBackingTexture();
            }
        }

        // One window's backing and ledge snow; windows are built in order, each adding its own list entry.
        internal static void BuildOutsideInRecessWindow(SeamlessInteriorInstance instance, int apertureIndex)
        {
            Vector3[] shellWorld; int[] shellTriangles;
            TryGetShellWorldMesh(instance, out shellWorld, out shellTriangles);

            long stepStart = PerfProbe.Begin();
            var pane = OutsideInPortals.s_OutsideInApertures[apertureIndex];
            OutsideInPortals.s_OutsideInBackings.Add(null);
            OutsideInPortals.s_OutsideInLedgeDrifts.Add(null);
            OutsideInPortals.s_OutsideInLedgeDriftBase.Add(null);

            BuildWindowBacking(instance, apertureIndex, pane);

            // The drift: a copy of each paired interior opening's snow slabs, carried from the interior's glass to the shell's with its standoff kept, which is why it needs the ledge.
            stepStart = PerfProbe.Step("recess-backing", stepStart);
            if (!pane.Paired || apertureIndex >= OutsideInPortals.s_OutsideInApertureDrifts.Count || OutsideInPortals.s_OutsideInApertureDrifts[apertureIndex] == null) return;

            Vector4 windowGlass = apertureIndex < OutsideInPortals.s_OutsideInGlassRectangles.Count ? OutsideInPortals.s_OutsideInGlassRectangles[apertureIndex]
                                : new Vector4(-pane.Width * 0.5f, pane.Width * 0.5f, -pane.Height * 0.5f, pane.Height * 0.5f);
            // The snow measures look only around this window; walking the whole shell for each took most of the frame.
            int[] nearTriangles = shellWorld != null ? WindowCoverOutside.TrianglesNearWindow(shellWorld, shellTriangles, pane, windowGlass, RECESS_NEAR_DEPTH) : null;

            if (!TryUseRoomSnowSlabs(apertureIndex, pane, windowGlass, shellWorld, nearTriangles, stepStart)) return;

            Vector3 interiorGlass = OutsideInPortals.s_OutsideInApertureGlass[apertureIndex];
            Vector2 interiorSize = OutsideInPortals.s_OutsideInApertureInteriorSize[apertureIndex];
            float scaleAcross = interiorSize.x > 0.01f ? pane.Width / interiorSize.x : 1f;
            float scaleUp = interiorSize.y > 0.01f ? pane.Height / interiorSize.y : 1f;
            Vector3 interiorSill = interiorGlass - pane.Up * (interiorSize.y * 0.5f);
            Vector3 shellSill = pane.Center - pane.Up * (pane.Height * 0.5f);

            var copies = new List<GameObject>();
            var bases = new List<Vector3>();
            var slabs = OutsideInPortals.s_OutsideInApertureDrifts[apertureIndex];
            for (int deepIndex = 0; deepIndex < slabs.Count; deepIndex++)
            {
                var slab = slabs[deepIndex];
                if (slab == null) continue;

                CopyRoomSlabToShell(slab, out stepStart, apertureIndex, interiorSill, shellSill, pane, scaleAcross, scaleUp, out GameObject copy, out Renderer copyRenderer);

                FitDriftCopy(copyRenderer, windowGlass, copy, pane, ref stepStart, shellWorld, nearTriangles);

                FinishDriftCopy(ref stepStart, copy, instance, apertureIndex, pane, copies, bases);
            }
            OutsideInPortals.s_OutsideInLedgeDrifts[apertureIndex] = copies;
            OutsideInPortals.s_OutsideInLedgeDriftBase[apertureIndex] = bases;
        }

        // The sheet behind a window that keeps the world from showing through it.
        private static void BuildWindowBacking(SeamlessInteriorInstance instance, int apertureIndex, ShellAperture pane)
        {
            // Every window gets a backing, paired or not, except a window left alone, which keeps the building's own pane.
            if (OutsideInPortals.s_OutsideInBackingMaterial != null && !WindowFitReader.IsLeftAloneAt(instance.Config.ExteriorShellPrefabName, apertureIndex))
            {
                Vector3 halfRight = pane.Right * (pane.Width * 0.5f + 0.01f);
                Vector3 halfUp = pane.Up * (pane.Height * 0.5f + 0.01f);

                var mesh = new Mesh();
                mesh.name = "SeamlessInteriors_WindowBackingMesh";
                if (pane.Outline != null)
                    // A window that is not a rectangle: the backing in the glass's own outline, so no dark
                    // rectangle stands out past its slanted edges. See ShapedViews.cs.
                    ShapedViews.BuildOutlineSheet(mesh, pane.Outline, pane.Center, pane.Right, pane.Up);
                else
                {
                    mesh.vertices = new Vector3[] { pane.Center - halfRight - halfUp, pane.Center - halfRight + halfUp,
                                                    pane.Center + halfRight + halfUp, pane.Center + halfRight - halfUp };
                    mesh.uv = new Vector2[] { new Vector2(0f, 0f), new Vector2(0f, 1f), new Vector2(1f, 1f), new Vector2(1f, 0f) };
                    // Both windings, so the facing cannot be got wrong for any window normal.
                    mesh.triangles = new int[] { 0, 1, 2, 0, 2, 3, 0, 2, 1, 0, 3, 2 };
                }
                mesh.RecalculateBounds();

                var backing = new GameObject("SeamlessInteriors_WindowBacking_" + apertureIndex);
                backing.AddComponent<MeshFilter>().sharedMesh = mesh;
                var backingRenderer = backing.AddComponent<MeshRenderer>();
                backingRenderer.sharedMaterial = OutsideInPortals.s_OutsideInBackingMaterial;
                backingRenderer.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
                backingRenderer.receiveShadows = false;
                backing.SetActive(false);
                OutsideInPortals.s_OutsideInBackings[apertureIndex] = backing;
            }
        }

        // True when the room has snow slabs to copy; otherwise builds the lifted snow instead.
        private static bool TryUseRoomSnowSlabs(int apertureIndex, ShellAperture pane, Vector4 windowGlass, Vector3[] shellWorld, int[] nearTriangles, long stepStart)
        {
            // A copy of an interior slab looks like a drift from outside only if it is mirrored front to back, seated on the sill and sized to the shell's pane; some rooms have no snow object (see WindowSnow.RoomToBuilding.cs).
            if (OutsideInPortals.s_OutsideInApertureDrifts[apertureIndex].Count == 0)
            {
                if (pane.Pretend) return false;
                bool liftedBar;
                var lifted = RoomToBuildingSnow.BuildLiftedWindowSnow(apertureIndex, pane, windowGlass, shellWorld, nearTriangles, out liftedBar);
                PerfProbe.Step("recess-lifted-snow", stepStart);
                if (lifted == null) return false;
                OutsideInPortals.s_OutsideInLedgeDrifts[apertureIndex] = new List<GameObject> { lifted };
                OutsideInPortals.s_OutsideInLedgeDriftBase[apertureIndex] = new List<Vector3> { lifted.transform.position };
                s_OutsideInLiftedSnowCount++; if (liftedBar) s_OutsideInLiftedBarCount++;
                return false;
            }
            return true;
        }

        // Copies a room snow slab to the shell window, scaled to its size and mirrored.
        private static void CopyRoomSlabToShell(Renderer slab, out long stepStart, int apertureIndex, Vector3 interiorSill, Vector3 shellSill, ShellAperture pane, float scaleAcross, float scaleUp, out GameObject copy, out Renderer copyRenderer)
        {
            var source = slab.gameObject;
            stepStart = PerfProbe.Begin();
            copy = Object.Instantiate(source);
            copy.name = "SeamlessInteriors_LedgeDrift_" + apertureIndex;
            copy.transform.SetParent(null, false);
            copy.transform.rotation = source.transform.rotation;

            // Made live before it is measured, because Renderer.bounds of an inactive object is a box at the origin; it goes inactive again at the end of this block.
            copy.SetActive(true);
            var copyRenderers = copy.GetComponentsInChildren<Renderer>(true);
            for (int rendererIndex = 0; rendererIndex < copyRenderers.Length; rendererIndex++) if (copyRenderers[rendererIndex] != null) copyRenderers[rendererIndex].enabled = true;

            // Where it stood relative to the interior's sill, re-expressed at the shell's,
            // with the in-plane distances resized. Its standoff from the glass is kept.
            stepStart = PerfProbe.Step("recess-drift-copy", stepStart);
            Vector3 fromSill = source.transform.position - interiorSill;
            copy.transform.position = shellSill
                + pane.Right * (Vector3.Dot(fromSill, pane.Right) * scaleAcross)
                + pane.Up * (Vector3.Dot(fromSill, pane.Up) * scaleUp)
                + pane.Outward * Vector3.Dot(fromSill, pane.Outward);

            // Each of the copy's own axes lines up with one of the window's. Resize the two
            // that lie in the pane and mirror the one along the normal.
            Vector3 scale = source.transform.lossyScale;
            Vector3[] localAxes = { copy.transform.right, copy.transform.up, copy.transform.forward };
            for (int axis = 0; axis < 3; axis++)
            {
                float across = Mathf.Abs(Vector3.Dot(localAxes[axis], pane.Right));
                float up = Mathf.Abs(Vector3.Dot(localAxes[axis], pane.Up));
                float along = Mathf.Abs(Vector3.Dot(localAxes[axis], pane.Outward));
                float factor = (along >= across && along >= up) ? -1f : (across >= up ? scaleAcross : scaleUp);
                if (axis == 0) scale.x *= factor; else if (axis == 1) scale.y *= factor; else scale.z *= factor;
            }

            // Mirroring is about the object's pivot, which is not the middle of the slab, so
            // it jumps along the normal. Measure the jump and take it back out.
            copyRenderer = copy.GetComponentInChildren<Renderer>(true);
            Vector3 unmirrored = new Vector3(Mathf.Abs(scale.x), Mathf.Abs(scale.y), Mathf.Abs(scale.z));
            copy.transform.localScale = unmirrored;
            float before = copyRenderer != null ? Vector3.Dot(copyRenderer.bounds.center, pane.Outward) : 0f;
            copy.transform.localScale = scale;
            float after = copyRenderer != null ? Vector3.Dot(copyRenderer.bounds.center, pane.Outward) : 0f;
            copy.transform.position += pane.Outward * (before - after);
        }

        // Fits the copied drift to the glass width, sill height and window depth.
        private static void FitDriftCopy(Renderer copyRenderer, Vector4 windowGlass, GameObject copy, ShellAperture pane, ref long stepStart, Vector3[] shellWorld, int[] nearTriangles)
        {
            // Seated by its own lowest point and fitted to this window's own glass (width, centring, bottom edge), measured in the window's own axes from the mesh bounds rather than the world-aligned Renderer.bounds.
            if (copyRenderer != null)
            {
                Vector4 glass = windowGlass;

                float lowerBound, upperBound;
                MeasureAlong(copy, pane.Center, pane.Right, out lowerBound, out upperBound);
                float widthWanted = (glass.y - glass.x) + 2f * (OUTSIDE_IN_DRIFT_PAST_GLASS + Mathf.Max(OutsideInPortals.OutsideInDriftOverlap, 0f));
                if (upperBound - lowerBound > 0.01f)
                {
                    Vector3 fitted = copy.transform.localScale;
                    Vector3[] axes = { copy.transform.right, copy.transform.up, copy.transform.forward };
                    int acrossAxis = 0; float bestDot = 0f;
                    for (int axis = 0; axis < 3; axis++) { float alignment = Mathf.Abs(Vector3.Dot(axes[axis], pane.Right)); if (alignment > bestDot) { bestDot = alignment; acrossAxis = axis; } }
                    float factor = widthWanted / (upperBound - lowerBound);
                    if (acrossAxis == 0) fitted.x *= factor; else if (acrossAxis == 1) fitted.y *= factor; else fitted.z *= factor;
                    copy.transform.localScale = fitted;
                }

                MeasureAlong(copy, pane.Center, pane.Right, out lowerBound, out upperBound);
                copy.transform.position += pane.Right * ((glass.x + glass.y) * 0.5f - (lowerBound + upperBound) * 0.5f);

                MeasureAlong(copy, pane.Center, pane.Up, out lowerBound, out upperBound);
                copy.transform.position += pane.Up * (glass.z - lowerBound);

                stepStart = PerfProbe.Step("recess-drift-fit", stepStart);
                // ...AND UP BY PART OF THE SILL'S LIP. See TryMeasureSillLip.
                float lip;
                if (TryMeasureSillLip(pane, glass, shellWorld, nearTriangles, out lip))
                    copy.transform.position += pane.Up * Mathf.Clamp(lip * OUTSIDE_IN_DRIFT_RISES_BY_SHARE_OF_SILL_LIP, 0f, 0.015f);

                // HOW FAR OUT: A FIXED DISTANCE BEHIND THE WINDOW'S OWN BAR, or behind its frame
                // where it has no bar. See OUTSIDE_IN_DRIFT_BEHIND_RELIEF.
                float relief;
                if (TryMeasureWindowRelief(pane, glass, shellWorld, nearTriangles, out relief))
                {
                    MeasureAlong(copy, pane.Center, pane.Outward, out lowerBound, out upperBound);
                    copy.transform.position += pane.Outward * ((relief - OUTSIDE_IN_DRIFT_BEHIND_RELIEF) - upperBound);
                }
                else
                {
                    copy.transform.position += pane.Outward * OutsideInPortals.OUTSIDE_IN_DRIFT_LEGACY_OFFSET;
                }
            }
        }

        // Moves the copy to the visible layer, drops its colliders and keeps it switched off.
        private static void FinishDriftCopy(ref long stepStart, GameObject copy, SeamlessInteriorInstance instance, int apertureIndex, ShellAperture pane, List<GameObject> copies, List<Vector3> bases)
        {
            stepStart = PerfProbe.Step("recess-drift-measure", stepStart);
            // A copy of an interior object is on whatever layer outside-in moved the interior
            // to, which the player's camera does not draw, and may carry a collider.
            var parts = copy.GetComponentsInChildren<Transform>(true);
            for (int partIndex = 0; partIndex < parts.Length; partIndex++) if (parts[partIndex] != null) parts[partIndex].gameObject.layer = 0;
            var colliders = copy.GetComponentsInChildren<Collider>(true);
            for (int colliderIndex = 0; colliderIndex < colliders.Length; colliderIndex++) if (colliders[colliderIndex] != null) colliders[colliderIndex].enabled = false;

            // Last, once it sits where it will be seen: the crop is by height in this window.
            if (OutsideInPortals.IsDriftSillOnly(instance.Config.ExteriorShellPrefabName, apertureIndex)) OutsideInPortals.CropLedgeDriftToSill(copy, pane);

            copy.SetActive(false);
            copies.Add(copy);
            bases.Add(copy.transform.position);
            PerfProbe.Step("recess-drift-finish", stepStart);
        }

        internal static void ReportLiftedWindowSnow(SeamlessInteriorInstance instance)
        {
            if (s_OutsideInLiftedSnowCount > 0 && ModLogger.IsVerbose)
                ModLogger.Info($"[OUTSIDE-IN] {instance.Config.ResolvedInstanceId}: {s_OutsideInLiftedSnowCount} windows' snow was part of the frame's own mesh in the room and was lifted out of it and set on the outside ({s_OutsideInLiftedBarCount} of them with snow on the center bar too).");
        }

        // ─── THE BAR CAPS ───

        internal static void BuildOutsideInBarCaps()
        {
            DestroyOutsideInBarCaps();

            // The shell's wall mesh in world space, read once for all its windows (cached by TryGetShellWorldMesh).
            Vector3[] shellWorld; int[] shellTriangles;
            TryGetShellWorldMesh(OutsideInPortals.s_OutsideInInstance, out shellWorld, out shellTriangles);

            for (int apertureIndex = 0; apertureIndex < OutsideInPortals.s_OutsideInApertures.Count; apertureIndex++)
            {
                OutsideInPortals.s_OutsideInBarCaps.Add(null);
                OutsideInPortals.s_OutsideInBarFront.Add(0f);
                if (!OutsideInPortals.s_OutsideInApertures[apertureIndex].Paired || OutsideInPortals.s_OutsideInApertures[apertureIndex].Pretend || apertureIndex >= OutsideInPortals.s_OutsideInApertureOpenings.Count) continue;

                var opening = OutsideInPortals.s_OutsideInApertureOpenings[apertureIndex];
                if (opening.PaneRoot == null) continue;

                // The frame, found the way WindowOpenings.cs finds it, and only if it can be read.
                MeshFilter frame = null;
                var filters = opening.PaneRoot.GetComponentsInChildren<MeshFilter>(true);
                for (int innerIndex = 0; innerIndex < filters.Length; innerIndex++)
                {
                    if (filters[innerIndex] == null || filters[innerIndex].sharedMesh == null) continue;
                    if (!filters[innerIndex].gameObject.name.EndsWith("_LOD0") || !filters[innerIndex].sharedMesh.isReadable) continue;
                    frame = filters[innerIndex];
                    break;
                }
                if (frame == null) continue;
                var frameRenderer = frame.GetComponent<MeshRenderer>();
                if (frameRenderer == null || frameRenderer.sharedMaterial == null) continue;

                MeasureRoomBar(frame, opening, out float low, out float high, out float left, out float rightMost, out float front, out int faces);
                // A bar has a top AND an underside. One height alone is a shelf or a sill.
                if (faces < 2 || high - low < 0.01f || high - low > 0.2f) continue;

                // Sized from the shell's bar, not the interior's: the portal lines the two windows up glass centre to glass centre, so the shell bar's heights carry across.
                float shellLow, shellHigh;
                if (TryMeasureShellBar(OutsideInPortals.s_OutsideInApertures[apertureIndex], shellTriangles, shellWorld, out shellLow, out shellHigh))
                {
                    // The bar itself is brought to the same heights, using a private copy of the frame mesh that is given back on return; the game's shared mesh is never written to.
                    float wantedLow = shellLow + OutsideInPortals.OUTSIDE_IN_BAR_UNDERSIDE_OVER_SHELL;
                    float wantedHigh = shellHigh - OutsideInPortals.OUTSIDE_IN_BAR_TOP_UNDER_SHELL;
                    if (wantedHigh - wantedLow > 0.01f)
                    {
                        ResizeInteriorBar(frame, opening, low, high, wantedLow, wantedHigh);
                        low = wantedLow;
                        high = wantedHigh;
                    }
                }

                CreateBarCap(opening, left, low, high, rightMost, apertureIndex, frameRenderer, front);
            }

            OutsideInPortals.s_OutsideInBarCapsApplied = float.NaN;
            ApplyOutsideInBarCaps();
            HideRoomFramesFromOutside();
        }

        // The extents of the room frame's middle bar, from its long level faces.
        private static void MeasureRoomBar(MeshFilter frame, InteriorWindowOpening opening, out float low, out float high, out float left, out float rightMost, out float front, out int faces)
        {
            // The bar's top and underside: faces looking up or down, strictly inside the glass's height and running most of the way across the opening.
            Vector3[] vertices = frame.sharedMesh.vertices;
            int[] triangles = frame.sharedMesh.triangles;
            Transform frameTransform = frame.transform;
            float insideHeight = opening.Height * 0.5f - 0.05f;
            low = float.MaxValue; high = float.MinValue; left = float.MaxValue; rightMost = float.MinValue; front = float.MinValue;
            faces = 0;
            for (int triangleStart = 0; triangleStart + 2 < triangles.Length; triangleStart += 3)
            {
                Vector3 firstCorner = frameTransform.TransformPoint(vertices[triangles[triangleStart]]) - opening.GlassCenter;
                Vector3 secondCorner = frameTransform.TransformPoint(vertices[triangles[triangleStart + 1]]) - opening.GlassCenter;
                Vector3 thirdCorner = frameTransform.TransformPoint(vertices[triangles[triangleStart + 2]]) - opening.GlassCenter;

                Vector3 normal = Vector3.Cross(secondCorner - firstCorner, thirdCorner - firstCorner);
                if (normal.sqrMagnitude < 1e-10f) continue;
                if (Mathf.Abs(Vector3.Dot(normal.normalized, opening.Up)) < 0.7f) continue;

                float height = Vector3.Dot(firstCorner + secondCorner + thirdCorner, opening.Up) / 3f;
                if (Mathf.Abs(height) > insideHeight) continue;

                float longest = Mathf.Max((firstCorner - secondCorner).magnitude, Mathf.Max((secondCorner - thirdCorner).magnitude, (firstCorner - thirdCorner).magnitude));
                if (longest < opening.Width * 0.5f) continue;

                faces++;
                if (height < low) low = height;
                if (height > high) high = height;
                for (int cornerIndex = 0; cornerIndex < 3; cornerIndex++)
                {
                    Vector3 corner = cornerIndex == 0 ? firstCorner : cornerIndex == 1 ? secondCorner : thirdCorner;
                    float across = Vector3.Dot(corner, opening.Right), depth = Vector3.Dot(corner, opening.Outward);
                    if (across < left) left = across;
                    if (across > rightMost) rightMost = across;
                    if (depth > front) front = depth;
                }
            }
        }

        // Makes the flat cap that closes the bar's front as seen from outside.
        private static void CreateBarCap(InteriorWindowOpening opening, float left, float low, float high, float rightMost, int apertureIndex, MeshRenderer frameRenderer, float front)
        {
            var mesh = new Mesh();
            mesh.name = "SeamlessInteriors_BarCapMesh";
            mesh.vertices = new Vector3[]
            {
                opening.Right * left + opening.Up * low, opening.Right * left + opening.Up * high,
                opening.Right * rightMost + opening.Up * high, opening.Right * rightMost + opening.Up * low
            };
            // The frame's wood, run along the bar at the scale the bar's own height gives it.
            float verticalSpan = (high - low) / Mathf.Max(rightMost - left, 0.01f);
            mesh.uv = new Vector2[] { new Vector2(0f, 0f), new Vector2(0f, verticalSpan), new Vector2(1f, verticalSpan), new Vector2(1f, 0f) };
            mesh.normals = new Vector3[] { opening.Outward, opening.Outward, opening.Outward, opening.Outward };
            // Both windings. From the room it is hidden behind the bar's own room-side face.
            mesh.triangles = new int[] { 0, 1, 2, 0, 2, 3, 0, 2, 1, 0, 3, 2 };
            mesh.RecalculateBounds();

            var cap = new GameObject("SeamlessInteriors_BarCap_" + apertureIndex);
            cap.layer = OutsideInBuildings.s_OutsideIn.Layer;
            cap.AddComponent<MeshFilter>().sharedMesh = mesh;
            var capRenderer = cap.AddComponent<MeshRenderer>();
            capRenderer.sharedMaterial = frameRenderer.sharedMaterial;
            capRenderer.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;

            OutsideInPortals.s_OutsideInBarCaps[apertureIndex] = cap;
            OutsideInPortals.s_OutsideInBarFront[apertureIndex] = front;
        }

        // A room whose window frames are not shown from outside: a private copy of the named object's mesh loses the triangles inside a box round each paired window; the game's own mesh is given back on the way in.
        private const float ROOM_FRAME_HIDDEN_PAST_GLASS = 0.17f;

        private const float ROOM_FRAME_HIDDEN_DEPTH = 0.08f;

        private static void HideRoomFramesFromOutside()
        {
            if (OutsideInPortals.s_OutsideInInstance == null || OutsideInPortals.s_OutsideInInstance.Config == null || OutsideInPortals.s_OutsideInInstance.MasterInterior == null) return;
            BuildingWindowOverride byHand;
            if (!BuildingWindowOverrides.TryGetBuildingWindowOverride(OutsideInPortals.s_OutsideInInstance.Config.ExteriorShellPrefabName, out byHand)) return;
            if (string.IsNullOrEmpty(byHand.RoomFramesHiddenFromOutside)) return;

            MeshFilter frames = null;
            var filters = OutsideInPortals.s_OutsideInInstance.MasterInterior.GetComponentsInChildren<MeshFilter>(true);
            for (int index = 0; index < filters.Length && frames == null; index++)
                if (filters[index] != null && filters[index].gameObject.name == byHand.RoomFramesHiddenFromOutside) frames = filters[index];

            string instanceId = OutsideInPortals.s_OutsideInInstance.Config.ResolvedInstanceId;
            if (frames == null || frames.sharedMesh == null || !frames.sharedMesh.isReadable)
            {
                ModLogger.Warning($"[OUTSIDE-IN] {instanceId}: the room's window frames '{byHand.RoomFramesHiddenFromOutside}' {(frames == null ? "were not found" : "cannot be read")}; they stay in the view from outside.");
                return;
            }
            if (OutsideInPortals.s_OutsideInResizedFrames.Contains(frames)) return;

            Mesh original = frames.sharedMesh;
            Vector3[] vertices = original.vertices;
            Transform framesTransform = frames.transform;
            var world = new Vector3[vertices.Length];
            for (int vertexIndex = 0; vertexIndex < vertices.Length; vertexIndex++) world[vertexIndex] = framesTransform.TransformPoint(vertices[vertexIndex]);

            var byWindow = new bool[vertices.Length];
            int windows = 0;
            for (int apertureIndex = 0; apertureIndex < OutsideInPortals.s_OutsideInApertures.Count && apertureIndex < OutsideInPortals.s_OutsideInApertureOpenings.Count; apertureIndex++)
            {
                if (!OutsideInPortals.s_OutsideInApertures[apertureIndex].Paired || OutsideInPortals.s_OutsideInApertures[apertureIndex].Pretend) continue;
                var opening = OutsideInPortals.s_OutsideInApertureOpenings[apertureIndex];
                if (opening.PaneRoot == null) continue;
                float halfWidth = (opening.GlassWidth > 0.01f ? opening.GlassWidth : opening.Width) * 0.5f + ROOM_FRAME_HIDDEN_PAST_GLASS;
                float halfHeight = (opening.GlassHeight > 0.01f ? opening.GlassHeight : opening.Height) * 0.5f + ROOM_FRAME_HIDDEN_PAST_GLASS;
                windows++;
                for (int vertexIndex = 0; vertexIndex < world.Length; vertexIndex++)
                {
                    if (byWindow[vertexIndex]) continue;
                    Vector3 offset = world[vertexIndex] - opening.GlassCenter;
                    if (Mathf.Abs(Vector3.Dot(offset, opening.Outward)) > ROOM_FRAME_HIDDEN_DEPTH) continue;
                    if (Mathf.Abs(Vector3.Dot(offset, opening.Right)) > halfWidth) continue;
                    if (Mathf.Abs(Vector3.Dot(offset, opening.Up)) > halfHeight) continue;
                    byWindow[vertexIndex] = true;
                }
            }
            if (windows == 0) return;

            Mesh copy = Object.Instantiate(original);
            copy.name = "SeamlessInteriors_FramesHiddenFromOutside_" + original.name;
            int hidden = 0, kept = 0;
            var keep = new List<int>();
            for (int deepIndex = 0; deepIndex < original.subMeshCount; deepIndex++)
            {
                int[] triangles = original.GetTriangles(deepIndex);
                keep.Clear();
                for (int triangleStart = 0; triangleStart + 2 < triangles.Length; triangleStart += 3)
                {
                    if (byWindow[triangles[triangleStart]] && byWindow[triangles[triangleStart + 1]] && byWindow[triangles[triangleStart + 2]]) { hidden++; continue; }
                    keep.Add(triangles[triangleStart]); keep.Add(triangles[triangleStart + 1]); keep.Add(triangles[triangleStart + 2]);
                    kept++;
                }
                copy.SetTriangles(keep.ToArray(), deepIndex);
            }
            if (hidden == 0) { Object.Destroy(copy); return; }

            frames.sharedMesh = copy;
            OutsideInPortals.s_OutsideInResizedFrames.Add(frames);
            OutsideInPortals.s_OutsideInResizedFrameOriginals.Add(original);

            if (ModLogger.IsVerbose)
                ModLogger.Info($"[OUTSIDE-IN] {instanceId}: the room's own window frames are left out of the view from outside: {hidden} triangles hidden round {windows} windows, {kept} kept. The game's own mesh comes back on the way in.");
        }

        // Moves every frame vertex at the bar's top or underside height to the shell bar's heights; nothing else in a window frame stands at those heights.
        private static void ResizeInteriorBar(MeshFilter frame, InteriorWindowOpening opening,
                                              float low, float high, float wantedLow, float wantedHigh)
        {
            const float SAME_HEIGHT = 0.003f;
            const float WORTH_MOVING = 0.0005f;
            bool moveTop = Mathf.Abs(wantedHigh - high) > WORTH_MOVING;
            bool moveUnderside = Mathf.Abs(wantedLow - low) > WORTH_MOVING;
            if (!moveTop && !moveUnderside) return;
            if (OutsideInPortals.s_OutsideInResizedFrames.Contains(frame)) return;

            Mesh original = frame.sharedMesh;
            Mesh copy = Object.Instantiate(original);
            copy.name = "SeamlessInteriors_ResizedFrame_" + original.name;

            Transform frameTransform = frame.transform;
            Vector3 topShift = frameTransform.InverseTransformVector(opening.Up * (wantedHigh - high));
            Vector3 undersideShift = frameTransform.InverseTransformVector(opening.Up * (wantedLow - low));

            Vector3[] vertices = copy.vertices;
            int moved = 0;
            for (int index = 0; index < vertices.Length; index++)
            {
                float height = Vector3.Dot(frameTransform.TransformPoint(vertices[index]) - opening.GlassCenter, opening.Up);
                if (moveTop && Mathf.Abs(height - high) < SAME_HEIGHT) { vertices[index] += topShift; moved++; }
                else if (moveUnderside && Mathf.Abs(height - low) < SAME_HEIGHT) { vertices[index] += undersideShift; moved++; }
            }
            if (moved == 0) { Object.Destroy(copy); return; }

            copy.vertices = vertices;
            copy.RecalculateBounds();
            frame.sharedMesh = copy;
            OutsideInPortals.s_OutsideInResizedFrames.Add(frame);
            OutsideInPortals.s_OutsideInResizedFrameOriginals.Add(original);
        }

        // The shell's own horizontal bar across one window: the heights of its top and underside
        // relative to the pane center. Same test as for the interior's bar, in the shell's frame.
        [System.Runtime.CompilerServices.MethodImpl(CoverLayers.CoverOptimised)]

        internal static bool TryMeasureShellBar(ShellAperture pane, int[] triangles, Vector3[] shellWorld, out float low, out float high)
        {
            low = float.MaxValue;
            high = float.MinValue;
            if (triangles == null || shellWorld == null) return false;

            // Searched inside the pane as measured, not as set by hand, so a hand-enlarged pane does not take in the frame's sill and head faces; heights are still returned from pane.Center.
            float measuredWidth = pane.BaseWidth > 0f ? pane.BaseWidth : pane.Width;
            float measuredHeight = pane.BaseHeight > 0f ? pane.BaseHeight : pane.Height;
            Vector3 toMeasured = pane.BaseHeight > 0f ? pane.BaseCenter - pane.Center : Vector3.zero;
            float measuredAcross = Vector3.Dot(toMeasured, pane.Right), measuredUp = Vector3.Dot(toMeasured, pane.Up);

            float insideHeight = measuredHeight * 0.5f - 0.05f;
            int faces = 0;
            for (int triangleStart = 0; triangleStart + 2 < triangles.Length; triangleStart += 3)
            {
                Vector3 firstCorner = shellWorld[triangles[triangleStart]] - pane.Center;
                Vector3 secondCorner = shellWorld[triangles[triangleStart + 1]] - pane.Center;
                Vector3 thirdCorner = shellWorld[triangles[triangleStart + 2]] - pane.Center;

                Vector3 middle = (firstCorner + secondCorner + thirdCorner) / 3f;
                if (Mathf.Abs(Vector3.Dot(middle, pane.Outward)) > 0.1f) continue;
                if (Mathf.Abs(Vector3.Dot(middle, pane.Right) - measuredAcross) > measuredWidth * 0.5f) continue;
                float height = Vector3.Dot(middle, pane.Up);
                if (Mathf.Abs(height - measuredUp) > insideHeight) continue;

                Vector3 normal = Vector3.Cross(secondCorner - firstCorner, thirdCorner - firstCorner);
                if (normal.sqrMagnitude < 1e-10f) continue;
                if (Mathf.Abs(Vector3.Dot(normal.normalized, pane.Up)) < 0.7f) continue;

                float longest = Mathf.Max((firstCorner - secondCorner).magnitude, Mathf.Max((secondCorner - thirdCorner).magnitude, (firstCorner - thirdCorner).magnitude));
                if (longest < measuredWidth * 0.5f) continue;

                faces++;
                if (height < low) low = height;
                if (height > high) high = height;
            }
            return faces >= 2 && high - low >= 0.01f && high - low <= 0.2f;
        }

        // Stands each cap at its bar's own front, or just inside the view's start plane when that is
        // further in. Cheap when neither dial has moved.
        internal static void ApplyOutsideInBarCaps()
        {
            float key = Mathf.Max(OutsideInPortals.OutsideInWindowRecess, 0f);
            if (key == OutsideInPortals.s_OutsideInBarCapsApplied) return;
            OutsideInPortals.s_OutsideInBarCapsApplied = key;

            for (int apertureIndex = 0; apertureIndex < OutsideInPortals.s_OutsideInBarCaps.Count; apertureIndex++)
            {
                var cap = OutsideInPortals.s_OutsideInBarCaps[apertureIndex];
                if (cap == null || apertureIndex >= OutsideInPortals.s_OutsideInApertureOpenings.Count) continue;
                var opening = OutsideInPortals.s_OutsideInApertureOpenings[apertureIndex];

                float viewStart = Vector3.Dot(opening.PortalCenter - opening.GlassCenter, opening.Outward) - key;
                float depth = Mathf.Min(OutsideInPortals.s_OutsideInBarFront[apertureIndex], viewStart - OutsideInPortals.OUTSIDE_IN_BAR_CAP_INSIDE_VIEW);
                cap.transform.position = opening.GlassCenter + opening.Outward * depth;
            }
        }

        internal static void DestroyOutsideInBarCaps()
        {
            for (int index = 0; index < OutsideInPortals.s_OutsideInBarCaps.Count; index++)
            {
                var cap = OutsideInPortals.s_OutsideInBarCaps[index];
                if (cap == null) continue;
                var filter = cap.GetComponent<MeshFilter>();
                if (filter != null && filter.sharedMesh != null) Object.Destroy(filter.sharedMesh);
                Object.Destroy(cap);
            }
            OutsideInPortals.s_OutsideInBarCaps.Clear();
            OutsideInPortals.s_OutsideInBarFront.Clear();

            // Each frame gets the game's own mesh back, so from inside the room nothing has changed.
            for (int index = 0; index < OutsideInPortals.s_OutsideInResizedFrames.Count && index < OutsideInPortals.s_OutsideInResizedFrameOriginals.Count; index++)
            {
                var frame = OutsideInPortals.s_OutsideInResizedFrames[index];
                if (frame == null) continue;
                Mesh copy = frame.sharedMesh;
                frame.sharedMesh = OutsideInPortals.s_OutsideInResizedFrameOriginals[index];
                if (copy != null && copy != OutsideInPortals.s_OutsideInResizedFrameOriginals[index]) Object.Destroy(copy);
            }
            OutsideInPortals.s_OutsideInResizedFrames.Clear();
            OutsideInPortals.s_OutsideInResizedFrameOriginals.Clear();
        }

        // Where a drift stands comes from the window's own shape: 2 mm behind the bar's front (or the frame's face when there is no bar) and 1 cm past the glass each side.
        internal const float OUTSIDE_IN_DRIFT_BEHIND_RELIEF = 0.002f;

        internal const float OUTSIDE_IN_DRIFT_PAST_GLASS = 0.01f;

        // An object's extent along one world direction, measured from an origin: every mesh's local
        // bounds, corner by corner, through its transform. Not Renderer.bounds; see the fit above.
        private static void MeasureAlong(GameObject gameObject, Vector3 origin, Vector3 axis, out float lowerBound, out float upperBound)
        {
            lowerBound = float.MaxValue; upperBound = float.MinValue;
            var filters = gameObject.GetComponentsInChildren<MeshFilter>(true);
            for (int index = 0; index < filters.Length; index++)
            {
                var filter = filters[index];
                if (filter == null || filter.sharedMesh == null) continue;
                Bounds meshBounds = filter.sharedMesh.bounds;
                for (int cornerIndex = 0; cornerIndex < 8; cornerIndex++)
                {
                    Vector3 corner = meshBounds.center + new Vector3(((cornerIndex & 1) == 0 ? 1f : -1f) * meshBounds.extents.x,
                                                            ((cornerIndex & 2) == 0 ? 1f : -1f) * meshBounds.extents.y,
                                                            ((cornerIndex & 4) == 0 ? 1f : -1f) * meshBounds.extents.z);
                    float distanceAlongAxis = Vector3.Dot(filter.transform.TransformPoint(corner) - origin, axis);
                    if (distanceAlongAxis < lowerBound) lowerBound = distanceAlongAxis;
                    if (distanceAlongAxis > upperBound) upperBound = distanceAlongAxis;
                }
            }
            if (lowerBound > upperBound) { lowerBound = 0f; upperBound = 0f; }
        }

        // A building that does not stand true: the tilt is the rotation carrying world up onto the wall mesh's own up (no turn about the vertical), applied to the frame the apertures are built in; an unrelated up is ignored with a log line.
        private const float SHELL_TILT_WORTH_HAVING_DEGREES = 0.05f;

        private const float SHELL_TILT_BELIEVABLE_DEGREES = 10f;

        internal static bool TryGetShellTilt(SeamlessInteriorInstance instance, out Quaternion tilt, out float degrees)
        {
            tilt = Quaternion.identity; degrees = 0f;
            if (instance == null || instance.ExteriorShell == null) return false;

            Mesh best = null; Transform bestTransform = null;
            var filters = instance.ExteriorShell.GetComponentsInChildren<MeshFilter>(true);
            for (int index = 0; index < filters.Length; index++)
            {
                var meshFilter = filters[index];
                if (meshFilter == null || meshFilter.sharedMesh == null) continue;
                if (best != null && meshFilter.sharedMesh.vertexCount <= best.vertexCount) continue;
                var meshRenderer = meshFilter.GetComponent<MeshRenderer>();
                if (meshRenderer == null) continue;
                bool carriesGlass = false;
                Material[] materials = meshRenderer.sharedMaterials;
                for (int deepIndex = 0; deepIndex < materials.Length && !carriesGlass; deepIndex++)
                    if (materials[deepIndex] != null && (materials[deepIndex] == OutsideInPortals.s_OutsideInHiddenPaneMaterial
                        || ShellWindows.IsShellGlassMaterial(materials[deepIndex]))) carriesGlass = true;
                if (!carriesGlass) continue;
                best = meshFilter.sharedMesh; bestTransform = meshFilter.transform;
            }
            if (bestTransform == null) return false;

            degrees = Vector3.Angle(Vector3.up, bestTransform.up);
            if (degrees < SHELL_TILT_WORTH_HAVING_DEGREES) { degrees = 0f; return false; }
            if (degrees > SHELL_TILT_BELIEVABLE_DEGREES)
            {
                ModLogger.Warning($"[OUTSIDE-IN] {instance.Config.ResolvedInstanceId}: the wall mesh's own 'up' is {degrees:F1} degrees from the world's; that is not a tilt (the asset was made lying down), ignored.");
                degrees = 0f;
                return false;
            }

            tilt = Quaternion.FromToRotation(Vector3.up, bestTransform.up);
            return true;
        }

        // Where the eye stands in the room for a viewer outside: its place is read along the building's axes (tipped if the building is) and set down along the room's axes at the paired interior pane.
        internal static Vector3 CarryEyeIntoRoom(ShellAperture pane, Vector3 eye)
        {
            Vector3 fromPane = eye - pane.Center;
            return pane.Center + pane.Delta
                 + pane.RoomRight * Vector3.Dot(fromPane, pane.Right)
                 + Vector3.up * Vector3.Dot(fromPane, pane.Up)
                 + pane.RoomOutward * Vector3.Dot(fromPane, pane.Outward);
        }

        private static readonly Dictionary<int, ShellWorldMesh> s_ShellWorldMeshes = new Dictionary<int, ShellWorldMesh>();

        // Called when a region unloads: its shells are gone.
        internal static void ForgetShellWorldMeshes()
        {
            s_ShellWorldMeshes.Clear();
        }

        // The shell's most detailed readable wall mesh, in world space. The arrays are shared: callers only read them.
        internal static bool TryGetShellWorldMesh(SeamlessInteriorInstance instance, out Vector3[] world, out int[] triangles)
        {
            world = null; triangles = null;
            if (instance == null || instance.ExteriorShell == null) return false;

            Mesh best = null; Transform bestTransform = null;
            var filters = instance.ExteriorShell.GetComponentsInChildren<MeshFilter>(true);
            for (int index = 0; index < filters.Length; index++)
            {
                var meshFilter = filters[index];
                if (meshFilter == null || meshFilter.sharedMesh == null || !meshFilter.sharedMesh.isReadable) continue;
                if (best != null && meshFilter.sharedMesh.vertexCount <= best.vertexCount) continue;
                var meshRenderer = meshFilter.GetComponent<MeshRenderer>();
                if (meshRenderer == null) continue;
                bool carriesGlass = false;
                Material[] materials = meshRenderer.sharedMaterials;
                for (int deepIndex = 0; deepIndex < materials.Length && !carriesGlass; deepIndex++)
                    if (materials[deepIndex] != null && (materials[deepIndex] == OutsideInPortals.s_OutsideInHiddenPaneMaterial
                        || ShellWindows.IsShellGlassMaterial(materials[deepIndex]))) carriesGlass = true;
                if (!carriesGlass) continue;
                best = meshFilter.sharedMesh; bestTransform = meshFilter.transform;
            }
            if (best == null) return false;

            int shellKey = instance.ExteriorShell.GetInstanceID();
            Matrix4x4 localToWorld = bestTransform.localToWorldMatrix;
            ShellWorldMesh cached;
            if (s_ShellWorldMeshes.TryGetValue(shellKey, out cached) && NoGarbageMath.SameObject(cached.Source, best) && cached.LocalToWorld == localToWorld)
            {
                world = cached.World; triangles = cached.Triangles;
                return true;
            }

            Vector3[] local = best.vertices;
            world = new Vector3[local.Length];
            for (int index = 0; index < local.Length; index++) world[index] = NoGarbageMath.MulPoint(localToWorld, local[index]);
            triangles = best.triangles;
            s_ShellWorldMeshes[shellKey] = new ShellWorldMesh { Source = best, LocalToWorld = localToWorld, World = world, Triangles = triangles };
            return true;
        }

        // The drift stands on the glass's bottom edge, raised by this share of the window's sill lip so windows with a rising sill sit right; a by-eye value with a measured lip under it.
        internal const float OUTSIDE_IN_DRIFT_RISES_BY_SHARE_OF_SILL_LIP = 0.45f;

        // The mean height, above the glass's bottom edge, of the shell's upward-looking faces that
        // lie under the pane's width, within 3 cm outside the glass and no more than 3 cm up.
        internal static bool TryMeasureSillLip(ShellAperture pane, Vector4 glass, Vector3[] world, int[] triangles, out float lip)
        {
            lip = 0f;
            if (world == null || triangles == null) return false;

            float total = 0f; int faces = 0;
            for (int triangleStart = 0; triangleStart + 2 < triangles.Length; triangleStart += 3)
            {
                Vector3 firstCorner = world[triangles[triangleStart]] - pane.Center, secondCorner = world[triangles[triangleStart + 1]] - pane.Center, thirdCorner = world[triangles[triangleStart + 2]] - pane.Center;
                Vector3 normal = Vector3.Cross(secondCorner - firstCorner, thirdCorner - firstCorner);
                if (normal.sqrMagnitude < 1e-10f || Vector3.Dot(normal.normalized, pane.Up) < 0.7f) continue;

                Vector3 middle = (firstCorner + secondCorner + thirdCorner) / 3f;
                float proud = Vector3.Dot(middle, pane.Outward);
                if (proud < 0f || proud > 0.03f) continue;
                float across = Vector3.Dot(middle, pane.Right);
                if (across < glass.x || across > glass.y) continue;
                float aboveBottom = Vector3.Dot(middle, pane.Up) - glass.z;
                if (aboveBottom < -0.005f || aboveBottom > 0.03f) continue;

                total += aboveBottom; faces++;
            }

            if (faces == 0) return false;
            lip = total / faces;
            return true;
        }

        // How far proud of the glass the thing a drift must stay behind stands: the front of the window's horizontal bar, otherwise the nearest face of its frame.
        [System.Runtime.CompilerServices.MethodImpl(CoverLayers.CoverOptimised)]
        internal static bool TryMeasureWindowRelief(ShellAperture pane, Vector4 glass, Vector3[] world, int[] triangles, out float relief)
        {
            relief = 0f;
            if (world == null || triangles == null) return false;

            // Which faces are the bar's: the outward faces between the bar's top and underside heights, so a flush shutter's big triangles do not count; a window with no bar or no front face is measured as before.
            float barLow, barHigh;
            bool barKnown = TryMeasureShellBar(pane, triangles, world, out barLow, out barHigh);
            float onBarSum = 0f; int onBarFaces = 0;

            float barSum = 0f; int barFaces = 0; float frameNearest = float.MaxValue;
            float glassHalfHeight = (glass.w - glass.z) * 0.5f, glassMidUp = (glass.w + glass.z) * 0.5f;
            float glassWidth = glass.y - glass.x;

            for (int triangleStart = 0; triangleStart + 2 < triangles.Length; triangleStart += 3)
            {
                Vector3 firstCorner = world[triangles[triangleStart]] - pane.Center, secondCorner = world[triangles[triangleStart + 1]] - pane.Center, thirdCorner = world[triangles[triangleStart + 2]] - pane.Center;
                Vector3 normal = Vector3.Cross(secondCorner - firstCorner, thirdCorner - firstCorner);
                if (normal.sqrMagnitude < 1e-10f || Vector3.Dot(normal.normalized, pane.Outward) < 0.7f) continue;

                Vector3 middle = (firstCorner + secondCorner + thirdCorner) / 3f;
                float proud = Vector3.Dot(middle, pane.Outward);
                if (proud < 0.003f || proud > 0.12f) continue;

                float across = Vector3.Dot(middle, pane.Right), upward = Vector3.Dot(middle, pane.Up);
                if (across < glass.x - 0.06f || across > glass.y + 0.06f) continue;
                if (upward < glass.z - 0.06f || upward > glass.w + 0.06f) continue;

                float longest = Mathf.Max((firstCorner - secondCorner).magnitude, Mathf.Max((secondCorner - thirdCorner).magnitude, (firstCorner - thirdCorner).magnitude));
                bool insideHeight = Mathf.Abs(upward - glassMidUp) < glassHalfHeight - 0.05f;
                bool insideWidth = across > glass.x + 0.03f && across < glass.y - 0.03f;

                if (insideHeight && insideWidth && longest >= glassWidth * 0.3f)
                {
                    barSum += proud; barFaces++;
                    if (barKnown && upward > barLow - 0.005f && upward < barHigh + 0.005f) { onBarSum += proud; onBarFaces++; }
                }
                else if (!insideHeight || !insideWidth) { if (proud < frameNearest) frameNearest = proud; }
            }

            if (onBarFaces > 0) { relief = onBarSum / onBarFaces; return true; }
            if (barFaces > 0) { relief = barSum / barFaces; return true; }
            if (frameNearest < float.MaxValue) { relief = frameNearest; return true; }
            return false;
        }

        // Brings everything that depends on the recess to the dial's current value. Cheap when the
        // value has not moved, which is every frame except while it is being dragged.
        internal static void ApplyOutsideInRecess(SeamlessInteriorInstance instance)
        {
            float recess = Mathf.Max(OutsideInPortals.OutsideInWindowRecess, 0f);
            float driftOffset = OutsideInPortals.OutsideInDriftOffset;
            // The overlap changes the drifts' SIZE, not just where they stand, so they are rebuilt.
            // Eight small copies, and only on the frames the dial is being dragged.
            float driftOverlap = OutsideInPortals.OutsideInDriftOverlap;
            if (driftOverlap != OutsideInPortals.s_OutsideInAppliedDriftOverlap)
            {
                bool first = float.IsNaN(OutsideInPortals.s_OutsideInAppliedDriftOverlap);
                OutsideInPortals.s_OutsideInAppliedDriftOverlap = driftOverlap;
                if (!first) { BuildOutsideInRecessObjects(instance); OutsideInPortals.s_OutsideInAppliedRecess = -1f; }
            }

            if (recess == OutsideInPortals.s_OutsideInAppliedRecess && driftOffset == OutsideInPortals.s_OutsideInAppliedDriftOffset) return;
            OutsideInPortals.s_OutsideInAppliedRecess = recess;
            OutsideInPortals.s_OutsideInAppliedDriftOffset = driftOffset;

            // The shell's painted panes stay hidden for as long as outside-in holds the building,
            // whatever the slider says, including zero. One path, no special case.
            if (!OutsideInPortals.s_OutsideInShellPanesHidden) HideShellPanes(instance);

            for (int apertureIndex = 0; apertureIndex < OutsideInPortals.s_OutsideInApertures.Count; apertureIndex++)
            {
                Vector3 outward = OutsideInPortals.s_OutsideInApertures[apertureIndex].Outward;

                if (apertureIndex < OutsideInPortals.s_OutsideInBackings.Count && OutsideInPortals.s_OutsideInBackings[apertureIndex] != null)
                {
                    OutsideInPortals.s_OutsideInBackings[apertureIndex].transform.position = -outward * (recess - OutsideInPortals.s_OutsideInApertures[apertureIndex].Toward + OutsideInPortals.OUTSIDE_IN_BACKING_BEHIND_QUAD);
                    bool backingOn = OutsideInBuildings.s_OutsideIn.CamerasOn && OutsideInBuildings.s_OutsideIn.Level >= 1f;
                    if (OutsideInPortals.s_OutsideInBackings[apertureIndex].activeSelf != backingOn) OutsideInPortals.s_OutsideInBackings[apertureIndex].SetActive(backingOn);
                }

                // A FIXED gap in front of the portal. This is the constant the stack is built round.
                if (apertureIndex < OutsideInPortals.s_OutsideInFrostOverlays.Count && OutsideInPortals.s_OutsideInFrostOverlays[apertureIndex] != null)
                    OutsideInPortals.s_OutsideInFrostOverlays[apertureIndex].transform.position = -outward * (recess - OutsideInPortals.s_OutsideInApertures[apertureIndex].Toward - OutsideInPortals.OUTSIDE_IN_FROST_PROUD_OF_QUAD);

                if (apertureIndex < OutsideInPortals.s_OutsideInLedgeDrifts.Count && OutsideInPortals.s_OutsideInLedgeDrifts[apertureIndex] != null)
                    for (int deepIndex = 0; deepIndex < OutsideInPortals.s_OutsideInLedgeDrifts[apertureIndex].Count; deepIndex++)
                        if (OutsideInPortals.s_OutsideInLedgeDrifts[apertureIndex][deepIndex] != null)
                            OutsideInPortals.s_OutsideInLedgeDrifts[apertureIndex][deepIndex].transform.position = OutsideInPortals.s_OutsideInLedgeDriftBase[apertureIndex][deepIndex] - outward * (recess - driftOffset);
            }
        }

        private static void HideShellPanes(SeamlessInteriorInstance instance)
        {
            if (OutsideInPortals.s_OutsideInShellPanesHidden || instance == null || instance.ExteriorShell == null) return;

            Shader shader = Shader.Find(OutsideInPortals.OUTSIDE_IN_FROST_SHADER);
            if (shader == null) return;

            // Fully transparent. There is no way to switch off one submesh of a renderer, and the
            // panes share theirs with the walls, the door and the roof.
            OutsideInPortals.s_OutsideInHiddenPaneMaterial = new Material(shader);
            OutsideInPortals.s_OutsideInHiddenPaneMaterial.name = "SeamlessInteriors_HiddenPane";
            OutsideInPortals.s_OutsideInHiddenPaneMaterial.color = new Color(0f, 0f, 0f, 0f);

            string shellName = instance.Config != null ? instance.Config.ExteriorShellPrefabName : null;
            bool anyLeftAlone = false;
            for (int apertureIndex = 0; apertureIndex < OutsideInPortals.s_OutsideInApertures.Count && !anyLeftAlone; apertureIndex++) anyLeftAlone = WindowFitReader.IsLeftAloneAt(shellName, apertureIndex);

            var shellRenderers = instance.ExteriorShell.GetComponentsInChildren<MeshRenderer>(true);
            for (int index = 0; index < shellRenderers.Length; index++)
            {
                var renderer = shellRenderers[index];
                if (renderer == null) continue;

                Material[] current = renderer.sharedMaterials;
                Material[] swapped = null;
                Mesh savedMesh = null, splitMesh = null;
                for (int deepIndex = 0; deepIndex < current.Length; deepIndex++)
                {
                    if (current[deepIndex] == null) continue;
                    if (!ShellWindows.IsShellGlassMaterial(current[deepIndex])) continue;
                    if (swapped == null) swapped = (Material[])current.Clone();
                    swapped[deepIndex] = OutsideInPortals.s_OutsideInHiddenPaneMaterial;

                    // A window left alone is skipped completely and its glass is never hidden (see SplitLeftAloneGlass); one glass submesh per renderer is split, a second keeps the plain swap.
                    if (!anyLeftAlone || splitMesh != null) continue;
                    var filter = renderer.GetComponent<MeshFilter>();
                    if (filter == null) continue;
                    splitMesh = SplitLeftAloneGlass(shellName, filter.sharedMesh, renderer.transform, deepIndex);
                    if (splitMesh == null) continue;
                    savedMesh = filter.sharedMesh;
                    filter.sharedMesh = splitMesh;
                    var grown = new Material[swapped.Length + 1];
                    for (int materialIndex = 0; materialIndex < swapped.Length; materialIndex++) grown[materialIndex] = swapped[materialIndex];
                    grown[swapped.Length] = current[deepIndex];
                    swapped = grown;
                }
                if (swapped == null) continue;

                OutsideInPortals.s_OutsideInPaneRenderers.Add(renderer);
                OutsideInPortals.s_OutsideInPaneSavedMaterials.Add(current);
                OutsideInBuildings.s_OutsideIn.PaneSavedMeshes.Add(savedMesh);
                OutsideInBuildings.s_OutsideIn.PaneSplitMeshes.Add(splitMesh);
                renderer.sharedMaterials = swapped;
            }
            OutsideInPortals.s_OutsideInShellPanesHidden = true;
        }

        // The glass of a window left alone is never touched: the wall mesh is cloned whole, the glass submesh keeps only triangles of windows that get a view, and the left-alone triangles move to a new last submesh wearing the building's glass material.
        private static Mesh SplitLeftAloneGlass(string shellName, Mesh mesh, Transform meshTransform, int glassSubmesh)
        {
            if (mesh == null || !mesh.isReadable || glassSubmesh < 0 || glassSubmesh >= mesh.subMeshCount) return null;

            Vector3[] vertices = mesh.vertices;
            int[] triangles = mesh.GetTriangles(glassSubmesh);
            if (vertices == null || triangles == null || triangles.Length < 3) return null;

            var viewed = new List<int>(triangles.Length);
            var leftAlone = new List<int>(24);
            for (int triangleStart = 0; triangleStart + 2 < triangles.Length; triangleStart += 3)
            {
                Vector3 middle = (meshTransform.TransformPoint(vertices[triangles[triangleStart]]) + meshTransform.TransformPoint(vertices[triangles[triangleStart + 1]])
                                  + meshTransform.TransformPoint(vertices[triangles[triangleStart + 2]])) / 3f;
                bool left = false;
                for (int apertureIndex = 0; apertureIndex < OutsideInPortals.s_OutsideInApertures.Count && !left; apertureIndex++)
                {
                    if (!WindowFitReader.IsLeftAloneAt(shellName, apertureIndex)) continue;
                    var pane = OutsideInPortals.s_OutsideInApertures[apertureIndex];
                    Vector3 fromCenter = middle - pane.BaseCenter;
                    left = Mathf.Abs(Vector3.Dot(fromCenter, pane.Right)) <= pane.BaseWidth * 0.5f + OutsideInPortals.OUTSIDE_IN_FROST_PANE_MARGIN
                        && Mathf.Abs(Vector3.Dot(fromCenter, pane.Up)) <= pane.BaseHeight * 0.5f + OutsideInPortals.OUTSIDE_IN_FROST_PANE_MARGIN
                        && Mathf.Abs(Vector3.Dot(fromCenter, pane.Outward)) <= OutsideInPortals.OUTSIDE_IN_FROST_PANE_MARGIN;
                }
                var list = left ? leftAlone : viewed;
                list.Add(triangles[triangleStart]); list.Add(triangles[triangleStart + 1]); list.Add(triangles[triangleStart + 2]);
            }
            if (leftAlone.Count == 0) return null;

            Mesh split = Object.Instantiate(mesh);
            split.name = mesh.name + "_SeamlessInteriors_SplitGlass";
            int last = split.subMeshCount;
            split.subMeshCount = last + 1;
            split.SetTriangles(viewed.ToArray(), glassSubmesh);
            split.SetTriangles(leftAlone.ToArray(), last);

            if (SeamlessInteriorsMod.s_PrefVerboseLogging != null && SeamlessInteriorsMod.s_PrefVerboseLogging.Value)
                ModLogger.Info($"[OUTSIDE-IN] {mesh.name}: {leftAlone.Count / 3} glass triangles of windows left alone stay as the building has them, {viewed.Count / 3} hidden.");
            return split;
        }

        internal static void RestoreShellPanes()
        {
            for (int index = 0; index < OutsideInPortals.s_OutsideInPaneRenderers.Count && index < OutsideInPortals.s_OutsideInPaneSavedMaterials.Count; index++)
            {
                var renderer = OutsideInPortals.s_OutsideInPaneRenderers[index];
                if (renderer == null) continue;
                try
                {
                    // The building's own mesh first, so its materials go back onto the submeshes they belong to.
                    if (index < OutsideInBuildings.s_OutsideIn.PaneSavedMeshes.Count && OutsideInBuildings.s_OutsideIn.PaneSavedMeshes[index] != null)
                    {
                        var filter = renderer.GetComponent<MeshFilter>();
                        if (filter != null) filter.sharedMesh = OutsideInBuildings.s_OutsideIn.PaneSavedMeshes[index];
                    }
                    renderer.sharedMaterials = OutsideInPortals.s_OutsideInPaneSavedMaterials[index];
                }
                catch (System.Exception exception) { ModLogger.ErrorOnce("[OUTSIDE-IN] A building's painted window pane could not be restored", exception); }
            }
            for (int index = 0; index < OutsideInBuildings.s_OutsideIn.PaneSplitMeshes.Count; index++)
                if (OutsideInBuildings.s_OutsideIn.PaneSplitMeshes[index] != null) Object.Destroy(OutsideInBuildings.s_OutsideIn.PaneSplitMeshes[index]);
            OutsideInPortals.s_OutsideInPaneRenderers.Clear();
            OutsideInPortals.s_OutsideInPaneSavedMaterials.Clear();
            OutsideInBuildings.s_OutsideIn.PaneSavedMeshes.Clear();
            OutsideInBuildings.s_OutsideIn.PaneSplitMeshes.Clear();
            OutsideInPortals.s_OutsideInShellPanesHidden = false;
            OutsideInBuildings.s_OutsideIn.GlassShownPastRange = false;

            if (OutsideInPortals.s_OutsideInHiddenPaneMaterial != null) Object.Destroy(OutsideInPortals.s_OutsideInHiddenPaneMaterial);
            OutsideInPortals.s_OutsideInHiddenPaneMaterial = null;
        }

        internal static void DestroyOutsideInRecessObjects()
        {
            for (int index = 0; index < OutsideInPortals.s_OutsideInBackings.Count; index++)
            {
                var backing = OutsideInPortals.s_OutsideInBackings[index];
                if (backing == null) continue;
                var filter = backing.GetComponent<MeshFilter>();
                if (filter != null && filter.sharedMesh != null) Object.Destroy(filter.sharedMesh);
                Object.Destroy(backing);
            }
            OutsideInPortals.s_OutsideInBackings.Clear();

            for (int index = 0; index < OutsideInPortals.s_OutsideInLedgeDrifts.Count; index++)
                if (OutsideInPortals.s_OutsideInLedgeDrifts[index] != null)
                    for (int deepIndex = 0; deepIndex < OutsideInPortals.s_OutsideInLedgeDrifts[index].Count; deepIndex++)
                    {
                        var drift = OutsideInPortals.s_OutsideInLedgeDrifts[index][deepIndex];
                        if (drift == null) continue;
                        // A cropped copy owns its mesh; an uncropped one shares the room's.
                        var filter = drift.GetComponentInChildren<MeshFilter>(true);
                        if (filter != null && filter.sharedMesh != null && filter.sharedMesh.name.EndsWith(OutsideInPortals.LEDGE_DRIFT_SILL_ONLY_SUFFIX, System.StringComparison.Ordinal))
                            Object.Destroy(filter.sharedMesh);
                        Object.Destroy(drift);
                    }
            OutsideInPortals.s_OutsideInLedgeDrifts.Clear();
            OutsideInPortals.s_OutsideInLedgeDriftBase.Clear();

            if (OutsideInPortals.s_OutsideInBackingMaterial != null) Object.Destroy(OutsideInPortals.s_OutsideInBackingMaterial);
            OutsideInPortals.s_OutsideInBackingMaterial = null;
            if (OutsideInPortals.s_OutsideInBackingTexture != null) Object.Destroy(OutsideInPortals.s_OutsideInBackingTexture);
            OutsideInPortals.s_OutsideInBackingTexture = null;
        }
    }
}
