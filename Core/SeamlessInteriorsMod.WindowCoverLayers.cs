using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using MelonLoader;
using UnityEngine;

namespace SeamlessInteriors
{
    public partial class SeamlessInteriorsMod
    {
        // The frost and snow drawn on the glass of the room the player is in (owner's look, 2026-10-13,
        // Tools/WindowFrostPrototype.md). Replaces the game's painted frost; the cover comes from WindowCover.cs.
        public static bool WindowCoverLayers = true;

        // The player's setting. Off: no growth and no banks; only a cleaned pane is drawn by the layers.
        internal static bool WindowCoverBuildUp => s_PrefWindowFrostSnowBuildUp == null || s_PrefWindowFrostSnowBuildUp.Value;

        private const int COVER_FROST_SIZE = 512;
        // How far the cover must move before the frost texture or the snow bank is made again.
        private const float COVER_FROST_STEP = 1f / 256f;
        private const float COVER_SNOW_STEP = 1f / 256f;

        // The snow bank outside each pane (owner's reference photo, 2026-10-13): metres and shape factors.
        private const int BANK_COLUMNS = 48, BANK_ROWS = 8, BANK_ROUND_ROWS = 5;
        // How far at most the rounded outer face bulges past the top's edge.
        private const float BANK_ROUND_REACH = 0.016f;
        private const float BANK_DEPTH = 0.018f, BANK_SLUMP = 0.45f;
        // Seen from the room, a 1.8 cm bank read as a thin cut-out: a 10 cm mound with a gentle top (owner's "C", 2026-10-20).
        private const float BANK_ROOM_VIEW_DEPTH = 0.075f, BANK_ROOM_VIEW_REACH = 0.025f, BANK_ROOM_VIEW_SLUMP = 0.12f;
        // Texture per metre, as the buildings' own snow is laid (0.09; at 2 the blots of the texture showed).
        private const float BANK_TEXTURE_COORDINATE_SCALE = 0.09f;
        private const float BANK_SIDE_WIDTH = 0.15f, BANK_SIDE_RISE = 0.35f, BANK_TOP_GAPS = 0.08f, BANK_DRIFT = 2.5f;
        // The pane bottom tucks this far under its bar, and a pane under another one hides this much of its top behind the bar.
        private const float BANK_TUCK = 0.03f, BANK_UNDER_BAR = 0.10f;
        // The view must stand at least this far out for the bank to fit in front of it.
        private const float COVER_BANK_OUTSIDE_NEEDS = 0.004f + BANK_DEPTH + BANK_ROUND_REACH;
        // A bank on the room side: its depth, all of it behind the frost moved this far into the room.
        private const float COVER_ROOM_SIDE_FROST_IN = 0.014f, COVER_ROOM_SIDE_STAND_OFF = 0.0005f;
        private const float COVER_ROOM_SIDE_DEPTH = 0.007f, COVER_ROOM_SIDE_REACH = 0.005f;

        private class WindowCoverLayer
        {
            public int Opening, Seed;
            public int FrostSize = COVER_FROST_SIZE;
            public GameObject FrostGameObject, BankGameObject;
            public Material FrostMaterial;
            public Texture2D FrostTex;
            public Mesh BankMesh;
            // The texture's RGBA32 bytes, mips included.
            public byte[] FrostBytes;
            // Per pixel, worked out once for the window's own shape.
            public CoverTables Tables;
            // Zero where a bar barely proud of the glass would be drawn over; null for none.
            public float[] FrostMask;
            public List<Vector2> Outline;   // a shaped pane's glass, triangles in across and up about Center
            // Panes in metres from Center along Right and Up: left, right, bottom, top, 1 when a bar sits above.
            public List<float[]> Panes;
            public Vector3 Center, Right, Up, Outward;
            public float FrostShown = -1f, SnowShown = -1f;
            // A fill under way: the cover it is for, and the next pixel to make (-1: none).
            public float FillTarget = -1f;
            public int FillNext = -1;
            // How far up the frost, as a fraction of its height from the bottom, a clean reaches. Above it the
            // frost is always full. 1 for every window but those in WindowsCleanedLowerThirdOnly.
            public float CleanTop = 1f;
            // The bank's depth out from the glass, its rounded face, and how it meets the bars.
            public float BankDepth = BANK_DEPTH, BankReach = BANK_ROUND_REACH, BankTuck = BANK_TUCK, BankUnderBar = BANK_UNDER_BAR;
            public float BankSlump = BANK_SLUMP;
            // How far from the glass the bank's flat face stands.
            public float BankStandOff = 0.004f;
            // The bank's mesh arrays and the noise its shape takes, kept between rebuilds.
            public float[] BankNoise;
            public Vector3[] BankVerts;
            public Vector2[] BankTextureCoordinates;
            public bool BankTrisSet;
            // Set by the worker thread once the per-pixel tables are done.
            public volatile bool Ready;
            public bool Shown;
            public string Error;
            public long PrepareMilliseconds;
        }

        private static readonly List<WindowCoverLayer> s_CoverLayers = new List<WindowCoverLayer>();
        private static string s_CoverLayersInstance;
        private static int s_CoverLayersBuilt;
        private static float s_CoverNextTick;
        private static bool s_CoverDirty;
        // The room the layers failed in; another room or save tries again.
        private static string s_CoverFailedIn;

        // Plain managed math: Mathf and Color calls cross into the game per call and are far too slow per pixel.
        // MethodImplOptions.AggressiveOptimization (512): this project builds against a framework that does not
        // name it, while the game's .NET 6 runtime honours it.
        internal const MethodImplOptions CoverOptimised = (MethodImplOptions)512;

        private static float C01(float inputValue) { return inputValue < 0f ? 0f : (inputValue > 1f ? 1f : inputValue); }
        private static float CLerp(float start, float end, float fraction) { return start + (end - start) * fraction; }
        private static int CFloor(float inputValue) { int index = (int)inputValue; return inputValue < index ? index - 1 : index; }

        [System.Runtime.CompilerServices.MethodImpl(CoverOptimised)]

        private static float CoverHash(int gridX, int gridY)
        {
            unchecked { int hash = gridX * 374761393 + gridY * 668265263; hash = (hash ^ (hash >> 13)) * 1274126177; return ((hash ^ (hash >> 16)) & 0xffff) / 65535f; }
        }

        [System.Runtime.CompilerServices.MethodImpl(CoverOptimised)]

        private static float CoverNoise(float coordinateX, float coordinateY)
        {
            int cellX = CFloor(coordinateX), cellY = CFloor(coordinateY);
            float fractionX = coordinateX - cellX, fractionY = coordinateY - cellY;
            fractionX = fractionX * fractionX * (3 - 2 * fractionX); fractionY = fractionY * fractionY * (3 - 2 * fractionY);
            return CLerp(CLerp(CoverHash(cellX, cellY), CoverHash(cellX + 1, cellY), fractionX), CLerp(CoverHash(cellX, cellY + 1), CoverHash(cellX + 1, cellY + 1), fractionX), fractionY);
        }

        [System.Runtime.CompilerServices.MethodImpl(CoverOptimised)]

        private static float CoverFbm(float coordinateX, float coordinateY, int octaves)
        {
            float total = 0, amp = 0.5f, norm = 0;
            for (int index = 0; index < octaves; index++) { total += CoverNoise(coordinateX, coordinateY) * amp; norm += amp; coordinateX = coordinateX * 2.03f + 17.1f; coordinateY = coordinateY * 2.03f + 9.7f; amp *= 0.5f; }
            return total / norm;
        }

        // The glass's own rectangle: its renderers' bounds laid on the opening's right and up.
        private static bool CoverRectangle(InteriorWindowOpening opening, out Vector3 center, out float width, out float height)
        {
            center = opening.GlassCenter; width = 0f; height = 0f;
            // A band's windows share one glass object: each is its own measured rectangle. Read from the glass,
            // seven of the hangar's eight front doors had none and got no frost layer, and the one that held
            // the glass switched it off for all eight (owner, 2026-10-23: "Inside is still messed up").
            if (opening.FromBand && opening.GlassWidth > 0f && opening.GlassHeight > 0f)
            {
                width = opening.GlassWidth; height = opening.GlassHeight;
                return true;
            }
            if (opening.Glass == null || opening.Glass.Count == 0) return false;
            float minimumRight = float.MaxValue, maximumRight = float.MinValue, minimumUp = float.MaxValue, maximumUp = float.MinValue;
            bool any = false;
            for (int glassIndex = 0; glassIndex < opening.Glass.Count; glassIndex++)
            {
                var renderer = opening.Glass[glassIndex];
                if (renderer == null) continue;
                var glassBounds = renderer.bounds;
                for (int innerIndex = 0; innerIndex < 8; innerIndex++)
                {
                    var cornerPoint = new Vector3((innerIndex & 1) == 0 ? glassBounds.min.x : glassBounds.max.x, (innerIndex & 2) == 0 ? glassBounds.min.y : glassBounds.max.y, (innerIndex & 4) == 0 ? glassBounds.min.z : glassBounds.max.z) - opening.GlassCenter;
                    float rightCoordinate = Vector3.Dot(cornerPoint, opening.Right), upCoordinate = Vector3.Dot(cornerPoint, opening.Up);
                    minimumRight = Mathf.Min(minimumRight, rightCoordinate); maximumRight = Mathf.Max(maximumRight, rightCoordinate); minimumUp = Mathf.Min(minimumUp, upCoordinate); maximumUp = Mathf.Max(maximumUp, upCoordinate);
                    any = true;
                }
            }
            if (!any) return false;
            // Some glass meshes run on below the frame behind the wall (Camp Office LakeCabinGlassB);
            // the game's own snow slab sits only in the frame, so its bottom is the pane's bottom.
            if (opening.Frost != null)
            {
                float slabMinimumUp = float.MaxValue;
                for (int frostIndex = 0; frostIndex < opening.Frost.Count; frostIndex++)
                {
                    var slab = opening.Frost[frostIndex];
                    if (slab == null) continue;
                    var frostBounds = slab.bounds;
                    for (int innerIndex = 0; innerIndex < 8; innerIndex++)
                    {
                        var frostCornerPoint = new Vector3((innerIndex & 1) == 0 ? frostBounds.min.x : frostBounds.max.x, (innerIndex & 2) == 0 ? frostBounds.min.y : frostBounds.max.y, (innerIndex & 4) == 0 ? frostBounds.min.z : frostBounds.max.z) - opening.GlassCenter;
                        slabMinimumUp = Mathf.Min(slabMinimumUp, Vector3.Dot(frostCornerPoint, opening.Up));
                    }
                }
                if (slabMinimumUp > minimumUp + 0.05f && slabMinimumUp < maximumUp - 0.2f) minimumUp = slabMinimumUp;
            }
            width = maximumRight - minimumRight; height = maximumUp - minimumUp;
            center = opening.GlassCenter + opening.Right * ((minimumRight + maximumRight) * 0.5f) + opening.Up * ((minimumUp + maximumUp) * 0.5f);
            // One glass mesh for the whole building (Community Hall's STR_CommunityHallA_GlassWin): its bounds
            // are the building's, 23 m across. The opening's own measure is the window then.
            float ownWidth = opening.GlassWidth > 0f ? opening.GlassWidth : opening.Width;
            float ownHeight = opening.GlassHeight > 0f ? opening.GlassHeight : opening.Height;
            if (ownWidth > 0.05f && ownHeight > 0.05f && (width > ownWidth * 1.5f + 0.1f || height > ownHeight * 1.5f + 0.1f))
            {
                width = ownWidth; height = ownHeight; center = opening.GlassCenter;
            }
            return width > 0.05f && height > 0.05f;
        }

        private static GameObject CoverQuad(string name, Material material, Vector3 center, Vector3 right, Vector3 up, Vector3 inward, float width, float height)
        {
            var gameObject = new GameObject(name);
            var mesh = new Mesh();
            Vector3 halfRight = right * (width * 0.5f), halfUp = up * (height * 0.5f);
            mesh.vertices = new[] { center - halfRight - halfUp, center + halfRight - halfUp, center - halfRight + halfUp, center + halfRight + halfUp };
            mesh.uv = new[] { new Vector2(0, 0), new Vector2(1, 0), new Vector2(0, 1), new Vector2(1, 1) };
            mesh.triangles = new[] { 0, 2, 1, 1, 2, 3, 0, 1, 2, 1, 3, 2 };
            mesh.normals = new[] { inward, inward, inward, inward };
            mesh.RecalculateBounds();
            gameObject.AddComponent<MeshFilter>().sharedMesh = mesh;
            var renderer = gameObject.AddComponent<MeshRenderer>();
            renderer.sharedMaterial = material;
            renderer.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            renderer.receiveShadows = false;
            return gameObject;
        }

        private static WindowCoverLayer BuildCoverLayer(int index)
        {
            long perf = PerfProbe.Begin();
            try { return BuildCoverLayerTimed(index); } finally { PerfProbe.End(PerfProbe.Section.CoverBuild, perf); }
        }

        private static WindowCoverLayer BuildCoverLayerTimed(int index)
        {
            var opening = s_WindowPortalOpenings[index];
            Vector3 center; float width, height;
            if (!CoverRectangle(opening, out center, out width, out height)) return null;
            center += opening.Outward * opening.CoverOut;

            // Seeded by the building's window where there is one, so the outside shows the same frost and snow.
            int window = index < s_WindowPortalSpot.Count ? s_WindowPortalSpot[index] : -1;
            var layer = new WindowCoverLayer { Opening = index, Seed = window >= 0 ? window : 100 + index };

            // Where the view of the outdoors stands in front of the bank's place (Community Hall's at 2.5 mm,
            // 2026-10-13), the bank would stand behind the picture. It moves to the room side, behind the
            // frost, turned to face the room (owner's choice "A").
            Vector3 portal = opening.PortalCenter != Vector3.zero ? opening.PortalCenter : opening.GlassCenter + opening.Outward * opening.PortalOffsetLocal;
            bool roomSide = Vector3.Dot(portal - center, opening.Outward) < COVER_BANK_OUTSIDE_NEEDS;
            float frostIn = roomSide ? COVER_ROOM_SIDE_FROST_IN : 0.008f;
            if (!MakeCoverFrost(layer, "SeamlessInteriors_WindowFrost_" + index, center - opening.Outward * frostIn, opening.Right, opening.Up, -opening.Outward,
                                width, height, WINDOW_VIEW_OUT_FROST_QUEUE + 2)) return null;

            // Snow is a real bank outside the glass in the game's own window snow; drawn flat on the glass
            // it looked like a cut-out from the side (owner, 2026-10-13).
            layer.Center = center; layer.Right = opening.Right; layer.Up = opening.Up; layer.Outward = opening.Outward;
            layer.Panes = CoverPanes(opening, center, width, height);
            if (CleansLowerThirdOnly(s_WindowPortalInstanceId, window))
            {
                // The frost's own rectangle need not be the glass's: the cut is placed on the glass.
                float glassHeight = opening.GlassHeight > 0f ? opening.GlassHeight : opening.Height;
                float cutUp = Vector3.Dot(opening.GlassCenter - center, opening.Up) - glassHeight * 0.5f + glassHeight * CLEAN_REACH_FRACTION;
                layer.CleanTop = Mathf.Clamp01(cutUp / height + 0.5f);
            }
            // A shaped pane's frost stops at its glass (Coastal House E's gable window, owner 2026-10-19).
            Vector3 offset = center - opening.GlassCenter;
            layer.FrostMask = ShapedGlassFrostMask(opening, layer.FrostSize, Vector3.Dot(offset, opening.Right), Vector3.Dot(offset, opening.Up), width, height, false);
            if (roomSide)
            {
                // Turned half round on its upright: across and out both reverse, so the panes are read mirrored.
                layer.Right = -opening.Right; layer.Outward = -opening.Outward;
                foreach (var pane in layer.Panes) { float left = pane[0]; pane[0] = -pane[1]; pane[1] = -left; }
                layer.BankStandOff = COVER_ROOM_SIDE_STAND_OFF;
                layer.BankDepth = COVER_ROOM_SIDE_DEPTH; layer.BankReach = COVER_ROOM_SIDE_REACH;
            }
            else
            {
                layer.BankDepth = BANK_ROOM_VIEW_DEPTH; layer.BankReach = BANK_ROOM_VIEW_REACH; layer.BankSlump = BANK_ROOM_VIEW_SLUMP;
            }
            // A shaped pane's bank stays under its glass's outline, in the layer's own across and up.
            var outline = ShapedGlassOutline(opening);
            if (outline != null)
            {
                layer.Outline = new List<Vector2>(outline.Count);
                foreach (var outlinePoint in outline)
                {
                    Vector3 at = opening.GlassCenter + opening.Right * outlinePoint.x + opening.Up * outlinePoint.y - layer.Center;
                    layer.Outline.Add(new Vector2(Vector3.Dot(at, layer.Right), Vector3.Dot(at, layer.Up)));
                }
            }
            MakeCoverBank(layer, CoverBankMaterial(opening), "SeamlessInteriors_WindowSnow_" + index);
            StartCoverTables(layer, width / height);
            return layer;
        }

        // Looked up once: a search by name each window, and the first one in a session took 387 ms (2026-10-14).
        private static Shader s_CoverFrostShader;

        internal static Shader CoverFrostShader()
        {
            if (s_CoverFrostShader == null) s_CoverFrostShader = Shader.Find("Sprites/Default");
            return s_CoverFrostShader;
        }

        // Both lit by the day outside, as frost and snow on a window are (dark mode showed the room-lit frost dark).
        private static bool MakeCoverFrost(WindowCoverLayer layer, string name, Vector3 center, Vector3 right, Vector3 up, Vector3 facing, float width, float height, int queue)
        {
            Shader unlit = CoverFrostShader();
            if (unlit == null) return false;
            int frostSize = layer.FrostSize;
            // Taken from the pool when a building before left some: making them was 2 ms a window.
            layer.FrostTex = TakePooled(s_FrostTexPool, frostSize);
            if (layer.FrostTex == null)
            {
                layer.FrostTex = new Texture2D(frostSize, frostSize, TextureFormat.RGBA32, true) { wrapMode = TextureWrapMode.Clamp, name = "SeamlessInteriors_WindowFrost" };
                layer.FrostTex.hideFlags = HideFlags.DontUnloadUnusedAsset;
            }
            layer.FrostMaterial = TakePooled(s_FrostMaterialPool, 0);
            if (layer.FrostMaterial == null)
            {
                layer.FrostMaterial = new Material(unlit) { name = "SeamlessInteriors_WindowFrost" };
                layer.FrostMaterial.hideFlags = HideFlags.DontUnloadUnusedAsset;
            }
            layer.FrostMaterial.mainTexture = layer.FrostTex;
            layer.FrostMaterial.renderQueue = queue;
            layer.FrostGameObject = CoverQuad(name, layer.FrostMaterial, center, right, up, facing, width, height);
            layer.FrostGameObject.SetActive(false);
            layer.FrostBytes = TakePooled(s_FrostBytesPool, frostSize) ?? new byte[CoverMipBytes(frostSize)];
            return true;
        }

        private static void MakeCoverBank(WindowCoverLayer layer, Material material, string name)
        {
            if (material == null || layer.Panes == null || layer.Panes.Count == 0) return;
            layer.BankGameObject = new GameObject(name);
            layer.BankMesh = new Mesh { name = "SeamlessInteriors_WindowSnow" };
            layer.BankGameObject.AddComponent<MeshFilter>().sharedMesh = layer.BankMesh;
            var renderer = layer.BankGameObject.AddComponent<MeshRenderer>();
            renderer.sharedMaterial = material;
            renderer.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            layer.BankGameObject.SetActive(false);
        }

        // A window's frost tables, packed: 11 bytes a pixel. Read only once made,
        // so windows of the same size, seed and shape share one set.
        private sealed class CoverTables
        {
            public byte[] Vein, Grain, HazeGain, GlassAlpha, GlassR, GlassG, GlassB;
            public ushort[] VeinTime, HazeTime;

            // How the stored numbers read back (stored = (value - base) / scale).
            public const float UnitScale = 1f / 255f;
            public const float TimeScale = 2f / 65535f;                              // vein time 0..2; later is "never"
            public const float HazeBase = -1f, HazeScale = 3f / 65535f;              // haze time -1..2
            public const float GrainBase = -0.2f, GrainScale = 1.4f / 255f;          // grain -0.2..1.2
            public const float GainScale = 1.2f / 255f;                              // haze gain 0..1.2

            // The glass's colour comes in already as bytes (PrepareCoverGlass).
            public static CoverTables Encode(int textureSize, float[] veinTime, float[] vein, float[] glow, float[] hazeTime, float[] grain,
                                             float[] glassAlpha, byte[] glassRedValues, byte[] glassGreenValues, byte[] glassBlueValues)
            {
                int count = textureSize * textureSize;
                var coverTables = new CoverTables
                {
                    Vein = new byte[count], Grain = new byte[count], HazeGain = new byte[count], GlassAlpha = new byte[count],
                    GlassR = glassRedValues, GlassG = glassGreenValues, GlassB = glassBlueValues, VeinTime = new ushort[count], HazeTime = new ushort[count]
                };
                for (int index = 0; index < count; index++)
                {
                    coverTables.Vein[index] = (byte)(C01(vein[index]) * 255f + 0.5f);
                    coverTables.VeinTime[index] = (ushort)(C01(veinTime[index] / 2f) * 65535f + 0.5f);
                    coverTables.HazeTime[index] = (ushort)(C01((hazeTime[index] - HazeBase) / 3f) * 65535f + 0.5f);
                    coverTables.Grain[index] = (byte)(C01((grain[index] - GrainBase) / 1.4f) * 255f + 0.5f);
                    // The haze's own strength, its grain and the glow round the ferns, folded into one.
                    coverTables.HazeGain[index] = (byte)(C01((0.36f + 0.22f * grain[index] + 0.3f * glow[index]) / 1.2f) * 255f + 0.5f);
                    coverTables.GlassAlpha[index] = (byte)(C01(glassAlpha[index]) * 255f + 0.5f);
                }
                return coverTables;
            }
        }

        // Made once a session per size, seed and shape: the same room's windows came back with every entry and
        // were worked out again, 0.7 to 1 s each in the background and 8 MB of arrays a window (2026-10-14).
        private const int COVER_TABLES_KEEP = 48;
        private static readonly Dictionary<string, CoverTables> s_CoverTablesMade = new Dictionary<string, CoverTables>();
        private static readonly Queue<string> s_CoverTablesOrder = new Queue<string>();
        private static readonly object s_CoverTablesLock = new object();

        private static string CoverTablesKey(int size, int seed, float aspect)
        {
            return size + ":" + seed + ":" + Mathf.RoundToInt(aspect * 1000f);
        }

        // The tables take a tenth of a second or more a window; worked out on the main thread they stalled the entry.
        private static void StartCoverTables(WindowCoverLayer layer, float aspect)
        {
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

        // Frost ferns: stems grow in from every edge with side branches, each pixel noting when growth reaches it.
        // Runs off the main thread, so plain managed code only.
        private class FrostSketch
        {
            public int Size;
            public float Aspect;
            public System.Random Rng;
            public float[] Time, Vein;

            private float NextRandomFraction() { return (float)Rng.NextDouble(); }

            private void Splat(float pointX, float pointY, float radius, float strength, float startTime)
            {
                float radiusX = radius / Aspect;
                int minimumX = CFloor(pointX - radiusX - 1), maximumX = CFloor(pointX + radiusX + 1), minimumY = CFloor(pointY - radius - 1), maximumY = CFloor(pointY + radius + 1);
                for (int pixelY = minimumY; pixelY <= maximumY; pixelY++)
                {
                    if (pixelY < 0 || pixelY >= Size) continue;
                    for (int pixelX = minimumX; pixelX <= maximumX; pixelX++)
                    {
                        if (pixelX < 0 || pixelX >= Size) continue;
                        float deltaX = (pixelX + 0.5f - pointX) * Aspect, deltaY = pixelY + 0.5f - pointY;
                        float falloff = 1f - (float)System.Math.Sqrt(deltaX * deltaX + deltaY * deltaY) / radius;
                        if (falloff <= 0f) continue;
                        int index = pixelY * Size + pixelX;
                        if (falloff * strength > Vein[index]) Vein[index] = falloff * strength;
                        if (startTime < Time[index]) Time[index] = startTime;
                    }
                }
            }

            public void Branch(float pointX, float pointY, float angle, float length, float startTime, float timePerStep, int depth, float width, float strength)
            {
                int side = Rng.Next(2) == 0 ? 1 : -1;
                float next = 2f + NextRandomFraction() * 4f;
                for (float travelledDistance = 0; travelledDistance < length; travelledDistance += 1f)
                {
                    angle += (NextRandomFraction() - 0.5f) * 0.10f;
                    pointX += (float)System.Math.Cos(angle) / Aspect; pointY += (float)System.Math.Sin(angle);
                    if (pointX < 0 || pointY < 0 || pointX >= Size || pointY >= Size) break;
                    float at = startTime + travelledDistance * timePerStep;
                    Splat(pointX, pointY, width * (1f - 0.55f * travelledDistance / length), strength, at);
                    if (depth <= 0 || travelledDistance < next) continue;
                    float subLength = (length - travelledDistance) * (0.18f + NextRandomFraction() * 0.22f);
                    if (subLength > 3f) Branch(pointX, pointY, angle + side * (0.95f + NextRandomFraction() * 0.25f), subLength, at, timePerStep * 1.15f, depth - 1, width * 0.62f, strength * 0.85f);
                    if (NextRandomFraction() < 0.45f) Branch(pointX, pointY, angle - side * (0.95f + NextRandomFraction() * 0.25f), subLength * (0.6f + NextRandomFraction() * 0.5f), at, timePerStep * 1.15f, depth - 1, width * 0.62f, strength * 0.85f);
                    else side = -side;
                    next = travelledDistance + (depth == 2 ? 3f : 2f) + NextRandomFraction() * (depth == 2 ? 6f : 4f);
                }
            }

            // Every edge gets stems in proportion to its length (the owner found the bottom-heavy first try uneven).
            public void Grow()
            {
                const float piConstant = 3.14159f;
                float step = 1f / Size;
                int across = 3 + (int)(6 * Aspect), down = 3 + (int)(6 / Aspect);
                for (int deepIndex = 0; deepIndex < across; deepIndex++) Branch(NextRandomFraction() * Size, 1f, piConstant / 2 + (NextRandomFraction() - 0.5f) * 1.2f, Size * (0.3f + NextRandomFraction() * 0.4f), NextRandomFraction() * 0.2f, step, 2, 1.6f, 1f);
                for (int deepIndex = 0; deepIndex < across; deepIndex++) Branch(NextRandomFraction() * Size, Size - 1.5f, -piConstant / 2 + (NextRandomFraction() - 0.5f) * 1.2f, Size * (0.3f + NextRandomFraction() * 0.4f), NextRandomFraction() * 0.2f, step, 2, 1.6f, 1f);
                for (int deepIndex = 0; deepIndex < down; deepIndex++) Branch(1f, NextRandomFraction() * Size, (NextRandomFraction() - 0.5f) * 1.2f, Size * (0.3f + NextRandomFraction() * 0.4f) * Aspect, NextRandomFraction() * 0.2f, step, 2, 1.6f, 1f);
                for (int deepIndex = 0; deepIndex < down; deepIndex++) Branch(Size - 1.5f, NextRandomFraction() * Size, piConstant + (NextRandomFraction() - 0.5f) * 1.2f, Size * (0.3f + NextRandomFraction() * 0.4f) * Aspect, NextRandomFraction() * 0.2f, step, 2, 1.6f, 1f);
                // A few stars that start later out on the glass.
                for (int deepIndex = 0; deepIndex < 6; deepIndex++)
                {
                    float starCenterX = (0.15f + NextRandomFraction() * 0.7f) * Size, starCenterY = (0.15f + NextRandomFraction() * 0.7f) * Size, starStartTime = 0.35f + NextRandomFraction() * 0.4f, starStartAngle = NextRandomFraction() * 6.28f;
                    int arms = 3 + Rng.Next(4);
                    for (int armIndex = 0; armIndex < arms; armIndex++) Branch(starCenterX, starCenterY, starStartAngle + armIndex * 6.283f / arms + (NextRandomFraction() - 0.5f) * 0.4f, Size * (0.06f + NextRandomFraction() * 0.12f), starStartTime, step * 1.3f, 1, 1.1f, 0.85f);
                }
            }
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
                    float edge = C01((edgeDistanceX < edgeDistanceY ? edgeDistanceX : edgeDistanceY) * 2f / edgeScale);
                    int index = rowIndex * size + columnIndex;
                    // The haze creeps in from the edges and gathers around the ferns first.
                    hazeTime[index] = edge * 0.85f + (CoverFbm(aspectX * 3f + seed * 3.1f, normalizedY * 3f + seed * 1.7f, 4) - 0.5f) * 0.4f + 0.02f - glow[index] * 0.5f;
                    grain[index] = 0.5f + (CoverHash(columnIndex + seed * 977, rowIndex) - 0.5f) * 0.45f + (CoverFbm(aspectX * 28f + seed, normalizedY * 28f, 2) - 0.5f) * 0.7f;
                }
            float[] glassAlpha = new float[size * size];
            byte[] glassRedValues = new byte[size * size], glassGreenValues = new byte[size * size], glassBlueValues = new byte[size * size];
            PrepareCoverGlass(size, aspect, seed, glassAlpha, glassRedValues, glassGreenValues, glassBlueValues);
            return CoverTables.Encode(size, veinTime, vein, glow, hazeTime, grain, glassAlpha, glassRedValues, glassGreenValues, glassBlueValues);
        }

        // The glass under the frost, painted like the game's own panes but see-through (owner and Lycanthor,
        // 2026-10-17: the old shine band and wipe arcs did not fit). Navy blotches and strokes, mist left at
        // the sides and corners, a few pale specks and chips; colours measured on STR_WindowGlassMixExtApha_A.
        // Plain floats, not Color: this runs off the main thread, where Color's methods call into the game.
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
                    float blotNoise = CoverFbm(aspectX * 1.8f + seedOffset, normalizedY * 1.8f, 5);
                    float warp = CoverFbm(aspectX * 1.5f + seedOffset + 40f, normalizedY * 1.5f, 2);
                    float stroke = CoverFbm(aspectX * 1.2f + warp * 1.2f + seedOffset, normalizedY * 6f, 4);
                    float shade = C01((blotNoise - 0.40f) * 2.6f) * 0.55f + C01((stroke - 0.48f) * 3f) * 0.45f;
                    shade = CLerp(shade, CFloor(shade * 4f) / 4f, 0.5f);   // flat brush steps
                    float wisp = C01((CoverFbm(aspectX * 3.5f + seedOffset + 90f, normalizedY * 3.5f, 5) - 0.58f) * 5f);
                    float tone = C01(shade * 0.8f + wisp * 0.5f);
                    float red = CLerp(s_GlassDark[0], s_GlassLight[0], tone), green = CLerp(s_GlassDark[1], s_GlassLight[1], tone), blue = CLerp(s_GlassDark[2], s_GlassLight[2], tone);
                    float alpha = 0.12f + shade * 0.09f + wisp * 0.10f;

                    // Mist at the sides, thicker in the corners, with a ragged painted edge.
                    float exception = (normalizedX < 1f - normalizedX ? normalizedX : 1f - normalizedX) * aspect, edgeDistanceY = normalizedY < 1f - normalizedY ? normalizedY : 1f - normalizedY;
                    float rag = (CoverFbm(aspectX * 7f + seedOffset + 200f, normalizedY * 7f, 4) - 0.5f) * 0.05f;
                    float side = C01(1f - ((exception < edgeDistanceY ? exception : edgeDistanceY) + rag) / 0.035f) * 0.75f;
                    float nook = C01(1f - ((float)System.Math.Sqrt(exception * edgeDistanceY) + rag * 1.5f) / 0.075f);
                    float fog = side > nook ? side : nook;
                    fog = C01(fog * fog * (3f - 2f * fog) * (0.75f + CoverFbm(aspectX * 12f + seedOffset, normalizedY * 12f, 3) * 0.5f));
                    red = CLerp(red, s_GlassMist[0], fog); green = CLerp(green, s_GlassMist[1], fog); blue = CLerp(blue, s_GlassMist[2], fog);
                    alpha = CLerp(alpha, 0.78f, fog);

                    int dotCellX = CFloor(aspectX / GLASS_DOT_CELL), dotCellY = CFloor(normalizedY / GLASS_DOT_CELL);
                    if (CoverHash(dotCellX + seed * 101, dotCellY) > 0.975f)
                    {
                        float dotCenterX = (dotCellX + 0.2f + CoverHash(dotCellX, dotCellY + 7) * 0.6f) * GLASS_DOT_CELL, dotCenterY = (dotCellY + 0.2f + CoverHash(dotCellX + 3, dotCellY) * 0.6f) * GLASS_DOT_CELL;
                        float dotRadius = 0.0025f + CoverHash(dotCellX + 9, dotCellY + 9) * 0.003f;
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
                    glassAlpha[index] = C01(alpha);
                    glassRedValues[index] = (byte)(C01(red) * 255f + 0.5f); glassGreenValues[index] = (byte)(C01(green) * 255f + 0.5f); glassBlueValues[index] = (byte)(C01(blue) * 255f + 0.5f);
                }
        }

        private static Color32 CoverPixel(float red, float green, float blue, float alpha)
        {
            // Field by field: a struct constructor is a call into the game here.
            var pixel = default(Color32);
            pixel.r = (byte)(C01(red) * 255f); pixel.g = (byte)(C01(green) * 255f); pixel.b = (byte)(C01(blue) * 255f); pixel.a = (byte)(C01(alpha) * 255f);
            return pixel;
        }

        private static void FillCoverFrost(WindowCoverLayer layer, float frost)
        {
            // Asked for here, made a few rows a frame by PumpCoverFills: a room window's 512 x 512 in one go was
            // 23 ms (2026-10-14). The texture keeps the old frost until the new one is whole.
            if (layer == null || layer.Tables == null) return;
            if (layer.FillNext >= 0 ? layer.FillTarget == frost : layer.FrostShown == frost) return;
            // A fill under way is not restarted for a smaller step than shows: it would never finish.
            if (layer.FillNext >= 0 && Mathf.Abs(frost - layer.FillTarget) < COVER_FROST_STEP && (frost == 0f) == (layer.FillTarget == 0f)) return;
            layer.FillTarget = frost;
            layer.FillNext = 0;
        }

        // Pixels made a frame, across all the windows waiting.
        private const int COVER_FILL_PIXELS_PER_FRAME = 32768;

        private static void PumpCoverFills(List<WindowCoverLayer> layers)
        {
            int budget = COVER_FILL_PIXELS_PER_FRAME;
            for (int layerIndex = 0; layerIndex < layers.Count && budget > 0; layerIndex++)
            {
                var layer = layers[layerIndex];
                if (layer == null || layer.FillNext < 0 || layer.Tables == null || layer.FrostTex == null) continue;
                long perf = PerfProbe.Begin();
                try
                {
                    int count = layer.Tables.Vein.Length;
                    if (layer.FillNext < count)
                    {
                        int end = System.Math.Min(count, layer.FillNext + budget);
                        FillCoverRange(layer, layer.FillTarget, layer.FillNext, end);
                        budget -= end - layer.FillNext;
                        layer.FillNext = end;
                        // The mips and the upload on a frame of their own: with the last rows they made the worst frame.
                        continue;
                    }
                    budget -= count / 4;

                    CoverMips(layer.FrostBytes, layer.FrostSize);
                    var pin = GCHandle.Alloc(layer.FrostBytes, GCHandleType.Pinned);
                    try { layer.FrostTex.LoadRawTextureData(pin.AddrOfPinnedObject(), layer.FrostBytes.Length); }
                    finally { pin.Free(); }
                    layer.FrostTex.Apply(false);
                    layer.FrostShown = layer.FillTarget;
                    layer.FillNext = -1;
                    PerfProbe.Count(PerfProbe.Hit.CoverFills);
                    // Shown on the next frame, not the next once-a-second look.
                    s_CoverDirty = true;
                }
                finally { PerfProbe.End(PerfProbe.Section.CoverFill, perf); }
            }
        }

        // Optimised from the first call: .NET runs a method's first calls unoptimised, and a fill comes seldom
        // enough to stay that way (16 ms first, 5 ms from the tenth on, 2026-10-14). The pixels go straight into
        // the texture's own bytes, mips made here: SetPixels32 copied a whole array into the game each fill.
        [MethodImpl(CoverOptimised)]
        private static void FillCoverRange(WindowCoverLayer layer, float frost, int from, int to)
        {
            var coverTables = layer.Tables;
            float reach = frost * 1.15f, haze0 = frost * 0.06f;
            var veinTime = coverTables.VeinTime; var vein = coverTables.Vein; var hazeTime = coverTables.HazeTime; var grain = coverTables.Grain; var hazeGain = coverTables.HazeGain;
            var glassAlpha = coverTables.GlassAlpha; var glassRedValues = coverTables.GlassR; var glassGreenValues = coverTables.GlassG; var glassBlueValues = coverTables.GlassB; var mask = layer.FrostMask;
            var bytes = layer.FrostBytes;
            // Rows from the bottom up; above the clean's reach the frost is full whatever the record says.
            int size = layer.FrostSize;
            int reachEnds = layer.CleanTop < 1f ? Mathf.Clamp(Mathf.RoundToInt(layer.CleanTop * size), 0, size) * size : int.MaxValue;
            for (int index = from; index < to; index++)
            {
                bool full = index >= reachEnds;
                float currentReach = full ? 1.15f : reach, baseHaze = full ? 0.06f : haze0;
                float grainValue = grain[index] * CoverTables.GrainScale + CoverTables.GrainBase;
                float veinValue = vein[index] * CoverTables.UnitScale * C01((currentReach - veinTime[index] * CoverTables.TimeScale) * 12f);
                float haze = C01((currentReach - (hazeTime[index] * CoverTables.HazeScale + CoverTables.HazeBase)) * 2.5f);
                float frostAlpha = C01(baseHaze + haze * hazeGain[index] * CoverTables.GainScale + veinValue * 0.7f);
                float whiteness = C01(0.80f + 0.20f * veinValue + 0.05f * grainValue);
                // The frost laid over the glass.
                float glassShare = glassAlpha[index] * CoverTables.UnitScale * (1f - frostAlpha), all = frostAlpha + glassShare, glassWeight = glassShare * CoverTables.UnitScale;
                float inverseTotal = all > 0.0001f ? 1f / all : 0f;
                int byteOffset = index * 4;
                bytes[byteOffset] = (byte)(C01((whiteness * 0.90f * frostAlpha + glassRedValues[index] * glassWeight) * inverseTotal) * 255f);
                bytes[byteOffset + 1] = (byte)(C01((whiteness * 0.95f * frostAlpha + glassGreenValues[index] * glassWeight) * inverseTotal) * 255f);
                bytes[byteOffset + 2] = (byte)(C01((whiteness * frostAlpha + glassBlueValues[index] * glassWeight) * inverseTotal) * 255f);
                bytes[byteOffset + 3] = (byte)(C01(mask != null ? all * mask[index] : all) * 255f);
            }
        }

        // The RGBA32 mip chain after the first level, each a 2x2 average of the one before.
        private static int CoverMipBytes(int size)
        {
            int total = 0;
            for (int levelSize = size; ; levelSize >>= 1) { total += levelSize * levelSize * 4; if (levelSize == 1) break; }
            return total;
        }

        [MethodImpl(CoverOptimised)]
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

        // The panes are the glass mesh's own rectangles (a sash window has one per sash).
        [System.Runtime.CompilerServices.MethodImpl(CoverOptimised)]
        private static List<float[]> CoverPanes(InteriorWindowOpening opening, Vector3 center, float width, float height)
        {
            var panes = new List<float[]>();
            float bottom = -height * 0.5f;
            for (int glassIndex = 0; glassIndex < opening.Glass.Count; glassIndex++)
            {
                var renderer = opening.Glass[glassIndex];
                var filter = renderer != null ? renderer.GetComponent<MeshFilter>() : null;
                var mesh = filter != null ? filter.sharedMesh : null;
                if (mesh == null) continue;
                // Managed copies, once: indexing the game's arrays and TransformPoint were a call per vertex.
                // Unreadable glass is read from the GPU: skipped, it left the keeper cabin with no panes and no bank (2026-11-06).
                int[] triangles; Vector3[] vertices;
                if (!TryReadMesh(mesh, out vertices, out triangles)) continue;
                Vector3[] world = CoverToWorld(renderer.transform, vertices);
                for (int deepIndex = 0; deepIndex + 2 < triangles.Length; deepIndex += 3)
                {
                    float minimumRight = float.MaxValue, maximumRight = float.MinValue, minimumUp = float.MaxValue, maximumUp = float.MinValue;
                    Vector3 firstPoint = Vector3.zero, secondPoint = Vector3.zero, thirdPoint = Vector3.zero;
                    for (int innerIndex = 0; innerIndex < 3; innerIndex++)
                    {
                        var cornerOffset = world[triangles[deepIndex + innerIndex]] - center;
                        if (innerIndex == 0) firstPoint = cornerOffset; else if (innerIndex == 1) secondPoint = cornerOffset; else thirdPoint = cornerOffset;
                        float rightCoordinate = Vector3.Dot(cornerOffset, opening.Right), upCoordinate = Vector3.Dot(cornerOffset, opening.Up);
                        minimumRight = Mathf.Min(minimumRight, rightCoordinate); maximumRight = Mathf.Max(maximumRight, rightCoordinate); minimumUp = Mathf.Min(minimumUp, upCoordinate); maximumUp = Mathf.Max(maximumUp, upCoordinate);
                    }
                    // A glass mesh shared by the building's windows: only this window's own glass counts.
                    Vector3 mid = (firstPoint + secondPoint + thirdPoint) / 3f, normal = Vector3.Cross(secondPoint - firstPoint, thirdPoint - firstPoint);
                    if (Mathf.Abs(Vector3.Dot(mid, opening.Outward)) > 0.15f) continue;
                    if (normal.sqrMagnitude > 1e-12f && Mathf.Abs(Vector3.Dot(normal.normalized, opening.Outward)) < 0.7f) continue;
                    float middleRight = Vector3.Dot(mid, opening.Right), middleUp = Vector3.Dot(mid, opening.Up);
                    if (Mathf.Abs(middleRight) > width * 0.5f + 0.05f || Mathf.Abs(middleUp) > height * 0.5f + 0.05f) continue;
                    minimumRight = Mathf.Max(minimumRight, -width * 0.5f); maximumRight = Mathf.Min(maximumRight, width * 0.5f);
                    minimumUp = Mathf.Max(minimumUp, -height * 0.5f - 0.05f); maximumUp = Mathf.Min(maximumUp, height * 0.5f);
                    // Glass that runs on behind the wall below the frame (see CoverRect) is cut off.
                    if (minimumUp < bottom - 0.02f) minimumUp = bottom;
                    if (maximumUp - minimumUp < 0.05f || maximumRight - minimumRight < 0.05f) continue;
                    bool seen = false;
                    foreach (var pane in panes)
                        if (Mathf.Abs(pane[0] - minimumRight) < 0.01f && Mathf.Abs(pane[1] - maximumRight) < 0.01f && Mathf.Abs(pane[2] - minimumUp) < 0.01f && Mathf.Abs(pane[3] - maximumUp) < 0.01f) { seen = true; break; }
                    if (!seen) panes.Add(new[] { minimumRight, maximumRight, minimumUp, maximumUp, 0f });
                }
            }
            MergeTouchingPanes(panes);
            float barLow, barHigh;
            if (TryMeasureRoomBar(opening, center, width, height, out barLow, out barHigh)) SplitPanesAtBar(panes, barLow, barHigh);
            SplitPanesAtPosts(panes, MeasureRoomPosts(opening, center, width, height));
            MarkBarsAbove(panes);
            return panes;
        }

        // One sheet of glass modelled as a grid of quads (Trapper's) is one pane: rectangles that share
        // a whole edge are joined. Panes split by a bar leave a gap and stay apart.
        [System.Runtime.CompilerServices.MethodImpl(CoverOptimised)]
        private static void MergeTouchingPanes(List<float[]> panes)
        {
            const float tol = 0.01f;
            bool merged = true;
            while (merged)
            {
                merged = false;
                for (int innerIndex = 0; innerIndex < panes.Count && !merged; innerIndex++)
                    for (int deepIndex = innerIndex + 1; deepIndex < panes.Count && !merged; deepIndex++)
                    {
                        float[] firstPane = panes[innerIndex], secondPane = panes[deepIndex];
                        bool sameRows = Mathf.Abs(firstPane[2] - secondPane[2]) < tol && Mathf.Abs(firstPane[3] - secondPane[3]) < tol;
                        bool sameColumns = Mathf.Abs(firstPane[0] - secondPane[0]) < tol && Mathf.Abs(firstPane[1] - secondPane[1]) < tol;
                        bool sideBySide = sameRows && (Mathf.Abs(firstPane[1] - secondPane[0]) < tol || Mathf.Abs(secondPane[1] - firstPane[0]) < tol);
                        bool stacked = sameColumns && (Mathf.Abs(firstPane[3] - secondPane[2]) < tol || Mathf.Abs(secondPane[3] - firstPane[2]) < tol);
                        // The two triangles of one slightly skewed pane give two rectangles over each other
                        // (Barn's: 0.06 and 0.10 to 0.38); two banks then stood inside each other and flickered.
                        float overlapX = Mathf.Min(firstPane[1], secondPane[1]) - Mathf.Max(firstPane[0], secondPane[0]), overlapY = Mathf.Min(firstPane[3], secondPane[3]) - Mathf.Max(firstPane[2], secondPane[2]);
                        float smaller = Mathf.Min((firstPane[1] - firstPane[0]) * (firstPane[3] - firstPane[2]), (secondPane[1] - secondPane[0]) * (secondPane[3] - secondPane[2]));
                        bool overlapping = overlapX > 0f && overlapY > 0f && overlapX * overlapY > smaller * 0.5f;
                        if (!sideBySide && !stacked && !overlapping) continue;
                        firstPane[0] = Mathf.Min(firstPane[0], secondPane[0]); firstPane[1] = Mathf.Max(firstPane[1], secondPane[1]);
                        firstPane[2] = Mathf.Min(firstPane[2], secondPane[2]); firstPane[3] = Mathf.Max(firstPane[3], secondPane[3]);
                        panes.RemoveAt(deepIndex);
                        merged = true;
                    }
            }
        }

        // Glass running on behind a bar is two panes, one under it and one over it.
        private static void SplitPanesAtBar(List<float[]> panes, float barLow, float barHigh)
        {
            for (int index = panes.Count - 1; index >= 0; index--)
            {
                var pane = panes[index];
                if (pane[2] > barLow - 0.02f || pane[3] < barHigh + 0.02f) continue;
                panes.Add(new[] { pane[0], pane[1], barHigh, pane[3], 0f });
                pane[3] = barLow;
            }
        }

        // A mesh's vertices in world space, from the transform's matrix read once.
        [MethodImpl(CoverOptimised)]
        private static Vector3[] CoverToWorld(Transform transform, Vector3[] local)
        {
            Matrix4x4 localToWorld = transform.localToWorldMatrix;
            var world = new Vector3[local.Length];
            for (int index = 0; index < local.Length; index++)
            {
                Vector3 localPoint = local[index];
                var worldPoint = default(Vector3);
                worldPoint.x = localToWorld.m00 * localPoint.x + localToWorld.m01 * localPoint.y + localToWorld.m02 * localPoint.z + localToWorld.m03;
                worldPoint.y = localToWorld.m10 * localPoint.x + localToWorld.m11 * localPoint.y + localToWorld.m12 * localPoint.z + localToWorld.m13;
                worldPoint.z = localToWorld.m20 * localPoint.x + localToWorld.m21 * localPoint.y + localToWorld.m22 * localPoint.z + localToWorld.m23;
                world[index] = worldPoint;
            }
            return world;
        }
        // UPRIGHT POSTS. The side faces of a frame that run most of the glass's height, inside its width, as
        // places along `right` from `center`. A sheet of glass behind a post is two panes (Thompson's Store, 2026-10-13).
        [System.Runtime.CompilerServices.MethodImpl(CoverOptimised)]
        private static void CollectPostSides(Vector3[] world, int[] triangles, Vector3 center, Vector3 right, Vector3 up, Vector3 outward,
                                             float left, float rightEdge, float bottom, float top, List<float> sides)
        {
            float height = top - bottom, midUp = (top + bottom) * 0.5f;
            for (int triangleStart = 0; triangleStart + 2 < triangles.Length; triangleStart += 3)
            {
                Vector3 firstPoint = world[triangles[triangleStart]] - center, secondPoint = world[triangles[triangleStart + 1]] - center, thirdPoint = world[triangles[triangleStart + 2]] - center;
                Vector3 middle = (firstPoint + secondPoint + thirdPoint) / 3f;
                if (Mathf.Abs(Vector3.Dot(middle, outward)) > 0.1f) continue;
                float across = Vector3.Dot(middle, right);
                if (across < left + 0.03f || across > rightEdge - 0.03f) continue;
                if (Mathf.Abs(Vector3.Dot(middle, up) - midUp) > height * 0.5f) continue;
                Vector3 normal = Vector3.Cross(secondPoint - firstPoint, thirdPoint - firstPoint);
                if (normal.sqrMagnitude < 1e-10f || Mathf.Abs(Vector3.Dot(normal.normalized, right)) < 0.95f) continue;
                float longest = Mathf.Max((firstPoint - secondPoint).magnitude, Mathf.Max((secondPoint - thirdPoint).magnitude, (firstPoint - thirdPoint).magnitude));
                if (longest < height * 0.5f) continue;
                sides.Add(across);
            }
        }

        // Side faces close together are one post: its two sides, or two chamfers of one side.
        private static List<Vector2> ClusterPosts(List<float> sides)
        {
            sides.Sort();
            var posts = new List<Vector2>();
            for (int index = 0; index < sides.Count; )
            {
                int innerIndex = index;
                while (innerIndex + 1 < sides.Count && sides[innerIndex + 1] - sides[index] <= 0.2f) innerIndex++;
                if (innerIndex > index && sides[innerIndex] - sides[index] >= 0.01f) posts.Add(new Vector2(sides[index], sides[innerIndex]));
                index = innerIndex + 1;
            }
            return posts;
        }

        // A pane running on behind a post is two panes, meeting behind its middle: cut at its sides, the
        // gap behind the post showed dark from the side (owner, 2026-10-13).
        private static void SplitPanesAtPosts(List<float[]> panes, List<Vector2> posts)
        {
            foreach (var post in posts)
            {
                float middle = (post.x + post.y) * 0.5f;
                for (int innerIndex = panes.Count - 1; innerIndex >= 0; innerIndex--)
                {
                    var pane = panes[innerIndex];
                    if (pane[0] > post.x - 0.02f || pane[1] < post.y + 0.02f) continue;
                    panes.Add(new[] { middle + 0.001f, pane[1], pane[2], pane[3], pane[4] });
                    pane[1] = middle - 0.001f;
                }
            }
        }

        // How far the posts' front faces stand out from the glass (the nearest of them), or 0 when none is found.
        [System.Runtime.CompilerServices.MethodImpl(CoverOptimised)]
        private static float PostFront(Vector3[] world, int[] triangles, Vector3 center, Vector3 right, Vector3 outward, List<Vector2> posts)
        {
            float front = float.MaxValue;
            foreach (var post in posts)
            {
                float best = 0f;
                for (int triangleStart = 0; triangleStart + 2 < triangles.Length; triangleStart += 3)
                {
                    Vector3 firstPoint = world[triangles[triangleStart]] - center, secondPoint = world[triangles[triangleStart + 1]] - center, thirdPoint = world[triangles[triangleStart + 2]] - center;
                    Vector3 middle = (firstPoint + secondPoint + thirdPoint) / 3f;
                    float across = Vector3.Dot(middle, right);
                    if (across < post.x || across > post.y) continue;
                    Vector3 normal = Vector3.Cross(secondPoint - firstPoint, thirdPoint - firstPoint);
                    if (normal.sqrMagnitude < 1e-10f || Vector3.Dot(normal.normalized, outward) < 0.7f) continue;
                    float proud = Vector3.Dot(middle, outward);
                    if (proud > best && proud < 0.15f) best = proud;
                }
                if (best > 0f && best < front) front = best;
            }
            return front < float.MaxValue ? front : 0f;
        }

        // The room frame's posts, from the frame meshes under the pane (glass and slabs left out).
        [System.Runtime.CompilerServices.MethodImpl(CoverOptimised)]
        private static List<Vector2> MeasureRoomPosts(InteriorWindowOpening opening, Vector3 center, float width, float height)
        {
            var sides = new List<float>();
            if (opening.PaneRoot != null)
                foreach (var filter in opening.PaneRoot.GetComponentsInChildren<MeshFilter>(true))
                {
                    var mesh = filter != null ? filter.sharedMesh : null;
                    if (mesh == null || !mesh.isReadable) continue;
                    var renderer = filter.GetComponent<Renderer>();
                    if (renderer != null && (opening.Glass.Contains(renderer) || (opening.Frost != null && opening.Frost.Contains(renderer)))) continue;
                    var local = mesh.vertices;
                    var world = CoverToWorld(filter.transform, local);
                    CollectPostSides(world, (int[])mesh.triangles, center, opening.Right, opening.Up, opening.Outward,
                                     -width * 0.5f, width * 0.5f, -height * 0.5f, height * 0.5f, sides);
                }
            return ClusterPosts(sides);
        }

        // The room frame's horizontal bar across the glass, as heights from center: the frame's flat
        // top and underside faces that run most of the glass's width (Trapper's frame, 2026-10-13).
        [System.Runtime.CompilerServices.MethodImpl(CoverOptimised)]
        private static bool TryMeasureRoomBar(InteriorWindowOpening opening, Vector3 center, float width, float height, out float low, out float high)
        {
            low = float.MaxValue; high = float.MinValue;
            if (opening.PaneRoot == null) return false;
            int faces = 0;
            foreach (var filter in opening.PaneRoot.GetComponentsInChildren<MeshFilter>(true))
            {
                var mesh = filter != null ? filter.sharedMesh : null;
                if (mesh == null || !mesh.isReadable) continue;
                var renderer = filter.GetComponent<Renderer>();
                if (renderer != null && (opening.Glass.Contains(renderer) || (opening.Frost != null && opening.Frost.Contains(renderer)))) continue;
                int[] triangles = mesh.triangles;
                Vector3[] world = CoverToWorld(filter.transform, mesh.vertices);
                for (int deepIndex = 0; deepIndex + 2 < triangles.Length; deepIndex += 3)
                {
                    Vector3 firstPoint = world[triangles[deepIndex]] - center;
                    Vector3 secondPoint = world[triangles[deepIndex + 1]] - center;
                    Vector3 thirdPoint = world[triangles[deepIndex + 2]] - center;
                    Vector3 middle = (firstPoint + secondPoint + thirdPoint) / 3f;
                    if (Mathf.Abs(Vector3.Dot(middle, opening.Outward)) > 0.1f) continue;
                    if (Mathf.Abs(Vector3.Dot(middle, opening.Right)) > width * 0.5f) continue;
                    float upCoordinate = Vector3.Dot(middle, opening.Up);
                    if (Mathf.Abs(upCoordinate) > height * 0.5f - 0.05f) continue;
                    Vector3 normal = Vector3.Cross(secondPoint - firstPoint, thirdPoint - firstPoint);
                    if (normal.sqrMagnitude < 1e-10f || Mathf.Abs(Vector3.Dot(normal.normalized, opening.Up)) < 0.95f) continue;
                    float longest = Mathf.Max((firstPoint - secondPoint).magnitude, Mathf.Max((secondPoint - thirdPoint).magnitude, (firstPoint - thirdPoint).magnitude));
                    if (longest < width * 0.5f) continue;
                    faces++;
                    if (upCoordinate < low) low = upCoordinate;
                    if (upCoordinate > high) high = upCoordinate;
                }
            }
            return faces >= 2 && high - low >= 0.01f && high - low <= 0.2f;
        }

        private static Material s_FrameSnowHiddenMaterial;

        // Snow modelled into the frame itself (Trapper's Obj_WindowCabinSnowA, a second material on the frame):
        // the bank stands in for it, and a slot of a renderer can only be hidden by a see-through material.
        //
        // Only snow assets, never a building surface. The game's wall, roof and concrete materials are GLB_ and
        // about 80 of them carry "Snow" in the name (GLB_ConcreteRust_A01_FlatSnow, GLB_WoodWallBlue_B01_Snow_Blend):
        // the surface itself, with snow on its top faces. Where a pane root is a whole building part, as the hangar's
        // front is (STR_AF_Hangar_Interior_Main_Split_Prefab), hiding those made all eight front doors invisible
        // from inside and took a slot each off the roof, stairs and wall (2.3.1 to 2.4.0, read live 2026-10-16).
        private static bool IsBuildingSurfaceSnow(Material material)
        {
            return material.name.StartsWith("GLB_", System.StringComparison.OrdinalIgnoreCase);
        }

        private static void HideFrameSnowSlots(Transform paneRoot)
        {
            if (!WindowCoverLayers || paneRoot == null) return;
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
                        Shader shader = Shader.Find(OUTSIDE_IN_FROST_SHADER);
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
        private static void MarkBarsAbove(List<float[]> panes)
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

        // The look the owner picked (2026-10-13, Community Hall): the snow modelled on the buildings themselves,
        // sills, chimneys and stairs alike, where the painted ground snow showed big blots. Kept as a copy of our
        // own once seen, so a region without it still has it.
        private const string COVER_BANK_PREFERRED = "TRN_Snow_A07";
        private static Material s_CoverBankPreferred;
        private static float s_CoverBankSearchAt;

        private static Material CoverBankMaterial(InteriorWindowOpening opening)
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

        private static float CoverSmooth(float inputValue) { inputValue = C01(inputValue); return inputValue * inputValue * (3f - 2f * inputValue); }

        [System.Runtime.CompilerServices.MethodImpl(CoverOptimised)]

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
        private static void BuildCoverBank(WindowCoverLayer layer, float snow)
        {
            long perf = PerfProbe.Begin();
            PerfProbe.Count(PerfProbe.Hit.CoverBanks);
            try { BuildCoverBankTimed(layer, snow); } finally { PerfProbe.End(PerfProbe.Section.CoverBank, perf); }
        }

        [System.Runtime.CompilerServices.MethodImpl(CoverOptimised)]

        private static void BuildCoverBankTimed(WindowCoverLayer layer, float snow)
        {
            const int columnCount = BANK_COLUMNS, rows = BANK_ROWS + BANK_ROUND_ROWS, columns = columnCount + 1;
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
                float sideLeft = CoverHash(seed, 1) > 0.45f ? 1f : -0.6f, sideRight = CoverHash(seed, 2) > 0.45f ? 1f : -0.6f;
                float textureOffsetX = CoverHash(seed, 11) * 7f, textureOffsetY = CoverHash(seed, 12) * 7f;
                int noiseBase = paneIndex * (columns * (rows + 2));
                for (int innerIndex = 0; innerIndex <= columnCount; innerIndex++)
                {
                    float columnFraction = (float)innerIndex / columnCount, scaledX = columnFraction * paneWidth / paneHeight;
                    float leftEdgeFalloff = CoverSmooth(1f - columnFraction * paneWidth / BANK_SIDE_WIDTH), rightEdgeFalloff = CoverSmooth(1f - (1f - columnFraction) * paneWidth / BANK_SIDE_WIDTH);
                    // Sampled along the snow amount too, so the bank rises unevenly instead of just scaling up.
                    float shape = (leftEdgeFalloff * sideLeft + rightEdgeFalloff * sideRight) * BANK_SIDE_RISE
                                + (CoverFbm(scaledX * 1.4f + seed, snow * BANK_DRIFT, 3) - 0.5f) * 1.8f
                                + (CoverFbm(scaledX * 9f + seed, 3.5f + snow * BANK_DRIFT * 2f, 2) - 0.5f) * 0.15f;
                    // Even a full pane keeps small gaps along its top (owner, 2026-10-13).
                    float gap = layer.BankNoise[noiseBase + (rows + 1) * columns + innerIndex];
                    float level = snow * (fullTop + 0.03f - gap) + shape * roll;
                    float cap = fullTop - gap * snow;
                    tops[innerIndex] = flat ? paneBottom : paneBottom + C01(level < cap ? level : cap) * paneHeight;
                    if (layer.Outline != null && !flat) tops[innerIndex] = Mathf.Max(paneBottom, Mathf.Min(tops[innerIndex], OutlineTop(layer.Outline, paneLeft + paneWidth * innerIndex / columnCount, tops[innerIndex])));
                }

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
                // the face seen from outside (owner, 2026-10-13).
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

                // End caps, both windings so they show from either side.
                for (int capIndex = 0; capIndex < 2; capIndex++)
                {
                    int index = capIndex == 0 ? 0 : columnCount;
                    float columnX = paneLeft + paneWidth * index / columnCount;
                    int capStart = vertexCursor;
                    vertices[vertexCursor] = CoverPoint(layer, columnX, paneBottom, layer.BankStandOff); uvs[vertexCursor++] = BankTextureCoordinate(textureOffsetX, textureOffsetY, 0f, paneBottom);
                    for (int innerIndex = 0; innerIndex <= rows; innerIndex++)
                    {
                        float bankHeight, bankOutward;
                        BankProfile(layer, tops[index], paneBottom, innerIndex, layer.BankNoise[noiseBase + innerIndex * columns + index], out bankHeight, out bankOutward);
                        vertices[vertexCursor] = CoverPoint(layer, columnX, bankHeight, bankOutward); uvs[vertexCursor++] = BankTextureCoordinate(textureOffsetX, textureOffsetY, bankOutward, bankHeight);
                    }
                    if (triangles != null)
                        for (int innerIndex = 1; innerIndex <= rows; innerIndex++)
                        {
                            triangles[triangleCursor++] = capStart; triangles[triangleCursor++] = capStart + innerIndex + 1; triangles[triangleCursor++] = capStart + innerIndex;
                            triangles[triangleCursor++] = capStart; triangles[triangleCursor++] = capStart + innerIndex; triangles[triangleCursor++] = capStart + innerIndex + 1;
                        }
                }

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

        private static readonly float[] s_BankTops = new float[BANK_COLUMNS + 1];

        // The parts of the bank's shape that do not change with the snow, once a window: the wobble of its top
        // across each row and the gaps along a full pane's top. Worked out again on every rebuild, they made a
        // wide window's bank 20 to 34 ms (2026-10-14).
        [System.Runtime.CompilerServices.MethodImpl(CoverOptimised)]
        private static void PrepareBankNoise(WindowCoverLayer layer)
        {
            const int columnCount = BANK_COLUMNS, rows = BANK_ROWS + BANK_ROUND_ROWS, columns = columnCount + 1;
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
                        int edgeRow = deepIndex < BANK_ROWS ? deepIndex : BANK_ROWS;
                        float depthFraction = (float)edgeRow / BANK_ROWS;
                        noise[noiseBase + deepIndex * columns + innerIndex] = (CoverFbm(columnX * 6f + seed, depthFraction * 3f, 2) - 0.5f) * 0.2f * depthFraction;
                    }
                    noise[noiseBase + (rows + 1) * columns + innerIndex] = C01((CoverFbm(scaledX * 3f + seed * 1.7f, 7.5f, 3) - 0.45f) * 4f) * BANK_TOP_GAPS;
                }
            }
            layer.BankNoise = noise;
        }

        // Where the snow texture is read for a point of the bank. Laid straight on, it tiled twice a metre and
        // a long window showed the same blots five times over (owner, Thompson's Store, 2026-10-13): each pane
        // starts somewhere of its own.
        private static Vector2 BankTextureCoordinate(float textureOffsetX, float textureOffsetY, float across, float up)
        {
            var textureCoordinate = default(Vector2);
            textureCoordinate.x = across * BANK_TEXTURE_COORDINATE_SCALE + textureOffsetX; textureCoordinate.y = up * BANK_TEXTURE_COORDINATE_SCALE + textureOffsetY;
            return textureCoordinate;
        }

        // One point of the bank's cross-section: the top, lower the further it lies out from the glass,
        // then a quarter ellipse from its outer edge down to the sill.
        private static void BankProfile(WindowCoverLayer layer, float top, float bottom, int row, float wobble, out float height, out float outward)
        {
            int edgeRow = row < BANK_ROWS ? row : BANK_ROWS;
            float depthFraction = (float)edgeRow / BANK_ROWS;
            height = bottom + (top - bottom) * (1f - layer.BankSlump * depthFraction * depthFraction + wobble);
            outward = layer.BankStandOff + layer.BankDepth * depthFraction;
            if (row <= BANK_ROWS) return;
            float rise = height - bottom;
            float angle = 1.5708f * (row - BANK_ROWS) / BANK_ROUND_ROWS;
            float reach = rise * 0.6f + 0.005f;
            outward += (layer.BankReach < reach ? layer.BankReach : reach) * (float)System.Math.Sin(angle);
            height = bottom + rise * (float)System.Math.Cos(angle);
        }
        // Frost is lit by the day outside, not by the room: lit by the room it read as a white wall.
        private static Color CoverSnowLight()
        {
            Color fog = RenderSettings.fogColor;
            Color ambient = RenderSettings.ambientLight;
            float level = (ambient.r + ambient.g + ambient.b) / 3f;
            // Under a skybox ambient the flat colour is not the light (Trapper's read 0.04 at 15:00, 2026-10-13):
            // the day's level is taken from the fog then.
            if (RenderSettings.ambientMode == UnityEngine.Rendering.AmbientMode.Skybox)
                level = Mathf.Max(level, (fog.r + fog.g + fog.b) / 3f * 0.8f);
            Color snowColor = Color.Lerp(fog, Color.white, 0.55f) * Mathf.Clamp(level * 1.35f, 0.05f, 1.1f);
            snowColor.a = 1f;
            return snowColor;
        }

        // Inside, the frost and the bank take the outdoor ambient the window views are drawn with (owner,
        // 2026-10-13). Read off the views themselves first, it jumped with what each view happened to show:
        // 0.17 to 0.7 within a tenth of a second at Community Hall, the frost flickering with every step.
        // The bank as bright as the frost: three times over-lit it white with blue blots, unlike the same bank seen
        // from outside (owner, Community Hall at night, 2026-10-19).
        // The thick mound's room-facing side read dark grey at 1x; 2.2x with a little more blue (owner's "C", 2026-10-20).
        private const float COVER_OUTDOOR_FROST = 0.85f, COVER_OUTDOOR_BANK = 2.2f, COVER_OUTDOOR_BANK_BLUE = 2.4f;
        private const float COVER_BANK_TINT_MAXIMUM = 1.2f, COVER_BANK_TINT_MAXIMUM_BLUE = 1.3f;
        // The last light, for layers made between two reads.
        private static Color s_CoverLight = new Color(0.3f, 0.3f, 0.3f, 1f), s_CoverBankLight = Color.white;
        private static readonly MaterialPropertyBlock s_CoverBankTint = new MaterialPropertyBlock();

        // The frost's colour and the bank's tint for this second's light.
        private static void CoverRoomLight(out Color frost, out Color bank)
        {
            long perf = PerfProbe.Begin();
            try { CoverRoomLightTimed(out frost, out bank); } finally { PerfProbe.End(PerfProbe.Section.CoverLight, perf); }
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
        private static void TintCoverBank(WindowCoverLayer layer, Color tint)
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

        // Anything that changed a pane's record asks for a look on the next frame.
        private static void MarkWindowCoverDirty() { s_CoverDirty = true; }

        // Every frame from OnUpdate: builds one window a frame after entering, then follows the cover once a second.
        private static void TickWindowCoverLayers()
        {
            long perf = PerfProbe.Begin();
            try { TickWindowCoverLayersTimed(); } finally { PerfProbe.End(PerfProbe.Section.CoverInside, perf); }
        }

        private static void TickWindowCoverLayersTimed()
        {
            string failedCheck = WindowCoverLayers ? s_WindowPortalInstanceId : null;
            if (s_CoverFailedIn != null && s_CoverFailedIn == failedCheck) return;
            s_CoverFailedIn = null;
            try
            {
                string id = WindowCoverLayers ? s_WindowPortalInstanceId : null;
                // The raised sash made for the view from outside holds the glass cut in half until it is
                // taken down; measured then, the lower pane got no frost (owner, 2026-10-18).
                if (id != null && id != s_CoverLayersInstance && HasOutsideSashes(id)) return;
                if (id != s_CoverLayersInstance || (id != null && s_CoverLayers.Count != s_WindowPortalOpenings.Count))
                {
                    TeardownWindowCoverLayers();
                    if (id == null || s_WindowPortalOpenings.Count == 0) return;
                    s_CoverLayersInstance = id;
                    // New layers start in this room's light, not the last room's.
                    CoverRoomLight(out s_CoverLight, out s_CoverBankLight);
                    for (int index = 0; index < s_WindowPortalOpenings.Count; index++) s_CoverLayers.Add(null);
                    s_CoverLayersBuilt = 0;
                }
                if (s_CoverLayersInstance == null) return;
                // Gone with their scene (a save loaded while they stood): built again next frame.
                foreach (var built in s_CoverLayers)
                    if (built != null && (!IsAliveDirect(built.FrostGameObject) || !IsAliveDirect(built.FrostMaterial))) { TeardownWindowCoverLayers(); return; }
                PumpCoverFills(s_CoverLayers);

                if (s_CoverLayersBuilt < s_CoverLayers.Count)
                {
                    int index = s_CoverLayersBuilt++;
                    s_CoverLayers[index] = BuildCoverLayer(index);
                    UpdateCoverLayer(index, true);
                    return;
                }

                // One finished window a frame takes over its glass.
                for (int index = 0; index < s_CoverLayers.Count; index++)
                {
                    var layer = s_CoverLayers[index];
                    if (layer == null || layer.Shown || !layer.Ready) continue;
                    if (layer.Error != null) throw new System.Exception(layer.Error);
                    layer.Shown = true;
                    UpdateCoverLayer(index, true);
                    ModLogger.Info($"[WINDOW-COVER] Window {index} prepared in {layer.PrepareMilliseconds} ms (background)");
                    return;
                }

                float real = Time.realtimeSinceStartup;
                if (!s_CoverDirty && real < s_CoverNextTick) return;
                s_CoverDirty = false;
                s_CoverNextTick = real + 1f;

                // Taken as read, not eased in: the slow follow made the frost brighten over half a minute (owner, 2026-10-18).
                Color light, bankTint;
                CoverRoomLight(out light, out bankTint);
                s_CoverLight = light; s_CoverBankLight = bankTint;
                TickSnowedUpWindowShafts();
                int fills = 0;
                for (int index = 0; index < s_CoverLayers.Count; index++)
                {
                    var layer = s_CoverLayers[index];
                    if (layer != null && layer.FrostMaterial.color != light) layer.FrostMaterial.color = light;
                    TintCoverBank(layer, bankTint);
                    // At most two fills a tick; the rest catch up on the next.
                    if (fills < 2 && UpdateCoverLayer(index, false)) fills++;
                }
            }
            catch (System.Exception exception)
            {
                s_CoverFailedIn = s_WindowPortalInstanceId ?? "";
                try { TeardownWindowCoverLayers(); } catch { }
                ModLogger.Warning($"[WINDOW-COVER] Turned off after an error: {exception.Message}");
            }
        }

        // True when a texture was filled.
        // True when the frost texture or the snow bank was made again.
        private static bool UpdateCoverLayer(int index, bool force)
        {
            var opening = s_WindowPortalOpenings[index];
            float frost, snow;
            GetRoomPaneCover(index, out frost, out snow);
            var layer = s_CoverLayers[index];
            // Build-up off: an uncleaned pane is the game's frost as before the layers; a cleaned one falls through.
            // A window cleaned only part way up always falls through: the hangar's eight doors share one room
            // glass object, which cannot be shown for one door and hidden for the next.
            bool partClean = layer != null && layer.CleanTop < 1f && layer.Shown;
            if (!WindowCoverBuildUp && !partClean && (frost > 0f || layer == null || !layer.Shown))
            {
                bool cleared = frost <= 0f;
                SetGlassShown(opening.Glass, !cleared);
                SetRenderersEnabled(opening.Frost, !cleared && InsideOutShowSnowSlab);
                if (!cleared && !s_WindowPortalKeepsOwnGlass) GiveGlassTheFrostMaterial(opening.Glass);
                if (layer != null && layer.FrostGameObject != null) layer.FrostGameObject.SetActive(false);
                if (layer != null && layer.BankGameObject != null) layer.BankGameObject.SetActive(false);
                return false;
            }
            // Until its tables are ready the window keeps the game's own frost.
            if (layer != null && !layer.Shown) { SetGlassShown(opening.Glass, true); return false; }

            // The game's painted frost and the frame's snow slab stay off; the bank stands in for the slab.
            // The game's glass stays until our frost has been filled once, so the pane never shows bare.
            SetGlassShown(opening.Glass, layer != null && layer.FrostShown < 0f);
            bool bank = layer != null && layer.BankGameObject != null;
            SetRenderersEnabled(opening.Frost, !bank && snow > 0f && InsideOutShowSnowSlab);
            if (layer == null) return false;

            bool filled = false;
            if (force || Mathf.Abs(frost - layer.FrostShown) >= COVER_FROST_STEP || (frost == 0f) != (layer.FrostShown == 0f))
            {
                FillCoverFrost(layer, frost);
                filled = true;
            }
            // The "snow in window frames" setting still turns the snow off.
            float bankSnow = InsideOutShowSnowSlab ? snow : 0f;
            if (bank && (force || Mathf.Abs(bankSnow - layer.SnowShown) >= COVER_SNOW_STEP || (bankSnow == 0f) != (layer.SnowShown == 0f)))
            {
                BuildCoverBank(layer, bankSnow);
                filled = true;
            }
            // Always once filled: the clean glass is drawn by it too. Before, it would show what the pooled texture held.
            layer.FrostGameObject.SetActive(layer.FrostShown >= 0f);
            if (bank) layer.BankGameObject.SetActive(bankSnow > 0f);
            if (force) { layer.FrostMaterial.color = s_CoverLight; TintCoverBank(layer, s_CoverBankLight); }
            return filled;
        }

        private static void TeardownWindowCoverLayers()
        {
            for (int index = 0; index < s_CoverLayers.Count; index++) DestroyCoverLayer(s_CoverLayers[index]);
            s_CoverLayers.Clear();
            s_CoverLayersInstance = null;
            s_CoverLayersBuilt = 0;
        }

        // The bank's material is the game's own and is left alone.
        private static void DestroyCoverLayer(WindowCoverLayer layer)
        {
            if (layer == null) return;
            if (layer.FrostGameObject != null) Object.Destroy(layer.FrostGameObject);
            if (layer.BankGameObject != null) Object.Destroy(layer.BankGameObject);
            if (layer.BankMesh != null) Object.Destroy(layer.BankMesh);
            // The texture, material and bytes go back to the pool for the next building.
            if (layer.FrostMaterial != null) GiveBack(s_FrostMaterialPool, 0, layer.FrostMaterial);
            if (layer.FrostTex != null) GiveBack(s_FrostTexPool, layer.FrostSize, layer.FrostTex);
            if (layer.FrostBytes != null) GiveBack(s_FrostBytesPool, layer.FrostSize, layer.FrostBytes);
            layer.FrostMaterial = null; layer.FrostTex = null; layer.FrostBytes = null;
        }

        private const int COVER_POOL_KEEP = 32;
        private static readonly Dictionary<int, Stack<Texture2D>> s_FrostTexPool = new Dictionary<int, Stack<Texture2D>>();
        private static readonly Dictionary<int, Stack<Material>> s_FrostMaterialPool = new Dictionary<int, Stack<Material>>();
        private static readonly Dictionary<int, Stack<byte[]>> s_FrostBytesPool = new Dictionary<int, Stack<byte[]>>();

        private static T TakePooled<T>(Dictionary<int, Stack<T>> pool, int size) where T : class
        {
            Stack<T> stack;
            if (!pool.TryGetValue(size, out stack)) return null;
            while (stack.Count > 0)
            {
                var item = stack.Pop();
                // A Unity object can still have been destroyed in between (Unity's == says so; plain null does not).
                var unity = item as Object;
                bool alive = ReferenceEquals(unity, null) ? item != null : unity != null;
                if (alive) return item;
            }
            return null;
        }

        private static void GiveBack<T>(Dictionary<int, Stack<T>> pool, int size, T item) where T : class
        {
            Stack<T> stack;
            if (!pool.TryGetValue(size, out stack)) { stack = new Stack<T>(); pool[size] = stack; }
            if (stack.Count < COVER_POOL_KEEP) { stack.Push(item); return; }
            var unity = item as Object;
            if (unity != null) Object.Destroy(unity);
        }

        // Once a session, while a region loads: the first frost a session makes took 387 ms (2026-10-14), so a
        // layer of each size is made and handed back to the pool behind the loading screen.
        private static bool s_CoverPrewarmed;

        internal static void PrewarmWindowCovers()
        {
            if (s_CoverPrewarmed || !WindowCoverLayers) return;
            s_CoverPrewarmed = true;
            try
            {
                foreach (int size in new[] { COVER_FROST_SIZE, COVER_OUTSIDE_FROST_SIZE })
                {
                    var layer = new WindowCoverLayer { FrostSize = size };
                    if (MakeCoverFrost(layer, "SeamlessInteriors_CoverPrewarm", Vector3.zero, Vector3.right, Vector3.up, Vector3.forward, 0.1f, 0.1f, 3000))
                        DestroyCoverLayer(layer);
                }
                CoverBankMaterial(default(InteriorWindowOpening));
            }
            catch (System.Exception exception)
            {
                ModLogger.Warning($"[WINDOW-COVER] prewarm: {exception.Message}");
            }
        }
    }
}
