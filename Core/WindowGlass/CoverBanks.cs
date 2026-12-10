using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using MelonLoader;
using UnityEngine;

namespace SeamlessInteriors
{
    // The bank of snow that settles along the bottom of a window.
    internal static class CoverBanks
    {
        private static Material s_FrameSnowHiddenMaterial;

        // Frame snow materials are hidden only when they are snow assets, never building surfaces that merely have "Snow" in their name.
        private static bool IsBuildingSurfaceSnow(Material material)
        {
            return material.name.StartsWith("GLB_", System.StringComparison.OrdinalIgnoreCase);
        }

        internal static void HideFrameSnowSlots(Transform paneRoot)
        {
            if (!CoverLayers.WindowCoverLayers || paneRoot == null) return;
            foreach (var renderer in paneRoot.GetComponentsInChildren<MeshRenderer>(true))
            {
                if (renderer == null) continue;
                var materials = renderer.sharedMaterials;
                if (materials.Length < 2) continue;
                bool changed = false;
                for (int deepIndex = 0; deepIndex < materials.Length; deepIndex++)
                {
                    var material = materials[deepIndex];
                    if (material == null || material.name.IndexOf("Snow", System.StringComparison.OrdinalIgnoreCase) < 0) continue;
                    if (IsBuildingSurfaceSnow(material))
                    {
                        ModLogger.Info($"[WINDOW] {renderer.gameObject.name}: '{material.name}' is a building surface, not frame snow; left drawn.");
                        continue;
                    }
                    ModLogger.Info($"[WINDOW] {renderer.gameObject.name}: '{material.name}' hidden as snow modelled into the frame.");
                    if (s_FrameSnowHiddenMaterial == null)
                    {
                        Shader shader = Shader.Find(OutsideInPortals.OUTSIDE_IN_FROST_SHADER);
                        if (shader == null) return;
                        s_FrameSnowHiddenMaterial = new Material(shader) { name = "SeamlessInteriors_HiddenFrameSnow", color = new Color(0f, 0f, 0f, 0f) };
                        s_FrameSnowHiddenMaterial.hideFlags = HideFlags.DontUnloadUnusedAsset;
                    }
                    materials[deepIndex] = s_FrameSnowHiddenMaterial;
                    changed = true;
                }
                if (changed) renderer.sharedMaterials = materials;
            }
        }

        // A pane with another pane just above it has a bar over its top.
        internal static void MarkBarsAbove(List<float[]> panes)
        {
            foreach (var pane in panes)
            {
                pane[4] = 0f;
                foreach (var other in panes)
                    if (other != pane && other[2] >= pane[3] - 0.01f && other[2] - pane[3] < 0.2f && other[0] < pane[1] && other[1] > pane[0]) pane[4] = 1f;
            }
        }

        // The game's own window snow (TRN_GroundSnowPaintyA on the frame's slab), lit like the rest of the scene.
        private static Material s_CoverBankMaterial;

        // The preferred bank snow look; kept as a copy once seen so a region without it still has it.
        private const string COVER_BANK_PREFERRED = "TRN_Snow_A07";

        private static Material s_CoverBankPreferred;

        private static float s_CoverBankSearchAt;

        internal static Material CoverBankMaterial(InteriorWindowOpening opening)
        {
            // Looked for at most every half minute: the search walks every material loaded.
            if (s_CoverBankPreferred == null && Time.realtimeSinceStartup >= s_CoverBankSearchAt)
            {
                s_CoverBankSearchAt = Time.realtimeSinceStartup + 30f;
                foreach (var material in Resources.FindObjectsOfTypeAll<Material>())
                    if (material != null && material.name == COVER_BANK_PREFERRED)
                    {
                        s_CoverBankPreferred = new Material(material) { name = COVER_BANK_PREFERRED + "_SeamlessInteriors" };
                        s_CoverBankPreferred.hideFlags = HideFlags.DontUnloadUnusedAsset;
                        break;
                    }
            }
            if (s_CoverBankPreferred != null) return s_CoverBankPreferred;

            if (opening.Frost != null)
                for (int index = 0; index < opening.Frost.Count; index++)
                    if (opening.Frost[index] != null && opening.Frost[index].sharedMaterial != null) return s_CoverBankMaterial = opening.Frost[index].sharedMaterial;
            if (s_CoverBankMaterial != null) return s_CoverBankMaterial;
            foreach (var material in Resources.FindObjectsOfTypeAll<Material>())
                if (material != null && material.name.StartsWith("TRN_GroundSnowPaintyA")) return s_CoverBankMaterial = material;
            return null;
        }

        private static float CoverSmooth(float inputValue) { inputValue = CoverLayers.ClampToUnit(inputValue); return inputValue * inputValue * (3f - 2f * inputValue); }

        [System.Runtime.CompilerServices.MethodImpl(CoverLayers.CoverOptimised)]

        private static Vector3 CoverPoint(WindowCoverLayer layer, float right, float up, float outward)
        {
            // Field by field, as for Color32: Vector3 sums are calls into the game here.
            Vector3 layerCenter = layer.Center, layerRight = layer.Right, layerUp = layer.Up, layerOutward = layer.Outward;
            var worldPoint = default(Vector3);
            worldPoint.x = layerCenter.x + layerRight.x * right + layerUp.x * up + layerOutward.x * outward;
            worldPoint.y = layerCenter.y + layerRight.y * right + layerUp.y * up + layerOutward.y * outward;
            worldPoint.z = layerCenter.z + layerRight.z * right + layerUp.z * up + layerOutward.z * outward;
            return worldPoint;
        }

        // Each pane's bank: a face against the glass, a top that slumps away outside, and closed ends.
        internal static void BuildCoverBank(WindowCoverLayer layer, float snow)
        {
            long perf = PerfProbe.Begin();
            PerfProbe.Count(PerfHit.CoverBanks);
            try { BuildCoverBankTimed(layer, snow); } finally { PerfProbe.End(PerfSection.CoverBank, perf); }
        }

        [System.Runtime.CompilerServices.MethodImpl(CoverLayers.CoverOptimised)]

        private static void BuildCoverBankTimed(WindowCoverLayer layer, float snow)
        {
            const int columnCount = CoverLayers.BANK_COLUMNS, rows = CoverLayers.BANK_ROWS + CoverLayers.BANK_ROUND_ROWS, columns = columnCount + 1;
            // Per pane: the face on the glass, the top and rounded face as a grid, two end caps.
            const int paneVerts = 2 * columns + (rows + 1) * columns + 2 * (rows + 2);
            const int paneTris = (columnCount + rows * columnCount + 2 * rows) * 6;
            if (layer.BankNoise == null) PrepareBankNoise(layer);
            int panes = layer.Panes.Count;
            if (snow <= 0f || panes == 0) { layer.SnowShown = snow; return; }

            int vertexCount = panes * paneVerts;
            if (layer.BankVerts == null || layer.BankVerts.Length != vertexCount)
            {
                layer.BankVerts = new Vector3[vertexCount];
                layer.BankTextureCoordinates = new Vector2[vertexCount];
                layer.BankTrisSet = false;
            }
            var vertices = layer.BankVerts; var uvs = layer.BankTextureCoordinates;
            int[] triangles = layer.BankTrisSet ? null : new int[panes * paneTris];
            int vertexCursor = 0, triangleCursor = 0;

            // The dunes roll while snow builds and settle into a full pane at the end.
            float roll = snow * (1f - snow * snow);
            var tops = s_BankTops;
            for (int paneIndex = 0; paneIndex < panes; paneIndex++)
            {
                var pane = layer.Panes[paneIndex];
                int seed = layer.Seed * 13 + paneIndex * 7;
                float paneLeft = pane[0], paneWidth = pane[1] - pane[0], paneBottom = pane[2] - layer.BankTuck, paneHeight = pane[3] - paneBottom;
                // A pane too narrow to hold snow still keeps its place in the mesh, folded flat.
                bool flat = paneWidth < 0.05f;
                float fullTop = pane[4] > 0f ? 1f - layer.BankUnderBar / paneHeight : 1f;
                float sideLeft = CoverLayers.CoverHash(seed, 1) > 0.45f ? 1f : -0.6f, sideRight = CoverLayers.CoverHash(seed, 2) > 0.45f ? 1f : -0.6f;
                float textureOffsetX = CoverLayers.CoverHash(seed, 11) * 7f, textureOffsetY = CoverLayers.CoverHash(seed, 12) * 7f;
                int noiseBase = paneIndex * (columns * (rows + 2));
                ComputeBankTops(new SnowBank { Layer = layer, PaneLeft = paneLeft, PaneBottom = paneBottom, PaneWidth = paneWidth, ColumnCount = columnCount, Columns = columns, Rows = rows, NoiseBase = noiseBase, Tops = tops }, paneHeight, sideLeft, sideRight, seed, snow, fullTop, roll, flat);

                int front = vertexCursor;
                for (int innerIndex = 0; innerIndex <= columnCount; innerIndex++)
                {
                    float columnX = paneLeft + paneWidth * innerIndex / columnCount;
                    vertices[vertexCursor] = CoverPoint(layer, columnX, paneBottom, layer.BankStandOff); uvs[vertexCursor++] = BankTextureCoordinate(textureOffsetX, textureOffsetY, columnX, paneBottom);
                    vertices[vertexCursor] = CoverPoint(layer, columnX, tops[innerIndex], layer.BankStandOff); uvs[vertexCursor++] = BankTextureCoordinate(textureOffsetX, textureOffsetY, columnX, tops[innerIndex]);
                }
                if (triangles != null)
                    for (int innerIndex = 0; innerIndex < columnCount; innerIndex++)
                    {
                        int quadStart = front + innerIndex * 2;
                        triangles[triangleCursor++] = quadStart; triangles[triangleCursor++] = quadStart + 1; triangles[triangleCursor++] = quadStart + 2; triangles[triangleCursor++] = quadStart + 1; triangles[triangleCursor++] = quadStart + 3; triangles[triangleCursor++] = quadStart + 2;
                    }

                // The top slumps away from the glass, then rolls over in a rounded face down to the sill:
                // the face seen from outside.
                int top = vertexCursor;
                for (int innerIndex = 0; innerIndex <= rows; innerIndex++)
                    for (int deepIndex = 0; deepIndex <= columnCount; deepIndex++)
                    {
                        float columnX = paneLeft + paneWidth * deepIndex / columnCount, bankHeight, bankOutward;
                        BankProfile(layer, tops[deepIndex], paneBottom, innerIndex, layer.BankNoise[noiseBase + innerIndex * columns + deepIndex], out bankHeight, out bankOutward);
                        vertices[vertexCursor] = CoverPoint(layer, columnX, bankHeight, bankOutward); uvs[vertexCursor++] = BankTextureCoordinate(textureOffsetX, textureOffsetY, columnX, bankOutward - bankHeight + 1.5f);
                    }
                if (triangles != null)
                    for (int innerIndex = 0; innerIndex < rows; innerIndex++)
                        for (int deepIndex = 0; deepIndex < columnCount; deepIndex++)
                        {
                            int rowStart = top + innerIndex * columns + deepIndex, nextRowStart = rowStart + columns;
                            triangles[triangleCursor++] = rowStart; triangles[triangleCursor++] = nextRowStart; triangles[triangleCursor++] = rowStart + 1; triangles[triangleCursor++] = rowStart + 1; triangles[triangleCursor++] = nextRowStart; triangles[triangleCursor++] = nextRowStart + 1;
                        }

                AddBankEndCaps(new SnowBank { Layer = layer, PaneLeft = paneLeft, PaneBottom = paneBottom, PaneWidth = paneWidth, ColumnCount = columnCount, Columns = columns, Rows = rows, NoiseBase = noiseBase, Tops = tops }, ref vertexCursor, vertices, uvs, textureOffsetX, textureOffsetY, triangles, ref triangleCursor);

                // Folded to one point: nothing to draw.
                if (flat)
                    for (int deepIndex = front + 1; deepIndex < vertexCursor; deepIndex++) { vertices[deepIndex] = vertices[front]; uvs[deepIndex] = uvs[front]; }
            }

            // The mesh keeps its triangles: only the points move as the snow builds.
            var mesh = layer.BankMesh;
            mesh.vertices = vertices;
            mesh.uv = uvs;
            if (triangles != null) { mesh.triangles = triangles; layer.BankTrisSet = true; }
            mesh.RecalculateNormals();
            mesh.RecalculateBounds();
            layer.SnowShown = snow;
        }

        // The height of the snow bank at each column of a pane.
        private static void ComputeBankTops(SnowBank bank, float paneHeight, float sideLeft, float sideRight, int seed, float snow, float fullTop, float roll, bool flat)
        {
            for (int innerIndex = 0; innerIndex <= bank.ColumnCount; innerIndex++)
            {
                float columnFraction = (float)innerIndex / bank.ColumnCount, scaledX = columnFraction * bank.PaneWidth / paneHeight;
                float leftEdgeFalloff = CoverSmooth(1f - columnFraction * bank.PaneWidth / CoverLayers.BANK_SIDE_WIDTH), rightEdgeFalloff = CoverSmooth(1f - (1f - columnFraction) * bank.PaneWidth / CoverLayers.BANK_SIDE_WIDTH);
                // Sampled along the snow amount too, so the bank rises unevenly instead of just scaling up.
                float shape = (leftEdgeFalloff * sideLeft + rightEdgeFalloff * sideRight) * CoverLayers.BANK_SIDE_RISE
                            + (CoverLayers.CoverFbm(scaledX * 1.4f + seed, snow * CoverLayers.BANK_DRIFT, 3) - 0.5f) * 1.8f
                            + (CoverLayers.CoverFbm(scaledX * 9f + seed, 3.5f + snow * CoverLayers.BANK_DRIFT * 2f, 2) - 0.5f) * 0.15f;
                // Even a full pane keeps small gaps along its top.
                float gap = bank.Layer.BankNoise[bank.NoiseBase + (bank.Rows + 1) * bank.Columns + innerIndex];
                float level = snow * (fullTop + 0.03f - gap) + shape * roll;
                float cap = fullTop - gap * snow;
                bank.Tops[innerIndex] = flat ? bank.PaneBottom : bank.PaneBottom + CoverLayers.ClampToUnit(level < cap ? level : cap) * paneHeight;
                if (bank.Layer.Outline != null && !flat) bank.Tops[innerIndex] = Mathf.Max(bank.PaneBottom, Mathf.Min(bank.Tops[innerIndex], ShapedGlass.OutlineTop(bank.Layer.Outline, bank.PaneLeft + bank.PaneWidth * innerIndex / bank.ColumnCount, bank.Tops[innerIndex])));
            }
        }

        // Closes both ends of a pane's snow bank.
        private static void AddBankEndCaps(SnowBank bank, ref int vertexCursor, Vector3[] vertices, Vector2[] uvs, float textureOffsetX, float textureOffsetY, int[] triangles, ref int triangleCursor)
        {
            // End caps, both windings so they show from either side.
            for (int capIndex = 0; capIndex < 2; capIndex++)
            {
                int index = capIndex == 0 ? 0 : bank.ColumnCount;
                float columnX = bank.PaneLeft + bank.PaneWidth * index / bank.ColumnCount;
                int capStart = vertexCursor;
                vertices[vertexCursor] = CoverPoint(bank.Layer, columnX, bank.PaneBottom, bank.Layer.BankStandOff); uvs[vertexCursor++] = BankTextureCoordinate(textureOffsetX, textureOffsetY, 0f, bank.PaneBottom);
                for (int innerIndex = 0; innerIndex <= bank.Rows; innerIndex++)
                {
                    float bankHeight, bankOutward;
                    BankProfile(bank.Layer, bank.Tops[index], bank.PaneBottom, innerIndex, bank.Layer.BankNoise[bank.NoiseBase + innerIndex * bank.Columns + index], out bankHeight, out bankOutward);
                    vertices[vertexCursor] = CoverPoint(bank.Layer, columnX, bankHeight, bankOutward); uvs[vertexCursor++] = BankTextureCoordinate(textureOffsetX, textureOffsetY, bankOutward, bankHeight);
                }
                if (triangles != null)
                    for (int innerIndex = 1; innerIndex <= bank.Rows; innerIndex++)
                    {
                        triangles[triangleCursor++] = capStart; triangles[triangleCursor++] = capStart + innerIndex + 1; triangles[triangleCursor++] = capStart + innerIndex;
                        triangles[triangleCursor++] = capStart; triangles[triangleCursor++] = capStart + innerIndex; triangles[triangleCursor++] = capStart + innerIndex + 1;
                    }
            }
        }

        private static readonly float[] s_BankTops = new float[CoverLayers.BANK_COLUMNS + 1];

        // The bank's shape parts that do not change with the snow, computed once per window instead of on every rebuild.
        [System.Runtime.CompilerServices.MethodImpl(CoverLayers.CoverOptimised)]
        private static void PrepareBankNoise(WindowCoverLayer layer)
        {
            const int columnCount = CoverLayers.BANK_COLUMNS, rows = CoverLayers.BANK_ROWS + CoverLayers.BANK_ROUND_ROWS, columns = columnCount + 1;
            var noise = new float[layer.Panes.Count * columns * (rows + 2)];
            for (int paneIndex = 0; paneIndex < layer.Panes.Count; paneIndex++)
            {
                var pane = layer.Panes[paneIndex];
                int seed = layer.Seed * 13 + paneIndex * 7, noiseBase = paneIndex * columns * (rows + 2);
                float paneLeft = pane[0], paneWidth = pane[1] - pane[0], paneHeight = pane[3] - (pane[2] - layer.BankTuck);
                for (int innerIndex = 0; innerIndex <= columnCount; innerIndex++)
                {
                    float columnX = paneLeft + paneWidth * innerIndex / columnCount, scaledX = (float)innerIndex / columnCount * paneWidth / paneHeight;
                    for (int deepIndex = 0; deepIndex <= rows; deepIndex++)
                    {
                        int edgeRow = deepIndex < CoverLayers.BANK_ROWS ? deepIndex : CoverLayers.BANK_ROWS;
                        float depthFraction = (float)edgeRow / CoverLayers.BANK_ROWS;
                        noise[noiseBase + deepIndex * columns + innerIndex] = (CoverLayers.CoverFbm(columnX * 6f + seed, depthFraction * 3f, 2) - 0.5f) * 0.2f * depthFraction;
                    }
                    noise[noiseBase + (rows + 1) * columns + innerIndex] = CoverLayers.ClampToUnit((CoverLayers.CoverFbm(scaledX * 3f + seed * 1.7f, 7.5f, 3) - 0.45f) * 4f) * CoverLayers.BANK_TOP_GAPS;
                }
            }
            layer.BankNoise = noise;
        }

        // Where the snow texture is read for a bank point; each pane starts at its own offset so long windows do not repeat blots.
        private static Vector2 BankTextureCoordinate(float textureOffsetX, float textureOffsetY, float across, float up)
        {
            var textureCoordinate = default(Vector2);
            textureCoordinate.x = across * CoverLayers.BANK_TEXTURE_COORDINATE_SCALE + textureOffsetX; textureCoordinate.y = up * CoverLayers.BANK_TEXTURE_COORDINATE_SCALE + textureOffsetY;
            return textureCoordinate;
        }

        // One point of the bank's cross-section: the top, lower the further it lies out from the glass,
        // then a quarter ellipse from its outer edge down to the sill.
        private static void BankProfile(WindowCoverLayer layer, float top, float bottom, int row, float wobble, out float height, out float outward)
        {
            int edgeRow = row < CoverLayers.BANK_ROWS ? row : CoverLayers.BANK_ROWS;
            float depthFraction = (float)edgeRow / CoverLayers.BANK_ROWS;
            height = bottom + (top - bottom) * (1f - layer.BankSlump * depthFraction * depthFraction + wobble);
            outward = layer.BankStandOff + layer.BankDepth * depthFraction;
            if (row <= CoverLayers.BANK_ROWS) return;
            float rise = height - bottom;
            float angle = 1.5708f * (row - CoverLayers.BANK_ROWS) / CoverLayers.BANK_ROUND_ROWS;
            float reach = rise * 0.6f + 0.005f;
            outward += (layer.BankReach < reach ? layer.BankReach : reach) * (float)System.Math.Sin(angle);
            height = bottom + rise * (float)System.Math.Cos(angle);
        }

        // Frost is lit by the day outside, not by the room: lit by the room it read as a white wall.
        internal static Color CoverSnowLight()
        {
            Color fog = RenderSettings.fogColor;
            Color ambient = RenderSettings.ambientLight;
            float level = (ambient.r + ambient.g + ambient.b) / 3f;
            // Under a skybox ambient the flat colour is not the light:
            // the day's level is taken from the fog then.
            if (RenderSettings.ambientMode == UnityEngine.Rendering.AmbientMode.Skybox)
                level = Mathf.Max(level, (fog.r + fog.g + fog.b) / 3f * 0.8f);
            Color snowColor = Color.Lerp(fog, Color.white, 0.55f) * Mathf.Clamp(level * 1.35f, 0.05f, 1.1f);
            snowColor.a = 1f;
            return snowColor;
        }

        // Indoors the frost and bank use the outdoor ambient the window views are drawn with, scaled per layer.
        private const float COVER_OUTDOOR_FROST = 0.85f, COVER_OUTDOOR_BANK = 2.2f, COVER_OUTDOOR_BANK_BLUE = 2.4f;

        private const float COVER_BANK_TINT_MAXIMUM = 1.2f, COVER_BANK_TINT_MAXIMUM_BLUE = 1.3f;

        // The last light, for layers made between two reads.
        internal static Color s_CoverLight = new Color(0.3f, 0.3f, 0.3f, 1f), s_CoverBankLight = Color.white;

        private static readonly MaterialPropertyBlock s_CoverBankTint = new MaterialPropertyBlock();

        // The frost's colour and the bank's tint for this second's light.
        internal static void CoverRoomLight(out Color frost, out Color bank)
        {
            long perf = PerfProbe.Begin();
            try { CoverRoomLightTimed(out frost, out bank); } finally { PerfProbe.End(PerfSection.CoverLight, perf); }
        }

        private static void CoverRoomLightTimed(out Color frost, out Color bank)
        {
            Color outdoor;
            if (!ClonedInteriorLightingGuard.TryGetExteriorLight(out outdoor)) { frost = CoverSnowLight(); bank = Color.white; return; }
            float level = (outdoor.r + outdoor.g + outdoor.b) / 3f;
            float brightnessScale = Mathf.Clamp(level * COVER_OUTDOOR_FROST, 0.02f, 1.1f) / Mathf.Max(level, 0.0001f);
            frost = new Color(outdoor.r * brightnessScale, outdoor.g * brightnessScale, outdoor.b * brightnessScale, 1f);
            bank = new Color(Mathf.Min(frost.r * COVER_OUTDOOR_BANK, COVER_BANK_TINT_MAXIMUM), Mathf.Min(frost.g * COVER_OUTDOOR_BANK, COVER_BANK_TINT_MAXIMUM),
                             Mathf.Min(frost.b * COVER_OUTDOOR_BANK_BLUE, COVER_BANK_TINT_MAXIMUM_BLUE), 1f);
        }

        // The rock-snow material has no _Color: its snow colour is what is darkened.
        internal static void TintCoverBank(WindowCoverLayer layer, Color tint)
        {
            if (layer == null || layer.BankGameObject == null) return;
            var renderer = layer.BankGameObject.GetComponent<MeshRenderer>();
            var material = renderer != null ? renderer.sharedMaterial : null;
            if (material == null) return;
            s_CoverBankTint.Clear();
            if (material.HasProperty("_SnowColor")) s_CoverBankTint.SetColor("_SnowColor", material.GetColor("_SnowColor") * tint);
            else s_CoverBankTint.SetColor("_Color", tint);
            renderer.SetPropertyBlock(s_CoverBankTint);
        }
    }
}
