using Il2Cpp;
using MelonLoader;
using System.Collections.Generic;
using UnityEngine;

namespace SeamlessInteriors
{
    // The frost seen on a building's windows from outside.
    internal static class OutsideInFrost
    {
        // ─── THE FROST OVERLAYS ───

        internal static void BuildOutsideInFrostOverlays(SeamlessInteriorInstance instance)
        {
            ResetOutsideInFrostEntries();

            if (instance == null || instance.ExteriorShell == null || instance.MasterInterior == null) return;

            long stepStart = PerfProbe.Begin();
            Texture frostTexture = FindOutsideInFrostTexture(instance, out Vector2 frostScale, out Vector2 frostOffset);

            stepStart = PerfProbe.Step("frost-sheet-search", stepStart);
            Shader frostShader = OutsideInPortals.OutsideInFrostTakesShadows ? OutsideInPortals.FindOutsideInShadowedFrostShader() : null;
            bool shadowed = frostShader != null;
            if (!shadowed) frostShader = Shader.Find(OutsideInPortals.OUTSIDE_IN_FROST_SHADER);
            if (frostTexture == null || frostShader == null) return;
            OutsideInBuildings.s_OutsideIn.FrostShadowed = shadowed;

            if (!ReadShellGlass(instance, out Vector3[] world, out Vector2[] shellTextureCoordinates, out int[] triangles)) return;

            stepStart = PerfProbe.Step("frost-shell-mesh", stepStart);
            CreateOutsideInFrostMaterials(frostShader, shadowed, frostTexture, frostScale, frostOffset);

            stepStart = PerfProbe.Step("frost-material", stepStart);
            var paneVertices = new List<Vector3>(64);
            var paneTextureCoordinates = new List<Vector2>(64);

            // Collected for every window first and built afterwards, because a window may end up
            // wearing another window's layout. See BorrowOutsideInFrostLayouts.
            var layoutVertices = new Vector3[OutsideInPortals.s_OutsideInApertures.Count][];
            var layoutTextureCoordinates = new Vector2[OutsideInPortals.s_OutsideInApertures.Count][];

            CollectOutsideInFrostLayouts(instance, world, shellTextureCoordinates, triangles, layoutVertices, layoutTextureCoordinates, paneVertices, paneTextureCoordinates);

            stepStart = PerfProbe.Step("frost-layouts", stepStart);
            BorrowOutsideInFrostLayouts(instance, layoutVertices, layoutTextureCoordinates);

            int built = CreateOutsideInFrostObjects(instance, layoutVertices, layoutTextureCoordinates, paneVertices, paneTextureCoordinates, shadowed);

            stepStart = PerfProbe.Step("frost-overlays", stepStart);
            if (SeamlessInteriorsMod.s_PrefVerboseLogging != null && SeamlessInteriorsMod.s_PrefVerboseLogging.Value)
                ModLogger.Info($"[OUTSIDE-IN] Frost overlay built on {built} windows (from {triangles.Length / 3} glass triangles).");
        }

        // Removes the old overlays and gives every window an empty entry.
        private static void ResetOutsideInFrostEntries()
        {
            OutsideInPortals.DestroyOutsideInFrostOverlays();
            OutsideInPortals.s_OutsideInGlassRectangles.Clear();
            OutsideInBuildings.s_OutsideIn.FrostRectangles.Clear();
            for (int index = 0; index < OutsideInPortals.s_OutsideInApertures.Count; index++)
            {
                OutsideInBuildings.s_OutsideIn.FrostRectangles.Add(Vector4.zero);
                OutsideInPortals.s_OutsideInFrostOverlays.Add(null);
                // Until measured, the author's table is the best available answer.
                var tablePane = OutsideInPortals.s_OutsideInApertures[index];
                OutsideInPortals.s_OutsideInGlassRectangles.Add(new Vector4(-tablePane.Width * 0.5f, tablePane.Width * 0.5f, -tablePane.Height * 0.5f, tablePane.Height * 0.5f));
            }
        }

        // Finds the see-through frost sheet the overlays are painted from, or null.
        private static Texture FindOutsideInFrostTexture(SeamlessInteriorInstance instance, out Vector2 frostScale, out Vector2 frostOffset)
        {
            // The frost outside is painted from the building's own see-through sheet in every building; off, the room's sheet is looked for first.
            Texture frostTexture = null;
            frostScale = Vector2.one;
            frostOffset = Vector2.zero;
            bool fromBuildingSheet = OutsideInFrostFromBuildingSheet;
            var interiorRenderers = instance.MasterInterior.GetComponentsInChildren<MeshRenderer>(true);
            for (int index = 0; index < interiorRenderers.Length && frostTexture == null && !fromBuildingSheet; index++)
            {
                var material = interiorRenderers[index] == null ? null : interiorRenderers[index].sharedMaterial;
                if (material == null || material.mainTexture == null) continue;
                if (material.name.IndexOf("WindowGlassMix", System.StringComparison.Ordinal) < 0) continue;
                if (material.renderQueue < 2500) continue;      // the opaque variant carries no alpha
                frostTexture = material.mainTexture;
                frostScale = material.mainTextureScale;
                frostOffset = material.mainTextureOffset;
            }

            // A room with no frosted glass of its own borrows the building's see-through frost sheet (STR_WindowGlassMix_A02_ExtAlpha), found once among the loaded materials and kept.
            if (frostTexture == null && fromBuildingSheet && s_OutsideInBuildingFrostSheet != null)
            {
                frostTexture = s_OutsideInBuildingFrostSheet;
                frostScale = s_OutsideInBuildingFrostScale;
                frostOffset = s_OutsideInBuildingFrostOffset;
            }
            if (frostTexture == null)
            {
                Material best = FindLoadedGlassSheetMaterial();
                if (best != null)
                {
                    frostTexture = best.mainTexture;
                    frostScale = best.mainTextureScale;
                    frostOffset = best.mainTextureOffset;
                    if (ModLogger.IsVerbose)
                        ModLogger.Info($"[OUTSIDE-IN] {instance.Config.ResolvedInstanceId}: the room has no frosted glass of its own; the frost is taken from the see-through variant of the building's own pane sheet ('{best.name}', texture '{frostTexture.name}').");
                }
            }
            return frostTexture;
        }

        // Reads the glass triangles of the shell's most detailed mesh that has them, in world space.
        private static bool ReadShellGlass(SeamlessInteriorInstance instance, out Vector3[] world, out Vector2[] shellTextureCoordinates, out int[] triangles)
        {
            world = null;
            shellTextureCoordinates = null;
            triangles = null;
            Mesh shellMesh = null; Transform shellTransform = null; int glassSubmesh = -1;
            var shellRenderers = instance.ExteriorShell.GetComponentsInChildren<MeshRenderer>(true);
            for (int index = 0; index < shellRenderers.Length; index++)
            {
                var renderer = shellRenderers[index];
                if (renderer == null) continue;
                var filter = renderer.GetComponent<MeshFilter>();
                if (filter == null || filter.sharedMesh == null || !filter.sharedMesh.isReadable) continue;

                Material[] materials = renderer.sharedMaterials;
                for (int materialIndex = 0; materialIndex < materials.Length && materialIndex < filter.sharedMesh.subMeshCount; materialIndex++)
                {
                    if (materials[materialIndex] == null) continue;
                    if (!ShellWindows.IsShellGlassMaterial(materials[materialIndex])) continue;
                    if (shellMesh != null && filter.sharedMesh.vertexCount <= shellMesh.vertexCount) continue;
                    shellMesh = filter.sharedMesh; shellTransform = renderer.transform; glassSubmesh = materialIndex;
                }
            }
            if (shellMesh == null) return false;

            Vector3[] vertices = shellMesh.vertices;
            shellTextureCoordinates = shellMesh.uv;
            triangles = shellMesh.GetTriangles(glassSubmesh);
            if (vertices == null || shellTextureCoordinates == null || triangles == null || shellTextureCoordinates.Length != vertices.Length) return false;

            // To world space once, not once per window.
            world = new Vector3[vertices.Length];
            for (int index = 0; index < vertices.Length; index++) world[index] = shellTransform.TransformPoint(vertices[index]);
            return true;
        }

        // Makes the frost material, and the glass tint behind it when the frost takes shadows.
        private static void CreateOutsideInFrostMaterials(Shader frostShader, bool shadowed, Texture frostTexture, Vector2 frostScale, Vector2 frostOffset)
        {
            OutsideInPortals.s_OutsideInFrostMaterial = new Material(frostShader);
            OutsideInPortals.s_OutsideInFrostMaterial.name = "SeamlessInteriors_FrostedPane";
            OutsideInBuildings.s_OutsideIn.FrostSheetSource = frostTexture;
            bool sheetReady;
            OutsideInPortals.s_OutsideInFrostMaterial.mainTexture = OutsideInPortals.OutsideInFrostSheetWithContrast(frostTexture, out sheetReady);
            // Not ready: the tick asks again until the full sheet has come.
            OutsideInBuildings.s_OutsideIn.FrostContrastApplied = sheetReady ? OutsideInPortals.OutsideInFrostContrast : -1f;
            OutsideInPortals.s_OutsideInFrostMaterial.mainTextureScale = frostScale;
            OutsideInPortals.s_OutsideInFrostMaterial.mainTextureOffset = frostOffset;
            // The frost draws after the portal quad (2600) and after a view part way through a fade; the cut-out frost keeps its shader's own place because it writes depth.
            if (shadowed)
            {
                float brightness = Mathf.Clamp01(OutsideInPortals.OutsideInFrostBrightness);
                OutsideInPortals.s_OutsideInFrostMaterial.color = new Color(brightness, brightness, brightness, 1f);
                OutsideInPortals.s_OutsideInFrostMaterial.SetFloat("_Cutoff", Mathf.Clamp01(OutsideInPortals.OutsideInFrostCutoff));
                if (OutsideInPortals.s_OutsideInGlassTintMaterial == null)
                {
                    var tintShader = Shader.Find("Sprites/Default");
                    if (tintShader != null)
                    {
                        OutsideInPortals.s_OutsideInGlassTintMaterial = new Material(tintShader);
                        OutsideInPortals.s_OutsideInGlassTintMaterial.name = "SeamlessInteriors_GlassTint";
                        // Over a view part way through a fade, which is drawn late (ViewFade.cs).
                        OutsideInPortals.s_OutsideInGlassTintMaterial.renderQueue = ViewFade.WINDOW_VIEW_FADE_RENDER_QUEUE + 7;
                        OutsideInPortals.s_OutsideInGlassTintMaterial.color = new Color(OutsideInPortals.OutsideInGlassTintColor.r, OutsideInPortals.OutsideInGlassTintColor.g, OutsideInPortals.OutsideInGlassTintColor.b, Mathf.Clamp01(OutsideInPortals.OutsideInGlassTint));
                    }
                }
            }
            else
            {
                float brightness = Mathf.Clamp01(OutsideInPortals.OutsideInFrostBrightness);
                OutsideInPortals.s_OutsideInFrostMaterial.renderQueue = ViewFade.WINDOW_VIEW_FADE_RENDER_QUEUE + 10;
                OutsideInPortals.s_OutsideInFrostMaterial.color = new Color(brightness, brightness, brightness, Mathf.Clamp01(OutsideInPortals.OutsideInFrostStrength));
            }
        }

        // Copies each paired window's glass triangles onto its pane and measures the glass.
        private static void CollectOutsideInFrostLayouts(SeamlessInteriorInstance instance, Vector3[] world, Vector2[] shellTextureCoordinates, int[] triangles, Vector3[][] layoutVertices, Vector2[][] layoutTextureCoordinates, List<Vector3> paneVertices, List<Vector2> paneTextureCoordinates)
        {
            for (int apertureIndex = 0; apertureIndex < OutsideInPortals.s_OutsideInApertures.Count; apertureIndex++)
            {
                var pane = OutsideInPortals.s_OutsideInApertures[apertureIndex];
                // A window left alone gets nothing of the mod's: its glass is never hidden in the first
                // place. See SplitLeftAloneGlass.
                if (!pane.Paired || WindowFitReader.IsLeftAloneAt(instance.Config.ExteriorShellPrefabName, apertureIndex)) continue;

                paneVertices.Clear();
                paneTextureCoordinates.Clear();
                Vector4 glassRectangle = Vector4.zero;
                bool glassMeasured = false;

                float halfWidth = pane.Width * 0.5f + OutsideInPortals.OUTSIDE_IN_FROST_PANE_MARGIN;
                float halfHeight = pane.Height * 0.5f + OutsideInPortals.OUTSIDE_IN_FROST_PANE_MARGIN;
                Vector3 lift = Vector3.zero;   // on the glass plane; ApplyOutsideInRecess moves the object

                for (int triangleStart = 0; triangleStart + 2 < triangles.Length; triangleStart += 3)
                {
                    Vector3 firstCorner = world[triangles[triangleStart]], secondCorner = world[triangles[triangleStart + 1]], thirdCorner = world[triangles[triangleStart + 2]];

                    // This window's, and facing out. The glass has an inner face too on some
                    // shells, and an overlay built from that would be drawn back to front.
                    Vector3 middle = (firstCorner + secondCorner + thirdCorner) / 3f - pane.Center;
                    if (Mathf.Abs(Vector3.Dot(middle, pane.Right)) > halfWidth) continue;
                    if (Mathf.Abs(Vector3.Dot(middle, pane.Up)) > halfHeight) continue;
                    if (Mathf.Abs(Vector3.Dot(middle, pane.Outward)) > OutsideInPortals.OUTSIDE_IN_FROST_PANE_MARGIN) continue;
                    if (Vector3.Dot(Vector3.Cross(secondCorner - firstCorner, thirdCorner - firstCorner).normalized, pane.Outward) < 0.5f) continue;

                    // Flat on the pane's plane, not the glass's own: every copied vertex is carried along the window's outward onto the plane so the frost cannot dip behind the room's picture.
                    firstCorner -= pane.Outward * Vector3.Dot(firstCorner - pane.Center, pane.Outward);
                    secondCorner -= pane.Outward * Vector3.Dot(secondCorner - pane.Center, pane.Outward);
                    thirdCorner -= pane.Outward * Vector3.Dot(thirdCorner - pane.Center, pane.Outward);
                    paneVertices.Add(firstCorner + lift); paneVertices.Add(secondCorner + lift); paneVertices.Add(thirdCorner + lift);

                    for (int corner = 0; corner < 3; corner++)
                    {
                        Vector3 fromCenter = (corner == 0 ? firstCorner : corner == 1 ? secondCorner : thirdCorner) - pane.Center;
                        float across = Vector3.Dot(fromCenter, pane.Right), upward = Vector3.Dot(fromCenter, pane.Up);
                        if (!glassMeasured) { glassRectangle = new Vector4(across, across, upward, upward); glassMeasured = true; }
                        glassRectangle.x = Mathf.Min(glassRectangle.x, across); glassRectangle.y = Mathf.Max(glassRectangle.y, across);
                        glassRectangle.z = Mathf.Min(glassRectangle.z, upward); glassRectangle.w = Mathf.Max(glassRectangle.w, upward);
                    }
                    paneTextureCoordinates.Add(shellTextureCoordinates[triangles[triangleStart]]); paneTextureCoordinates.Add(shellTextureCoordinates[triangles[triangleStart + 1]]); paneTextureCoordinates.Add(shellTextureCoordinates[triangles[triangleStart + 2]]);
                }

                if (paneVertices.Count == 0) continue;
                if (glassMeasured) OutsideInPortals.s_OutsideInGlassRectangles[apertureIndex] = glassRectangle;
                layoutVertices[apertureIndex] = paneVertices.ToArray();
                layoutTextureCoordinates[apertureIndex] = paneTextureCoordinates.ToArray();
            }
        }

        // Creates the hidden overlay object of every window with a layout and returns how many.
        private static int CreateOutsideInFrostObjects(SeamlessInteriorInstance instance, Vector3[][] layoutVertices, Vector2[][] layoutTextureCoordinates, List<Vector3> paneVertices, List<Vector2> paneTextureCoordinates, bool shadowed)
        {
            int built = 0;
            for (int apertureIndex = 0; apertureIndex < OutsideInPortals.s_OutsideInApertures.Count; apertureIndex++)
            {
                if (layoutVertices[apertureIndex] == null) continue;
                var pane = OutsideInPortals.s_OutsideInApertures[apertureIndex];
                OutsideInBuildings.s_OutsideIn.FrostRectangles[apertureIndex] = WindowFitReader.FitOutsideInFrostLayout(instance.Config.ExteriorShellPrefabName, apertureIndex, layoutVertices[apertureIndex]);
                paneVertices.Clear(); paneVertices.AddRange(layoutVertices[apertureIndex]);
                paneTextureCoordinates.Clear(); paneTextureCoordinates.AddRange(layoutTextureCoordinates[apertureIndex]);

                var overlayNormals = new Vector3[paneVertices.Count];
                var overlayTriangles = new int[paneVertices.Count];
                for (int innerIndex = 0; innerIndex < overlayTriangles.Length; innerIndex++) { overlayTriangles[innerIndex] = innerIndex; overlayNormals[innerIndex] = pane.Outward; }

                var mesh = new Mesh();
                mesh.name = "SeamlessInteriors_FrostOverlayMesh";
                mesh.vertices = paneVertices.ToArray();
                mesh.uv = paneTextureCoordinates.ToArray();
                mesh.normals = overlayNormals;
                mesh.triangles = overlayTriangles;
                mesh.RecalculateBounds();

                // World-space vertices on an identity transform, the same way the portal quads are
                // built, so nothing here depends on the shell's transform after setup.
                var overlay = new GameObject("SeamlessInteriors_FrostOverlay_" + apertureIndex);
                overlay.AddComponent<MeshFilter>().sharedMesh = mesh;
                var overlayRenderer = overlay.AddComponent<MeshRenderer>();
                overlayRenderer.sharedMaterial = OutsideInPortals.s_OutsideInFrostMaterial;
                overlayRenderer.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
                overlayRenderer.receiveShadows = shadowed;
                overlayRenderer.enabled = false;

                if (shadowed && OutsideInPortals.s_OutsideInGlassTintMaterial != null)
                {
                    // A child, so it goes where the frost goes and is destroyed with it.
                    var tintObject = new GameObject("SeamlessInteriors_GlassTint_" + apertureIndex);
                    tintObject.transform.SetParent(overlay.transform, false);
                    tintObject.transform.localPosition = -OutsideInPortals.s_OutsideInApertures[apertureIndex].Outward * OutsideInPortals.OUTSIDE_IN_GLASS_TINT_BEHIND_FROST;
                    tintObject.AddComponent<MeshFilter>().sharedMesh = mesh;
                    var tintRenderer = tintObject.AddComponent<MeshRenderer>();
                    tintRenderer.sharedMaterial = OutsideInPortals.s_OutsideInGlassTintMaterial;
                    tintRenderer.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
                    tintRenderer.receiveShadows = false;
                    tintRenderer.enabled = false;
                }

                OutsideInPortals.s_OutsideInFrostOverlays[apertureIndex] = overlay;
                built++;
            }
            return built;
        }

        // The outside of a window wears the frost its own room window wears inside: the building pane of like size whose UVs cover what the room glass covers; a window with no such pane keeps its own layout.
        private static bool OutsideInFrostFromBuildingSheet = true;

        // Unity's own null test tells when a region change has unloaded it; it is then looked for again.
        private static Texture s_OutsideInBuildingFrostSheet;

        private static Vector2 s_OutsideInBuildingFrostScale = Vector2.one, s_OutsideInBuildingFrostOffset = Vector2.zero;

        // The see-through glass material among all loaded ones, the building's own ("Ext") preferred and kept; the search walks every material in the game.
        private static Material FindLoadedGlassSheetMaterial()
        {
            Material best = null;
            var loaded = Resources.FindObjectsOfTypeAll<Material>();
            for (int index = 0; index < loaded.Length; index++)
            {
                var material = loaded[index];
                if (material == null || material.mainTexture == null || material.renderQueue < 2500) continue;
                string name = material.name;
                if (name.IndexOf("WindowGlassMix", System.StringComparison.Ordinal) < 0) continue;
                if (name.StartsWith("SeamlessInteriors_", System.StringComparison.Ordinal)) continue;
                bool exterior = name.IndexOf("Ext", System.StringComparison.Ordinal) >= 0;
                if (best == null || (exterior && best.name.IndexOf("Ext", System.StringComparison.Ordinal) < 0)) best = material;
            }
            if (best != null && best.name.IndexOf("Ext", System.StringComparison.Ordinal) >= 0)
            {
                s_OutsideInBuildingFrostSheet = best.mainTexture;
                s_OutsideInBuildingFrostScale = best.mainTextureScale;
                s_OutsideInBuildingFrostOffset = best.mainTextureOffset;
            }
            return best;
        }

        // Done behind the loading screen: on the way up to the first building it cost about 100 ms in one frame.
        internal static void PrewarmBuildingFrostSheet()
        {
            if (!OutsideInFrostFromBuildingSheet || s_OutsideInBuildingFrostSheet != null) return;
            try { FindLoadedGlassSheetMaterial(); }
            catch (System.Exception exception) { ModLogger.ErrorOnce("[OUTSIDE-IN] frost sheet prewarm", exception); }
        }

        private const float OUTSIDE_IN_FROST_BORROW_TEXTURE_COORDINATE_TOLERANCE = 0.04f;

        private const float OUTSIDE_IN_FROST_BORROW_SIZE_TOLERANCE = 0.10f;

        private static void BorrowOutsideInFrostLayouts(SeamlessInteriorInstance instance, Vector3[][] layoutVertices, Vector2[][] layoutTextureCoordinates)
        {
            int count = OutsideInPortals.s_OutsideInApertures.Count;
            var layoutTextureCoordinateRectangles = new Vector4[count];
            for (int apertureIndex = 0; apertureIndex < count; apertureIndex++)
                if (layoutTextureCoordinates[apertureIndex] != null) layoutTextureCoordinateRectangles[apertureIndex] = TextureCoordinateRectangleOf(layoutTextureCoordinates[apertureIndex], null);

            var sources = new int[count];
            for (int apertureIndex = 0; apertureIndex < count; apertureIndex++) sources[apertureIndex] = -1;

            ChooseFrostSources(count, instance, layoutVertices, sources, layoutTextureCoordinateRectangles);

            // Carried only once every source is chosen, so a source is always its own glass.
            var carriedVertices = new Vector3[count][];
            var carriedTextureCoordinates = new Vector2[count][];
            for (int apertureIndex = 0; apertureIndex < count; apertureIndex++)
            {
                int sourceIndex = sources[apertureIndex];
                if (sourceIndex < 0) continue;
                var from = OutsideInPortals.s_OutsideInApertures[sourceIndex]; var targetAperture = OutsideInPortals.s_OutsideInApertures[apertureIndex];
                Vector4 fromRectangle = OutsideInPortals.s_OutsideInGlassRectangles[sourceIndex], toRectangle = OutsideInPortals.s_OutsideInGlassRectangles[apertureIndex];
                float fromWidth = fromRectangle.y - fromRectangle.x, fromHeight = fromRectangle.w - fromRectangle.z;
                if (fromWidth < 0.01f || fromHeight < 0.01f) { sources[apertureIndex] = -1; continue; }

                if (!TryCarryFrostPerPane(instance, apertureIndex, targetAperture, sourceIndex, count, layoutVertices, layoutTextureCoordinates, from, carriedVertices, carriedTextureCoordinates)) continue;

                var carried = new Vector3[layoutVertices[sourceIndex].Length];
                for (int innerIndex = 0; innerIndex < carried.Length; innerIndex++)
                {
                    Vector3 fromCenter = layoutVertices[sourceIndex][innerIndex] - from.Center;
                    float across = (Vector3.Dot(fromCenter, from.Right) - fromRectangle.x) / fromWidth;
                    float upward = (Vector3.Dot(fromCenter, from.Up) - fromRectangle.z) / fromHeight;
                    carried[innerIndex] = targetAperture.Center + targetAperture.Right * Mathf.Lerp(toRectangle.x, toRectangle.y, across) + targetAperture.Up * Mathf.Lerp(toRectangle.z, toRectangle.w, upward);
                }
                carriedVertices[apertureIndex] = carried;
            }

            string borrowed = "";
            for (int apertureIndex = 0; apertureIndex < count; apertureIndex++)
            {
                if (sources[apertureIndex] < 0 || carriedVertices[apertureIndex] == null) continue;
                layoutVertices[apertureIndex] = carriedVertices[apertureIndex];
                layoutTextureCoordinates[apertureIndex] = carriedTextureCoordinates[apertureIndex] ?? layoutTextureCoordinates[sources[apertureIndex]];
                borrowed += (borrowed.Length > 0 ? ", " : "") + apertureIndex + "<-" + sources[apertureIndex];
            }

            if (borrowed.Length > 0 && SeamlessInteriorsMod.s_PrefVerboseLogging != null && SeamlessInteriorsMod.s_PrefVerboseLogging.Value)
            {
                string instanceId = instance.Config.ResolvedInstanceId;
                ModLogger.Info($"[OUTSIDE-IN] {instanceId}: these windows wear another window's frost layout (window<-source): {borrowed}. The source is the pane of like size that carries the same frost picture as the room's window does inside.");
            }
        }

        // Picks for each window the building pane whose frost matches its room glass.
        private static void ChooseFrostSources(int count, SeamlessInteriorInstance instance, Vector3[][] layoutVertices, int[] sources, Vector4[] layoutTextureCoordinateRectangles)
        {
            for (int apertureIndex = 0; apertureIndex < count; apertureIndex++)
            {
                var pane = OutsideInPortals.s_OutsideInApertures[apertureIndex];
                if (!pane.Paired || pane.Pretend || apertureIndex >= OutsideInPortals.s_OutsideInApertureOpenings.Count) continue;

                // A source named by hand wins, and -2 means this window keeps its own; a window with no frost of its own can wear another's by hand only.
                WindowFit fit;
                if (WindowFitReader.TryGetWindowFit(instance.Config.ExteriorShellPrefabName, apertureIndex, out fit) && fit.FrostSource != -1)
                {
                    if (layoutVertices[apertureIndex] == null && WindowFitReader.IsLeftAloneAt(instance.Config.ExteriorShellPrefabName, apertureIndex)) continue;
                    if (fit.FrostSource >= 0 && fit.FrostSource < count && fit.FrostSource != apertureIndex && layoutVertices[fit.FrostSource] != null) sources[apertureIndex] = fit.FrostSource;
                    continue;
                }

                if (layoutVertices[apertureIndex] == null) continue;

                Vector4 roomTextureCoordinateRectangle;
                if (!TryGetRoomGlassTextureCoordinateRectangle(OutsideInPortals.s_OutsideInApertureOpenings[apertureIndex], out roomTextureCoordinateRectangle)) continue;
                if (TextureCoordinateRectangleDistance(layoutTextureCoordinateRectangles[apertureIndex], roomTextureCoordinateRectangle) <= OUTSIDE_IN_FROST_BORROW_TEXTURE_COORDINATE_TOLERANCE) continue;   // wears it already

                float best = OUTSIDE_IN_FROST_BORROW_TEXTURE_COORDINATE_TOLERANCE;
                for (int sourceIndex = 0; sourceIndex < count; sourceIndex++)
                {
                    if (sourceIndex == apertureIndex || layoutVertices[sourceIndex] == null) continue;
                    var candidate = OutsideInPortals.s_OutsideInApertures[sourceIndex];
                    // Like size AS MEASURED. A pane set by hand grows past its neighbors (Safe House A's
                    // window 0 went to 138 cm tall against 124) and is still the same kind of window.
                    if (Mathf.Abs(candidate.BaseWidth - pane.BaseWidth) > OUTSIDE_IN_FROST_BORROW_SIZE_TOLERANCE) continue;
                    if (Mathf.Abs(candidate.BaseHeight - pane.BaseHeight) > OUTSIDE_IN_FROST_BORROW_SIZE_TOLERANCE) continue;
                    float distance = TextureCoordinateRectangleDistance(layoutTextureCoordinateRectangles[sourceIndex], roomTextureCoordinateRectangle);
                    if (distance > best) continue;
                    best = distance; sources[apertureIndex] = sourceIndex;
                }
            }
        }

        // Lays frost once per pane on a window with several panes.
        private static bool TryCarryFrostPerPane(SeamlessInteriorInstance instance, int apertureIndex, ShellAperture targetAperture, int sourceIndex, int count, Vector3[][] layoutVertices, Vector2[][] layoutTextureCoordinates, ShellAperture from, Vector3[][] carriedVertices, Vector2[][] carriedTextureCoordinates)
        {
            // Glass in several panes wears the frost once per pane: each pane shows a pane-shaped part of a source window's largest frost piece, taking turns among sources and piece edges.
            List<FrostPane> toPanes = ExtraGlassPanes(instance, apertureIndex, targetAperture);
            if (toPanes != null)
            {
                var paneSources = new List<int> { sourceIndex };
                for (int otherIndex = 0; otherIndex < count; otherIndex++)
                {
                    if (otherIndex == sourceIndex || otherIndex == apertureIndex || layoutVertices[otherIndex] == null || layoutTextureCoordinates[otherIndex] == null) continue;
                    var other = OutsideInPortals.s_OutsideInApertures[otherIndex];
                    if (Mathf.Abs(other.BaseWidth - from.BaseWidth) > OUTSIDE_IN_FROST_BORROW_SIZE_TOLERANCE) continue;
                    if (Mathf.Abs(other.BaseHeight - from.BaseHeight) > OUTSIDE_IN_FROST_BORROW_SIZE_TOLERANCE) continue;
                    paneSources.Add(otherIndex);
                }

                var paneVerts = new List<Vector3>(6 * toPanes.Count);
                var paneTextureCoordinateList = new List<Vector2>(6 * toPanes.Count);
                for (int paneIndex = 0; paneIndex < toPanes.Count; paneIndex++)
                {
                    int paneSourceIndex = paneSources[paneIndex % paneSources.Count];
                    var fromPane = OutsideInPortals.s_OutsideInApertures[paneSourceIndex];
                    List<FrostPane> pieces = SplitFrostIntoPanes(layoutVertices[paneSourceIndex], fromPane.Center, fromPane.Right, fromPane.Up);
                    FrostPane piece = null;
                    for (int deepIndex = 0; deepIndex < pieces.Count; deepIndex++) if (piece == null || pieces[deepIndex].Area > piece.Area) piece = pieces[deepIndex];
                    if (piece == null || piece.Triangles.Count == 0) continue;
                    float pieceWidth = piece.Rect.y - piece.Rect.x, pieceHeight = piece.Rect.w - piece.Rect.z;
                    Vector4 rectangle = toPanes[paneIndex].Rect;
                    float paneWidth = rectangle.y - rectangle.x, paneHeight = rectangle.w - rectangle.z;
                    if (pieceWidth < 0.01f || pieceHeight < 0.01f || paneWidth < 0.01f || paneHeight < 0.01f) continue;

                    // The sheet's place for any point of the piece, from one of its triangles: the frost is
                    // laid flat on the glass, so one triangle gives the whole piece.
                    int triangleStart = piece.Triangles[0] * 3;
                    Vector2 firstPlace = FrostPlace(layoutVertices[paneSourceIndex][triangleStart], fromPane), secondPlace = FrostPlace(layoutVertices[paneSourceIndex][triangleStart + 1], fromPane), thirdPlace = FrostPlace(layoutVertices[paneSourceIndex][triangleStart + 2], fromPane);
                    Vector2 firstTextureCoordinate = layoutTextureCoordinates[paneSourceIndex][triangleStart], secondTextureCoordinate = layoutTextureCoordinates[paneSourceIndex][triangleStart + 1], thirdTextureCoordinate = layoutTextureCoordinates[paneSourceIndex][triangleStart + 2];
                    Vector2 firstEdge = secondPlace - firstPlace, secondEdge = thirdPlace - firstPlace;
                    float determinant = firstEdge.x * secondEdge.y - secondEdge.x * firstEdge.y;
                    if (Mathf.Abs(determinant) < 1e-6f) continue;
                    Vector2 textureCoordinateAcross = ((secondTextureCoordinate - firstTextureCoordinate) * secondEdge.y - (thirdTextureCoordinate - firstTextureCoordinate) * firstEdge.y) / determinant;    // per meter across
                    Vector2 textureCoordinateUp = ((thirdTextureCoordinate - firstTextureCoordinate) * firstEdge.x - (secondTextureCoordinate - firstTextureCoordinate) * secondEdge.x) / determinant;          // per meter up

                    // The largest part of the piece that has the pane's shape, at one scale both ways.
                    float scale = Mathf.Max(paneWidth / pieceWidth, paneHeight / pieceHeight);
                    float partWidth = paneWidth / scale, partHeight = paneHeight / scale;
                    float partLeft = piece.Rect.x + (pieceWidth - partWidth) * ((paneIndex / Mathf.Max(1, paneSources.Count)) % 2 == 0 ? (paneIndex % 2 == 0 ? 0f : 1f) : (paneIndex % 2 == 0 ? 1f : 0f));
                    float partBottom = piece.Rect.z + (pieceHeight - partHeight) * 0.5f;

                    var corner = new Vector3[4]; var cornerTextureCoordinate = new Vector2[4];
                    for (int cornerIndex = 0; cornerIndex < 4; cornerIndex++)
                    {
                        float acrossFraction = cornerIndex == 1 || cornerIndex == 2 ? 1f : 0f, upFraction = cornerIndex >= 2 ? 1f : 0f;
                        corner[cornerIndex] = targetAperture.Center + targetAperture.Right * Mathf.Lerp(rectangle.x, rectangle.y, acrossFraction) + targetAperture.Up * Mathf.Lerp(rectangle.z, rectangle.w, upFraction);
                        Vector2 place = new Vector2(partLeft + partWidth * acrossFraction, partBottom + partHeight * upFraction);
                        cornerTextureCoordinate[cornerIndex] = firstTextureCoordinate + textureCoordinateAcross * (place.x - firstPlace.x) + textureCoordinateUp * (place.y - firstPlace.y);
                    }
                    // Wound to face out of the building, as the glass's own triangles are.
                    bool facesOut = Vector3.Dot(Vector3.Cross(corner[1] - corner[0], corner[2] - corner[0]), targetAperture.Outward) > 0f;
                    int[] order = facesOut ? new[] { 0, 1, 2, 0, 2, 3 } : new[] { 0, 2, 1, 0, 3, 2 };
                    for (int deepIndex = 0; deepIndex < order.Length; deepIndex++) { paneVerts.Add(corner[order[deepIndex]]); paneTextureCoordinateList.Add(cornerTextureCoordinate[order[deepIndex]]); }
                }
                if (paneVerts.Count > 0)
                {
                    carriedVertices[apertureIndex] = paneVerts.ToArray();
                    carriedTextureCoordinates[apertureIndex] = paneTextureCoordinateList.ToArray();
                    return false;
                }
            }
            return true;
        }

        // Where a point of a window's frost stands in that window's own frame: x across, y up, in meters.
        private static Vector2 FrostPlace(Vector3 world, ShellAperture window)
        {
            Vector3 offset = world - window.Center;
            return new Vector2(Vector3.Dot(offset, window.Right), Vector3.Dot(offset, window.Up));
        }

        // A list of triangles (three corners each, world space) gathered into the panes they form: triangles
        // whose boxes touch or overlap in the window's frame belong to one pane.
        private static List<FrostPane> SplitFrostIntoPanes(Vector3[] corners, Vector3 center, Vector3 right, Vector3 up)
        {
            var panes = new List<FrostPane>();
            if (corners == null) return panes;
            for (int triangleStart = 0; triangleStart + 2 < corners.Length; triangleStart += 3)
            {
                var pane = new FrostPane();
                for (int cornerIndex = 0; cornerIndex < 3; cornerIndex++)
                {
                    Vector3 offset = corners[triangleStart + cornerIndex] - center;
                    float across = Vector3.Dot(offset, right), upward = Vector3.Dot(offset, up);
                    if (cornerIndex == 0) pane.Rect = new Vector4(across, across, upward, upward);
                    pane.Rect.x = Mathf.Min(pane.Rect.x, across); pane.Rect.y = Mathf.Max(pane.Rect.y, across);
                    pane.Rect.z = Mathf.Min(pane.Rect.z, upward); pane.Rect.w = Mathf.Max(pane.Rect.w, upward);
                }
                pane.Triangles.Add(triangleStart / 3);
                panes.Add(pane);
            }
            const float TOUCHING = 0.015f;
            bool merged = true;
            while (merged)
            {
                merged = false;
                for (int innerIndex = 0; innerIndex < panes.Count && !merged; innerIndex++)
                    for (int deepIndex = innerIndex + 1; deepIndex < panes.Count && !merged; deepIndex++)
                    {
                        Vector4 firstRectangle = panes[innerIndex].Rect, secondRectangle = panes[deepIndex].Rect;
                        if (firstRectangle.x > secondRectangle.y + TOUCHING || secondRectangle.x > firstRectangle.y + TOUCHING || firstRectangle.z > secondRectangle.w + TOUCHING || secondRectangle.z > firstRectangle.w + TOUCHING) continue;
                        panes[innerIndex].Rect = new Vector4(Mathf.Min(firstRectangle.x, secondRectangle.x), Mathf.Max(firstRectangle.y, secondRectangle.y), Mathf.Min(firstRectangle.z, secondRectangle.z), Mathf.Max(firstRectangle.w, secondRectangle.w));
                        panes[innerIndex].Triangles.AddRange(panes[deepIndex].Triangles);
                        panes.RemoveAt(deepIndex);
                        merged = true;
                    }
            }
            return panes;
        }

        // The separate panes of a window the row added from its own glass object (ExtraShellGlassObjects), read
        // from that object's mesh; null for any other window and for glass that is one pane.
        private static List<FrostPane> ExtraGlassPanes(SeamlessInteriorInstance instance, int window, ShellAperture pane)
        {
            BuildingWindowOverride row;
            if (instance == null || instance.Config == null || instance.ExteriorShell == null) return null;
            if (!BuildingWindowOverrides.TryGetBuildingWindowOverride(instance.Config.ExteriorShellPrefabName, out row) || row.ExtraShellGlassObjects == null) return null;
            int first = OutsideInPortals.s_OutsideInApertures.Count - row.ExtraShellGlassObjects.Length;
            if (window < first || window - first >= row.ExtraShellGlassObjects.Length) return null;
            string want = row.ExtraShellGlassObjects[window - first];
            if (string.IsNullOrEmpty(want)) return null;

            MeshFilter best = null;
            var filters = instance.ExteriorShell.GetComponentsInChildren<MeshFilter>(true);
            for (int index = 0; index < filters.Length; index++)
            {
                var meshFilter = filters[index];
                if (meshFilter == null || meshFilter.sharedMesh == null || !meshFilter.sharedMesh.isReadable) continue;
                if (!meshFilter.gameObject.name.StartsWith(want, System.StringComparison.Ordinal)) continue;
                if (best == null || meshFilter.sharedMesh.vertexCount > best.sharedMesh.vertexCount) best = meshFilter;
            }
            if (best == null) return null;

            Vector3[] local = best.sharedMesh.vertices; int[] triangles = best.sharedMesh.triangles;
            Transform transform = best.transform;
            float halfWidth = pane.Width * 0.5f + 0.05f, halfHeight = pane.Height * 0.5f + 0.05f;
            var facingOut = new List<Vector3>(); var either = new List<Vector3>();
            for (int deepIndex = 0; deepIndex + 2 < triangles.Length; deepIndex += 3)
            {
                Vector3 firstCorner = transform.TransformPoint(local[triangles[deepIndex]]), secondCorner = transform.TransformPoint(local[triangles[deepIndex + 1]]), thirdCorner = transform.TransformPoint(local[triangles[deepIndex + 2]]);
                bool inside = true;
                for (int cornerIndex = 0; cornerIndex < 3 && inside; cornerIndex++)
                {
                    Vector3 offset = (cornerIndex == 0 ? firstCorner : cornerIndex == 1 ? secondCorner : thirdCorner) - pane.Center;
                    inside = Mathf.Abs(Vector3.Dot(offset, pane.Right)) <= halfWidth && Mathf.Abs(Vector3.Dot(offset, pane.Up)) <= halfHeight && Mathf.Abs(Vector3.Dot(offset, pane.Outward)) <= 0.15f;
                }
                if (!inside) continue;
                either.Add(firstCorner); either.Add(secondCorner); either.Add(thirdCorner);
                if (Vector3.Dot(Vector3.Cross(secondCorner - firstCorner, thirdCorner - firstCorner).normalized, pane.Outward) > 0.5f) { facingOut.Add(firstCorner); facingOut.Add(secondCorner); facingOut.Add(thirdCorner); }
            }
            var glass = facingOut.Count > 0 ? facingOut : either;
            if (glass.Count == 0) return null;
            List<FrostPane> panes = SplitFrostIntoPanes(glass.ToArray(), pane.Center, pane.Right, pane.Up);
            return panes.Count > 1 ? panes : null;
        }

        // x, y = lowest and highest across the sheet; z, w = lowest and highest up it.
        private static Vector4 TextureCoordinateRectangleOf(Vector2[] uvs, int[] indices)
        {
            int length = indices != null ? indices.Length : uvs.Length;
            if (length == 0) return Vector4.zero;
            Vector2 first = uvs[indices != null ? indices[0] : 0];
            var rectangle = new Vector4(first.x, first.x, first.y, first.y);
            for (int index = 1; index < length; index++)
            {
                Vector2 textureCoordinate = uvs[indices != null ? indices[index] : index];
                rectangle.x = Mathf.Min(rectangle.x, textureCoordinate.x); rectangle.y = Mathf.Max(rectangle.y, textureCoordinate.x);
                rectangle.z = Mathf.Min(rectangle.z, textureCoordinate.y); rectangle.w = Mathf.Max(rectangle.w, textureCoordinate.y);
            }
            return rectangle;
        }

        private static float TextureCoordinateRectangleDistance(Vector4 firstRectangle, Vector4 secondRectangle)
        {
            return Mathf.Max(Mathf.Max(Mathf.Abs(firstRectangle.x - secondRectangle.x), Mathf.Abs(firstRectangle.y - secondRectangle.y)), Mathf.Max(Mathf.Abs(firstRectangle.z - secondRectangle.z), Mathf.Abs(firstRectangle.w - secondRectangle.w)));
        }

        private static bool TryGetRoomGlassTextureCoordinateRectangle(InteriorWindowOpening opening, out Vector4 rectangle)
        {
            rectangle = Vector4.zero;
            if (opening.Glass == null) return false;
            for (int glassIndex = 0; glassIndex < opening.Glass.Count; glassIndex++)
            {
                var renderer = opening.Glass[glassIndex];
                if (renderer == null) continue;
                var filter = renderer.GetComponent<MeshFilter>();
                if (filter == null || filter.sharedMesh == null || !filter.sharedMesh.isReadable) continue;

                Vector2[] uvs = filter.sharedMesh.uv;
                if (uvs == null || uvs.Length == 0) continue;
                Material[] materials = renderer.sharedMaterials;
                for (int deepIndex = 0; deepIndex < materials.Length && deepIndex < filter.sharedMesh.subMeshCount; deepIndex++)
                {
                    if (materials[deepIndex] == null || !ShellWindows.IsShellGlassMaterial(materials[deepIndex])) continue;
                    int[] indices = filter.sharedMesh.GetTriangles(deepIndex);
                    if (indices == null || indices.Length == 0) continue;
                    rectangle = TextureCoordinateRectangleOf(uvs, indices);
                    return true;
                }
            }
            return false;
        }
    }
}
