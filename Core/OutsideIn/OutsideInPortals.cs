using Il2Cpp;
using MelonLoader;
using System.Collections.Generic;
using UnityEngine;

namespace SeamlessInteriors
{
    internal static class OutsideInPortals
    {
        // Frost over the views into rooms and how far away they are drawn.
        internal static void RegisterPreferences(MelonPreferences_Category category)
        {
            s_PrefOutsideInFrostedPane = category.CreateEntry<bool>(
                "WindowFrostOutside", true, "Painted Frost Outside",
                "Draw the game's painted window frost over the view into the room.");
            s_PrefOutsideInFrostStrength = category.CreateEntry<float>(
                "WindowFrostStrengthFromOutside", 1f, "Frost Strength Outside",
                "0 to 1. How solid the frosted pane is drawn over the view into a room. 1 is the building's own pane as tuned.");
            OutsideInPortalRangeEntry = category.CreateEntry<float>(
                "WindowInteriorRangeMeters", 100f, "Interior Visible Through Windows Within",
                "From outside, how near a building must be, in meters, before its windows show the real room. Past this, and 5 m more once showing, a window keeps its shape, frost and drift and shows dark glass.");
        }

        // Seeing the real interior through a shell window from outside: the quad is opaque in the window opening; the clone is kept active, moved to its own layer (with the main camera's mask edited), kept open against the watchdog and its collision suppressed, all restored on teardown.

        // The interior's private layer while a portal is showing it. Unused by the game.
        internal const int OUTSIDE_IN_INTERIOR_LAYER = 3;

        // One layer per held room, so a camera draws only its own room; layers 4 and 30 are unused by the game, and 28 is avoided because a frozen river uses it.
        private static readonly int[] OUTSIDE_IN_ROOM_LAYERS = { OUTSIDE_IN_INTERIOR_LAYER, 4, 30 };
        private static readonly int OUTSIDE_IN_ROOM_LAYERS_MASK = (1 << 3) | (1 << 4) | (1 << 30);

        // A pool layer no other held room uses; the shared layer 3 when all are taken.
        private static int PickOutsideInRoomLayer(OutsideInBuilding building)
        {
            for (int layerIndex = 0; layerIndex < OUTSIDE_IN_ROOM_LAYERS.Length; layerIndex++)
            {
                bool taken = false;
                for (int buildingIndex = 0; buildingIndex < OutsideInBuildings.s_OutsideInBuildings.Count && !taken; buildingIndex++)
                {
                    var other = OutsideInBuildings.s_OutsideInBuildings[buildingIndex];
                    taken = other != building && other.Borrowed && other.Layer == OUTSIDE_IN_ROOM_LAYERS[layerIndex];
                }
                if (!taken) return OUTSIDE_IN_ROOM_LAYERS[layerIndex];
            }
            return OUTSIDE_IN_INTERIOR_LAYER;
        }

        // Two lifetimes: the portals are expensive and run only while a window is big enough on screen; the dressing (hidden painted panes, dark backing, frost, drifts) is nearly free and stays.

        // How near the player must be to a shell before its windows are worth rendering, in meters; a preference so it can be adjusted live.
        internal static MelonPreferences_Entry<float> OutsideInPortalRangeEntry { get; private set; }
        public static float OutsideInPortalRange
        {
            get { return OutsideInPortalRangeEntry != null ? Mathf.Clamp(OutsideInPortalRangeEntry.Value, 5f, OUTSIDE_IN_DRESSING_RANGE) : 100f; }
            set { if (OutsideInPortalRangeEntry != null) OutsideInPortalRangeEntry.Value = value; }
        }

        // Portals already drawing are kept this much further out, so a player pacing along the range line does not flick them on and off.
        internal const float OUTSIDE_IN_RELEASE_MARGIN = 5f;

        // How near before the nearest supported building is dressed. NOT JUDGED BY EYE YET: chosen
        // so a meter-wide window is about a third of a degree across when its dressing changes.
        internal const float OUTSIDE_IN_DRESSING_RANGE = 150f;

        // Minimum eye-to-aperture distance. Below this the off-axis frustum degenerates.
        internal const float OUTSIDE_IN_MINIMUM_EYE_DISTANCE = 0.05f;

        internal const float OUTSIDE_IN_FAR_CLIP = 500f;      // an interior is small; this is generous

        // How far in front of the pane the quad sits (positive = toward the player): in front rather than behind, because the shell's own pane is opaque, and not coplanar with the glass to avoid z-fighting.
        private const float OUTSIDE_IN_QUAD_OUTSET = 0.02f;

        // Keeps the shell's painted frost over the view per window: each paired window gets an overlay of its own glass triangles drawn in front of the quad with the see-through twin texture; needs a readable shell mesh.
        private static MelonPreferences_Entry<bool> s_PrefOutsideInFrostedPane;
        public static bool OutsideInFrostedPane
        {
            get { return s_PrefOutsideInFrostedPane != null ? s_PrefOutsideInFrostedPane.Value : true; }
            set { if (s_PrefOutsideInFrostedPane != null) s_PrefOutsideInFrostedPane.Value = value; }
        }

        // Overall strength of the painted frost, multiplied into the texture's own alpha; kept in a preference so a tuned value survives the session.
        private static MelonPreferences_Entry<float> s_PrefOutsideInFrostStrength;
        internal static float OutsideInFrostStrength
        {
            get { return s_PrefOutsideInFrostStrength != null ? s_PrefOutsideInFrostStrength.Value : 0.5f; }
            set { if (s_PrefOutsideInFrostStrength != null) s_PrefOutsideInFrostStrength.Value = value; }
        }

        // How far in front of the portal quad an overlay sits, in meters: enough not to z-fight, near enough not to float off the wall.
        internal const float OUTSIDE_IN_FROST_PROUD_OF_QUAD = 0.005f;

        // How far outside the room's box a pretend window's eye may still land (it stands in the wall).
        private const float PRETEND_EYE_IN_ROOM = 0.5f;

        // How far outside a pane's nominal rectangle a triangle's middle may lie and still belong
        // to it. Panes are split by glazing bars, so a window is several quads, not one.
        internal const float OUTSIDE_IN_FROST_PANE_MARGIN = 0.12f;

        internal const string OUTSIDE_IN_FROST_SHADER = "Legacy Shaders/Transparent/Diffuse";

        // The frost is drawn with the game's cut-out shader so it takes shadows, with a dark tint 2.5 mm behind it for the clear part of the pane; the shader is found once among the loaded ones.
        private const string OUTSIDE_IN_FROST_SHADOWED_SHADER = "_LongDark/Transparent/Cutout/Diffuse";
        internal const float OUTSIDE_IN_GLASS_TINT_BEHIND_FROST = 0.0025f;
        // Off: the cut-out frost loses the building sheet's glassy middle; the blended frost is darkened with OutsideInFrostBrightness instead.
        internal static bool OutsideInFrostTakesShadows = false;
        internal static float OutsideInFrostCutoff = 0.75f;
        // Brightness 76% and contrast 125% of the frost sheet, tuned by eye.
        internal static float OutsideInFrostBrightness = 0.76f;
        internal static float OutsideInGlassTint = 0.5f;
        internal static Color OutsideInGlassTintColor = new Color(0.03f, 0.04f, 0.07f);
        private static Shader s_OutsideInFrostShadowedShader;
        private static bool s_OutsideInFrostShadowedShaderLooked;
        internal static Material s_OutsideInGlassTintMaterial;

        // The frost sheet's contrast: a copy of the sheet with colours spread about the middle is made once per sheet, once the full-resolution sheet has streamed in (or after three seconds), and again when the number changes and settles.
        internal static float OutsideInFrostContrast = 1.25f;
        private const float OUTSIDE_IN_FROST_SHEET_WAIT_SECONDS = 3f;
        private static float s_OutsideInFrostSheetWaitingSince = -1f;
        private static readonly Dictionary<int, Texture2D> s_OutsideInFrostContrastSheets = new Dictionary<int, Texture2D>();
        private static readonly List<Texture2D> s_OutsideInFrostContrastRetired = new List<Texture2D>();
        private static float s_OutsideInFrostContrastSheetsAt = 1f;
        private static float s_OutsideInFrostContrastSeen = -1f, s_OutsideInFrostContrastSettlesAt;

        // `ready` is false while the full sheet is still coming: what is returned is then the sheet
        // as painted, and the caller asks again.
        internal static Texture OutsideInFrostSheetWithContrast(Texture source, out bool ready)
        {
            ready = true;
            float contrast = Mathf.Clamp(OutsideInFrostContrast, 0f, 4f);
            if (source == null || Mathf.Abs(contrast - 1f) < 0.005f) return source;

            if (s_OutsideInFrostContrastSheetsAt != contrast)
            {
                // The copies before last go now: another building's frost may wear the last ones
                // until its own next frame.
                foreach (var old in s_OutsideInFrostContrastRetired) if (old != null) Object.Destroy(old);
                s_OutsideInFrostContrastRetired.Clear();
                s_OutsideInFrostContrastRetired.AddRange(s_OutsideInFrostContrastSheets.Values);
                s_OutsideInFrostContrastSheets.Clear();
                s_OutsideInFrostContrastSheetsAt = contrast;
            }

            int key = source.GetInstanceID();
            Texture2D made;
            if (s_OutsideInFrostContrastSheets.TryGetValue(key, out made) && made != null) return made;

            var streamed = source.TryCast<Texture2D>();
            if (streamed != null && streamed.streamingMipmaps && streamed.loadedMipmapLevel > 0)
            {
                if (streamed.requestedMipmapLevel != 0) streamed.requestedMipmapLevel = 0;
                if (s_OutsideInFrostSheetWaitingSince < 0f) s_OutsideInFrostSheetWaitingSince = Time.unscaledTime;
                if (Time.unscaledTime - s_OutsideInFrostSheetWaitingSince < OUTSIDE_IN_FROST_SHEET_WAIT_SECONDS) { ready = false; return source; }
            }
            s_OutsideInFrostSheetWaitingSince = -1f;

            try
            {
                long stepStart = PerfProbe.Begin();
                int width = source.width, height = source.height;
                // The game's sheet cannot be read where it is, so it is drawn into a texture that can.
                var target = RenderTexture.GetTemporary(width, height, 0, RenderTextureFormat.ARGB32, RenderTextureReadWrite.sRGB);
                Graphics.Blit(source, target);
                var before = RenderTexture.active;
                RenderTexture.active = target;
                made = new Texture2D(width, height, TextureFormat.RGBA32, true, false);
                made.ReadPixels(new Rect(0, 0, width, height), 0, 0, false);
                RenderTexture.active = before;
                RenderTexture.ReleaseTemporary(target);
                stepStart = PerfProbe.Step("frost-sheet-read", stepStart);

                var spread = new byte[256];
                for (int level = 0; level < 256; level++) spread[level] = (byte)Mathf.RoundToInt(Mathf.Clamp01((level / 255f - 0.5f) * contrast + 0.5f) * 255f);
                var pixels = made.GetPixels32(0);
                RemapPixelColours(pixels, spread);
                stepStart = PerfProbe.Step("frost-sheet-contrast", stepStart);
                made.SetPixels32(pixels, 0);
                made.Apply(true, false);
                PerfProbe.Step("frost-sheet-upload", stepStart);
                made.name = "SeamlessInteriors_FrostSheet";
                made.wrapMode = source.wrapMode;
                made.filterMode = source.filterMode;
                made.anisoLevel = source.anisoLevel;
                s_OutsideInFrostContrastSheets[key] = made;
                // The game goes back to streaming its sheet as it sees fit; the copy is not streamed.
                if (streamed != null && streamed.streamingMipmaps) streamed.ClearRequestedMipmapLevel();
                return made;
            }
            catch (System.Exception exception)
            {
                ModLogger.ErrorOnce("[OUTSIDE-IN] The frost sheet could not be copied for its contrast and is used as painted", exception);
                return source;
            }
        }

        private const int BYTES_PER_PIXEL = 4;
        private const int ALPHA_BYTE_OFFSET = 3;
        // The words ahead of an IL2CPP array's first element.
        private const int ARRAY_HEADER_WORDS = 4;

        // Replaces each colour byte through the table, alpha kept; the pixels are copied out and back in one block each,
        // since reading and writing them one by one crosses into the game every time and took over 200 ms.
        [System.Runtime.CompilerServices.MethodImpl(CoverLayers.CoverOptimised)]
        private static void RemapPixelColours(Il2CppInterop.Runtime.InteropTypes.Arrays.Il2CppStructArray<Color32> pixels, byte[] table)
        {
            var bytes = new byte[pixels.Length * BYTES_PER_PIXEL];
            System.IntPtr firstPixel = pixels.Pointer + ARRAY_HEADER_WORDS * System.IntPtr.Size;
            System.Runtime.InteropServices.Marshal.Copy(firstPixel, bytes, 0, bytes.Length);
            for (int index = 0; index < bytes.Length; index++)
                if (index % BYTES_PER_PIXEL != ALPHA_BYTE_OFFSET) bytes[index] = table[bytes[index]];
            System.Runtime.InteropServices.Marshal.Copy(bytes, 0, firstPixel, bytes.Length);
        }

        internal static Shader FindOutsideInShadowedFrostShader()
        {
            if (s_OutsideInFrostShadowedShader != null || s_OutsideInFrostShadowedShaderLooked) return s_OutsideInFrostShadowedShader;
            s_OutsideInFrostShadowedShaderLooked = true;
            var loaded = Resources.FindObjectsOfTypeAll<Shader>();
            for (int index = 0; index < loaded.Length; index++)
                if (loaded[index] != null && loaded[index].name == OUTSIDE_IN_FROST_SHADOWED_SHADER) { s_OutsideInFrostShadowedShader = loaded[index]; break; }
            return s_OutsideInFrostShadowedShader;
        }
        internal static Material s_OutsideInFrostMaterial { get => OutsideInBuildings.s_OutsideIn.FrostMaterial; set => OutsideInBuildings.s_OutsideIn.FrostMaterial = value; }

        // One per aperture, by aperture index, which is also the window's index in s_ShellWindows
        // and therefore its key in the shared cleaned state. Null where a window got no overlay.
        internal static List<GameObject> s_OutsideInFrostOverlays => OutsideInBuildings.s_OutsideIn.FrostOverlays;

        // The snow drift in the frame seen from outside: the interior's drift renderers per aperture follow the window's shared frost state; the look-in depth applies only to a cleaned window.
        internal static List<List<Renderer>> s_OutsideInApertureDrifts => OutsideInBuildings.s_OutsideIn.ApertureDrifts;

        // The window set back into the wall: how far behind the shell's glass the window plane sits; fixed at zero and kept so another shell can use a per-building value.
        internal static float OutsideInWindowRecess { get { return 0f; } }

        // How much of the fit is applied, 0 to 1; full fit is the default.
        internal static float OutsideInViewFit = 1f;

        // Where the drift stands relative to the window along the window normal; now measured per window (OUTSIDE_IN_DRIFT_BEHIND_RELIEF), this value is only the fallback.
        internal static float OutsideInDriftOffset { get { return 0f; } }
        internal const float OUTSIDE_IN_DRIFT_LEGACY_OFFSET = -0.0625f;
        internal static float s_OutsideInAppliedDriftOffset { get => OutsideInBuildings.s_OutsideIn.AppliedDriftOffset; set => OutsideInBuildings.s_OutsideIn.AppliedDriftOffset = value; }

        // Each drift is fitted to its own window, measured from the shell mesh: centred on the glass, as wide as the glass plus this overlap, seated on its bottom edge; the overlap is fixed at zero.
        internal static float OutsideInDriftOverlap { get { return 0f; } }
        internal static float s_OutsideInAppliedDriftOverlap { get => OutsideInBuildings.s_OutsideIn.AppliedDriftOverlap; set => OutsideInBuildings.s_OutsideIn.AppliedDriftOverlap = value; }

        // The vertical offset and view depth dials were removed; the bar's missing front face is handled by the bar caps below.

        // Each window's glass, measured: min and max along Right (x, y) and along Up (z, w), relative to the pane centre; filled while the frost overlays are built.
        internal static List<Vector4> s_OutsideInGlassRectangles => OutsideInBuildings.s_OutsideIn.GlassRectangles;

        internal const float OUTSIDE_IN_BACKING_BEHIND_QUAD = 0.002f;
        internal static float s_OutsideInAppliedRecess { get => OutsideInBuildings.s_OutsideIn.AppliedRecess; set => OutsideInBuildings.s_OutsideIn.AppliedRecess = value; }
        internal static bool s_OutsideInShellPanesHidden { get => OutsideInBuildings.s_OutsideIn.ShellPanesHidden; set => OutsideInBuildings.s_OutsideIn.ShellPanesHidden = value; }
        internal static Material s_OutsideInHiddenPaneMaterial { get => OutsideInBuildings.s_OutsideIn.HiddenPaneMaterial; set => OutsideInBuildings.s_OutsideIn.HiddenPaneMaterial = value; }
        internal static Material s_OutsideInBackingMaterial { get => OutsideInBuildings.s_OutsideIn.BackingMaterial; set => OutsideInBuildings.s_OutsideIn.BackingMaterial = value; }
        internal static Texture2D s_OutsideInBackingTexture { get => OutsideInBuildings.s_OutsideIn.BackingTexture; set => OutsideInBuildings.s_OutsideIn.BackingTexture = value; }
        internal static List<Renderer> s_OutsideInPaneRenderers => OutsideInBuildings.s_OutsideIn.PaneRenderers;
        internal static List<Material[]> s_OutsideInPaneSavedMaterials => OutsideInBuildings.s_OutsideIn.PaneSavedMaterials;
        internal static List<GameObject> s_OutsideInBackings => OutsideInBuildings.s_OutsideIn.Backings;          // by aperture
        internal static List<Vector3> s_OutsideInApertureGlass => OutsideInBuildings.s_OutsideIn.ApertureGlass;           // interior glass center, by aperture
        internal static List<Vector2> s_OutsideInApertureInteriorSize => OutsideInBuildings.s_OutsideIn.ApertureInteriorSize;    // interior opening width, height
        internal static List<InteriorWindowOpening> s_OutsideInApertureOpenings => OutsideInBuildings.s_OutsideIn.ApertureOpenings;   // the paired opening, whole

        // The interior's window bar has no face toward the outside, so a cap is made at the bar's front or just inside the view's start plane, created when the portals are borrowed and destroyed when returned.
        internal static List<GameObject> s_OutsideInBarCaps => OutsideInBuildings.s_OutsideIn.BarCaps;   // by aperture, null where none
        internal static List<float> s_OutsideInBarFront => OutsideInBuildings.s_OutsideIn.BarFront;            // the bar's own front, meters outboard of the interior glass
        internal static float s_OutsideInBarCapsApplied { get => OutsideInBuildings.s_OutsideIn.BarCapsApplied; set => OutsideInBuildings.s_OutsideIn.BarCapsApplied = value; }

        // Frames wearing a private copy of their mesh with the bar resized, and what to give back.
        internal static List<MeshFilter> s_OutsideInResizedFrames => OutsideInBuildings.s_OutsideIn.ResizedFrames;
        internal static List<Mesh> s_OutsideInResizedFrameOriginals => OutsideInBuildings.s_OutsideIn.ResizedFrameOriginals;
        // The cap stands a millimeter inside the plane, since whether it survives the near clip on the plane itself is a matter of rounding.
        internal const float OUTSIDE_IN_BAR_CAP_INSIDE_VIEW = 0.001f;

        // The interior bar is tucked inside the shell bar's height (top 0.95 cm under it, underside 0.10 cm over it), as insets from each window's own measured shell bar.
        internal const float OUTSIDE_IN_BAR_TOP_UNDER_SHELL = 0.0095f;
        internal const float OUTSIDE_IN_BAR_UNDERSIDE_OVER_SHELL = 0.0010f;
        internal static List<List<GameObject>> s_OutsideInLedgeDrifts => OutsideInBuildings.s_OutsideIn.LedgeDrifts;   // by aperture
        internal static List<List<Vector3>> s_OutsideInLedgeDriftBase => OutsideInBuildings.s_OutsideIn.LedgeDriftBase;      // their positions at zero recess

        // A setup that paired nothing is retried about once a second, bounded to a few attempts, because a retry tears down and sets up again.
        private const int OUTSIDE_IN_MAXIMUM_PAIRING_RETRIES = 3;
        private static int s_OutsideInPairedCount { get => OutsideInBuildings.s_OutsideIn.PairedCount; set => OutsideInBuildings.s_OutsideIn.PairedCount = value; }
        private static float s_OutsideInRetryAt { get => OutsideInBuildings.s_OutsideIn.RetryAt; set => OutsideInBuildings.s_OutsideIn.RetryAt = value; }
        // The retry budget is kept by building id outside the building's own state and refilled when the building leaves dressing range.
        internal static readonly Dictionary<string, int> s_OutsideInRetriesLeft = new Dictionary<string, int>();

        private static bool TakeOutsideInRetry(string instanceId)
        {
            if (instanceId == null) return false;
            int left;
            if (!s_OutsideInRetriesLeft.TryGetValue(instanceId, out left)) left = OUTSIDE_IN_MAXIMUM_PAIRING_RETRIES;
            if (left <= 0) return false;
            s_OutsideInRetriesLeft[instanceId] = left - 1;
            return true;
        }

        // How far outside the visible sub-rectangle to render. Erring outward costs a few pixels
        // of shading; erring inward shows a seam of the wrong world at the window edge.
        internal const float OUTSIDE_IN_SUBRECT_MARGIN = 0.03f;
        // One centimetre, absolute, so it can never scale with a tall pane again.
        internal const float OUTSIDE_IN_SUBRECT_MARGIN_FLOOR = 0.01f;

        // A pane already drawing defends its slot; a rival must beat it by this much, the same hysteresis as the inside-out system.
        internal const float OUTSIDE_IN_HYSTERESIS = 1.25f;

        internal static List<ShellAperture> s_OutsideInApertures => OutsideInBuildings.s_OutsideIn.Apertures;
        internal static string s_OutsideInInstanceId { get => OutsideInBuildings.s_OutsideIn.InstanceId; set => OutsideInBuildings.s_OutsideIn.InstanceId = value; }
        internal static SeamlessInteriorInstance s_OutsideInInstance { get => OutsideInBuildings.s_OutsideIn.Instance; set => OutsideInBuildings.s_OutsideIn.Instance = value; }

        // One slot per simultaneously visible pane: a slot is a camera, a target and a quad, and panes compete for slots by priority with hysteresis; cameras must not share a target.
        internal static int s_OutsideInSlotCount;
        internal static Camera[] s_OutsideInCams;
        internal static RenderTexture[] s_OutsideInTargets;
        internal static Material[] s_OutsideInMaterials;
        internal static GameObject[] s_OutsideInQuads;

        // Which aperture each slot is currently showing, and which apertures drew last frame. The
        // second is what hysteresis reads.
        internal static readonly List<int> s_OutsideInSlotAperture = new List<int>();
        internal static List<bool> s_OutsideInWasDrawn => OutsideInBuildings.s_OutsideIn.WasDrawn;
        internal static readonly List<int> s_OutsideInCandidates = new List<int>();
        internal static readonly List<float> s_OutsideInPriority = new List<float>();
        internal static readonly List<OutsideInBuilding> s_OutsideInCandidateBuilding = new List<OutsideInBuilding>();   // whose pane each candidate is

        // True from BorrowInteriorForOutsideIn to ReturnInteriorFromOutsideIn; s_OutsideInInstanceId says which building is dressed, this says its portals are live.
        internal static bool s_OutsideInBorrowed { get => OutsideInBuildings.s_OutsideIn.Borrowed; set => OutsideInBuildings.s_OutsideIn.Borrowed = value; }
        private static bool s_OutsideInActivatedClone { get => OutsideInBuildings.s_OutsideIn.ActivatedClone; set => OutsideInBuildings.s_OutsideIn.ActivatedClone = value; }
        private static bool s_OutsideInMaskEdited;
        private static int s_OutsideInSavedMainMask;
        private static List<Renderer> s_OutsideInRelayered => OutsideInBuildings.s_OutsideIn.Relayered;
        private static List<int> s_OutsideInSavedLayers => OutsideInBuildings.s_OutsideIn.SavedLayers;

        // Colliders this switched off: activating the clone also activates its collision, so the colliders are swept off every frame while the portal holds the clone open, and the record accumulates until Restore().
        private static List<Collider> s_OutsideInDisabledColliders => OutsideInBuildings.s_OutsideIn.DisabledColliders;
        private static HashSet<Collider> s_OutsideInDisabledSet => OutsideInBuildings.s_OutsideIn.DisabledSet;

        // The clone's own ambient, captured at setup from its TodAmbientLight and swapped in around the portal render in Outdoor Lighting mode.
        internal static Color s_OutsideInAmbientDay { get => OutsideInBuildings.s_OutsideIn.AmbientDay; set => OutsideInBuildings.s_OutsideIn.AmbientDay = value; }
        internal static Color s_OutsideInAmbientNight { get => OutsideInBuildings.s_OutsideIn.AmbientNight; set => OutsideInBuildings.s_OutsideIn.AmbientNight = value; }
        internal static bool s_OutsideInAmbientValid { get => OutsideInBuildings.s_OutsideIn.AmbientValid; set => OutsideInBuildings.s_OutsideIn.AmbientValid = value; }

        // ─── THE TICK ───

        // Where the last room's switch-on went, in ms, for the log line that follows it.
        private static string s_OutsideInLastBorrowLaps = "";
        private static string s_OutsideInLastReturnLaps = "";

        public static void TickOutsideInPortals()
        {
            if (SeamlessInteriorsMod.s_PrefEnableWindowPortals == null || !SeamlessInteriorsMod.s_PrefEnableWindowPortals.Value)
            {
                OutsideInBuildings.TeardownAllOutsideIn();
                return;
            }

            // Inside the building this system has nothing to say, and leaving it running would
            // fight the mod's own interior/shell swap.
            if (PlayerLocation.IsPlayerInside)
            {
                OutsideInBuildings.TeardownAllOutsideIn();
                return;
            }

            Camera main = GameManager.GetMainCamera();
            // Not Camera.main: FPSCamera's Camera component is disabled and Camera.main returns only enabled cameras, but its transform and matrices are valid.
            if (main == null)
            {
                OutsideInBuildings.TeardownAllOutsideIn();
                return;
            }

            Vector3 eye = main.transform.position;
            var tickTimer = ModLogger.IsVerbose ? System.Diagnostics.Stopwatch.StartNew() : null;

            // Which buildings are dressed and which have rooms held open are decided in OutsideInBuildings.cs; a lever that changes the set-up asks for everything to be set up again.
            if (OutsideInViewFitting.s_OutsideInRebuildAsked) { OutsideInViewFitting.s_OutsideInRebuildAsked = false; OutsideInBuildings.TeardownAllOutsideIn(); }

            long stepStart = PerfProbe.Begin();
            OutsideInBuildings.UpdateOutsideInBuildingSet(eye);
            stepStart = PerfProbe.Step("windows-building-set", stepStart);
            OutsideInBuildings.ChooseOutsideInHeldRooms(eye);
            PerfProbe.Step("windows-choose-rooms", stepStart);

            // ONE ROOM SWITCHED ON PER FRAME, however many are wanted. Switching one on was timed at
            // three in one frame is a stall, three in three frames is not.
            bool borrowedThisFrame = false;

            for (int buildingIndex = OutsideInBuildings.s_OutsideInBuildings.Count - 1; buildingIndex >= 0; buildingIndex--)
            {
                var building = OutsideInBuildings.s_OutsideInBuildings[buildingIndex];
                OutsideInBuildings.BindOutsideIn(building);
                var instance = building.Instance;

                // A setup that paired nothing is retried a few times; see s_OutsideInRetriesLeft. The
                // building is dropped here and OutsideInBuildings.UpdateOutsideInBuildingSet sets it up afresh.
                if (s_OutsideInPairedCount == 0 && Time.realtimeSinceStartup >= s_OutsideInRetryAt
                    && TakeOutsideInRetry(building.InstanceId))
                {
                    TeardownOutsideInPortals();
                    continue;
                }

                // The portals come and go inside the dressing's lifetime. See OutsideInPortalRange.
                bool wantPortals = building.WantHeld;

                HoldOrReturnRoom(wantPortals, instance, ref borrowedThisFrame, building, eye);

                stepStart = PerfProbe.Begin();
                // Re-assert the hold every frame, because the visibility watchdog closes the clone whenever it decides the player is outside.
                if (s_OutsideInBorrowed) ReassertOutsideInHold(instance, main);
                if (s_OutsideInBorrowed) OutsideInRecess.ApplyOutsideInBarCaps();

                OutsideInRecess.ApplyOutsideInRecess(instance);
                stepStart = PerfProbe.Step("windows-hold-room", stepStart);

                UpdateOutsideInFrostLook();

                OutsideInRendering.UpdateOutsideInDressing();
            }

            if (OutsideInBuildings.CountOutsideInHeldRooms() > 0)
            {
                // Drawn after the game has finished moving the player's camera, when it can be. See
                // DrawOutsideInViewsLate.
                if (OutsideInRendering.OutsideInViewsDrawLate()) OutsideInRendering.s_OutsideInDrawLateFrame = Time.frameCount;
                else
                {
                    stepStart = PerfProbe.Begin();
                    OutsideInRendering.RenderOutsideInPortals(main);
                    PerfProbe.Step("windows-draw-views", stepStart);
                }
            }

            // Left bound to the building the player is nearest, which is what the code outside this
            // system means by "the building the player is at" (cleaning a window, WindowFrostState).
            OutsideInBuildings.BindOutsideIn(OutsideInBuildings.NearestOutsideInBuilding());

            if (tickTimer != null) OutsideInBuildings.ReportOutsideInCost(tickTimer.Elapsed.TotalMilliseconds);
        }

        // Switches the room on for its window views, or gives it back.
        private static void HoldOrReturnRoom(bool wantPortals, SeamlessInteriorInstance instance, ref bool borrowedThisFrame, OutsideInBuilding building, Vector3 eye)
        {
            if (wantPortals && !s_OutsideInBorrowed)
            {
                // A room whose contents are not restored yet is filled by the background fill first; filling it here took one frame of up to 100 ms.
                if (SeamlessInteriorsMod.IsLazyContentEnabled && !instance.ContentHydrated && (instance.HydrationInProgress || Hydration.NeedsHydration(instance)))
                {
                    Hydration.RequestHydration(instance);
                }
                else if (!borrowedThisFrame)
                {
                    borrowedThisFrame = true;
                    var borrowTimer = System.Diagnostics.Stopwatch.StartNew();
                    long borrowStart = PerfProbe.Begin();
                    CaptureOutsideInAmbient(instance);
                    PerfProbe.Step("view-in-ambient", borrowStart);
                    double ambientMilliseconds = borrowTimer.Elapsed.TotalMilliseconds;
                    s_OutsideInBorrowed = BorrowInteriorForOutsideIn(instance);
                    double beforeCapsMilliseconds = borrowTimer.Elapsed.TotalMilliseconds;
                    borrowStart = PerfProbe.Begin();
                    if (s_OutsideInBorrowed) OutsideInRecess.BuildOutsideInBarCaps();
                    PerfProbe.Step("view-in-bar-caps", borrowStart);
                    double capsMilliseconds = borrowTimer.Elapsed.TotalMilliseconds - beforeCapsMilliseconds;
                    s_OutsideInLastBorrowLaps += $", read room lighting {ambientMilliseconds:F1}, fit window bars {capsMilliseconds:F1}";
                    if (s_OutsideInBorrowed && ModLogger.IsVerbose)
                        ModLogger.Info($"[OUTSIDE-IN] {instance.Config.ResolvedInstanceId}: room switched ON so it can be seen through the windows (building is {building.ShellDistance:F0} m away), {s_OutsideInRelayered.Count} objects moved to the hidden layer only the window cameras draw. Took {borrowTimer.Elapsed.TotalMilliseconds:F1} ms ({s_OutsideInLastBorrowLaps}). Rooms now switched on: {OutsideInBuildings.CountOutsideInHeldRooms()}. Player at X {eye.x:F0}, Z {eye.z:F0}.");
                }
            }
            else if (!wantPortals && s_OutsideInBorrowed)
            {
                var returnTimer = System.Diagnostics.Stopwatch.StartNew();
                ReturnInteriorFromOutsideIn();
                bool mayBeInside = ModLogger.IsVerbose && PlayerMayBeInsideForOutsideIn(instance, eye);
                if (ModLogger.IsVerbose)
                    ModLogger.Info($"[OUTSIDE-IN] {instance.Config.ResolvedInstanceId}: room switched OFF (building is {building.ShellDistance:F0} m away), its window frost and snow stay in place. Took {returnTimer.Elapsed.TotalMilliseconds:F1} ms ({s_OutsideInLastReturnLaps}). Rooms now switched on: {OutsideInBuildings.CountOutsideInHeldRooms()}. Player at X {eye.x:F0}, Z {eye.z:F0}; window cameras work out to {OutsideInPortalRange:F0} m; player could be inside this room: {mayBeInside}.");
            }
        }

        // Follows the frost dials on the shared frost and tint materials.
        private static void UpdateOutsideInFrostLook()
        {
            // Followed every frame rather than set once, so the dial works in the running game.
            if (s_OutsideInFrostMaterial != null)
            {
                if (OutsideInBuildings.s_OutsideIn.FrostSheetSource != null)
                {
                    float contrast = OutsideInFrostContrast;
                    if (contrast != s_OutsideInFrostContrastSeen) { s_OutsideInFrostContrastSeen = contrast; s_OutsideInFrostContrastSettlesAt = Time.unscaledTime + 0.3f; }
                    if (OutsideInBuildings.s_OutsideIn.FrostContrastApplied != contrast && Time.unscaledTime >= s_OutsideInFrostContrastSettlesAt)
                    {
                        bool ready;
                        s_OutsideInFrostMaterial.mainTexture = OutsideInFrostSheetWithContrast(OutsideInBuildings.s_OutsideIn.FrostSheetSource, out ready);
                        if (ready) OutsideInBuildings.s_OutsideIn.FrostContrastApplied = contrast;
                        else s_OutsideInFrostContrastSettlesAt = Time.unscaledTime + 0.25f;
                    }
                }

                if (OutsideInBuildings.s_OutsideIn.FrostShadowed)
                {
                    // Cut out, not blended: the strength dial has nothing to act on here.
                    float brightness = Mathf.Clamp01(OutsideInFrostBrightness);
                    if (s_OutsideInFrostMaterial.color.r != brightness) s_OutsideInFrostMaterial.color = new Color(brightness, brightness, brightness, 1f);
                    float cut = Mathf.Clamp01(OutsideInFrostCutoff);
                    if (s_OutsideInFrostMaterial.GetFloat("_Cutoff") != cut) s_OutsideInFrostMaterial.SetFloat("_Cutoff", cut);
                    if (s_OutsideInGlassTintMaterial != null)
                    {
                        var tint = new Color(OutsideInGlassTintColor.r, OutsideInGlassTintColor.g, OutsideInGlassTintColor.b, Mathf.Clamp01(OutsideInGlassTint));
                        if (s_OutsideInGlassTintMaterial.color != tint) s_OutsideInGlassTintMaterial.color = tint;
                    }
                }
                else
                {
                    float strength = Mathf.Clamp01(OutsideInFrostStrength);
                    float brightness = Mathf.Clamp01(OutsideInFrostBrightness);
                    Color now = s_OutsideInFrostMaterial.color;
                    if (now.a != strength || now.r != brightness) s_OutsideInFrostMaterial.color = new Color(brightness, brightness, brightness, strength);
                }
            }
        }

        // Guards against the player falling through the floor when a load is made inside: the save's own record of the player's building, and for a parked building the interior's padded box, are used instead of the late inside flag.
        internal static bool PlayerMayBeInsideForOutsideIn(SeamlessInteriorInstance instance, Vector3 eye)
        {
            if (instance == null || instance.Config == null) return false;

            if (SeamlessInteriorsMod.IsLoadStateAuthoritative()
                && SaveData.GetSavedPlayerInsideInstanceId() == instance.Config.ResolvedInstanceId) return true;

            if (instance.IsPositionInParkedRoom(eye, 2f)) return true;

            return false;
        }

        // Cheap per-frame guard: three comparisons in the common case where nothing has moved.
        private static void ReassertOutsideInHold(SeamlessInteriorInstance instance, Camera main)
        {
            var interior = instance.MasterInterior;
            if (interior == null) return;

            if (!interior.activeSelf)
            {
                interior.SetActive(true);
                s_OutsideInActivatedClone = true;
                // Re-show the loot too, since a clone reopened without Spawning.SetInteriorItemsVisible renders a room stripped of what the player put down.
                ShowInteriorLootForOutsideIn(instance);
            }

            // Every frame, because the clone's spawn logic keeps producing collider-carrying objects for several frames after SetActive(true).
            DisableInteriorCollisionForOutsideIn(interior);

            if (Time.realtimeSinceStartup >= s_OutsideInNextRelayerSweep)
            {
                s_OutsideInNextRelayerSweep = Time.realtimeSinceStartup + OUTSIDE_IN_RELAYER_SWEEP_SECONDS;
                RelayerInteriorForOutsideIn(interior);
            }

            if (main != null && s_OutsideInMaskEdited)
            {
                int wanted = s_OutsideInSavedMainMask & ~OUTSIDE_IN_ROOM_LAYERS_MASK;
                if (main.cullingMask != wanted) main.cullingMask = wanted;
            }
        }

        // True while the portal system is holding this instance's clone open for rendering. The
        // visibility watchdog asks before closing it, so the two do not fight frame by frame.
        internal static bool OutsideInHoldsCloneOpen(SeamlessInteriorInstance instance)
        {
            // A building that is only dressed has its clone closed, and the watchdog may keep it so.
            if (instance == null || instance.Config == null) return false;
            string instanceId = instance.Config.ResolvedInstanceId;
            for (int buildingIndex = 0; buildingIndex < OutsideInBuildings.s_OutsideInBuildings.Count; buildingIndex++)
                if (OutsideInBuildings.s_OutsideInBuildings[buildingIndex].Borrowed && OutsideInBuildings.s_OutsideInBuildings[buildingIndex].InstanceId == instanceId) return true;
            return false;
        }

        // Setup pairs the windows and dresses the shell; nothing here opens the clone (borrowing is BorrowInteriorForOutsideIn).

        internal static bool SetupOutsideInPortals(SeamlessInteriorInstance instance, string instanceId)
        {
            // Lap times from the top of the function, so each block of the setup can be timed.
            var lapTimer = System.Diagnostics.Stopwatch.StartNew();
            OutsideInWallCameras.DestroyOutsideInWall(OutsideInBuildings.s_OutsideIn);
            s_OutsideInApertures.Clear();
            s_OutsideInApertureDrifts.Clear();
            s_OutsideInApertureGlass.Clear();
            s_OutsideInApertureInteriorSize.Clear();
            s_OutsideInApertureOpenings.Clear();
            OutsideInBuildings.s_OutsideIn.ApertureRoomWindow.Clear();
            s_OutsideInPairedCount = 0;
            s_OutsideInRetryAt = Time.realtimeSinceStartup + 1f;

            WindowSpot[] spots;
            string shellName = instance.Config.ExteriorShellPrefabName;
            if (!ShellWindows.TryGetShellWindows(instance, out spots))
            {
                // Remembered anyway, so an unsupported shell is not rescanned every frame.
                s_OutsideInInstanceId = instanceId;
                return false;
            }

            // The interior's own apertures, found by glass material. This reads the clone's mesh
            // renderers with includeInactive true, so it works before the clone is switched on.
            double lapShellWindows = lapTimer.Elapsed.TotalMilliseconds;
            long openingsStart = PerfProbe.Begin();
            var allRoomOpenings = WindowOpenings.FindInteriorWindowOpenings(instance);
            openingsStart = PerfProbe.Step("setup-room-openings", openingsStart);
            // The room seen through its windows is squared too, entered or not.
            HallWindowSquaring.SquareHallWindows(allRoomOpenings);
            PerfProbe.Step("setup-hall-windows", openingsStart);
            var interiorOpenings = WindowOpenings.WithoutViewOutOnly(allRoomOpenings);
            double lapRoomOpenings = lapTimer.Elapsed.TotalMilliseconds;

            Transform shell = instance.ExteriorShell.transform;

            PairRoomWindowsToShellSpots(spots, shell, interiorOpenings, instance, lapTimer, shellName, instanceId, out List<Vector3> shellCenters, out List<Vector3> shellOutwards, out Vector3 meanSlide, out double lapCenters, out bool fitted, out double lapPairing, out int[] shellToRoom);

            Quaternion shellTilt;
            float shellTiltDegrees;
            if (OutsideInRecess.TryGetShellTilt(instance, out shellTilt, out shellTiltDegrees))
                ModLogger.Info($"[OUTSIDE-IN] {instanceId}: the building stands tipped {shellTiltDegrees:F2} degrees; its windows are set up in the building's own tilted frame and the room's side stays upright.");

            double lapTilt = lapTimer.Elapsed.TotalMilliseconds;
            var pairSizes = new System.Text.StringBuilder(); int pairSizesLarger = 0;
            for (int spotIndex = 0; spotIndex < spots.Length; spotIndex++)
            {
                AddShellAperture(spots, spotIndex, shellCenters, shellOutwards, shellTilt, shellName, shell, shellToRoom, interiorOpenings, fitted, instance, meanSlide, allRoomOpenings, ref pairSizesLarger, pairSizes);
            }

            HallWindowSquaring.SquareHallShell(instance, s_OutsideInApertures, OutsideInBuildings.s_OutsideIn.ApertureRoomWindow, allRoomOpenings);
            GarageWindows.SplitGarageShellTransoms(instance, s_OutsideInApertures, OutsideInBuildings.s_OutsideIn.ApertureRoomWindow, allRoomOpenings);
            double lapApertures = lapTimer.Elapsed.TotalMilliseconds;
            ModLogger.Info($"[OUTSIDE-IN] {instanceId}: setup laps, ms: building windows {lapShellWindows:F1}, room openings {(lapRoomOpenings - lapShellWindows):F1}, centers {(lapCenters - lapRoomOpenings):F1}, pairing {(lapPairing - lapCenters):F1}, tilt {(lapTilt - lapPairing):F1}, window loop {(lapApertures - lapTilt):F1}; {spots.Length} building windows, {interiorOpenings.Count} room openings.");

            if (ModLogger.IsVerbose && pairSizes.Length > 0)
                ModLogger.Info($"[OUTSIDE-IN] {instanceId}: each window pair, room opening -> building pane, width x height in m (! = the pane is LARGER than the room's opening, so it shows past the opening's edges; {pairSizesLarger} of them): {pairSizes}");

            s_OutsideInInstance = instance;
            s_OutsideInInstanceId = instanceId;

            int paired = 0, pretend = 0;
            for (int index = 0; index < s_OutsideInApertures.Count; index++)
            {
                if (!s_OutsideInApertures[index].Paired) continue;
                if (s_OutsideInApertures[index].Pretend) pretend++; else paired++;
            }
            s_OutsideInPairedCount = paired;

            WindowFitReader.ApplyWindowFitsToApertures(shellName);
            OutsideInViewFitting.AssignOutsideInViews(instanceId);
            s_OutsideInDressingPretendCount = pretend;
            // The frost, recess, drifts and covers follow in DressOutsideInStep, one slice a frame.
            return true;
        }

        // Pairs the building's windows with the room's windows, hand-set pairs included.
        private static void PairRoomWindowsToShellSpots(WindowSpot[] spots, Transform shell, List<InteriorWindowOpening> interiorOpenings, SeamlessInteriorInstance instance, System.Diagnostics.Stopwatch lapTimer, string shellName, string instanceId, out List<Vector3> shellCenters, out List<Vector3> shellOutwards, out Vector3 meanSlide, out double lapCenters, out bool fitted, out double lapPairing, out int[] shellToRoom)
        {
            // The whole building's windows are paired at once (see WindowPairing.cs), matched in the shell's frame; the stored Delta stays the real world-space one, park included.
            shellCenters = new List<Vector3>(spots.Length); shellOutwards = new List<Vector3>(spots.Length);
            for (int spotIndex = 0; spotIndex < spots.Length; spotIndex++)
            {
                shellCenters.Add(shell.TransformPoint(new Vector3(spots[spotIndex].X, spots[spotIndex].Y, spots[spotIndex].Z)));
                shellOutwards.Add(shell.TransformDirection(new Vector3(spots[spotIndex].NormalX, 0f, spots[spotIndex].NormalZ)).normalized);
            }
            var roomCenters = new List<Vector3>(interiorOpenings.Count); var roomOutwards = new List<Vector3>(interiorOpenings.Count);
            for (int index = 0; index < interiorOpenings.Count; index++)
            {
                roomCenters.Add(interiorOpenings[index].PortalCenter - instance.Config.ParkOffset);
                roomOutwards.Add(interiorOpenings[index].Outward);
            }
            int[] roomToShell; 
            lapCenters = lapTimer.Elapsed.TotalMilliseconds;
            BuildingWindowOverride pairRow;
            fitted = BuildingWindowOverrides.TryGetBuildingWindowOverride(shellName, out pairRow) && !float.IsNaN(pairRow.PairInPlaceWithinCentimeters)
                ? WindowPairing.PairWindowsInPlace(roomCenters, roomOutwards, shellCenters, shellOutwards, pairRow.PairInPlaceWithinCentimeters / 100f, out roomToShell, out meanSlide)
                : ModServices.WindowPairing.FitWindowPattern(roomCenters, roomOutwards, shellCenters, shellOutwards, out roomToShell, out meanSlide);
            lapPairing = lapTimer.Elapsed.TotalMilliseconds;
            shellToRoom = new int[spots.Length];
            for (int spotIndex = 0; spotIndex < shellToRoom.Length; spotIndex++) shellToRoom[spotIndex] = -1;
            if (fitted) for (int index = 0; index < roomToShell.Length; index++) if (roomToShell[index] >= 0) shellToRoom[roomToShell[index]] = index;
            if (ApplyHandPairs(shellName, instanceId, shellToRoom, interiorOpenings.Count))
            {
                // The pretend windows' eye follows the slide the pairs agree on, so it is taken again
                // from the pairs as they now stand.
                var handRoomToShell = new int[interiorOpenings.Count];
                for (int index = 0; index < handRoomToShell.Length; index++) handRoomToShell[index] = -1;
                for (int spotIndex = 0; spotIndex < shellToRoom.Length; spotIndex++) if (shellToRoom[spotIndex] >= 0) handRoomToShell[shellToRoom[spotIndex]] = spotIndex;
                Vector3 handSlide;
                if (WindowPairing.MeanSlideOf(roomCenters, shellCenters, handRoomToShell, out handSlide)) { meanSlide = handSlide; fitted = true; }
            }
        }

        // Records one building window and the room window it looks into.
        private static void AddShellAperture(WindowSpot[] spots, int spotIndex, List<Vector3> shellCenters, List<Vector3> shellOutwards, Quaternion shellTilt, string shellName, Transform shell, int[] shellToRoom, List<InteriorWindowOpening> interiorOpenings, bool fitted, SeamlessInteriorInstance instance, Vector3 meanSlide, List<InteriorWindowOpening> allRoomOpenings, ref int pairSizesLarger, System.Text.StringBuilder pairSizes)
        {
            var spot = spots[spotIndex];

            Vector3 center = shellCenters[spotIndex];
            Vector3 outward = shellOutwards[spotIndex];

            var aperture = new ShellAperture();
            aperture.Center = center;
            // Right-handed about the outside viewer's forward (-outward); getting it wrong mirrors the interior left to right.
            Vector3 levelRight = Vector3.Cross(Vector3.up, -outward).normalized;
            aperture.RoomOutward = outward;
            aperture.RoomRight = levelRight;
            // The building's frame is the level one carried through the building's own tilt; identity for a building that stands true.
            aperture.Outward = (shellTilt * outward).normalized;
            aperture.Up = (shellTilt * Vector3.up).normalized;
            aperture.Right = (shellTilt * levelRight).normalized;
            aperture.Width = spot.Width;
            aperture.Height = spot.Height;
            aperture.BaseCenter = center; aperture.BaseWidth = spot.Width; aperture.BaseHeight = spot.Height;
            Vector3[] localOutline = ShellWindows.ShellWindowOutline(shellName, spotIndex);
            if (localOutline != null)
            {
                aperture.Outline = new Vector3[localOutline.Length];
                for (int outlineIndex = 0; outlineIndex < localOutline.Length; outlineIndex++) aperture.Outline[outlineIndex] = shell.TransformPoint(localOutline[outlineIndex]);
            }
            aperture.Delta = Vector3.zero;
            aperture.Paired = false;
            aperture.Toward = OutsideInViewFitting.PicturePlaneFor(shellName, spotIndex);

            int best = shellToRoom[spotIndex];
            if (best >= 0 && WindowFitReader.HasNoView(shellName, spotIndex)) best = -1;
            if (best >= 0)
            {
                // Carry the eye from this shell pane to its interior twin. This is exactly the
                // inside-out delta with the sign reversed.
                aperture.Delta = OutsideInViewFitting.RoomPointBehindPane(interiorOpenings[best], shellName, spotIndex) - center;
                aperture.Paired = true;
            }
            // Only where the eye lands in the room: the lighthouse's lantern stands above its room, and its
            // 34 panes showed the empty space there. Those keep the building's own glass.
            else if (fitted && !WindowFitReader.HasNoView(shellName, spotIndex)
                     && (instance.InteriorTrigger == null || instance.IsPositionInVolume(center + meanSlide + instance.Config.ParkOffset, PRETEND_EYE_IN_ROOM)))
            {
                // A building window with no room window gets a pretend view: an eye put where the window would be, by the slide the real pairs agree on, looks through the back of the room's wall (Pretend).
                aperture.Delta = meanSlide + instance.Config.ParkOffset;
                // A pretend eye moved by hand is added once, in AssignOutsideInViews (PretendWindowHandMove).
                aperture.Paired = true;
                aperture.Pretend = true;
            }

            s_OutsideInApertures.Add(aperture);
            bool real = best >= 0;
            s_OutsideInApertureDrifts.Add(real ? interiorOpenings[best].Frost : null);
            s_OutsideInApertureGlass.Add(real ? interiorOpenings[best].GlassCenter : Vector3.zero);
            s_OutsideInApertureInteriorSize.Add(real ? new Vector2(interiorOpenings[best].Width, interiorOpenings[best].Height) : Vector2.zero);
            s_OutsideInApertureOpenings.Add(real ? interiorOpenings[best] : default(InteriorWindowOpening));
            // The number the room knows it by, in the list the views out keep (view-out-only glass included).
            OutsideInBuildings.s_OutsideIn.ApertureRoomWindow.Add(real ? allRoomOpenings.FindIndex(interiorWindowOpening => interiorWindowOpening.PaneRoot == interiorOpenings[best].PaneRoot && interiorWindowOpening.GlassCenter == interiorOpenings[best].GlassCenter) : -1);

            // Each pair's two sizes are logged at load, marking panes larger than the room's opening, which show past its edges.
            if (real)
            {
                var room = interiorOpenings[best];
                bool paneLarger = spot.Width > room.Width * 1.05f || spot.Height > room.Height * 1.05f;
                if (paneLarger) pairSizesLarger++;
                pairSizes.Append($"{spotIndex}: {room.Width:F2}x{room.Height:F2}->{spot.Width:F2}x{spot.Height:F2}{(paneLarger ? "!" : "")}  ");
            }
        }

        internal const int OUTSIDE_IN_DRESSING_STAGE_COUNT = (int)OutsideInDressingStage.Count;
        private static int s_OutsideInDressingPretendCount;

        // Runs one slice of the bound building's dressing and moves the stage and window on; true once the last one is done.
        internal static bool DressOutsideInStep(SeamlessInteriorInstance instance, ref OutsideInDressingStage stage, ref int windowIndex)
        {
            switch (stage)
            {
                case OutsideInDressingStage.Frost:
                    OutsideInFrost.BuildOutsideInFrostOverlays(instance);
                    stage = OutsideInDressingStage.Recess;
                    return false;
                case OutsideInDressingStage.Recess:
                    if (windowIndex == 0) OutsideInRecess.BeginOutsideInRecessObjects();
                    if (windowIndex < s_OutsideInApertures.Count) OutsideInRecess.BuildOutsideInRecessWindow(instance, windowIndex++);
                    if (windowIndex < s_OutsideInApertures.Count) return false;
                    OutsideInRecess.ReportLiftedWindowSnow(instance);
                    stage = OutsideInDressingStage.Drifts;
                    windowIndex = 0;
                    return false;
                case OutsideInDressingStage.Drifts:
                    BuildCopiedShellDrifts(instance);
                    stage = OutsideInDressingStage.Covers;
                    return false;
            }

            bool coversWanted = windowIndex > 0 || WindowCoverOutside.BeginOutsideCovers(instance);
            if (coversWanted && windowIndex < s_OutsideInApertures.Count) WindowCoverOutside.BuildOutsideCoverWindow(instance, windowIndex++);
            if (coversWanted && windowIndex < s_OutsideInApertures.Count) return false;

            s_OutsideInAppliedRecess = -1f;     // force ApplyOutsideInRecess on the next tick
            // Always said when NOTHING paired, which is a building with no view through any window;
            // otherwise only with Verbose Logging on (F7).
            if (ModLogger.IsVerbose || s_OutsideInPairedCount == 0)
                ModLogger.Info($"[OUTSIDE-IN] {s_OutsideInInstanceId} ({instance.Config.ExteriorShellPrefabName}): {s_OutsideInApertures.Count} windows on the outside of the building, {s_OutsideInPairedCount} matched to a window of the room, {s_OutsideInDressingPretendCount} more shown with no window in the room behind them; frost and snow set up on them.");
            return true;
        }

        // Activates the clone, moves its renderers to the private layer and takes that layer from the main camera, recording everything for restoration; the leaked-loot purge runs once per room object the first time it is held.
        private static readonly HashSet<int> s_OutsideInLeakPurgedRooms = new HashSet<int>();

        internal static void PurgeLeakedCopiesOncePerRoom(SeamlessInteriorInstance instance)
        {
            if (instance == null || instance.MasterInterior == null) return;
            if (!s_OutsideInLeakPurgedRooms.Add(instance.MasterInterior.GetInstanceID())) return;

            ModServices.SceneScan.Begin();
            try
            {
                // The physics search of the building's box, as on the way out: a whole-scene search here cost 140-190 ms in one frame.
                Spawning.QuickExitSearch(instance);
                // Copies first, then what is left: an object at the building with no twin in the room is the room's own and is never carried up (TryCarryStrayToParkedRoom).
                GearLeak.PurgeLeakedCloneGearDuplicates(instance);
                Spawning.AdoptStrayInteriorObjects(instance);
            }
            catch (System.Exception exception)
            {
                ModLogger.ErrorOnce($"[OUTSIDE-IN] {instance.Config.ResolvedInstanceId}: could not clean up the copies of this room's items that the game's save left at the building", exception);
            }
            finally
            {
                ModServices.SceneScan.SetLocal(null, null);
                ModServices.SceneScan.End();
            }
        }

        private static bool BorrowInteriorForOutsideIn(SeamlessInteriorInstance instance)
        {
            var interior = instance.MasterInterior;
            if (interior == null) return false;

            // What is seen through the window must be the room the player will walk into, so the lazy content fill is forced here before anything is drawn.
            long stepStart = PerfProbe.Begin();
            var lap = System.Diagnostics.Stopwatch.StartNew();
            Hydration.EnsureHydratedNow(instance, "view in from outside");
            PurgeLeakedCopiesOncePerRoom(instance);
            stepStart = PerfProbe.Step("view-in-fill", stepStart);
            double hydrateMilliseconds = lap.Elapsed.TotalMilliseconds;

            s_OutsideInActivatedClone = !interior.activeSelf;
            if (s_OutsideInActivatedClone) interior.SetActive(true);
            double activateMilliseconds = lap.Elapsed.TotalMilliseconds - hydrateMilliseconds;

            // Make visible first, strip collision second: the visibility call re-enables item colliders, so the sweep must follow it.
            ShowInteriorLootForOutsideIn(instance);
            SwitchOnAllSectorsForOutsideIn(instance);
            double lootMilliseconds = lap.Elapsed.TotalMilliseconds - hydrateMilliseconds - activateMilliseconds;

            // The layer belongs to the GameObject, so this also moves each renderer's collider to layer 3; safe because the collision sweep switches those colliders off.
            s_OutsideInRelayered.Clear();
            s_OutsideInSavedLayers.Clear();
            OutsideInBuildings.s_OutsideIn.Layer = PickOutsideInRoomLayer(OutsideInBuildings.s_OutsideIn);
            for (int capIndex = 0; capIndex < s_OutsideInBarCaps.Count; capIndex++)
                if (s_OutsideInBarCaps[capIndex] != null) s_OutsideInBarCaps[capIndex].layer = OutsideInBuildings.s_OutsideIn.Layer;
            RelayerInteriorForOutsideIn(interior);
            s_OutsideInNextRelayerSweep = Time.realtimeSinceStartup + OUTSIDE_IN_RELAYER_SWEEP_SECONDS;
            double relayerMilliseconds = lap.Elapsed.TotalMilliseconds - hydrateMilliseconds - activateMilliseconds - lootMilliseconds;

            DisableInteriorCollisionForOutsideIn(interior);
            double collisionMilliseconds = lap.Elapsed.TotalMilliseconds - hydrateMilliseconds - activateMilliseconds - lootMilliseconds - relayerMilliseconds;
            PerfProbe.Step("view-in-switch-on", stepStart);
            s_OutsideInLastBorrowLaps = $"ms per step: fill room contents {hydrateMilliseconds:F1}, switch on {activateMilliseconds:F1}, show items {lootMilliseconds:F1}, move to hidden layer {relayerMilliseconds:F1}, turn collision off {collisionMilliseconds:F1}";

            // The main camera's mask is edited once, by the first room held, and given back by the
            // last one returned: the saved value must be the game's, never an already edited one.
            Camera main = GameManager.GetMainCamera();
            if (main != null)
            {
                if (!s_OutsideInMaskEdited)
                {
                    s_OutsideInSavedMainMask = main.cullingMask;
                    s_OutsideInMaskEdited = true;
                }
                main.cullingMask = s_OutsideInSavedMainMask & ~OUTSIDE_IN_ROOM_LAYERS_MASK;
            }

            return true;
        }

        // The layer move is repeated twice a second, because objects that arrive after the borrow (such as restored gear) would otherwise keep their ordinary layer.
        private const float OUTSIDE_IN_RELAYER_SWEEP_SECONDS = 0.5f;
        private static float s_OutsideInNextRelayerSweep { get => OutsideInBuildings.s_OutsideIn.NextRelayerSweep; set => OutsideInBuildings.s_OutsideIn.NextRelayerSweep = value; }

        private static void RelayerInteriorForOutsideIn(GameObject interior)
        {
            var renderers = interior.GetComponentsInChildren<Renderer>(true);
            for (int index = 0; index < renderers.Length; index++)
            {
                var renderer = renderers[index];
                if (renderer == null) continue;
                var gameObject = renderer.gameObject;
                if (gameObject == null || gameObject.layer == OutsideInBuildings.s_OutsideIn.Layer) continue;
                s_OutsideInRelayered.Add(renderer);
                s_OutsideInSavedLayers.Add(gameObject.layer);
                gameObject.layer = OutsideInBuildings.s_OutsideIn.Layer;
            }
            KeepRoomLightsOnHiddenLayer(interior);
        }

        // A room switched on for the window view lights only its hidden layer, so its lamps do not tint the outdoors.
        // Lights with an empty mask are already switched off by another system and are left alone.
        private static void KeepRoomLightsOnHiddenLayer(GameObject interior)
        {
            int roomOnlyMask = 1 << OutsideInBuildings.s_OutsideIn.Layer;
            var lights = interior.GetComponentsInChildren<Light>(true);
            for (int index = 0; index < lights.Length; index++)
            {
                var light = lights[index];
                if (light == null || light.cullingMask == 0 || light.cullingMask == roomOnlyMask) continue;
                if (!OutsideInBuildings.s_OutsideIn.MaskedLights.Contains(light))
                {
                    OutsideInBuildings.s_OutsideIn.MaskedLights.Add(light);
                    OutsideInBuildings.s_OutsideIn.SavedLightMasks.Add(light.cullingMask);
                }
                light.cullingMask = roomOnlyMask;
            }
        }

        private static void RestoreRoomLightMasks()
        {
            for (int index = 0; index < OutsideInBuildings.s_OutsideIn.MaskedLights.Count && index < OutsideInBuildings.s_OutsideIn.SavedLightMasks.Count; index++)
            {
                var light = OutsideInBuildings.s_OutsideIn.MaskedLights[index];
                if (light != null && light.cullingMask == (1 << OutsideInBuildings.s_OutsideIn.Layer)) light.cullingMask = OutsideInBuildings.s_OutsideIn.SavedLightMasks[index];
            }
            OutsideInBuildings.s_OutsideIn.MaskedLights.Clear();
            OutsideInBuildings.s_OutsideIn.SavedLightMasks.Clear();
        }

        // The clone's own TodAmbientLight holds the values the room was authored under; if it is missing the ambient swap does not happen.
        private static void CaptureOutsideInAmbient(SeamlessInteriorInstance instance)
        {
            s_OutsideInAmbientValid = false;
            if (instance == null || instance.MasterInterior == null) return;

            // Whatever the mode is now: the values are only used in Dark Atmosphere and the mode can change after this is read, so a dark-only TodAmbientLight counts.
            TodAmbientLight ambient = null;
            foreach (var ambientCandidate in instance.MasterInterior.GetComponentsInChildren<TodAmbientLight>(true))
                if (ambientCandidate != null) { ambient = ambientCandidate; break; }
            if (ambient == null) return;

            s_OutsideInAmbientDay = ambient.m_AmbientIndoorsDay;
            s_OutsideInAmbientNight = ambient.m_AmbientIndoorsNight;
            s_OutsideInAmbientValid = true;
        }

        // Hands the clone's collision back immediately for every held room, without tearing the portal system down, so a door transition finds the building solid.
        internal static void RestoreOutsideInCollisionNow()
        {
            for (int buildingIndex = 0; buildingIndex < OutsideInBuildings.s_OutsideInBuildings.Count; buildingIndex++)
            {
                var building = OutsideInBuildings.s_OutsideInBuildings[buildingIndex];
                if (building.DisabledColliders.Count == 0) continue;

                for (int innerIndex = 0; innerIndex < building.DisabledColliders.Count; innerIndex++)
                {
                    var collider = building.DisabledColliders[innerIndex];
                    if (collider != null) collider.enabled = true;
                }
                building.DisabledColliders.Clear();
                building.DisabledSet.Clear();
            }
        }

        // The mod's own call for putting a clone's items back on screen, wrapped so the collision sweep that must follow it is called from one place.
        private static void ShowInteriorLootForOutsideIn(SeamlessInteriorInstance instance)
        {
            if (instance == null) return;
            Spawning.SetInteriorItemsVisible(instance, true);
        }

        // A room seen from outside has left its sectors: BoxSectorManager is told to switch every sector on (m_ActivateAllOnExit), since the mod's door never lets the game see the player leave.
        private static void SwitchOnAllSectorsForOutsideIn(SeamlessInteriorInstance instance)
        {
            if (instance == null || instance.MasterInterior == null) return;
            foreach (var manager in instance.MasterInterior.GetComponentsInChildren<BoxSectorManager>(true))
            {
                if (manager == null) continue;
                try { manager.ForceAllActive(); }
                catch (System.Exception exception)
                {
                    ModLogger.ErrorOnce($"[OUTSIDE-IN] {instance.Config.ResolvedInstanceId}: could not switch on the room's sectors", exception);
                }
            }
        }

        // Visible, never solid: an active clone brings its collision, so the colliders are switched off to keep the player from standing on the interior's floor outside.
        private static void DisableInteriorCollisionForOutsideIn(GameObject interior)
        {
            // No Clear() here: this runs every frame and the record must accumulate so teardown can restore everything; the room stays solid while something thrown in settles.
            if (ShootThroughWindow.RoomHeldSolidForThrownIn(interior)) return;
            var colliders = interior.GetComponentsInChildren<Collider>(true);
            for (int index = 0; index < colliders.Length; index++)
            {
                var collider = colliders[index];
                if (collider == null || !collider.enabled) continue;
                collider.enabled = false;
                // Only record the flip the first time, so one collider cannot occupy two entries
                // and a collider the game legitimately disabled later is not re-enabled twice.
                if (s_OutsideInDisabledSet.Add(collider)) s_OutsideInDisabledColliders.Add(collider);
            }
        }

        // Snow by hand: a room copy cut to its sill and the game's own drift copied, each asked for building by building in s_BuildingWindowOverrides.

        internal const string LEDGE_DRIFT_SILL_ONLY_SUFFIX = "_SillOnly";

        // The building's row may pair windows by hand (BuildingWindowOverride.PairedRoomWindows). A room
        // window given to one building window is taken from any other the automatic pairing gave it to.
        internal static bool ApplyHandPairs(string shellName, string instanceId, int[] shellToRoom, int roomWindows)
        {
            BuildingWindowOverride row;
            if (!BuildingWindowOverrides.TryGetBuildingWindowOverride(shellName, out row) || row.PairedRoomWindows == null) return false;
            int pairedCount = Mathf.Min(row.PairedRoomWindows.Length, shellToRoom.Length);
            for (int shellIndex = 0; shellIndex < pairedCount; shellIndex++)
            {
                int room = row.PairedRoomWindows[shellIndex];
                if (room >= roomWindows)
                {
                    ModLogger.Warning($"[OUTSIDE-IN] {instanceId}: the hand pairing gives window {shellIndex} room window {room}, but the room has {roomWindows}; left as the automatic pairing had it.");
                    continue;
                }
                if (room >= 0) for (int other = 0; other < shellToRoom.Length; other++) if (shellToRoom[other] == room) shellToRoom[other] = -1;
                shellToRoom[shellIndex] = room;
            }
            return true;
        }

        internal static bool IsDriftSillOnly(string shellName, int window)
        {
            BuildingWindowOverride row;
            if (!BuildingWindowOverrides.TryGetBuildingWindowOverride(shellName, out row) || row.DriftSillOnly == null) return false;
            return System.Array.IndexOf(row.DriftSillOnly, window) >= 0;
        }

        // Keeps the triangles in the lower quarter of the window and drops the rest (the snow on a bar the building's window does not have); the copy gets its own mesh.
        internal static void CropLedgeDriftToSill(GameObject copy, ShellAperture pane)
        {
            var filter = copy.GetComponentInChildren<MeshFilter>(true);
            if (filter == null || filter.sharedMesh == null) return;
            var source = filter.sharedMesh;
            if (!source.isReadable)
            {
                ModLogger.Warning($"[OUTSIDE-IN] {copy.name}: the room's snow mesh '{source.name}' cannot be read, so its bar snow is left on.");
                return;
            }

            float keepBelow = -pane.Height * 0.25f;
            var vertices = source.vertices;
            var triangles = source.triangles;
            var kept = new List<int>(triangles.Length);
            for (int index = 0; index + 2 < triangles.Length; index += 3)
            {
                Vector3 middle = (vertices[triangles[index]] + vertices[triangles[index + 1]] + vertices[triangles[index + 2]]) / 3f;
                if (Vector3.Dot(filter.transform.TransformPoint(middle) - pane.Center, pane.Up) < keepBelow)
                {
                    kept.Add(triangles[index]); kept.Add(triangles[index + 1]); kept.Add(triangles[index + 2]);
                }
            }
            if (kept.Count == 0 || kept.Count == triangles.Length) return;

            var cropped = Object.Instantiate(source);
            cropped.name = source.name + LEDGE_DRIFT_SILL_ONLY_SUFFIX;
            cropped.subMeshCount = 1;
            cropped.triangles = kept.ToArray();
            cropped.RecalculateBounds();
            filter.sharedMesh = cropped;
        }

        // Made once per scene: a copy already on the shell is left where it is. Named SI_ so the
        // hide pass and the watchdog leave it alone (IsOwnPortalObject), like the mod's other objects.
        private static void BuildCopiedShellDrifts(SeamlessInteriorInstance instance)
        {
            BuildingWindowOverride row;
            if (instance == null || instance.ExteriorShell == null) return;
            if (!BuildingWindowOverrides.TryGetBuildingWindowOverride(instance.Config.ExteriorShellPrefabName, out row) || row.CopiedDrifts == null) return;

            var shell = instance.ExteriorShell.transform;
            var parts = shell.GetComponentsInChildren<Transform>(true);
            for (int driftIndex = 0; driftIndex < row.CopiedDrifts.Length; driftIndex++)
            {
                var want = row.CopiedDrifts[driftIndex];
                if (want == null || string.IsNullOrEmpty(want.SourceObject)) continue;
                if (want.FromWindow < 0 || want.FromWindow >= s_OutsideInApertures.Count || want.ToWindow < 0 || want.ToWindow >= s_OutsideInApertures.Count) continue;

                string name = "SI_ShellDriftCopy_" + want.SourceObject + "_w" + want.FromWindow + "_to_w" + want.ToWindow;
                bool made = false;
                for (int innerIndex = 0; innerIndex < parts.Length && !made; innerIndex++) if (parts[innerIndex] != null && parts[innerIndex].name == name) made = true;
                if (made) continue;

                var from = s_OutsideInApertures[want.FromWindow];
                var targetAperture = s_OutsideInApertures[want.ToWindow];
                Vector3 overFrom = from.BaseCenter + from.Up * (from.BaseHeight * 0.5f);
                Transform source = null; float best = 1f;
                for (int innerIndex = 0; innerIndex < parts.Length; innerIndex++)
                {
                    var transform = parts[innerIndex];
                    if (transform == null || !transform.name.StartsWith(want.SourceObject, System.StringComparison.Ordinal)) continue;
                    float distance = (transform.position - overFrom).magnitude;
                    if (distance < best) { best = distance; source = transform; }
                }
                if (source == null)
                {
                    ModLogger.Warning($"[OUTSIDE-IN] {instance.Config.ResolvedInstanceId}: no '{want.SourceObject}' within 1 m of window {want.FromWindow}'s top, so window {want.ToWindow} gets no copy of it.");
                    continue;
                }

                // Turned as the one window faces from the other; straight opposite walls turn about up.
                Quaternion turn = Vector3.Dot(from.Outward, targetAperture.Outward) < -0.99f
                    ? Quaternion.AngleAxis(180f, Vector3.up)
                    : Quaternion.FromToRotation(from.Outward, targetAperture.Outward);
                var copy = Object.Instantiate(source.gameObject, source.parent);
                copy.name = name;
                copy.transform.rotation = turn * source.rotation;
                copy.transform.localScale = source.localScale;
                copy.transform.position = targetAperture.BaseCenter + targetAperture.Right * (want.AcrossCentimeters / 100f) + targetAperture.Up * (want.UpCentimeters / 100f) + targetAperture.Outward * (want.OutCentimeters / 100f);
                MatchCopiedDriftFade(copy, parts, want.SourceObject);
                if (ModLogger.IsVerbose)
                    ModLogger.Info($"[OUTSIDE-IN] {instance.Config.ResolvedInstanceId}: the game's '{source.name}' over window {want.FromWindow} copied over window {want.ToWindow}.");
            }
        }

        // The copy fades with the building's other drifts: its LOD heights are scaled so it is culled where the longest-lasting drift of the same kind on the shell is; LODs are rebuilt, not edited.
        private static void MatchCopiedDriftFade(GameObject copy, Transform[] shellParts, string kindPrefix)
        {
            var group = copy.GetComponent<LODGroup>();
            float fade = LodFadeSize(group);
            if (fade <= 0f) return;

            string kind = kindPrefix.Length >= 8 ? kindPrefix.Substring(0, 8) : kindPrefix;   // "TRN_Snow"
            float furthest = 0f;
            for (int index = 0; index < shellParts.Length; index++)
            {
                var transform = shellParts[index];
                if (transform == null || !transform.name.StartsWith(kind, System.StringComparison.Ordinal)) continue;
                furthest = Mathf.Max(furthest, LodFadeSize(transform.GetComponent<LODGroup>()));
            }
            if (furthest <= fade) return;

            float factor = fade / furthest;
            var lods = group.GetLODs();
            var scaled = new LOD[lods.Length];
            for (int index = 0; index < lods.Length; index++) scaled[index] = new LOD(lods[index].screenRelativeTransitionHeight * factor, lods[index].renderers);
            group.SetLODs(scaled);
        }

        // Proportional to the distance at which the group is culled: its world size over its last LOD's height.
        private static float LodFadeSize(LODGroup group)
        {
            if (group == null || group.lodCount == 0) return 0f;
            var lods = group.GetLODs();
            float last = lods[lods.Length - 1].screenRelativeTransitionHeight;
            if (last <= 0f) return 0f;
            Vector3 scale = group.transform.lossyScale;
            return group.size * Mathf.Max(Mathf.Abs(scale.x), Mathf.Max(Mathf.Abs(scale.y), Mathf.Abs(scale.z))) / last;
        }

        internal static void DestroyOutsideInFrostOverlays()
        {
            for (int index = 0; index < s_OutsideInFrostOverlays.Count; index++)
            {
                var overlay = s_OutsideInFrostOverlays[index];
                if (overlay == null) continue;

                var filter = overlay.GetComponent<MeshFilter>();
                if (filter != null && filter.sharedMesh != null) Object.Destroy(filter.sharedMesh);
                Object.Destroy(overlay);
            }
            s_OutsideInFrostOverlays.Clear();

            if (s_OutsideInFrostMaterial != null) Object.Destroy(s_OutsideInFrostMaterial);
            s_OutsideInFrostMaterial = null;
            WindowCoverOutside.DestroyOutsideCovers();
        }

        // Teardown: give everything back; each step stands alone so one failure does not abandon the rest and leave a half-restored state.

        public static void TeardownOutsideInPortals()
        {
            try { ModServices.ViewMotionVectors.TeardownViewMotion(); } catch (System.Exception exception) { ModLogger.ErrorOnce("[OUTSIDE-IN] TeardownViewMotion failed", exception); }
            // First, and on its own: overlays left behind would hang painted frost in mid air over a
            // window the portal system has stopped drawing.
            DestroyOutsideInFrostOverlays();

            // The window models go back to the game's own choice of detail first, for the same reason.
            try { OutsideInWallCameras.PinOutsideInWindowModels(OutsideInBuildings.s_OutsideIn, false); } catch (System.Exception exception) { ModLogger.ErrorOnce("[OUTSIDE-IN] PinOutsideInWindowModels failed", exception); }
            // The shell gets its painted panes back before anything else can fail: a shell left
            // wearing invisible panes with nothing behind them is a building with holes in it.
            OutsideInRecess.RestoreShellPanes();
            OutsideInRecess.DestroyOutsideInRecessObjects();
            s_OutsideInAppliedRecess = -1f;

            ReturnInteriorFromOutsideIn();

            s_OutsideInApertureDrifts.Clear();
            s_OutsideInApertures.Clear();
            s_OutsideInInstance = null;
            s_OutsideInInstanceId = null;

            // This tears down the BOUND building, and it is then no longer one of the set.
            OutsideInBuildings.s_OutsideInBuildings.Remove(OutsideInBuildings.s_OutsideIn);
            OutsideInBuildings.s_OutsideIn = OutsideInBuildings.s_OutsideInNone;
        }

        // A room's own window is not drawn while seen from behind: renderers at the window are switched off per window while the carried eye stands on its outward side, only where the building's pane is the larger.
        private const float ROOM_WINDOW_PANE_LARGER_BY = 1.05f;

        internal static void UpdateOutsideInRoomWindowSides(Vector3 eye)
        {
            int count = Mathf.Min(s_OutsideInApertures.Count, s_OutsideInApertureOpenings.Count);

            if (OutsideInBuildings.s_OutsideIn.RoomWindowRenderers.Count != count)
            {
                RestoreOutsideInRoomWindows();
                for (int apertureIndex = 0; apertureIndex < count; apertureIndex++)
                {
                    List<Renderer> taken = null;
                    var pane = s_OutsideInApertures[apertureIndex];
                    var opening = s_OutsideInApertureOpenings[apertureIndex];
                    bool paneLarger = pane.Width > opening.Width * ROOM_WINDOW_PANE_LARGER_BY
                                   || pane.Height > opening.Height * ROOM_WINDOW_PANE_LARGER_BY;

                    if (pane.Paired && !pane.Pretend && opening.PaneRoot != null && opening.Width > 0.01f && paneLarger)
                    {
                        taken = new List<Renderer>();
                        var drifts = apertureIndex < s_OutsideInApertureDrifts.Count ? s_OutsideInApertureDrifts[apertureIndex] : null;
                        var renderers = opening.PaneRoot.GetComponentsInChildren<Renderer>(false);
                        for (int rendererIndex = 0; rendererIndex < renderers.Length; rendererIndex++)
                        {
                            var renderer = renderers[rendererIndex];
                            if (renderer == null || !renderer.enabled) continue;
                            if (drifts != null && drifts.Contains(renderer)) continue;

                            Vector3 from = renderer.bounds.center - opening.GlassCenter;
                            if (Mathf.Abs(Vector3.Dot(from, opening.Right)) > opening.Width * 0.5f + 0.5f) continue;
                            if (Mathf.Abs(Vector3.Dot(from, opening.Up)) > opening.Height * 0.5f + 0.5f) continue;
                            if (Mathf.Abs(Vector3.Dot(from, opening.Outward)) > 0.3f) continue;
                            taken.Add(renderer);
                        }
                    }

                    OutsideInBuildings.s_OutsideIn.RoomWindowRenderers.Add(taken);
                    OutsideInBuildings.s_OutsideIn.RoomWindowShown.Add(true);
                }
            }

            for (int apertureIndex = 0; apertureIndex < count; apertureIndex++)
            {
                var taken = OutsideInBuildings.s_OutsideIn.RoomWindowRenderers[apertureIndex];
                if (taken == null || taken.Count == 0) continue;

                var opening = s_OutsideInApertureOpenings[apertureIndex];
                // Hiding the room's own window was the cheap answer to a pane larger than it. With the
                // view fitted the room's frame lies on the building's and is wanted in the picture.
                bool fitted = OutsideInViewFit > 0.5f;
                bool fromBehind = !fitted && Vector3.Dot(OutsideInRecess.CarryEyeIntoRoom(s_OutsideInApertures[apertureIndex], eye) - opening.GlassCenter, opening.Outward) > 0f;
                bool show = !fromBehind;
                if (OutsideInBuildings.s_OutsideIn.RoomWindowShown[apertureIndex] == show) continue;

                OutsideInBuildings.s_OutsideIn.RoomWindowShown[apertureIndex] = show;
                for (int rendererIndex = 0; rendererIndex < taken.Count; rendererIndex++) if (taken[rendererIndex] != null) taken[rendererIndex].enabled = show;
            }
        }

        // Every room window this took goes back on. Called before the room is handed back, which is
        // before the player can stand in it.
        private static void RestoreOutsideInRoomWindows()
        {
            for (int apertureIndex = 0; apertureIndex < OutsideInBuildings.s_OutsideIn.RoomWindowRenderers.Count; apertureIndex++)
            {
                var taken = OutsideInBuildings.s_OutsideIn.RoomWindowRenderers[apertureIndex];
                if (taken == null) continue;
                for (int rendererIndex = 0; rendererIndex < taken.Count; rendererIndex++) if (taken[rendererIndex] != null) taken[rendererIndex].enabled = true;
            }
            OutsideInBuildings.s_OutsideIn.RoomWindowRenderers.Clear();
            OutsideInBuildings.s_OutsideIn.RoomWindowShown.Clear();
        }

        // Gives back everything BorrowInteriorForOutsideIn took, and leaves the dressing standing.
        // Safe to call when nothing is borrowed: every step is conditional on its own record.
        private static void ReturnInteriorFromOutsideIn()
        {
            // Its wall cameras' grids and the room pieces they switch off belong to this borrowing.
            try { OutsideInWallCameras.DestroyOutsideInWall(OutsideInBuildings.s_OutsideIn); } catch (System.Exception exception) { ModLogger.ErrorOnce("[OUTSIDE-IN] DestroyOutsideInWall failed", exception); }
            RestoreOutsideInRoomWindows();

            // The drifts go back ON, which is how the clone keeps them when no portal system is
            // managing it. Inside-out applies each pane's recorded state itself when it sets up.
            for (int index = 0; index < s_OutsideInApertureDrifts.Count; index++)
                if (s_OutsideInApertureDrifts[index] != null) RoomWindowPanes.SetRenderersEnabled(s_OutsideInApertureDrifts[index], true);

            var lap = System.Diagnostics.Stopwatch.StartNew();

            // The mask and the camera pool are shared by every held room and go with the last one.
            bool lastHeldRoom = s_OutsideInBorrowed && OutsideInBuildings.CountOutsideInHeldRooms() <= 1;

            Camera main = GameManager.GetMainCamera();
            if (lastHeldRoom)
            {
                if (s_OutsideInMaskEdited && main != null) main.cullingMask = s_OutsideInSavedMainMask;
                s_OutsideInMaskEdited = false;
            }

            for (int index = 0; index < s_OutsideInRelayered.Count && index < s_OutsideInSavedLayers.Count; index++)
            {
                var renderer = s_OutsideInRelayered[index];
                // Unity's overloaded == is what detects a destroyed native object here, which a
                // renderer belonging to a clone being torn down may well be.
                if (renderer == null) continue;
                var gameObject = renderer.gameObject;
                if (gameObject != null) gameObject.layer = s_OutsideInSavedLayers[index];
            }
            s_OutsideInRelayered.Clear();
            s_OutsideInSavedLayers.Clear();
            RestoreRoomLightMasks();
            double layersMilliseconds = lap.Elapsed.TotalMilliseconds;

            // The clone becomes solid again here, the only place that clears the record, since the player may be about to walk into the building.
            for (int index = 0; index < s_OutsideInDisabledColliders.Count; index++)
            {
                var collider = s_OutsideInDisabledColliders[index];
                if (collider != null) collider.enabled = true;
            }
            s_OutsideInDisabledColliders.Clear();
            s_OutsideInDisabledSet.Clear();
            double collidersMilliseconds = lap.Elapsed.TotalMilliseconds - layersMilliseconds;

            // Only switch the clone off again if this system switched it on; with several rooms held, a room is also switched off here when the player is known to be standing in a different open room.
            bool playerIsElsewhere = !PlayerLocation.IsPlayerInside || PlayerLocation.PlayerIsInAnotherParkedBuilding(s_OutsideInInstance);
            if (!playerIsElsewhere && s_OutsideInActivatedClone && s_OutsideInInstance != null)
            {
                var playerTransform = GameManager.GetPlayerTransform();
                if (playerTransform != null && !s_OutsideInInstance.IsPositionInVolume(playerTransform.position, 2.0f))
                {
                    foreach (var other in ModServices.InteriorRegistry.ActiveInteriors.Values)
                    {
                        if (other == null || other == s_OutsideInInstance || other.MasterInterior == null) continue;
                        if (!other.MasterInterior.activeInHierarchy) continue;
                        if (other.IsPositionInVolume(playerTransform.position)) { playerIsElsewhere = true; break; }
                    }
                }
            }

            if (s_OutsideInActivatedClone && playerIsElsewhere
                && s_OutsideInInstance != null && s_OutsideInInstance.MasterInterior != null)
            {
                Spawning.HideInteriorCompletely(s_OutsideInInstance);
                // What the watchdog did after closing a room: the outdoor objects hidden on an
                // open room's account follow the set of open rooms.
                if (PlayerLocation.IsPlayerInside)
                {
                    Visibility.SyncExternalHiddenObjects();
                    if (ModLogger.IsVerbose)
                        ModLogger.Info($"[OUTSIDE-IN] {s_OutsideInInstance.Config.ResolvedInstanceId}: room switched OFF at the door because the player walked into a different building (took {lap.Elapsed.TotalMilliseconds - layersMilliseconds - collidersMilliseconds:F1} ms).");
                }
            }
            s_OutsideInActivatedClone = false;
            double hideMilliseconds = lap.Elapsed.TotalMilliseconds - layersMilliseconds - collidersMilliseconds;
            s_OutsideInLastReturnLaps = $"ms per step: restore layers {layersMilliseconds:F1}, turn collision back on {collidersMilliseconds:F1}, switch off {hideMilliseconds:F1}";

            if (lastHeldRoom) { OutsideInRendering.DestroyOutsideInSlots(); ViewFade.DestroyOutsideInFadeMaterials(); }
            OutsideInRecess.DestroyOutsideInBarCaps();
            s_OutsideInBorrowed = false;
        }
    }
}
