using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using MelonLoader;
using UnityEngine;

namespace SeamlessInteriors
{
    // Paints the frost texture of a window cover.
    internal static class CoverFrostPainting
    {
        // Made once a session per size, seed and shape: the same room's windows came back with every entry and
        // were worked out again, 0.7 to 1 s each in the background and 8 MB of arrays a window.
        private const int COVER_TABLES_KEEP = 48;

        private static readonly Dictionary<string, CoverTables> s_CoverTablesMade = new Dictionary<string, CoverTables>();

        private static readonly Queue<string> s_CoverTablesOrder = new Queue<string>();

        private static readonly object s_CoverTablesLock = new object();

        private static string CoverTablesKey(int size, int seed, float aspect)
        {
            return size + ":" + seed + ":" + Mathf.RoundToInt(aspect * 1000f);
        }

        // The tables take a tenth of a second or more a window; worked out on the main thread they stalled the entry.
        internal static void StartCoverTables(WindowCoverLayer layer, float aspect)
        {
            layer.Aspect = aspect;
            string key = CoverTablesKey(layer.FrostSize, layer.Seed, aspect);
            lock (s_CoverTablesLock)
            {
                CoverTables made;
                if (s_CoverTablesMade.TryGetValue(key, out made)) { layer.Tables = made; layer.Ready = true; return; }
            }
            int size = layer.FrostSize, seed = layer.Seed;
            System.Threading.ThreadPool.QueueUserWorkItem(_ =>
            {
                var watch = System.Diagnostics.Stopwatch.StartNew();
                try
                {
                    var tables = PrepareCoverPixels(size, aspect, seed);
                    lock (s_CoverTablesLock)
                    {
                        if (!s_CoverTablesMade.ContainsKey(key))
                        {
                            s_CoverTablesMade[key] = tables;
                            s_CoverTablesOrder.Enqueue(key);
                            while (s_CoverTablesOrder.Count > COVER_TABLES_KEEP) s_CoverTablesMade.Remove(s_CoverTablesOrder.Dequeue());
                        }
                    }
                    layer.Tables = tables;
                }
                catch (System.Exception exception) { layer.Error = exception.Message; }
                layer.PrepareMilliseconds = watch.ElapsedMilliseconds;
                layer.Ready = true;
            });
        }

        // Separable box blur, for the soft glow around the ferns.
        private static float[] CoverBlur(float[] source, int size, int radius)
        {
            var intermediate = new float[size * size]; var destination = new float[size * size];
            float norm = 1f / (2 * radius + 1);
            for (int rowIndex = 0; rowIndex < size; rowIndex++)
            {
                float runningSum = 0;
                for (int columnIndex = -radius; columnIndex < size + radius; columnIndex++)
                {
                    int addIndex = columnIndex + radius, removeIndex = columnIndex - radius - 1;
                    if (addIndex >= 0 && addIndex < size) runningSum += source[rowIndex * size + addIndex];
                    if (removeIndex >= 0 && removeIndex < size) runningSum -= source[rowIndex * size + removeIndex];
                    if (columnIndex >= 0 && columnIndex < size) intermediate[rowIndex * size + columnIndex] = runningSum * norm;
                }
            }
            for (int columnIndex = 0; columnIndex < size; columnIndex++)
            {
                float runningSum = 0;
                for (int rowIndex = -radius; rowIndex < size + radius; rowIndex++)
                {
                    int addIndex = rowIndex + radius, removeIndex = rowIndex - radius - 1;
                    if (addIndex >= 0 && addIndex < size) runningSum += intermediate[addIndex * size + columnIndex];
                    if (removeIndex >= 0 && removeIndex < size) runningSum -= intermediate[removeIndex * size + columnIndex];
                    if (rowIndex >= 0 && rowIndex < size) destination[rowIndex * size + columnIndex] = runningSum * norm;
                }
            }
            return destination;
        }

        // Everything that does not change with the cover, so a fill is a few sums a pixel.
        private static CoverTables PrepareCoverPixels(int size, float aspect, int seed)
        {
            var sketch = new FrostSketch { Size = size, Aspect = aspect, Rng = new System.Random(seed * 7919 + 13), Time = new float[size * size], Vein = new float[size * size] };
            for (int index = 0; index < size * size; index++) sketch.Time[index] = 9f;
            sketch.Grow();
            float[] veinTime = sketch.Time, vein = sketch.Vein;
            float[] glow = CoverBlur(sketch.Vein, size, 4);
            float[] hazeTime = new float[size * size], grain = new float[size * size];
            float edgeScale = aspect < 1f ? aspect : 1f;
            for (int rowIndex = 0; rowIndex < size; rowIndex++)
                for (int columnIndex = 0; columnIndex < size; columnIndex++)
                {
                    float normalizedX = (columnIndex + 0.5f) / size, normalizedY = (rowIndex + 0.5f) / size, aspectX = normalizedX * aspect;
                    float edgeDistanceX = (normalizedX < 1f - normalizedX ? normalizedX : 1f - normalizedX) * aspect, edgeDistanceY = normalizedY < 1f - normalizedY ? normalizedY : 1f - normalizedY;
                    float edge = CoverLayers.ClampToUnit((edgeDistanceX < edgeDistanceY ? edgeDistanceX : edgeDistanceY) * 2f / edgeScale);
                    int index = rowIndex * size + columnIndex;
                    // The haze creeps in from the edges and gathers around the ferns first.
                    hazeTime[index] = edge * 0.85f + (CoverLayers.CoverFbm(aspectX * 3f + seed * 3.1f, normalizedY * 3f + seed * 1.7f, 4) - 0.5f) * 0.4f + 0.02f - glow[index] * 0.5f;
                    grain[index] = 0.5f + (CoverLayers.CoverHash(columnIndex + seed * 977, rowIndex) - 0.5f) * 0.45f + (CoverLayers.CoverFbm(aspectX * 28f + seed, normalizedY * 28f, 2) - 0.5f) * 0.7f;
                }
            float[] glassAlpha = new float[size * size];
            byte[] glassRedValues = new byte[size * size], glassGreenValues = new byte[size * size], glassBlueValues = new byte[size * size];
            PrepareCoverGlass(size, aspect, seed, glassAlpha, glassRedValues, glassGreenValues, glassBlueValues);
            return CoverTables.Encode(size, veinTime, vein, glow, hazeTime, grain, glassAlpha, glassRedValues, glassGreenValues, glassBlueValues);
        }

        // The see-through glass painted under the frost: blotches, strokes, edge mist, specks and chips; plain floats because it runs off the main thread.
        private static readonly float[] s_GlassDark = { 0.19f, 0.24f, 0.28f }, s_GlassLight = { 0.34f, 0.43f, 0.50f };

        private static readonly float[] s_GlassSpeck = { 0.59f, 0.66f, 0.72f }, s_GlassMist = { 0.62f, 0.70f, 0.75f };

        private static readonly float[] s_GlassChip = { 0.49f, 0.57f, 0.63f };   // speck toward light, 0.4

        private const float GLASS_DOT_CELL = 0.035f;

        private static void PrepareCoverGlass(int size, float aspect, int seed, float[] glassAlpha, byte[] glassRedValues, byte[] glassGreenValues, byte[] glassBlueValues)
        {
            var random = new System.Random(seed * 31 + 7);
            float seedOffset = (seed % 1000) * 13.7f;
            int chips = 1 + random.Next(2);
            var chipCenterXs = new float[chips]; var chipCenterYs = new float[chips]; var chipSizes = new float[chips]; var chipCosines = new float[chips]; var chipSines = new float[chips];
            for (int deepIndex = 0; deepIndex < chips; deepIndex++)
            {
                chipCenterXs[deepIndex] = (0.1f + (float)random.NextDouble() * 0.8f) * aspect; chipCenterYs[deepIndex] = 0.1f + (float)random.NextDouble() * 0.8f;
                chipSizes[deepIndex] = 0.012f + (float)random.NextDouble() * 0.012f;
                float turn = (float)random.NextDouble() * 6.28f; chipCosines[deepIndex] = (float)System.Math.Cos(turn); chipSines[deepIndex] = (float)System.Math.Sin(turn);
            }
            for (int rowIndex = 0; rowIndex < size; rowIndex++)
                for (int columnIndex = 0; columnIndex < size; columnIndex++)
                {
                    float normalizedX = (columnIndex + 0.5f) / size, normalizedY = (rowIndex + 0.5f) / size, aspectX = normalizedX * aspect;
                    float blotNoise = CoverLayers.CoverFbm(aspectX * 1.8f + seedOffset, normalizedY * 1.8f, 5);
                    float warp = CoverLayers.CoverFbm(aspectX * 1.5f + seedOffset + 40f, normalizedY * 1.5f, 2);
                    float stroke = CoverLayers.CoverFbm(aspectX * 1.2f + warp * 1.2f + seedOffset, normalizedY * 6f, 4);
                    float shade = CoverLayers.ClampToUnit((blotNoise - 0.40f) * 2.6f) * 0.55f + CoverLayers.ClampToUnit((stroke - 0.48f) * 3f) * 0.45f;
                    shade = CoverLayers.CLerp(shade, CoverLayers.FloorToWholeNumber(shade * 4f) / 4f, 0.5f);   // flat brush steps
                    float wisp = CoverLayers.ClampToUnit((CoverLayers.CoverFbm(aspectX * 3.5f + seedOffset + 90f, normalizedY * 3.5f, 5) - 0.58f) * 5f);
                    float tone = CoverLayers.ClampToUnit(shade * 0.8f + wisp * 0.5f);
                    float red = CoverLayers.CLerp(s_GlassDark[0], s_GlassLight[0], tone), green = CoverLayers.CLerp(s_GlassDark[1], s_GlassLight[1], tone), blue = CoverLayers.CLerp(s_GlassDark[2], s_GlassLight[2], tone);
                    float alpha = 0.12f + shade * 0.09f + wisp * 0.10f;

                    // Mist at the sides, thicker in the corners, with a ragged painted edge.
                    float exception = (normalizedX < 1f - normalizedX ? normalizedX : 1f - normalizedX) * aspect, edgeDistanceY = normalizedY < 1f - normalizedY ? normalizedY : 1f - normalizedY;
                    float rag = (CoverLayers.CoverFbm(aspectX * 7f + seedOffset + 200f, normalizedY * 7f, 4) - 0.5f) * 0.05f;
                    float side = CoverLayers.ClampToUnit(1f - ((exception < edgeDistanceY ? exception : edgeDistanceY) + rag) / 0.035f) * 0.75f;
                    float nook = CoverLayers.ClampToUnit(1f - ((float)System.Math.Sqrt(exception * edgeDistanceY) + rag * 1.5f) / 0.075f);
                    float fog = side > nook ? side : nook;
                    fog = CoverLayers.ClampToUnit(fog * fog * (3f - 2f * fog) * (0.75f + CoverLayers.CoverFbm(aspectX * 12f + seedOffset, normalizedY * 12f, 3) * 0.5f));
                    red = CoverLayers.CLerp(red, s_GlassMist[0], fog); green = CoverLayers.CLerp(green, s_GlassMist[1], fog); blue = CoverLayers.CLerp(blue, s_GlassMist[2], fog);
                    alpha = CoverLayers.CLerp(alpha, 0.78f, fog);

                    int dotCellX = CoverLayers.FloorToWholeNumber(aspectX / GLASS_DOT_CELL), dotCellY = CoverLayers.FloorToWholeNumber(normalizedY / GLASS_DOT_CELL);
                    if (CoverLayers.CoverHash(dotCellX + seed * 101, dotCellY) > 0.975f)
                    {
                        float dotCenterX = (dotCellX + 0.2f + CoverLayers.CoverHash(dotCellX, dotCellY + 7) * 0.6f) * GLASS_DOT_CELL, dotCenterY = (dotCellY + 0.2f + CoverLayers.CoverHash(dotCellX + 3, dotCellY) * 0.6f) * GLASS_DOT_CELL;
                        float dotRadius = 0.0025f + CoverLayers.CoverHash(dotCellX + 9, dotCellY + 9) * 0.003f;
                        if ((aspectX - dotCenterX) * (aspectX - dotCenterX) + (normalizedY - dotCenterY) * (normalizedY - dotCenterY) < dotRadius * dotRadius)
                        { red = s_GlassSpeck[0]; green = s_GlassSpeck[1]; blue = s_GlassSpeck[2]; alpha = alpha > 0.6f ? alpha : 0.6f; }
                    }
                    for (int deepIndex = 0; deepIndex < chips; deepIndex++)
                    {
                        float chipDeltaX = aspectX - chipCenterXs[deepIndex], chipDeltaY = normalizedY - chipCenterYs[deepIndex], localX = chipDeltaX * chipCosines[deepIndex] - chipDeltaY * chipSines[deepIndex], localY = chipDeltaX * chipSines[deepIndex] + chipDeltaY * chipCosines[deepIndex];
                        float chipDistance = System.Math.Max(System.Math.Abs(localX) * 1.3f, System.Math.Abs(localY)) + System.Math.Abs(localX + localY) * 0.35f;
                        if (chipDistance < chipSizes[deepIndex]) { red = s_GlassChip[0]; green = s_GlassChip[1]; blue = s_GlassChip[2]; alpha = alpha > 0.5f ? alpha : 0.5f; }
                    }
                    int index = rowIndex * size + columnIndex;
                    glassAlpha[index] = CoverLayers.ClampToUnit(alpha);
                    glassRedValues[index] = (byte)(CoverLayers.ClampToUnit(red) * 255f + 0.5f); glassGreenValues[index] = (byte)(CoverLayers.ClampToUnit(green) * 255f + 0.5f); glassBlueValues[index] = (byte)(CoverLayers.ClampToUnit(blue) * 255f + 0.5f);
                }
        }

        private static Color32 CoverPixel(float red, float green, float blue, float alpha)
        {
            // Field by field: a struct constructor is a call into the game here.
            var pixel = default(Color32);
            pixel.r = (byte)(CoverLayers.ClampToUnit(red) * 255f); pixel.g = (byte)(CoverLayers.ClampToUnit(green) * 255f); pixel.b = (byte)(CoverLayers.ClampToUnit(blue) * 255f); pixel.a = (byte)(CoverLayers.ClampToUnit(alpha) * 255f);
            return pixel;
        }

        internal static void FillCoverFrost(WindowCoverLayer layer, float frost)
        {
            // Asked for here, made a few rows a frame by PumpCoverFills: a room window's 512 x 512 in one go was
            // 23 ms. The texture keeps the old frost until the new one is whole.
            if (layer == null || layer.Tables == null) return;
            if (layer.FillNext >= 0 ? layer.FillTarget == frost : layer.FrostShown == frost) return;
            // A fill under way is not restarted for a smaller step than shows: it would never finish.
            if (layer.FillNext >= 0 && Mathf.Abs(frost - layer.FillTarget) < CoverLayers.COVER_FROST_STEP && (frost == 0f) == (layer.FillTarget == 0f)) return;
            layer.FillTarget = frost;
            layer.FillNext = 0;
        }

        // Pixels made a frame, across all the windows waiting.
        private const int COVER_FILL_PIXELS_PER_FRAME = 32768;

        internal static void PumpCoverFills(List<WindowCoverLayer> layers)
        {
            int budget = COVER_FILL_PIXELS_PER_FRAME;
            for (int layerIndex = 0; layerIndex < layers.Count && budget > 0; layerIndex++)
            {
                var layer = layers[layerIndex];
                if (layer == null || layer.FillNext < 0 || layer.Tables == null || layer.FrostTex == null) continue;
                long perf = PerfProbe.Begin();
                try { ContinueCoverFill(layer, ref budget); }
                finally { PerfProbe.End(PerfSection.CoverFill, perf); }
            }
        }

        // Fills the next rows of the layer's frost; the frame after the last rows uploads the texture.
        private static void ContinueCoverFill(WindowCoverLayer layer, ref int budget)
        {
            int count = layer.Tables.Vein.Length;
            if (layer.FillNext < count)
            {
                int end = System.Math.Min(count, layer.FillNext + budget);
                FillCoverRange(layer, layer.FillTarget, layer.FillNext, end);
                budget -= end - layer.FillNext;
                layer.FillNext = end;
                // The mips and the upload on a frame of their own: with the last rows they made the worst frame.
                return;
            }
            budget -= count / 4;

            CoverMips(layer.FrostBytes, layer.FrostSize);
            UploadCoverFrost(layer);
            layer.FrostShown = layer.FillTarget;
            layer.FillNext = -1;
            PerfProbe.Count(PerfHit.CoverFills);
            // Shown on the next frame, not the next once-a-second look.
            CoverLayers.s_CoverDirty = true;
        }

        private static void UploadCoverFrost(WindowCoverLayer layer)
        {
            var pin = GCHandle.Alloc(layer.FrostBytes, GCHandleType.Pinned);
            try { layer.FrostTex.LoadRawTextureData(pin.AddrOfPinnedObject(), layer.FrostBytes.Length); }
            finally { pin.Free(); }
            layer.FrostTex.Apply(false);
        }

        // Optimised from the first call; pixels are written straight into the texture bytes and the mips are built here.
        [MethodImpl(CoverLayers.CoverOptimised)]
        private static void FillCoverRange(WindowCoverLayer layer, float frost, int from, int end)
        {
            var coverTables = layer.Tables;
            float reach = frost * 1.15f, haze0 = frost * 0.06f;
            var veinTime = coverTables.VeinTime; var vein = coverTables.Vein; var hazeTime = coverTables.HazeTime; var grain = coverTables.Grain; var hazeGain = coverTables.HazeGain;
            var glassAlpha = coverTables.GlassAlpha; var glassRedValues = coverTables.GlassR; var glassGreenValues = coverTables.GlassG; var glassBlueValues = coverTables.GlassB; var mask = layer.FrostMask;
            var bytes = layer.FrostBytes;
            var brokenOpacity = layer.BrokenParts != 0 && layer.BrokenMask != null ? layer.BrokenMask.Opacity : null;
            var brokenWhite = brokenOpacity != null ? layer.BrokenMask.White : null;
            // Rows from the bottom up; above the clean's reach the frost is full whatever the record says.
            int size = layer.FrostSize;
            int reachEnds = layer.CleanTop < 1f ? Mathf.Clamp(Mathf.RoundToInt(layer.CleanTop * size), 0, size) * size : int.MaxValue;
            for (int index = from; index < end; index++)
            {
                bool full = index >= reachEnds;
                float currentReach = full ? 1.15f : reach, baseHaze = full ? 0.06f : haze0;
                float grainValue = grain[index] * CoverTables.GrainScale + CoverTables.GrainBase;
                float veinValue = vein[index] * CoverTables.UnitScale * CoverLayers.ClampToUnit((currentReach - veinTime[index] * CoverTables.TimeScale) * 12f);
                float haze = CoverLayers.ClampToUnit((currentReach - (hazeTime[index] * CoverTables.HazeScale + CoverTables.HazeBase)) * 2.5f);
                float frostAlpha = CoverLayers.ClampToUnit(baseHaze + haze * hazeGain[index] * CoverTables.GainScale + veinValue * 0.7f);
                float whiteness = CoverLayers.ClampToUnit(0.80f + 0.20f * veinValue + 0.05f * grainValue);
                // The frost laid over the glass.
                float glassShare = glassAlpha[index] * CoverTables.UnitScale * (1f - frostAlpha), all = frostAlpha + glassShare, glassWeight = glassShare * CoverTables.UnitScale;
                float inverseTotal = all > 0.0001f ? 1f / all : 0f;
                int byteOffset = index * 4;
                float red = CoverLayers.ClampToUnit((whiteness * 0.90f * frostAlpha + glassRedValues[index] * glassWeight) * inverseTotal);
                float green = CoverLayers.ClampToUnit((whiteness * 0.95f * frostAlpha + glassGreenValues[index] * glassWeight) * inverseTotal);
                float blue = CoverLayers.ClampToUnit((whiteness * frostAlpha + glassBlueValues[index] * glassWeight) * inverseTotal);
                float alpha = mask != null ? all * mask[index] : all;
                // A broken pane: its holes clear, its broken edge and cracks white.
                if (brokenOpacity != null)
                {
                    float white = brokenWhite[index];
                    if (white > 0f)
                    {
                        red += (BrokenGlass.BROKEN_GLASS_WHITE_RED - red) * white; green += (BrokenGlass.BROKEN_GLASS_WHITE_GREEN - green) * white; blue += (BrokenGlass.BROKEN_GLASS_WHITE_BLUE - blue) * white;
                        if (alpha < white * BrokenGlass.BROKEN_GLASS_WHITE_ALPHA) alpha = white * BrokenGlass.BROKEN_GLASS_WHITE_ALPHA;
                    }
                    alpha *= brokenOpacity[index];
                }
                bytes[byteOffset] = (byte)(red * 255f);
                bytes[byteOffset + 1] = (byte)(green * 255f);
                bytes[byteOffset + 2] = (byte)(blue * 255f);
                bytes[byteOffset + 3] = (byte)(CoverLayers.ClampToUnit(alpha) * 255f);
            }
        }

        // The RGBA32 mip chain after the first level, each a 2x2 average of the one before.
        internal static int CoverMipBytes(int size)
        {
            int total = 0;
            for (int levelSize = size; ; levelSize >>= 1) { total += levelSize * levelSize * 4; if (levelSize == 1) break; }
            return total;
        }

        [MethodImpl(CoverLayers.CoverOptimised)]
        private static void CoverMips(byte[] bytes, int size)
        {
            int sourceOffset = 0;
            for (int levelSize = size; levelSize > 1; levelSize >>= 1)
            {
                int half = levelSize >> 1, destinationOffset = sourceOffset + levelSize * levelSize * 4, row = levelSize * 4;
                for (int rowIndex = 0; rowIndex < half; rowIndex++)
                    for (int columnIndex = 0; columnIndex < half; columnIndex++)
                    {
                        int sourceIndex = sourceOffset + (rowIndex * 2) * row + columnIndex * 8, destinationIndex = destinationOffset + (rowIndex * half + columnIndex) * 4;
                        for (int channelIndex = 0; channelIndex < 4; channelIndex++)
                            bytes[destinationIndex + channelIndex] = (byte)((bytes[sourceIndex + channelIndex] + bytes[sourceIndex + 4 + channelIndex] + bytes[sourceIndex + row + channelIndex] + bytes[sourceIndex + row + 4 + channelIndex] + 2) >> 2);
                    }
                sourceOffset = destinationOffset;
            }
        }
    }
}
