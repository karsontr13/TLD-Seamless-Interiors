using Il2Cpp;
using MelonLoader;
using System.Collections.Generic;
using UnityEngine;

namespace SeamlessInteriors
{
    // The glass of a room window: shown, cleared, made and re-materialled.
    internal static class RoomWindowPanes
    {
        public static bool IsWindowPaneCleared(int openingIndex)
        {
            if (openingIndex < 0 || openingIndex >= WindowPortals.s_WindowPaneCleared.Count) return false;
            return WindowPortals.s_WindowPaneCleared[openingIndex];
        }

        public static void SetWindowPaneCleared(int openingIndex, bool cleared)
        {
            if (openingIndex < 0 || openingIndex >= WindowPortals.s_WindowPortalOpenings.Count) return;
            if (openingIndex >= WindowPortals.s_WindowPaneCleared.Count) return;
            // With the cover layers a cleaned pane frosts over again, and wiping it again restarts its clock.
            if (WindowPortals.s_WindowPaneCleared[openingIndex] == cleared && !(cleared && CoverLayers.WindowCoverLayers)) return;

            // Through the shared state when this opening has a shell window, so the outside of the
            // same window follows. WindowFrostState.SetWindowCleaned comes back here through ApplyWindowPane.
            int window = openingIndex < WindowPortals.s_WindowPortalSpot.Count ? WindowPortals.s_WindowPortalSpot[openingIndex] : -1;
            // Without one, through the room window's own record, so it is still there next entry.
            if (window >= 0 && WindowPortals.s_WindowPortalInstanceId != null) WindowFrostState.SetWindowCleaned(WindowPortals.s_WindowPortalInstanceId, window, cleared);
            else if (WindowPortals.s_WindowPortalInstanceId != null) WindowFrostState.SetRoomWindowCleaned(WindowPortals.s_WindowPortalInstanceId, openingIndex, cleared);
            else ApplyWindowPane(openingIndex, cleared);

            if (ModLogger.IsVerbose)
                ModLogger.Info($"[WINPORTAL] window {openingIndex}: glass and snow {((cleared ? "removed." : "put back."))}");
        }

        // Does the work, unconditionally and without touching the shared state. Setup uses this to
        // bring a pane to the state it already has on record.
        internal static void ApplyWindowPane(int openingIndex, bool cleared)
        {
            if (openingIndex < 0 || openingIndex >= WindowPortals.s_WindowPortalOpenings.Count) return;
            if (openingIndex >= WindowPortals.s_WindowPaneCleared.Count) return;

            var opening = WindowPortals.s_WindowPortalOpenings[openingIndex];
            // The cover layers draw the window instead of the painted frost (CoverLayers.cs).
            if (CoverLayers.WindowCoverLayers)
            {
                SetGlassShown(opening.Glass, false);
                WindowPortals.s_WindowPaneCleared[openingIndex] = cleared;
                CoverLayers.MarkWindowCoverDirty();
                return;
            }
            SetGlassShown(opening.Glass, !cleared);
            SetRenderersEnabled(opening.Frost, !cleared && WindowPortals.InsideOutShowSnowSlab);
            if (!cleared && !WindowPortals.s_WindowPortalKeepsOwnGlass) GiveGlassTheFrostMaterial(opening.Glass);
            WindowPortals.s_WindowPaneCleared[openingIndex] = cleared;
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
            if (material == WindowPortals.s_WindowPortalFrostMaterial || material == s_WindowPortalClearGlassMaterial) return true;
            return material.name.StartsWith(GlassPieceOpenings.GLASS_MATERIAL_PREFIX) || material.name.StartsWith(GlassPieceOpenings.MANY_PANE_GLASS_MATERIAL_PREFIX) || IsWindowGlassMaterial(material);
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
                    int frostedAt = WindowPortals.s_WindowPortalFrostedGlass.IndexOf(renderers[index]);
                    if (frostedAt >= 0 && frostedAt < WindowPortals.s_WindowPortalFrostedGlassSaved.Count) asMade = WindowPortals.s_WindowPortalFrostedGlassSaved[frostedAt];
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
            if (WindowPortals.s_WindowPaneCleared.Count == 0) return false;
            for (int index = 0; index < WindowPortals.s_WindowPaneCleared.Count; index++) if (!WindowPortals.s_WindowPaneCleared[index]) return false;
            return true;
        }

        // A pane of glass for an opening that has none: one flat pane wearing the material of a real pane of the same house, with that pane's frost laid over it whole, turned and squashed to fit.
        internal static readonly List<GameObject> s_WindowPortalMadeGlass = new List<GameObject>();

        private const float MADE_GLASS_PAST_THE_RIM = 0.025f;

        private const float MADE_GLASS_DOWN = 0.001f;

        private const float MADE_GLASS_INTO_THE_ROOM = 0.006f;      // in front of the picture of the outdoors, which stands on the glass plane

        internal static Renderer MakeGlassForAnOpeningWithNone(InteriorWindowOpening opening, List<InteriorWindowOpening> all)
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
                if (WindowPortals.s_WindowPortalFrostedGlass.Contains(renderer))
                {
                    // Back from cleared: its glass slots wear the frost again.
                    if (!mixed || WindowPortals.s_WindowPortalFrostMaterial == null) continue;
                    Material[] again = renderer.sharedMaterials;
                    for (int deepIndex = 0; deepIndex < again.Length; deepIndex++) if (IsGlassSlot(again[deepIndex])) again[deepIndex] = WindowPortals.s_WindowPortalFrostMaterial;
                    renderer.sharedMaterials = again;
                    continue;
                }

                Material[] current = renderer.sharedMaterials;
                if (current == null || current.Length == 0 || current[0] == null) continue;
                int source = 0;
                if (mixed) for (int deepIndex = 0; deepIndex < current.Length; deepIndex++) if (IsGlassSlot(current[deepIndex])) { source = deepIndex; break; }

                if (WindowPortals.s_WindowPortalFrostMaterial == null)
                {
                    Shader shader = Shader.Find("Legacy Shaders/Transparent/Diffuse");
                    if (shader == null || current[source].mainTexture == null) return;

                    WindowPortals.s_WindowPortalFrostMaterial = new Material(shader);
                    WindowPortals.s_WindowPortalFrostMaterial.name = "SeamlessInteriors_FrostedGlassInside";
                    WindowPortals.s_WindowPortalFrostMaterial.mainTexture = current[source].mainTexture;
                    WindowPortals.s_WindowPortalFrostMaterial.mainTextureScale = current[source].mainTextureScale;
                    WindowPortals.s_WindowPortalFrostMaterial.mainTextureOffset = current[source].mainTextureOffset;
                    WindowPortals.s_WindowPortalFrostMaterial.renderQueue = WindowPortals.WINDOW_VIEW_OUT_FROST_QUEUE;   // after the view
                    WindowPortals.s_WindowPortalFrostMaterial.color = new Color(1f, 1f, 1f, Mathf.Clamp01(WindowPortals.InsideOutFrostStrength));
                }

                // Frame and glass in one renderer: only the glass slots wear the frost.
                var frosted = new Material[current.Length];
                for (int deepIndex = 0; deepIndex < frosted.Length; deepIndex++) frosted[deepIndex] = !mixed || IsGlassSlot(current[deepIndex]) ? WindowPortals.s_WindowPortalFrostMaterial : current[deepIndex];

                WindowPortals.s_WindowPortalFrostedGlass.Add(renderer);
                WindowPortals.s_WindowPortalFrostedGlassSaved.Add(current);
                renderer.sharedMaterials = frosted;
            }
        }

        // The levers are public fields a panel can write at any moment, so they are followed
        // rather than read once.
        internal static void FollowWindowFrostLevers()
        {
            if (WindowPortals.s_WindowPortalFrostMaterial != null)
            {
                float strength = Mathf.Clamp01(WindowPortals.InsideOutFrostStrength);
                if (WindowPortals.s_WindowPortalFrostMaterial.color.a != strength)
                    WindowPortals.s_WindowPortalFrostMaterial.color = new Color(1f, 1f, 1f, strength);
            }

            if (WindowPortals.s_WindowPortalSnowSlabApplied == WindowPortals.InsideOutShowSnowSlab) return;
            WindowPortals.s_WindowPortalSnowSlabApplied = WindowPortals.InsideOutShowSnowSlab;
            if (CoverLayers.WindowCoverLayers) { CoverLayers.MarkWindowCoverDirty(); return; }
            for (int index = 0; index < WindowPortals.s_WindowPaneCleared.Count && index < WindowPortals.s_WindowPortalOpenings.Count; index++)
                if (!WindowPortals.s_WindowPaneCleared[index]) SetRenderersEnabled(WindowPortals.s_WindowPortalOpenings[index].Frost, WindowPortals.InsideOutShowSnowSlab);
        }
    }
}
