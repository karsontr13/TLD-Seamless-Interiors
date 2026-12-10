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
        private const int OUTSIDE_IN_INTERIOR_LAYER = 3;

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
        private static float OutsideInFrostStrength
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
        private const float OUTSIDE_IN_FROST_PANE_MARGIN = 0.12f;

        internal const string OUTSIDE_IN_FROST_SHADER = "Legacy Shaders/Transparent/Diffuse";

        // The frost is drawn with the game's cut-out shader so it takes shadows, with a dark tint 2.5 mm behind it for the clear part of the pane; the shader is found once among the loaded ones.
        private const string OUTSIDE_IN_FROST_SHADOWED_SHADER = "_LongDark/Transparent/Cutout/Diffuse";
        private const float OUTSIDE_IN_GLASS_TINT_BEHIND_FROST = 0.0025f;
        // Off: the cut-out frost loses the building sheet's glassy middle; the blended frost is darkened with OutsideInFrostBrightness instead.
        private static bool OutsideInFrostTakesShadows = false;
        private static float OutsideInFrostCutoff = 0.75f;
        // Brightness 76% and contrast 125% of the frost sheet, tuned by eye.
        private static float OutsideInFrostBrightness = 0.76f;
        private static float OutsideInGlassTint = 0.5f;
        private static Color OutsideInGlassTintColor = new Color(0.03f, 0.04f, 0.07f);
        private static Shader s_OutsideInFrostShadowedShader;
        private static bool s_OutsideInFrostShadowedShaderLooked;
        private static Material s_OutsideInGlassTintMaterial;

        // The frost sheet's contrast: a copy of the sheet with colours spread about the middle is made once per sheet, once the full-resolution sheet has streamed in (or after three seconds), and again when the number changes and settles.
        private static float OutsideInFrostContrast = 1.25f;
        private const float OUTSIDE_IN_FROST_SHEET_WAIT_SECONDS = 3f;
        private static float s_OutsideInFrostSheetWaitingSince = -1f;
        private static readonly Dictionary<int, Texture2D> s_OutsideInFrostContrastSheets = new Dictionary<int, Texture2D>();
        private static readonly List<Texture2D> s_OutsideInFrostContrastRetired = new List<Texture2D>();
        private static float s_OutsideInFrostContrastSheetsAt = 1f;
        private static float s_OutsideInFrostContrastSeen = -1f, s_OutsideInFrostContrastSettlesAt;

        // `ready` is false while the full sheet is still coming: what is returned is then the sheet
        // as painted, and the caller asks again.
        private static Texture OutsideInFrostSheetWithContrast(Texture source, out bool ready)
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

        private static Shader FindOutsideInShadowedFrostShader()
        {
            if (s_OutsideInFrostShadowedShader != null || s_OutsideInFrostShadowedShaderLooked) return s_OutsideInFrostShadowedShader;
            s_OutsideInFrostShadowedShaderLooked = true;
            var loaded = Resources.FindObjectsOfTypeAll<Shader>();
            for (int index = 0; index < loaded.Length; index++)
                if (loaded[index] != null && loaded[index].name == OUTSIDE_IN_FROST_SHADOWED_SHADER) { s_OutsideInFrostShadowedShader = loaded[index]; break; }
            return s_OutsideInFrostShadowedShader;
        }
        private static Material s_OutsideInFrostMaterial { get => OutsideInBuildings.s_OutsideIn.FrostMaterial; set => OutsideInBuildings.s_OutsideIn.FrostMaterial = value; }

        // One per aperture, by aperture index, which is also the window's index in s_ShellWindows
        // and therefore its key in the shared cleaned state. Null where a window got no overlay.
        internal static List<GameObject> s_OutsideInFrostOverlays => OutsideInBuildings.s_OutsideIn.FrostOverlays;

        // The snow drift in the frame seen from outside: the interior's drift renderers per aperture follow the window's shared frost state; the look-in depth applies only to a cleaned window.
        private static List<List<Renderer>> s_OutsideInApertureDrifts => OutsideInBuildings.s_OutsideIn.ApertureDrifts;

        // The window set back into the wall: how far behind the shell's glass the window plane sits; fixed at zero and kept so another shell can use a per-building value.
        internal static float OutsideInWindowRecess { get { return 0f; } }

        // How much of the fit is applied, 0 to 1; full fit is the default.
        internal static float OutsideInViewFit = 1f;

        // Where the drift stands relative to the window along the window normal; now measured per window (OUTSIDE_IN_DRIFT_BEHIND_RELIEF), this value is only the fallback.
        private static float OutsideInDriftOffset { get { return 0f; } }
        internal const float OUTSIDE_IN_DRIFT_LEGACY_OFFSET = -0.0625f;
        private static float s_OutsideInAppliedDriftOffset { get => OutsideInBuildings.s_OutsideIn.AppliedDriftOffset; set => OutsideInBuildings.s_OutsideIn.AppliedDriftOffset = value; }

        // Each drift is fitted to its own window, measured from the shell mesh: centred on the glass, as wide as the glass plus this overlap, seated on its bottom edge; the overlap is fixed at zero.
        internal static float OutsideInDriftOverlap { get { return 0f; } }
        private static float s_OutsideInAppliedDriftOverlap { get => OutsideInBuildings.s_OutsideIn.AppliedDriftOverlap; set => OutsideInBuildings.s_OutsideIn.AppliedDriftOverlap = value; }

        // The vertical offset and view depth dials were removed; the bar's missing front face is handled by the bar caps below.

        // Each window's glass, measured: min and max along Right (x, y) and along Up (z, w), relative to the pane centre; filled while the frost overlays are built.
        internal static List<Vector4> s_OutsideInGlassRectangles => OutsideInBuildings.s_OutsideIn.GlassRectangles;

        private const float OUTSIDE_IN_BACKING_BEHIND_QUAD = 0.002f;
        private static float s_OutsideInAppliedRecess { get => OutsideInBuildings.s_OutsideIn.AppliedRecess; set => OutsideInBuildings.s_OutsideIn.AppliedRecess = value; }
        private static bool s_OutsideInShellPanesHidden { get => OutsideInBuildings.s_OutsideIn.ShellPanesHidden; set => OutsideInBuildings.s_OutsideIn.ShellPanesHidden = value; }
        private static Material s_OutsideInHiddenPaneMaterial { get => OutsideInBuildings.s_OutsideIn.HiddenPaneMaterial; set => OutsideInBuildings.s_OutsideIn.HiddenPaneMaterial = value; }
        private static Material s_OutsideInBackingMaterial { get => OutsideInBuildings.s_OutsideIn.BackingMaterial; set => OutsideInBuildings.s_OutsideIn.BackingMaterial = value; }
        private static Texture2D s_OutsideInBackingTexture { get => OutsideInBuildings.s_OutsideIn.BackingTexture; set => OutsideInBuildings.s_OutsideIn.BackingTexture = value; }
        private static List<Renderer> s_OutsideInPaneRenderers => OutsideInBuildings.s_OutsideIn.PaneRenderers;
        private static List<Material[]> s_OutsideInPaneSavedMaterials => OutsideInBuildings.s_OutsideIn.PaneSavedMaterials;
        private static List<GameObject> s_OutsideInBackings => OutsideInBuildings.s_OutsideIn.Backings;          // by aperture
        internal static List<Vector3> s_OutsideInApertureGlass => OutsideInBuildings.s_OutsideIn.ApertureGlass;           // interior glass center, by aperture
        internal static List<Vector2> s_OutsideInApertureInteriorSize => OutsideInBuildings.s_OutsideIn.ApertureInteriorSize;    // interior opening width, height
        internal static List<InteriorWindowOpening> s_OutsideInApertureOpenings => OutsideInBuildings.s_OutsideIn.ApertureOpenings;   // the paired opening, whole

        // The interior's window bar has no face toward the outside, so a cap is made at the bar's front or just inside the view's start plane, created when the portals are borrowed and destroyed when returned.
        private static List<GameObject> s_OutsideInBarCaps => OutsideInBuildings.s_OutsideIn.BarCaps;   // by aperture, null where none
        private static List<float> s_OutsideInBarFront => OutsideInBuildings.s_OutsideIn.BarFront;            // the bar's own front, meters outboard of the interior glass
        private static float s_OutsideInBarCapsApplied { get => OutsideInBuildings.s_OutsideIn.BarCapsApplied; set => OutsideInBuildings.s_OutsideIn.BarCapsApplied = value; }

        // Frames wearing a private copy of their mesh with the bar resized, and what to give back.
        private static List<MeshFilter> s_OutsideInResizedFrames => OutsideInBuildings.s_OutsideIn.ResizedFrames;
        private static List<Mesh> s_OutsideInResizedFrameOriginals => OutsideInBuildings.s_OutsideIn.ResizedFrameOriginals;
        // The cap stands a millimeter inside the plane, since whether it survives the near clip on the plane itself is a matter of rounding.
        private const float OUTSIDE_IN_BAR_CAP_INSIDE_VIEW = 0.001f;

        // The interior bar is tucked inside the shell bar's height (top 0.95 cm under it, underside 0.10 cm over it), as insets from each window's own measured shell bar.
        private const float OUTSIDE_IN_BAR_TOP_UNDER_SHELL = 0.0095f;
        private const float OUTSIDE_IN_BAR_UNDERSIDE_OVER_SHELL = 0.0010f;
        private static List<List<GameObject>> s_OutsideInLedgeDrifts => OutsideInBuildings.s_OutsideIn.LedgeDrifts;   // by aperture
        private static List<List<Vector3>> s_OutsideInLedgeDriftBase => OutsideInBuildings.s_OutsideIn.LedgeDriftBase;      // their positions at zero recess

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
        private const float OUTSIDE_IN_HYSTERESIS = 1.25f;

        internal static List<ShellAperture> s_OutsideInApertures => OutsideInBuildings.s_OutsideIn.Apertures;
        internal static string s_OutsideInInstanceId { get => OutsideInBuildings.s_OutsideIn.InstanceId; set => OutsideInBuildings.s_OutsideIn.InstanceId = value; }
        private static SeamlessInteriorInstance s_OutsideInInstance { get => OutsideInBuildings.s_OutsideIn.Instance; set => OutsideInBuildings.s_OutsideIn.Instance = value; }

        // One slot per simultaneously visible pane: a slot is a camera, a target and a quad, and panes compete for slots by priority with hysteresis; cameras must not share a target.
        internal static int s_OutsideInSlotCount;
        internal static Camera[] s_OutsideInCams;
        internal static RenderTexture[] s_OutsideInTargets;
        internal static Material[] s_OutsideInMaterials;
        internal static GameObject[] s_OutsideInQuads;

        // Which aperture each slot is currently showing, and which apertures drew last frame. The
        // second is what hysteresis reads.
        internal static readonly List<int> s_OutsideInSlotAperture = new List<int>();
        private static List<bool> s_OutsideInWasDrawn => OutsideInBuildings.s_OutsideIn.WasDrawn;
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
        private static Color s_OutsideInAmbientDay { get => OutsideInBuildings.s_OutsideIn.AmbientDay; set => OutsideInBuildings.s_OutsideIn.AmbientDay = value; }
        private static Color s_OutsideInAmbientNight { get => OutsideInBuildings.s_OutsideIn.AmbientNight; set => OutsideInBuildings.s_OutsideIn.AmbientNight = value; }
        private static bool s_OutsideInAmbientValid { get => OutsideInBuildings.s_OutsideIn.AmbientValid; set => OutsideInBuildings.s_OutsideIn.AmbientValid = value; }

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
            if (s_OutsideInRebuildAsked) { s_OutsideInRebuildAsked = false; OutsideInBuildings.TeardownAllOutsideIn(); }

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
                if (s_OutsideInBorrowed) ApplyOutsideInBarCaps();

                ApplyOutsideInRecess(instance);
                stepStart = PerfProbe.Step("windows-hold-room", stepStart);

                UpdateOutsideInFrostLook();

                UpdateOutsideInDressing();
            }

            if (OutsideInBuildings.CountOutsideInHeldRooms() > 0)
            {
                // Drawn after the game has finished moving the player's camera, when it can be. See
                // DrawOutsideInViewsLate.
                if (OutsideInViewsDrawLate()) s_OutsideInDrawLateFrame = Time.frameCount;
                else
                {
                    stepStart = PerfProbe.Begin();
                    RenderOutsideInPortals(main);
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
                    if (s_OutsideInBorrowed) BuildOutsideInBarCaps();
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
            HallWindows.SquareHallWindows(allRoomOpenings);
            PerfProbe.Step("setup-hall-windows", openingsStart);
            var interiorOpenings = WindowOpenings.WithoutViewOutOnly(allRoomOpenings);
            double lapRoomOpenings = lapTimer.Elapsed.TotalMilliseconds;

            Transform shell = instance.ExteriorShell.transform;

            PairRoomWindowsToShellSpots(spots, shell, interiorOpenings, instance, lapTimer, shellName, instanceId, out List<Vector3> shellCenters, out List<Vector3> shellOutwards, out Vector3 meanSlide, out double lapCenters, out bool fitted, out double lapPairing, out int[] shellToRoom);

            Quaternion shellTilt;
            float shellTiltDegrees;
            if (TryGetShellTilt(instance, out shellTilt, out shellTiltDegrees))
                ModLogger.Info($"[OUTSIDE-IN] {instanceId}: the building stands tipped {shellTiltDegrees:F2} degrees; its windows are set up in the building's own tilted frame and the room's side stays upright.");

            double lapTilt = lapTimer.Elapsed.TotalMilliseconds;
            var pairSizes = new System.Text.StringBuilder(); int pairSizesLarger = 0;
            for (int spotIndex = 0; spotIndex < spots.Length; spotIndex++)
            {
                AddShellAperture(spots, spotIndex, shellCenters, shellOutwards, shellTilt, shellName, shell, shellToRoom, interiorOpenings, fitted, instance, meanSlide, allRoomOpenings, ref pairSizesLarger, pairSizes);
            }

            HallWindows.SquareHallShell(instance, s_OutsideInApertures, OutsideInBuildings.s_OutsideIn.ApertureRoomWindow, allRoomOpenings);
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
            AssignOutsideInViews(instanceId);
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
            aperture.Toward = PicturePlaneFor(shellName, spotIndex);

            int best = shellToRoom[spotIndex];
            if (best >= 0 && WindowFitReader.HasNoView(shellName, spotIndex)) best = -1;
            if (best >= 0)
            {
                // Carry the eye from this shell pane to its interior twin. This is exactly the
                // inside-out delta with the sign reversed.
                aperture.Delta = RoomPointBehindPane(interiorOpenings[best], shellName, spotIndex) - center;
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
                    BuildOutsideInFrostOverlays(instance);
                    stage = OutsideInDressingStage.Recess;
                    return false;
                case OutsideInDressingStage.Recess:
                    if (windowIndex == 0) BeginOutsideInRecessObjects();
                    if (windowIndex < s_OutsideInApertures.Count) BuildOutsideInRecessWindow(instance, windowIndex++);
                    if (windowIndex < s_OutsideInApertures.Count) return false;
                    ReportLiftedWindowSnow(instance);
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

        // Drawing one window: one fixed full-resolution target per slot, only the visible sub-rectangle of the aperture is rendered, with a 3% margin; Camera.Render() is safe here because an interior clone has no streaming or late activation.

        // The views into a room are drawn in the postfix on vp_FPSCamera.LateUpdate from the player's eye as the game leaves it; if that postfix did not run the frame before, the tick draws.
        private static int s_OutsideInDrawLateFrame = -1;
        private static int s_OutsideInLateHookFrame = -10;
        private static bool s_OutsideInLateFaulted;

        private static bool OutsideInViewsDrawLate()
        {
            return !s_OutsideInLateFaulted && Time.frameCount - s_OutsideInLateHookFrame <= 1;
        }

        // Called from the postfix on vp_FPSCamera.LateUpdate, before the outside-in wall cameras.
        internal static void DrawOutsideInViewsLate()
        {
            s_OutsideInLateHookFrame = Time.frameCount;
            if (s_OutsideInLateFaulted || s_OutsideInDrawLateFrame != Time.frameCount) return;
            try
            {
                Camera main = GameManager.GetMainCamera();
                if (main == null) return;
                RenderOutsideInPortals(main);
                // The tick leaves the nearest building bound; drawing binds each building in turn.
                OutsideInBuildings.BindOutsideIn(OutsideInBuildings.NearestOutsideInBuilding());
            }
            catch (System.Exception exception)
            {
                s_OutsideInLateFaulted = true;
                ModLogger.ErrorOnce("[OUTSIDE-IN] Drawing the views after the player's camera has moved failed; they are drawn from the mod's tick again until the game is restarted", exception);
            }
        }

        private static void RenderOutsideInPortals(Camera main)
        {
            if (!EnsureOutsideInSlotArrays()) return;

            Vector3 eye = main.transform.position;

            // Once per frame, not once per pane: the frustum depends only on the player's camera.
            // Same reason as the looking-out tick: the late capture owns these planes once it runs.
            if (!WindowPortals.s_FrustumCapturedLate) WindowPortals.BuildWindowPortalFrustum(main);

            s_OutsideInCandidates.Clear();
            s_OutsideInPriority.Clear();
            s_OutsideInCandidateBuilding.Clear();

            CollectViewInCandidates(eye);

            // All candidates are tried in order, since one is only known to be on screen once RenderOutsideInPane has clipped it, and one that is not gives its place up.
            int drawCount = s_OutsideInCandidates.Count;

            SortViewInCandidates(drawCount);

            // Before the panes render: the interior's own snow slab is never drawn while looking in, and it is checked against the renderer itself every frame because the mod re-enables renderers in bulk elsewhere.
            for (int buildingIndex = 0; buildingIndex < OutsideInBuildings.s_OutsideInBuildings.Count; buildingIndex++)
            {
                var held = OutsideInBuildings.s_OutsideInBuildings[buildingIndex];
                if (!held.Borrowed) continue;
                OutsideInBuildings.BindOutsideIn(held);

                for (int innerIndex = 0; innerIndex < s_OutsideInWasDrawn.Count; innerIndex++) s_OutsideInWasDrawn[innerIndex] = false;

                for (int innerIndex = 0; innerIndex < s_OutsideInApertureDrifts.Count; innerIndex++)
                {
                    var drifts = s_OutsideInApertureDrifts[innerIndex];
                    if (drifts == null) continue;
                    for (int deepIndex = 0; deepIndex < drifts.Count; deepIndex++)
                        if (drifts[deepIndex] != null && drifts[deepIndex].enabled) drifts[deepIndex].enabled = false;
                }
            }

            // Grouped panes are drawn by their wall's camera, in the postfix after the zoom; here their
            // group only takes a slot, at the place of its highest-ranked pane. See OutsideInWallCameras.cs.
            bool wallCameras = OutsideInWallCameras.OutsideInWallCamerasWanted();
            OutsideInWallCameras.BeginOutsideInPlaneFrame();
            if (wallCameras) OutsideInWallCameras.BeginOutsideInWallFrame();
            // Panes already showing first, so one fading out keeps its slot. See ViewFade.cs.
            ViewFade.OrderOutsideInCandidatesForFade(wallCameras);

            int used = 0;
            for (int candidateIndex = 0; candidateIndex < drawCount && used < s_OutsideInSlotCount; candidateIndex++)
            {
                int index = s_OutsideInCandidates[candidateIndex];
                var candidateBuilding = s_OutsideInCandidateBuilding[candidateIndex];
                bool wanted = ViewFade.s_OutsideInCandidateWanted[candidateIndex];
                // Neither wanted nor still showing: nothing to draw, not even at zero.
                if (!wanted && ViewFade.OutsideInPaneLevel(candidateBuilding, index) <= 0f) continue;
                OutsideInBuildings.BindOutsideIn(candidateBuilding);
                if (wallCameras)
                {
                    int claim = OutsideInWallCameras.ClaimOutsideInWallSlot(candidateBuilding, index, used, wanted);
                    if (claim > 0) { s_OutsideInSlotAperture[used] = index; used++; continue; }
                    if (claim == 0) continue;
                }
                ViewFade.MarkOutsideInPaneDrawn(candidateBuilding, index, wanted);
                if (!RenderOutsideInPane(index, used, main, eye)) { candidateBuilding.PaneDrawnFrame[index] = -1; continue; }
                if (index < s_OutsideInWasDrawn.Count) s_OutsideInWasDrawn[index] = true;
                s_OutsideInSlotAperture[used] = index;
                used++;
            }
            ViewFade.UpdateOutsideInPaneLevels(used >= s_OutsideInSlotCount);

            // A slot with nothing to draw stops drawing. Leaving it enabled would hang a frozen
            // image of wherever it last pointed in a window the player has since walked past.
            for (int slot = used; slot < s_OutsideInSlotCount; slot++) HideOutsideInSlot(slot);
        }

        // Lists the windows facing the player in every held room, with their priority.
        private static void CollectViewInCandidates(Vector3 eye)
        {
            // Every held room's windows compete for the one camera pool by apparent size, whichever building they belong to.
            for (int buildingIndex = 0; buildingIndex < OutsideInBuildings.s_OutsideInBuildings.Count; buildingIndex++)
            {
                var held = OutsideInBuildings.s_OutsideInBuildings[buildingIndex];
                // Held but too far for its windows to be worth a camera: its panes show the dark backing; a building still fading out past the range keeps drawing until its views are gone.
                if (!held.Borrowed || !(held.CamerasOn || held.Level > 0f)) continue;
                OutsideInBuildings.BindOutsideIn(held);
                UpdateOutsideInRoomWindowSides(eye);

                // Per-aperture bookkeeping grows to match the building. Apertures only change when
                // the instance does, so this is a no-op in the steady state.
                while (s_OutsideInWasDrawn.Count < s_OutsideInApertures.Count) s_OutsideInWasDrawn.Add(false);

                for (int innerIndex = 0; innerIndex < s_OutsideInApertures.Count; innerIndex++)
                {
                    var candidate = s_OutsideInApertures[innerIndex];
                    if (!candidate.Paired || candidate.ViewFollows >= 0) continue;      // a follower is drawn by its leader
                    if (WindowCoverOutside.IsOutsideViewSnowedOver(innerIndex)) continue;

                    // The player must be outside this pane: a positive distance from pane to eye along Outward means standing in the yard, which also rejects panes on the far side.
                    float eyeDistance = Vector3.Dot(eye - candidate.Center, candidate.Outward);
                    if (eyeDistance <= OUTSIDE_IN_MINIMUM_EYE_DISTANCE) continue;

                    // The pane's apparent size as for the views out: foreshortened area over the squared straight-line distance.
                    float straight = Mathf.Max((eye - candidate.Center).magnitude, 0.1f);
                    float priority = (candidate.ViewWidth * candidate.ViewHeight) * (eyeDistance / straight) / (straight * straight);

                    // A pane already drawing defends its slot with the hysteresis factor.
                    if (innerIndex < s_OutsideInWasDrawn.Count && s_OutsideInWasDrawn[innerIndex]) priority *= OUTSIDE_IN_HYSTERESIS;

                    s_OutsideInCandidates.Add(innerIndex);
                    s_OutsideInCandidateBuilding.Add(held);
                    s_OutsideInPriority.Add(priority);
                }
            }
        }

        // Sorts the candidates so the most important windows come first.
        private static void SortViewInCandidates(int drawCount)
        {
            // Selection sort: the list is at most the windows of the few buildings held.
            for (int candidateIndex = 0; candidateIndex < drawCount; candidateIndex++)
            {
                int best = candidateIndex;
                for (int otherIndex = candidateIndex + 1; otherIndex < s_OutsideInCandidates.Count; otherIndex++)
                    if (s_OutsideInPriority[otherIndex] > s_OutsideInPriority[best]) best = otherIndex;
                if (best == candidateIndex) continue;

                int swapIndex = s_OutsideInCandidates[candidateIndex];
                s_OutsideInCandidates[candidateIndex] = s_OutsideInCandidates[best];
                s_OutsideInCandidates[best] = swapIndex;

                float swapPriority = s_OutsideInPriority[candidateIndex];
                s_OutsideInPriority[candidateIndex] = s_OutsideInPriority[best];
                s_OutsideInPriority[best] = swapPriority;

                var swapBuilding = s_OutsideInCandidateBuilding[candidateIndex];
                s_OutsideInCandidateBuilding[candidateIndex] = s_OutsideInCandidateBuilding[best];
                s_OutsideInCandidateBuilding[best] = swapBuilding;
            }
        }

        // The dark backing texture is marked never to be unloaded and put back if it is gone anyway.
        private static void EnsureOutsideInBackingTexture()
        {
            if (s_OutsideInBackingMaterial == null) return;
            if (s_OutsideInBackingTexture != null && s_OutsideInBackingMaterial.mainTexture != null) return;
            s_OutsideInBackingTexture = new Texture2D(1, 1, TextureFormat.RGBA32, false);
            s_OutsideInBackingTexture.hideFlags = HideFlags.DontUnloadUnusedAsset;
            s_OutsideInBackingTexture.SetPixel(0, 0, new Color(0.03f, 0.04f, 0.05f, 1f));
            s_OutsideInBackingTexture.Apply();
            s_OutsideInBackingMaterial.mainTexture = s_OutsideInBackingTexture;
        }

        // Past the camera range the building wears its own glass: the hidden glass is given back and the backings and frost overlays are put away; the drifts on the ledges stay.
        private static void ShowShellGlassPastRange(bool show)
        {
            if (!s_OutsideInShellPanesHidden || OutsideInBuildings.s_OutsideIn.GlassShownPastRange == show) return;
            OutsideInBuildings.s_OutsideIn.GlassShownPastRange = show;
            for (int index = 0; index < s_OutsideInPaneRenderers.Count && index < s_OutsideInPaneSavedMaterials.Count; index++)
            {
                var renderer = s_OutsideInPaneRenderers[index];
                if (renderer == null) continue;
                Material[] saved = s_OutsideInPaneSavedMaterials[index];
                Material[] current = renderer.sharedMaterials;
                // Index for index: a split mesh's extra last submesh (a window left alone) is beyond
                // `saved` and keeps the building's glass either way.
                for (int deepIndex = 0; deepIndex < current.Length && deepIndex < saved.Length; deepIndex++)
                {
                    if (saved[deepIndex] == null || !ShellWindows.IsShellGlassMaterial(saved[deepIndex])) continue;
                    current[deepIndex] = show ? saved[deepIndex] : s_OutsideInHiddenPaneMaterial;
                }
                renderer.sharedMaterials = current;
            }
        }

        // The parts of a window that do not need its portal, brought to the window's shared state.
        // Runs for as long as the building is dressed, portals or no portals.
        private static void UpdateOutsideInDressing()
        {
            EnsureOutsideInBackingTexture();

            // The building's own glass stays until its views have fully faded in and returns the moment they start fading out (ViewFade.cs); asking about a window frosts it when due.
            if (OutsideInBuildings.s_OutsideIn.Level <= 0f)
                for (int index = 0; index < s_OutsideInApertures.Count; index++) WindowFrostState.IsWindowCleaned(s_OutsideInInstanceId, index);

            OutsideInBuildings.s_OutsideIn.Level = Mathf.MoveTowards(OutsideInBuildings.s_OutsideIn.Level, OutsideInBuildings.s_OutsideIn.CamerasOn ? 1f : 0f, ViewFade.OutsideInFadeStep());
            bool live = OutsideInBuildings.s_OutsideIn.CamerasOn && OutsideInBuildings.s_OutsideIn.Level >= 1f;
            ShowShellGlassPastRange(!live);
            for (int index = 0; index < s_OutsideInBackings.Count; index++)
            {
                var backing = s_OutsideInBackings[index];
                if (backing != null && backing.activeSelf != live) backing.SetActive(live);
            }

            // A frosted window wears its frost whether or not a portal is drawing behind it, since the shell's painted pane is hidden while the building is dressed.
            for (int index = 0; index < s_OutsideInFrostOverlays.Count; index++)
            {
                var overlay = s_OutsideInFrostOverlays[index];
                if (overlay == null) continue;

                bool show = live && OutsideInFrostedPane && WindowCoverOutside.OutsideOldDressingShows(index, true);

                var overlayRenderer = overlay.GetComponent<MeshRenderer>();
                if (overlayRenderer != null && overlayRenderer.enabled != show) overlayRenderer.enabled = show;

                // The glass tint behind it, when the frost is the cut-out kind.
                if (overlay.transform.childCount > 0)
                {
                    var tintRenderer = overlay.transform.GetChild(0).GetComponent<MeshRenderer>();
                    bool showTint = show && OutsideInGlassTint > 0f;
                    if (tintRenderer != null && tintRenderer.enabled != showTint) tintRenderer.enabled = showTint;
                }
            }

            // The drift on the ledge does not depend on a portal drawing: it is real geometry on the
            // outside of the building, there whenever the window is frosted.
            for (int index = 0; index < s_OutsideInLedgeDrifts.Count; index++)
            {
                var drifts = s_OutsideInLedgeDrifts[index];
                if (drifts == null) continue;
                bool showDrift = WindowPortals.InsideOutShowSnowSlab && WindowCoverOutside.OutsideOldDressingShows(index, false);
                for (int deepIndex = 0; deepIndex < drifts.Count; deepIndex++)
                    if (drifts[deepIndex] != null && drifts[deepIndex].activeSelf != showDrift) drifts[deepIndex].SetActive(showDrift);
            }

            WindowCoverOutside.TickOutsideCovers(live);
        }

        // Draws one pane into one slot. Returns false when the pane turns out not to be worth
        // drawing, which simply costs it its slot rather than taking the system down.
        private static bool RenderOutsideInPane(int index, int slot, Camera main, Vector3 eye)
        {
            // The pane's VIEW, which for the leader of a double window spans both panes.
            var pane = s_OutsideInApertures[index];
            pane.Center = pane.ViewCenter; pane.Delta = pane.ViewDelta;
            pane.Width = pane.ViewWidth; pane.Height = pane.ViewHeight;
            // Everything toward the viewer. See OutsideInViewTowardViewer.
            pane.Center += pane.Outward * pane.Toward;
            pane.Delta -= pane.Outward * pane.Toward + pane.RoomOutward * pane.Toward;

            Vector3 right = pane.Right;
            Vector3 up = pane.Up;
            Vector3 forward = -pane.Outward;       // looking INTO the building

            // The window plane is the shell's glass plane set back into the wall by the recess; the frost glass rides 5 mm in front of it and the drift on the ledge in front of that, as one rigid stack.
            float recess = Mathf.Max(OutsideInWindowRecess, 0f);
            Vector3 planeCenter = pane.Center - pane.Outward * recess;
            Vector3 firstPoint = planeCenter - right * (pane.Width * 0.5f) - up * (pane.Height * 0.5f);
            Vector3 secondPoint = firstPoint + right * pane.Width;
            Vector3 thirdPoint = firstPoint + up * pane.Height;
            Vector3 fourthPoint = secondPoint + up * pane.Height;

            if (!TryClipPaneToView(firstPoint, secondPoint, fourthPoint, thirdPoint, pane, right, up, out float minimumRight, out float maximumRight, out float minimumUp, out float maximumUp)) return false;

            Vector3 otherFirstPoint = firstPoint + right * minimumRight + up * minimumUp;
            Vector3 otherSecondPoint = firstPoint + right * maximumRight + up * minimumUp;
            Vector3 otherThirdPoint = firstPoint + right * minimumRight + up * maximumUp;
            Vector3 otherFourthPoint = firstPoint + right * maximumRight + up * maximumUp;

            Vector3 firstVector = otherFirstPoint - eye, secondVector = otherSecondPoint - eye, thirdVector = otherThirdPoint - eye;
            float near = Vector3.Dot(firstVector, forward);
            if (near <= OUTSIDE_IN_MINIMUM_EYE_DISTANCE) return false;

            // The target is sized to the sub-rectangle's own screen footprint in powers of two, which holds at least one texel per screen pixel while a distant pane costs a small texture.
            int width, height;
            WindowPortals.ComputeWindowPortalPixelSize(otherFirstPoint, otherSecondPoint, otherThirdPoint, main, out width, out height);
            if (!EnsureOutsideInSlot(slot, main, width, height)) return false;

            // The quad covers the sub-rectangle and the target covers exactly the same cone, so the
            // UVs stay 0..1 and only the corners move.
            var quad = s_OutsideInQuads[slot];
            var filter = quad.GetComponent<MeshFilter>();
            if (filter != null && filter.sharedMesh != null)
                // A window that is not a rectangle shows the picture only inside its glass's outline.
                ModServices.ShapedViews.WriteViewSurface(filter.sharedMesh, firstPoint, right, up, minimumRight, maximumRight, minimumUp, maximumUp, s_OutsideInApertures[index].Outline);

            // Kooima off-axis frustum whose near plane IS the aperture plane, so nothing between
            // the player and the window is drawn and the view lines up with the hole exactly.
            float left = Vector3.Dot(right, firstVector);
            float rightExtent = Vector3.Dot(right, secondVector);
            float bottom = Vector3.Dot(up, firstVector);
            float top = Vector3.Dot(up, thirdVector);

            // The fit: the eye's place and the view's four edges are scaled across and up by the two windows' size ratio, so the room's opening lies exactly over the building's; depth is not scaled.
            float fitAcross = Mathf.Lerp(1f, pane.FitAcross > 0f ? pane.FitAcross : 1f, OutsideInViewFit);
            float fitUp = Mathf.Lerp(1f, pane.FitUp > 0f ? pane.FitUp : 1f, OutsideInViewFit);
            left *= fitAcross; rightExtent *= fitAcross; bottom *= fitUp; top *= fitUp;

            Camera camera = s_OutsideInCams[slot];
            PlaceViewInCamera(eye, pane, camera, fitAcross, fitUp, near, main, rightExtent, left, top, bottom);

            // The room's own TodAmbientLight values are swapped in around the render and restored in a finally block so an exception cannot leave the world lit like an interior.
            var savedMode = RenderSettings.ambientMode;
            var savedLight = RenderSettings.ambientLight;
            // Nor is the room's painted outside, which showed white between the bars at steep angles
            // (see OutsideInWallCameras.OutsideInBackdrops).
            try
            {
                OutsideInWallCameras.SwitchOffForViewIn(OutsideInWallCameras.OutsideInBackdrops(OutsideInBuildings.s_OutsideIn), OutsideInWallCameras.s_OutsideInWallSwitchedOff);
                ApplyOutsideInAmbient(OutsideInBuildings.s_OutsideIn);
                camera.cullingMask = 1 << OutsideInBuildings.s_OutsideIn.Layer;
                ModServices.OutsideInDecals.DrawDecalsForViewIn(camera, slot);   // see OutsideInDecals.cs
                camera.Render();
            }
            finally { RenderSettings.ambientMode = savedMode; RenderSettings.ambientLight = savedLight; RestoreOutsideInLightingStrength(); OutsideInWallCameras.SwitchBackOn(OutsideInWallCameras.s_OutsideInWallSwitchedOff); }

            var quadRenderer = quad.GetComponent<MeshRenderer>();
            if (quadRenderer != null)
            {
                ViewFade.ApplyViewFade(quadRenderer, slot, ViewFade.OutsideInPaneLevel(OutsideInBuildings.s_OutsideIn, index));
                quadRenderer.enabled = true;
                ModServices.ViewMotionVectors.TellTaaWhichSheet(camera, quadRenderer);
            }
            return true;
        }

        // The part of the window inside the player's view, with a margin.
        private static bool TryClipPaneToView(Vector3 firstPoint, Vector3 secondPoint, Vector3 fourthPoint, Vector3 thirdPoint, ShellAperture pane, Vector3 right, Vector3 up, out float minimumRight, out float maximumRight, out float minimumUp, out float maximumUp)
        {
            minimumRight = default;
            maximumRight = default;
            minimumUp = default;
            maximumUp = default;
            // ── the visible part of the aperture, clipped against the main camera's frustum ──
            WindowPortals.s_WindowPortalPoly.Clear();
            WindowPortals.s_WindowPortalPoly.Add(firstPoint);
            WindowPortals.s_WindowPortalPoly.Add(secondPoint);
            WindowPortals.s_WindowPortalPoly.Add(fourthPoint);
            WindowPortals.s_WindowPortalPoly.Add(thirdPoint);
            for (int innerIndex = 0; innerIndex < WindowPortals.s_WindowPortalPlanes.Length; innerIndex++)
            {
                WindowPortals.ClipWindowPortalPolygon(WindowPortals.s_WindowPortalPoly, WindowPortals.s_WindowPortalPolyB, WindowPortals.s_WindowPortalPlanes[innerIndex]);
                WindowPortals.s_WindowPortalPoly.Clear();
                for (int deepIndex = 0; deepIndex < WindowPortals.s_WindowPortalPolyB.Count; deepIndex++) WindowPortals.s_WindowPortalPoly.Add(WindowPortals.s_WindowPortalPolyB[deepIndex]);
                if (WindowPortals.s_WindowPortalPoly.Count == 0) return false;
            }
            if (WindowPortals.s_WindowPortalPoly.Count < 3) return false;

            minimumRight = pane.Width; maximumRight = 0f; minimumUp = pane.Height; maximumUp = 0f;
            for (int innerIndex = 0; innerIndex < WindowPortals.s_WindowPortalPoly.Count; innerIndex++)
            {
                Vector3 offset = WindowPortals.s_WindowPortalPoly[innerIndex] - firstPoint;
                float rightCoordinate = Vector3.Dot(offset, right);
                float upCoordinate = Vector3.Dot(offset, up);
                if (rightCoordinate < minimumRight) minimumRight = rightCoordinate;
                if (rightCoordinate > maximumRight) maximumRight = rightCoordinate;
                if (upCoordinate < minimumUp) minimumUp = upCoordinate;
                if (upCoordinate > maximumUp) maximumUp = upCoordinate;
            }

            // The margin is a fraction of the visible slice, not of the whole pane, with an absolute floor.
            float marginRight = Mathf.Max((maximumRight - minimumRight) * OUTSIDE_IN_SUBRECT_MARGIN, OUTSIDE_IN_SUBRECT_MARGIN_FLOOR);
            float marginUp = Mathf.Max((maximumUp - minimumUp) * OUTSIDE_IN_SUBRECT_MARGIN, OUTSIDE_IN_SUBRECT_MARGIN_FLOOR);
            minimumRight = Mathf.Clamp(minimumRight - marginRight, 0f, pane.Width);
            maximumRight = Mathf.Clamp(maximumRight + marginRight, 0f, pane.Width);
            minimumUp = Mathf.Clamp(minimumUp - marginUp, 0f, pane.Height);
            maximumUp = Mathf.Clamp(maximumUp + marginUp, 0f, pane.Height);
            if (maximumRight - minimumRight < 0.005f || maximumUp - minimumUp < 0.005f) return false;
            return true;
        }

        // Places the camera in the room and gives it the off-axis frustum through the window.
        private static void PlaceViewInCamera(Vector3 eye, ShellAperture pane, Camera camera, float fitAcross, float fitUp, float near, Camera main, float rightExtent, float left, float top, float bottom)
        {
            // Only a cleaned window starts its view behind the snow slab; the camera's near plane is the window plane, and the eye is carried into the room (CarryEyeIntoRoom).
            Vector3 fromPane = eye - pane.Center;
            camera.transform.position = pane.Center + pane.Delta
                                   + pane.RoomRight * (Vector3.Dot(fromPane, pane.Right) * fitAcross)
                                   + Vector3.up * (Vector3.Dot(fromPane, pane.Up) * fitUp)
                                   + pane.RoomOutward * Vector3.Dot(fromPane, pane.Outward);
            camera.transform.rotation = Quaternion.LookRotation(-pane.RoomOutward, Vector3.up);
            // The slot's camera may last have drawn a wall, with a view matrix of its own.
            camera.ResetWorldToCameraMatrix();
            camera.nearClipPlane = near;
            camera.farClipPlane = OUTSIDE_IN_FAR_CLIP;

            // Unity picks LOD from fieldOfView, so the player's field of view captured after the zoom is used.
            camera.fieldOfView = WindowPortals.s_FrustumCapturedLate ? WindowPortals.s_LateFieldOfView : main.fieldOfView;
            camera.aspect = (rightExtent - left) / (top - bottom);
            // ORDER MATTERS: assigning fieldOfView or aspect resets an explicit projection matrix.
            camera.projectionMatrix = Matrix4x4.Frustum(left, rightExtent, bottom, top, near, OUTSIDE_IN_FAR_CLIP);
            // The same carry as the position above, as one matrix, undone. See ViewMotionVectors.cs.
            float carriedAcross, carriedUp;
            ModServices.ViewMotionVectors.TellTaaHowViewMoves(camera, main, OutsideInWallCameras.OutsideInBuildingToRoom(pane, out carriedAcross, out carriedUp).inverse);
        }

        internal static void HideOutsideInSlot(int slot)
        {
            if (s_OutsideInQuads == null || slot < 0 || slot >= s_OutsideInQuads.Length) return;
            var quad = s_OutsideInQuads[slot];
            if (quad == null) return;
            var renderer = quad.GetComponent<MeshRenderer>();
            if (renderer != null) renderer.enabled = false;
            if (slot < s_OutsideInSlotAperture.Count) s_OutsideInSlotAperture[slot] = -1;
        }

        // The room seen through the window is lit as it is for someone standing in it: nothing swapped in Outdoor Lighting; in Dark Atmosphere the room's own ambient, or the outdoor level darkened by a fallback factor.
        private const float OUTSIDE_IN_DARK_FACTOR_NO_OWN_AMBIENT = 0.30f;

        // The room's _LightingStrength (near black at night) dims its lightmaps; without it the view in was
        // a brightness room at night while inside was dark (player's FarmHouse shots, 2.3.0). Render only.
        private static readonly int s_OutsideInLightingStrengthId = Shader.PropertyToID("_LightingStrength");
        private static bool s_OutsideInLightingStrengthSwapped;
        private static Vector4 s_OutsideInLightingStrengthSaved;

        internal static void ApplyOutsideInAmbient(OutsideInBuilding outsideInBuilding)
        {
            if (!SeamlessInteriorsMod.IsDarkAtmosphereMode) return;
            Vector4 roomStrength;
            if (!s_OutsideInLightingStrengthSwapped && outsideInBuilding != null
                && ClonedInteriorLightingGuard.TryGetRoomLightingStrength(outsideInBuilding.Instance, out roomStrength))
            {
                s_OutsideInLightingStrengthSaved = Shader.GetGlobalVector(s_OutsideInLightingStrengthId);
                Shader.SetGlobalVector(s_OutsideInLightingStrengthId, roomStrength);
                s_OutsideInLightingStrengthSwapped = true;
            }
            if (s_OutsideInAmbientValid)
            {
                var timeOfDay = GameManager.GetTimeOfDayComponent();
                bool night = timeOfDay != null && timeOfDay.IsNight();
                RenderSettings.ambientMode = UnityEngine.Rendering.AmbientMode.Flat;
                RenderSettings.ambientLight = night ? s_OutsideInAmbientNight : s_OutsideInAmbientDay;
                return;
            }
            Color outdoors = RenderSettings.ambientLight;
            RenderSettings.ambientMode = UnityEngine.Rendering.AmbientMode.Flat;
            RenderSettings.ambientLight = new Color(outdoors.r * OUTSIDE_IN_DARK_FACTOR_NO_OWN_AMBIENT, outdoors.g * OUTSIDE_IN_DARK_FACTOR_NO_OWN_AMBIENT,
                                                    outdoors.b * OUTSIDE_IN_DARK_FACTOR_NO_OWN_AMBIENT, outdoors.a);
        }

        internal static void RestoreOutsideInLightingStrength()
        {
            if (!s_OutsideInLightingStrengthSwapped) return;
            s_OutsideInLightingStrengthSwapped = false;
            Shader.SetGlobalVector(s_OutsideInLightingStrengthId, s_OutsideInLightingStrengthSaved);
        }

        // The slot pool is sized from the preference once, read through a new key rather than a raised default.
        private static bool EnsureOutsideInSlotArrays()
        {
            if (s_OutsideInCams != null && s_OutsideInSlotCount > 0) return true;

            int wanted = SeamlessInteriorsMod.s_PrefWindowPortalLimit != null ? SeamlessInteriorsMod.s_PrefWindowPortalLimit.Value : 10;
            s_OutsideInSlotCount = Mathf.Clamp(wanted, 1, 16);

            s_OutsideInCams = new Camera[s_OutsideInSlotCount];
            s_OutsideInTargets = new RenderTexture[s_OutsideInSlotCount];
            s_OutsideInMaterials = new Material[s_OutsideInSlotCount];
            s_OutsideInQuads = new GameObject[s_OutsideInSlotCount];

            s_OutsideInSlotAperture.Clear();
            for (int index = 0; index < s_OutsideInSlotCount; index++) s_OutsideInSlotAperture.Add(-1);
            return true;
        }

        // Builds slot `slot` the first time it is needed and rebuilds its target when the needed size changes; false means that pane goes undrawn this frame.
        internal static bool EnsureOutsideInSlot(int slot, Camera main, int width, int height)
        {
            if (s_OutsideInCams == null || slot < 0 || slot >= s_OutsideInSlotCount) return false;

            var target = s_OutsideInTargets[slot];
            if (target != null && (target.width != width || target.height != height))
            {
                // The pane changed size on screen, or the player changed resolution. Drop the stale
                // target rather than keeping this portal at the old pixel count all session.
                if (s_OutsideInCams[slot] != null) s_OutsideInCams[slot].targetTexture = null;
                target.Release();
                Object.Destroy(target);
                s_OutsideInTargets[slot] = null;
                target = null;
            }

            if (target == null)
            {
                // HDR is required (an LDR target double-tonemaps); RGB111110Float where supported gives the ARGBHalf result at half the memory.
                RenderTextureFormat format =
                    SystemInfo.SupportsRenderTextureFormat(RenderTextureFormat.RGB111110Float)
                        ? RenderTextureFormat.RGB111110Float
                        : RenderTextureFormat.ARGBHalf;

                target = new RenderTexture(width, height, 24, format);
                target.name = "SI_OutsideInPortalTarget" + slot;
                if (!target.Create()) { Object.Destroy(target); return false; }
                s_OutsideInTargets[slot] = target;

                if (s_OutsideInMaterials[slot] == null)
                {
                    // Queue 2600: after the alpha-tested foliage (2450) and before transparent (3000), so trees do not paint themselves over the portal.
                    s_OutsideInMaterials[slot] = new Material(Shader.Find("Unlit/Texture"));
                    s_OutsideInMaterials[slot].renderQueue = WindowPortals.WINDOW_PORTAL_RENDER_QUEUE;
                }
                s_OutsideInMaterials[slot].mainTexture = target;
            }

            if (s_OutsideInCams[slot] == null)
            {
                var cameraObject = new GameObject("SI_OutsideInPortalCamera" + slot);
                var camera = cameraObject.AddComponent<Camera>();

                // DISABLED, and rendered by hand. Unlike the inside-out portal there is nothing to
                // be early for: a clone does not stream and is not activated late in the frame.
                camera.enabled = false;
                camera.depth = -60f;
                camera.clearFlags = CameraClearFlags.Skybox;
                camera.allowHDR = true;                 // LDR here double-tonemaps and blows out
                camera.useOcclusionCulling = false;     // baked for the player's viewpoint
                camera.cullingMask = 1 << OUTSIDE_IN_INTERIOR_LAYER;   // ONLY the interior
                if (main != null)
                {
                    camera.allowMSAA = main.allowMSAA;
                    camera.renderingPath = main.renderingPath;
                    camera.depthTextureMode = main.depthTextureMode;
                }
                s_OutsideInCams[slot] = camera;
            }

            if (s_OutsideInCams[slot].targetTexture != s_OutsideInTargets[slot])
                s_OutsideInCams[slot].targetTexture = s_OutsideInTargets[slot];

            if (s_OutsideInQuads[slot] == null)
            {
                var quad = new GameObject("SI_OutsideInPortalQuad" + slot);
                quad.layer = WindowPortals.WINDOW_PORTAL_QUAD_LAYER;   // main camera draws it, portal camera does not

                var mesh = new Mesh();
                mesh.vertices = new Vector3[4];
                mesh.uv = new Vector2[] { new Vector2(0f, 0f), new Vector2(0f, 1f), new Vector2(1f, 1f), new Vector2(1f, 0f) };
                mesh.triangles = new int[] { 0, 1, 2, 0, 2, 3 };

                var filter = quad.AddComponent<MeshFilter>();
                filter.sharedMesh = mesh;
                var renderer = quad.AddComponent<MeshRenderer>();
                renderer.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
                renderer.receiveShadows = false;

                // Motion vectors use Object mode: Camera mode would derive motion from the quad's depth, which is wrong for the content behind it.
                renderer.motionVectorGenerationMode = MotionVectorGenerationMode.Object;
                renderer.enabled = false;

                s_OutsideInQuads[slot] = quad;
            }

            // Re-assigned every time because the material's texture is replaced whenever the slot's
            // target is rebuilt, and a quad still pointing at the released one renders nothing.
            var quadRenderer2 = s_OutsideInQuads[slot].GetComponent<MeshRenderer>();
            if (quadRenderer2 != null && quadRenderer2.sharedMaterial != s_OutsideInMaterials[slot])
                quadRenderer2.sharedMaterial = s_OutsideInMaterials[slot];

            return true;
        }

        internal static void DestroyOutsideInSlots()
        {
            if (s_OutsideInCams == null) { s_OutsideInSlotCount = 0; return; }

            for (int slot = 0; slot < s_OutsideInSlotCount; slot++)
            {
                if (s_OutsideInQuads[slot] != null) { Object.Destroy(s_OutsideInQuads[slot]); s_OutsideInQuads[slot] = null; }
                if (s_OutsideInCams[slot] != null)
                {
                    s_OutsideInCams[slot].targetTexture = null;
                    Object.Destroy(s_OutsideInCams[slot].gameObject);
                    s_OutsideInCams[slot] = null;
                }
                if (s_OutsideInTargets[slot] != null)
                {
                    s_OutsideInTargets[slot].Release();
                    Object.Destroy(s_OutsideInTargets[slot]);
                    s_OutsideInTargets[slot] = null;
                }
                if (s_OutsideInMaterials[slot] != null) { Object.Destroy(s_OutsideInMaterials[slot]); s_OutsideInMaterials[slot] = null; }
            }

            s_OutsideInCams = null;
            s_OutsideInTargets = null;
            s_OutsideInMaterials = null;
            s_OutsideInQuads = null;
            s_OutsideInSlotCount = 0;
            s_OutsideInSlotAperture.Clear();
            s_OutsideInWasDrawn.Clear();
        }

        // Where in the room a view from outside starts (OutsideInCutMode): 0 at the room window's PortalCenter, 1 at the outer face of the room's own frame measured per window (default), 2 behind the frame.
        private static int OutsideInCutMode = 1;

        // How far the picture reaches past the hole on every side, in meters, and what the fit is multiplied by (under 1 draws the room larger); levers are WindowFitDev.ViewPastHoleCm and ViewZoomPercent.
        private static float OutsideInViewPastHole = 0.015f;
        // THE 97% IS THE FARMHOUSE'S ALONE: its row in BuildingWindowOverrides.cs carries it, and this
        // lever multiplies whatever the building's row says (1 = as the row says).
        private static float OutsideInViewZoom = 1f;

        // The picture stands this far in front of the building's glass and the room comes that far toward the viewer with it; the frost and dark backing go with the picture.
        internal static float OutsideInViewTowardViewer = 0.01f;

        // The picture plane of one window: its own row value, else its building's, else the global above.
        // Meters. Worked out when the windows are fitted and kept on the window (ShellAperture.Toward).
        internal static float PicturePlaneFor(string shellName, int window)
        {
            BuildingWindowOverride row;
            if (!string.IsNullOrEmpty(shellName) && BuildingWindowOverrides.TryGetBuildingWindowOverride(shellName, out row))
            {
                if (row.PicturePlaneCentimetersByWindow != null && window >= 0 && window < row.PicturePlaneCentimetersByWindow.Length && !float.IsNaN(row.PicturePlaneCentimetersByWindow[window]))
                    return row.PicturePlaneCentimetersByWindow[window] * 0.01f;
                if (!float.IsNaN(row.PicturePlaneCentimeters)) return row.PicturePlaneCentimeters * 0.01f;
            }
            return OutsideInViewTowardViewer;
        }
        private static bool OutsideInCutBehindRoomFrame { get { return OutsideInCutMode == 2; } }
        private const float ROOM_FRAME_FACE_CLEARED_BY = 0.001f;
        private static bool s_OutsideInRebuildAsked;
        private const float ROOM_FRAME_RIM = 0.12f;
        private const float ROOM_FRAME_DEEPEST = 0.30f;
        private const float ROOM_FRAME_CLEARED_BY = 0.003f;

        // The point in the room a view from outside is taken from: where along the wall it starts (RoomPointAlongTheWall), then for a hand-set window slid sideways and up in the room.
        internal static Vector3 RoomPointBehindPane(InteriorWindowOpening opening, string shellName, int window)
        {
            Vector3 point = RoomPointAlongTheWall(opening, shellName, window);
            WindowFit thisWindow;
            if (window >= 0 && WindowFitReader.TryGetWindowFit(shellName, window, out thisWindow) && (thisWindow.RoomRightCentimeters != 0f || thisWindow.RoomUpCentimeters != 0f))
                point += opening.Right * (thisWindow.RoomRightCentimeters * 0.01f) + opening.Up * (thisWindow.RoomUpCentimeters * 0.01f);
            return point;
        }

        private static Vector3 RoomPointAlongTheWall(InteriorWindowOpening opening, string shellName, int window)
        {
            // A start set by hand wins over anything measured: this window's own (WindowFit.ViewStartCentimeters) first, then the building's (s_BuildingWindowOverrides).
            WindowFit thisWindow;
            if (window >= 0 && WindowFitReader.TryGetWindowFit(shellName, window, out thisWindow) && thisWindow.HasViewStart)
                return opening.GlassCenter + opening.Outward * (thisWindow.ViewStartCentimeters * 0.01f);

            BuildingWindowOverride byHand;
            if (BuildingWindowOverrides.TryGetBuildingWindowOverride(shellName, out byHand) && !float.IsNaN(byHand.ViewFromOutsideStartsCentimeters))
                return opening.GlassCenter + opening.Outward * (byHand.ViewFromOutsideStartsCentimeters * 0.01f);

            // A band strip knows its frame's depth from the frame's box: the view starts 15 cm past a frame inside the glass, and at the glass where the frame stands outside it.
            if (opening.FrameDepthKnown)
                return opening.GlassCenter - opening.Outward * (opening.FrameDepthIntoRoom > -WindowOpenings.BAND_VIEW_PAST_INBOARD_FRAME ? opening.FrameDepthIntoRoom + WindowOpenings.BAND_VIEW_PAST_INBOARD_FRAME : 0f);

            float reach;
            if (OutsideInCutMode == 2 && TryMeasureRoomFrameReach(opening, true, out reach))
                return opening.GlassCenter - opening.Outward * (reach + ROOM_FRAME_CLEARED_BY);

            // A bent glass keeps its own plane (BENT_GLASS_VIEW_OUTSIDE_GLASS), since round a bend the corner posts reach further out than the panes' own frames.
            if (OutsideInCutMode == 1 && opening.Companions == null && TryMeasureRoomFrameReach(opening, false, out reach))
            {
                Vector3 onGlass = opening.PortalCenter - opening.Outward * Vector3.Dot(opening.PortalCenter - opening.GlassCenter, opening.Outward);
                return onGlass + opening.Outward * (reach + ROOM_FRAME_FACE_CLEARED_BY);
            }
            return opening.PortalCenter;
        }

        // How far the window's own frame reaches from its glass, in meters: INTO the room, or OUT of it
        // toward the yard.
        private static bool TryMeasureRoomFrameReach(InteriorWindowOpening opening, bool intoRoom, out float inner)
        {
            inner = 0f;
            if (opening.PaneRoot == null) return false;

            var parts = new List<Renderer>(opening.PaneRoot.GetComponentsInChildren<Renderer>(true));
            if (opening.Companions != null) parts.AddRange(opening.Companions);

            float halfWidth = (opening.GlassWidth > 0.01f ? opening.GlassWidth : opening.Width) * 0.5f;
            float halfHeight = (opening.GlassHeight > 0.01f ? opening.GlassHeight : opening.Height) * 0.5f;
            bool any = false;

            for (int partIndex = 0; partIndex < parts.Count; partIndex++)
            {
                var renderer = parts[partIndex] as MeshRenderer;
                if (renderer == null) continue;
                string materialName = renderer.sharedMaterial != null ? renderer.sharedMaterial.name : string.Empty;
                string objectName = renderer.gameObject.name;
                if (objectName.StartsWith("SeamlessInteriors_", System.StringComparison.Ordinal)) continue;
                if (WindowOpenings.MatchesWindowRole(0, objectName, materialName) || WindowOpenings.MatchesWindowRole(1, objectName, materialName) || WindowOpenings.MatchesWindowRole(3, objectName, materialName)) continue;
                if (materialName.IndexOf("FrostedGlass", System.StringComparison.Ordinal) >= 0) continue;
                if (renderer.shadowCastingMode == UnityEngine.Rendering.ShadowCastingMode.ShadowsOnly) continue;

                var filter = renderer.GetComponent<MeshFilter>();
                if (filter == null || filter.sharedMesh == null || !filter.sharedMesh.isReadable) continue;
                Vector3[] vertices = filter.sharedMesh.vertices;
                Transform transform = renderer.transform;
                for (int innerIndex = 0; innerIndex < vertices.Length; innerIndex++)
                {
                    Vector3 cornerOffset = transform.TransformPoint(vertices[innerIndex]) - opening.GlassCenter;
                    float across = Mathf.Abs(Vector3.Dot(cornerOffset, opening.Right)), up = Mathf.Abs(Vector3.Dot(cornerOffset, opening.Up));
                    // Round the opening's rim only: a sill board or a shelf further off is not the frame.
                    if (across > halfWidth + ROOM_FRAME_RIM || up > halfHeight + ROOM_FRAME_RIM) continue;
                    if (across < halfWidth - ROOM_FRAME_RIM && up < halfHeight - ROOM_FRAME_RIM) continue;
                    float into = intoRoom ? -Vector3.Dot(cornerOffset, opening.Outward) : Vector3.Dot(cornerOffset, opening.Outward);
                    if (into < 0f || into > ROOM_FRAME_DEEPEST) continue;
                    if (into > inner) inner = into;
                    any = true;
                }
            }
            return any && inner > 0.005f;
        }

        // One view for a double window: a real pair whose room window is much wider than its pane plus an unpaired pane in the same wall share one camera spanning both; frost, backing and snow stay per pane.
        internal const float DOUBLE_WINDOW_ROOM_WIDER_BY = 1.4f;
        internal const float DOUBLE_WINDOW_SAME_PLANE = 0.05f;
        internal const float DOUBLE_WINDOW_WIDTH_AGREES_WITHIN = 0.30f;

        // A pretend window's view moved by hand: the same three levers as a room window, from where the view would otherwise start.
        private static Vector3 PretendWindowHandMove(string shellName, int window, Vector3 roomOutward)
        {
            WindowFit fit;
            if (string.IsNullOrEmpty(shellName) || !WindowFitReader.TryGetWindowFit(shellName, window, out fit)) return Vector3.zero;
            Vector3 right = Vector3.Cross(Vector3.up, roomOutward).normalized;
            Vector3 move = right * (fit.RoomRightCentimeters * 0.01f) + Vector3.up * (fit.RoomUpCentimeters * 0.01f);
            if (fit.HasViewStart) move += roomOutward * (fit.ViewStartCentimeters * 0.01f);
            return move;
        }

        private static void AssignOutsideInViews(string instanceId)
        {
            string viewsShellName = s_OutsideInInstance != null && s_OutsideInInstance.Config != null ? s_OutsideInInstance.Config.ExteriorShellPrefabName : null;
            int count = s_OutsideInApertures.Count;
            for (int apertureIndex = 0; apertureIndex < count; apertureIndex++)
            {
                var pane = s_OutsideInApertures[apertureIndex];
                pane.ViewCenter = pane.Center; pane.ViewDelta = pane.Delta;
                if (pane.Paired && pane.Pretend) pane.ViewDelta += PretendWindowHandMove(viewsShellName, apertureIndex, pane.RoomOutward);
                pane.ViewWidth = pane.Width; pane.ViewHeight = pane.Height;
                pane.ViewFollows = -1;
                s_OutsideInApertures[apertureIndex] = pane;
            }

            string doubles = JoinDoubleWindows(count, viewsShellName);

            // The fit of each view to its room window. The room window's size is its GLASS as measured,
            // not a view widened to meet a neighbor at a bend.
            string fits = "";
            for (int apertureIndex = 0; apertureIndex < count; apertureIndex++)
            {
                var pane = s_OutsideInApertures[apertureIndex];
                pane.FitAcross = 1f; pane.FitUp = 1f;
                if (pane.Paired && !pane.Pretend && pane.ViewFollows < 0 && apertureIndex < s_OutsideInApertureOpenings.Count)
                {
                    var opening = s_OutsideInApertureOpenings[apertureIndex];
                    float roomWidth = opening.GlassWidth > 0.01f ? opening.GlassWidth : opening.Width;
                    float roomHeight = opening.GlassHeight > 0.01f ? opening.GlassHeight : opening.Height;
                    if (roomWidth > 0.01f && roomHeight > 0.01f && pane.ViewWidth > 0.01f && pane.ViewHeight > 0.01f)
                    {
                        pane.FitAcross = Mathf.Clamp(roomWidth / pane.ViewWidth, 0.5f, 2f);
                        pane.FitUp = Mathf.Clamp(roomHeight / pane.ViewHeight, 0.5f, 2f);
                        float startsAt = -Vector3.Dot(RoomPointBehindPane(opening, viewsShellName, apertureIndex) - opening.GlassCenter, opening.Outward);
                        fits += $"{apertureIndex}: {pane.FitAcross * 100f:F0}x{pane.FitUp * 100f:F0} @{startsAt * 100f:F1}  ";
                    }
                }
                // The room a little larger than the plain fit and the picture larger than the hole, so slanted views see the room's own frame instead of the dark backing.
                float roomSize = OutsideInViewZoom;
                BuildingWindowOverride sizeRow;
                if (BuildingWindowOverrides.TryGetBuildingWindowOverride(viewsShellName, out sizeRow) && !float.IsNaN(sizeRow.ViewRoomSizePercent))
                    roomSize *= sizeRow.ViewRoomSizePercent / 100f;
                pane.FitAcross *= roomSize; pane.FitUp *= roomSize;
                // The room stretched inside the hole by hand, where its window is a different shape
                // from the building's. See WindowFit.RoomTallerPercent.
                WindowFit stretch;
                if (WindowFitReader.TryGetWindowFit(viewsShellName, apertureIndex, out stretch))
                {
                    if (stretch.RoomWiderPercent > -90f) pane.FitAcross /= 1f + stretch.RoomWiderPercent / 100f;
                    if (stretch.RoomTallerPercent > -90f) pane.FitUp /= 1f + stretch.RoomTallerPercent / 100f;
                }
                if (pane.Paired && pane.ViewFollows < 0)
                {
                    pane.ViewWidth += 2f * OutsideInViewPastHole;
                    pane.ViewHeight += 2f * OutsideInViewPastHole;
                }
                s_OutsideInApertures[apertureIndex] = pane;
            }
            if (fits.Length > 0 && ModLogger.IsVerbose)
                ModLogger.Info($"[OUTSIDE-IN] {instanceId}: what each view would be scaled by for the room's window to fill the building's, percent across x up (the lever stands at {OutsideInViewFit * 100f:F0}% of that), and @ how many cm INSIDE the room's glass the view starts (negative = outside it; cut mode {OutsideInCutMode}: 0 as found, 1 at the room frame's outer face, 2 behind the frame): {fits}");

            if (doubles.Length > 0 && ModLogger.IsVerbose)
                ModLogger.Info($"[OUTSIDE-IN] {instanceId}: double windows share one view (window+its neighbor): {doubles}. One wide window in the room, two panes and a post between them outside.");
        }

        // Lets one view cover two building windows that share one wide room window.
        private static string JoinDoubleWindows(int count, string viewsShellName)
        {
            string doubles = "";
            for (int apertureIndex = 0; apertureIndex < count; apertureIndex++)
            {
                var pane = s_OutsideInApertures[apertureIndex];
                if (!pane.Paired || pane.Pretend || pane.ViewFollows >= 0 || apertureIndex >= s_OutsideInApertureInteriorSize.Count || apertureIndex >= s_OutsideInApertureOpenings.Count) continue;
                float roomWidth = s_OutsideInApertureInteriorSize[apertureIndex].x;
                if (roomWidth < pane.BaseWidth * DOUBLE_WINDOW_ROOM_WIDER_BY) continue;

                int partner = -1; float bestMiss = DOUBLE_WINDOW_WIDTH_AGREES_WITHIN;
                for (int otherApertureIndex = 0; otherApertureIndex < count; otherApertureIndex++)
                {
                    if (otherApertureIndex == apertureIndex) continue;
                    var other = s_OutsideInApertures[otherApertureIndex];
                    if ((other.Paired && !other.Pretend) || other.ViewFollows >= 0) continue;
                    if (Vector3.Dot(other.Outward, pane.Outward) < 0.999f) continue;
                    Vector3 between = other.BaseCenter - pane.BaseCenter;
                    if (Mathf.Abs(Vector3.Dot(between, pane.Outward)) > DOUBLE_WINDOW_SAME_PLANE) continue;
                    if (Mathf.Abs(Vector3.Dot(between, pane.Up)) > DOUBLE_WINDOW_SAME_PLANE) continue;
                    float spacing = Mathf.Abs(Vector3.Dot(between, pane.Right));
                    float miss = Mathf.Abs(spacing + (pane.BaseWidth + other.BaseWidth) * 0.5f - roomWidth);
                    if (miss >= bestMiss) continue;
                    bestMiss = miss; partner = otherApertureIndex;
                }
                if (partner < 0) continue;

                var follower = s_OutsideInApertures[partner];

                // The rectangle over both panes, as they are DRAWN (a hand-set fit included)...
                float acrossOther = Vector3.Dot(follower.Center - pane.Center, pane.Right);
                float left = Mathf.Min(-pane.Width * 0.5f, acrossOther - follower.Width * 0.5f);
                float right = Mathf.Max(pane.Width * 0.5f, acrossOther + follower.Width * 0.5f);
                pane.ViewCenter = pane.Center + pane.Right * ((left + right) * 0.5f);
                pane.ViewWidth = right - left;
                pane.ViewHeight = Mathf.Max(pane.Height, follower.Height);

                // ...and the slide that carries the middle of the two panes AS MEASURED onto the middle
                // of the room's window, which is what a single pane's Delta is for a single window.
                float baseAcrossOther = Vector3.Dot(follower.BaseCenter - pane.BaseCenter, pane.Right);
                float baseLeft = Mathf.Min(-pane.BaseWidth * 0.5f, baseAcrossOther - follower.BaseWidth * 0.5f);
                float baseRight = Mathf.Max(pane.BaseWidth * 0.5f, baseAcrossOther + follower.BaseWidth * 0.5f);
                Vector3 measuredMiddle = pane.BaseCenter + pane.Right * ((baseLeft + baseRight) * 0.5f);
                pane.ViewDelta = RoomPointBehindPane(s_OutsideInApertureOpenings[apertureIndex], viewsShellName, apertureIndex) - measuredMiddle;

                follower.ViewFollows = apertureIndex;
                s_OutsideInApertures[apertureIndex] = pane;
                s_OutsideInApertures[partner] = follower;
                doubles += (doubles.Length > 0 ? ", " : "") + apertureIndex + "+" + partner;
            }
            return doubles;
        }

        // ─── THE FROST OVERLAYS ───

        private static void BuildOutsideInFrostOverlays(SeamlessInteriorInstance instance)
        {
            ResetOutsideInFrostEntries();

            if (instance == null || instance.ExteriorShell == null || instance.MasterInterior == null) return;

            long stepStart = PerfProbe.Begin();
            Texture frostTexture = FindOutsideInFrostTexture(instance, out Vector2 frostScale, out Vector2 frostOffset);

            stepStart = PerfProbe.Step("frost-sheet-search", stepStart);
            Shader frostShader = OutsideInFrostTakesShadows ? FindOutsideInShadowedFrostShader() : null;
            bool shadowed = frostShader != null;
            if (!shadowed) frostShader = Shader.Find(OUTSIDE_IN_FROST_SHADER);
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
            var layoutVertices = new Vector3[s_OutsideInApertures.Count][];
            var layoutTextureCoordinates = new Vector2[s_OutsideInApertures.Count][];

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
            DestroyOutsideInFrostOverlays();
            s_OutsideInGlassRectangles.Clear();
            OutsideInBuildings.s_OutsideIn.FrostRectangles.Clear();
            for (int index = 0; index < s_OutsideInApertures.Count; index++)
            {
                OutsideInBuildings.s_OutsideIn.FrostRectangles.Add(Vector4.zero);
                s_OutsideInFrostOverlays.Add(null);
                // Until measured, the author's table is the best available answer.
                var tablePane = s_OutsideInApertures[index];
                s_OutsideInGlassRectangles.Add(new Vector4(-tablePane.Width * 0.5f, tablePane.Width * 0.5f, -tablePane.Height * 0.5f, tablePane.Height * 0.5f));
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
            s_OutsideInFrostMaterial = new Material(frostShader);
            s_OutsideInFrostMaterial.name = "SeamlessInteriors_FrostedPane";
            OutsideInBuildings.s_OutsideIn.FrostSheetSource = frostTexture;
            bool sheetReady;
            s_OutsideInFrostMaterial.mainTexture = OutsideInFrostSheetWithContrast(frostTexture, out sheetReady);
            // Not ready: the tick asks again until the full sheet has come.
            OutsideInBuildings.s_OutsideIn.FrostContrastApplied = sheetReady ? OutsideInFrostContrast : -1f;
            s_OutsideInFrostMaterial.mainTextureScale = frostScale;
            s_OutsideInFrostMaterial.mainTextureOffset = frostOffset;
            // The frost draws after the portal quad (2600) and after a view part way through a fade; the cut-out frost keeps its shader's own place because it writes depth.
            if (shadowed)
            {
                float brightness = Mathf.Clamp01(OutsideInFrostBrightness);
                s_OutsideInFrostMaterial.color = new Color(brightness, brightness, brightness, 1f);
                s_OutsideInFrostMaterial.SetFloat("_Cutoff", Mathf.Clamp01(OutsideInFrostCutoff));
                if (s_OutsideInGlassTintMaterial == null)
                {
                    var tintShader = Shader.Find("Sprites/Default");
                    if (tintShader != null)
                    {
                        s_OutsideInGlassTintMaterial = new Material(tintShader);
                        s_OutsideInGlassTintMaterial.name = "SeamlessInteriors_GlassTint";
                        // Over a view part way through a fade, which is drawn late (ViewFade.cs).
                        s_OutsideInGlassTintMaterial.renderQueue = ViewFade.WINDOW_VIEW_FADE_RENDER_QUEUE + 7;
                        s_OutsideInGlassTintMaterial.color = new Color(OutsideInGlassTintColor.r, OutsideInGlassTintColor.g, OutsideInGlassTintColor.b, Mathf.Clamp01(OutsideInGlassTint));
                    }
                }
            }
            else
            {
                float brightness = Mathf.Clamp01(OutsideInFrostBrightness);
                s_OutsideInFrostMaterial.renderQueue = ViewFade.WINDOW_VIEW_FADE_RENDER_QUEUE + 10;
                s_OutsideInFrostMaterial.color = new Color(brightness, brightness, brightness, Mathf.Clamp01(OutsideInFrostStrength));
            }
        }

        // Copies each paired window's glass triangles onto its pane and measures the glass.
        private static void CollectOutsideInFrostLayouts(SeamlessInteriorInstance instance, Vector3[] world, Vector2[] shellTextureCoordinates, int[] triangles, Vector3[][] layoutVertices, Vector2[][] layoutTextureCoordinates, List<Vector3> paneVertices, List<Vector2> paneTextureCoordinates)
        {
            for (int apertureIndex = 0; apertureIndex < s_OutsideInApertures.Count; apertureIndex++)
            {
                var pane = s_OutsideInApertures[apertureIndex];
                // A window left alone gets nothing of the mod's: its glass is never hidden in the first
                // place. See SplitLeftAloneGlass.
                if (!pane.Paired || WindowFitReader.IsLeftAloneAt(instance.Config.ExteriorShellPrefabName, apertureIndex)) continue;

                paneVertices.Clear();
                paneTextureCoordinates.Clear();
                Vector4 glassRectangle = Vector4.zero;
                bool glassMeasured = false;

                float halfWidth = pane.Width * 0.5f + OUTSIDE_IN_FROST_PANE_MARGIN;
                float halfHeight = pane.Height * 0.5f + OUTSIDE_IN_FROST_PANE_MARGIN;
                Vector3 lift = Vector3.zero;   // on the glass plane; ApplyOutsideInRecess moves the object

                for (int triangleStart = 0; triangleStart + 2 < triangles.Length; triangleStart += 3)
                {
                    Vector3 firstCorner = world[triangles[triangleStart]], secondCorner = world[triangles[triangleStart + 1]], thirdCorner = world[triangles[triangleStart + 2]];

                    // This window's, and facing out. The glass has an inner face too on some
                    // shells, and an overlay built from that would be drawn back to front.
                    Vector3 middle = (firstCorner + secondCorner + thirdCorner) / 3f - pane.Center;
                    if (Mathf.Abs(Vector3.Dot(middle, pane.Right)) > halfWidth) continue;
                    if (Mathf.Abs(Vector3.Dot(middle, pane.Up)) > halfHeight) continue;
                    if (Mathf.Abs(Vector3.Dot(middle, pane.Outward)) > OUTSIDE_IN_FROST_PANE_MARGIN) continue;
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
                if (glassMeasured) s_OutsideInGlassRectangles[apertureIndex] = glassRectangle;
                layoutVertices[apertureIndex] = paneVertices.ToArray();
                layoutTextureCoordinates[apertureIndex] = paneTextureCoordinates.ToArray();
            }
        }

        // Creates the hidden overlay object of every window with a layout and returns how many.
        private static int CreateOutsideInFrostObjects(SeamlessInteriorInstance instance, Vector3[][] layoutVertices, Vector2[][] layoutTextureCoordinates, List<Vector3> paneVertices, List<Vector2> paneTextureCoordinates, bool shadowed)
        {
            int built = 0;
            for (int apertureIndex = 0; apertureIndex < s_OutsideInApertures.Count; apertureIndex++)
            {
                if (layoutVertices[apertureIndex] == null) continue;
                var pane = s_OutsideInApertures[apertureIndex];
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
                overlayRenderer.sharedMaterial = s_OutsideInFrostMaterial;
                overlayRenderer.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
                overlayRenderer.receiveShadows = shadowed;
                overlayRenderer.enabled = false;

                if (shadowed && s_OutsideInGlassTintMaterial != null)
                {
                    // A child, so it goes where the frost goes and is destroyed with it.
                    var tintObject = new GameObject("SeamlessInteriors_GlassTint_" + apertureIndex);
                    tintObject.transform.SetParent(overlay.transform, false);
                    tintObject.transform.localPosition = -s_OutsideInApertures[apertureIndex].Outward * OUTSIDE_IN_GLASS_TINT_BEHIND_FROST;
                    tintObject.AddComponent<MeshFilter>().sharedMesh = mesh;
                    var tintRenderer = tintObject.AddComponent<MeshRenderer>();
                    tintRenderer.sharedMaterial = s_OutsideInGlassTintMaterial;
                    tintRenderer.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
                    tintRenderer.receiveShadows = false;
                    tintRenderer.enabled = false;
                }

                s_OutsideInFrostOverlays[apertureIndex] = overlay;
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
            int count = s_OutsideInApertures.Count;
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
                var from = s_OutsideInApertures[sourceIndex]; var targetAperture = s_OutsideInApertures[apertureIndex];
                Vector4 fromRectangle = s_OutsideInGlassRectangles[sourceIndex], toRectangle = s_OutsideInGlassRectangles[apertureIndex];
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
                var pane = s_OutsideInApertures[apertureIndex];
                if (!pane.Paired || pane.Pretend || apertureIndex >= s_OutsideInApertureOpenings.Count) continue;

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
                if (!TryGetRoomGlassTextureCoordinateRectangle(s_OutsideInApertureOpenings[apertureIndex], out roomTextureCoordinateRectangle)) continue;
                if (TextureCoordinateRectangleDistance(layoutTextureCoordinateRectangles[apertureIndex], roomTextureCoordinateRectangle) <= OUTSIDE_IN_FROST_BORROW_TEXTURE_COORDINATE_TOLERANCE) continue;   // wears it already

                float best = OUTSIDE_IN_FROST_BORROW_TEXTURE_COORDINATE_TOLERANCE;
                for (int sourceIndex = 0; sourceIndex < count; sourceIndex++)
                {
                    if (sourceIndex == apertureIndex || layoutVertices[sourceIndex] == null) continue;
                    var candidate = s_OutsideInApertures[sourceIndex];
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
                    var other = s_OutsideInApertures[otherIndex];
                    if (Mathf.Abs(other.BaseWidth - from.BaseWidth) > OUTSIDE_IN_FROST_BORROW_SIZE_TOLERANCE) continue;
                    if (Mathf.Abs(other.BaseHeight - from.BaseHeight) > OUTSIDE_IN_FROST_BORROW_SIZE_TOLERANCE) continue;
                    paneSources.Add(otherIndex);
                }

                var paneVerts = new List<Vector3>(6 * toPanes.Count);
                var paneTextureCoordinateList = new List<Vector2>(6 * toPanes.Count);
                for (int paneIndex = 0; paneIndex < toPanes.Count; paneIndex++)
                {
                    int paneSourceIndex = paneSources[paneIndex % paneSources.Count];
                    var fromPane = s_OutsideInApertures[paneSourceIndex];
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
            int first = s_OutsideInApertures.Count - row.ExtraShellGlassObjects.Length;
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

        // ─── THE RECESSED WINDOW ───

        // Deeper than any face the snow measures accept, the sill ledge included.
        private const float RECESS_NEAR_DEPTH = 1f;

        private static int s_OutsideInLiftedSnowCount;
        private static int s_OutsideInLiftedBarCount;

        private static void BuildOutsideInRecessObjects(SeamlessInteriorInstance instance)
        {
            BeginOutsideInRecessObjects();
            for (int apertureIndex = 0; apertureIndex < s_OutsideInApertures.Count; apertureIndex++)
                BuildOutsideInRecessWindow(instance, apertureIndex);
            ReportLiftedWindowSnow(instance);
        }

        // Clears the old recess objects and makes what every window of the building shares.
        private static void BeginOutsideInRecessObjects()
        {
            DestroyOutsideInRecessObjects();
            s_OutsideInLiftedSnowCount = 0;
            s_OutsideInLiftedBarCount = 0;

            Shader backingShader = Shader.Find("Unlit/Texture");
            if (backingShader != null)
            {
                s_OutsideInBackingMaterial = new Material(backingShader);
                s_OutsideInBackingMaterial.name = "SeamlessInteriors_WindowBacking";
                s_OutsideInBackingMaterial.hideFlags = HideFlags.DontUnloadUnusedAsset;
                EnsureOutsideInBackingTexture();
            }
        }

        // One window's backing and ledge snow; windows are built in order, each adding its own list entry.
        private static void BuildOutsideInRecessWindow(SeamlessInteriorInstance instance, int apertureIndex)
        {
            Vector3[] shellWorld; int[] shellTriangles;
            TryGetShellWorldMesh(instance, out shellWorld, out shellTriangles);

            long stepStart = PerfProbe.Begin();
            var pane = s_OutsideInApertures[apertureIndex];
            s_OutsideInBackings.Add(null);
            s_OutsideInLedgeDrifts.Add(null);
            s_OutsideInLedgeDriftBase.Add(null);

            BuildWindowBacking(instance, apertureIndex, pane);

            // The drift: a copy of each paired interior opening's snow slabs, carried from the interior's glass to the shell's with its standoff kept, which is why it needs the ledge.
            stepStart = PerfProbe.Step("recess-backing", stepStart);
            if (!pane.Paired || apertureIndex >= s_OutsideInApertureDrifts.Count || s_OutsideInApertureDrifts[apertureIndex] == null) return;

            Vector4 windowGlass = apertureIndex < s_OutsideInGlassRectangles.Count ? s_OutsideInGlassRectangles[apertureIndex]
                                : new Vector4(-pane.Width * 0.5f, pane.Width * 0.5f, -pane.Height * 0.5f, pane.Height * 0.5f);
            // The snow measures look only around this window; walking the whole shell for each took most of the frame.
            int[] nearTriangles = shellWorld != null ? WindowCoverOutside.TrianglesNearWindow(shellWorld, shellTriangles, pane, windowGlass, RECESS_NEAR_DEPTH) : null;

            if (!TryUseRoomSnowSlabs(apertureIndex, pane, windowGlass, shellWorld, nearTriangles, stepStart)) return;

            Vector3 interiorGlass = s_OutsideInApertureGlass[apertureIndex];
            Vector2 interiorSize = s_OutsideInApertureInteriorSize[apertureIndex];
            float scaleAcross = interiorSize.x > 0.01f ? pane.Width / interiorSize.x : 1f;
            float scaleUp = interiorSize.y > 0.01f ? pane.Height / interiorSize.y : 1f;
            Vector3 interiorSill = interiorGlass - pane.Up * (interiorSize.y * 0.5f);
            Vector3 shellSill = pane.Center - pane.Up * (pane.Height * 0.5f);

            var copies = new List<GameObject>();
            var bases = new List<Vector3>();
            var slabs = s_OutsideInApertureDrifts[apertureIndex];
            for (int deepIndex = 0; deepIndex < slabs.Count; deepIndex++)
            {
                var slab = slabs[deepIndex];
                if (slab == null) continue;

                CopyRoomSlabToShell(slab, out stepStart, apertureIndex, interiorSill, shellSill, pane, scaleAcross, scaleUp, out GameObject copy, out Renderer copyRenderer);

                FitDriftCopy(copyRenderer, windowGlass, copy, pane, ref stepStart, shellWorld, nearTriangles);

                FinishDriftCopy(ref stepStart, copy, instance, apertureIndex, pane, copies, bases);
            }
            s_OutsideInLedgeDrifts[apertureIndex] = copies;
            s_OutsideInLedgeDriftBase[apertureIndex] = bases;
        }

        // The sheet behind a window that keeps the world from showing through it.
        private static void BuildWindowBacking(SeamlessInteriorInstance instance, int apertureIndex, ShellAperture pane)
        {
            // Every window gets a backing, paired or not, except a window left alone, which keeps the building's own pane.
            if (s_OutsideInBackingMaterial != null && !WindowFitReader.IsLeftAloneAt(instance.Config.ExteriorShellPrefabName, apertureIndex))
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
                backingRenderer.sharedMaterial = s_OutsideInBackingMaterial;
                backingRenderer.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
                backingRenderer.receiveShadows = false;
                backing.SetActive(false);
                s_OutsideInBackings[apertureIndex] = backing;
            }
        }

        // True when the room has snow slabs to copy; otherwise builds the lifted snow instead.
        private static bool TryUseRoomSnowSlabs(int apertureIndex, ShellAperture pane, Vector4 windowGlass, Vector3[] shellWorld, int[] nearTriangles, long stepStart)
        {
            // A copy of an interior slab looks like a drift from outside only if it is mirrored front to back, seated on the sill and sized to the shell's pane; some rooms have no snow object (see WindowSnow.RoomToBuilding.cs).
            if (s_OutsideInApertureDrifts[apertureIndex].Count == 0)
            {
                if (pane.Pretend) return false;
                bool liftedBar;
                var lifted = RoomToBuildingSnow.BuildLiftedWindowSnow(apertureIndex, pane, windowGlass, shellWorld, nearTriangles, out liftedBar);
                PerfProbe.Step("recess-lifted-snow", stepStart);
                if (lifted == null) return false;
                s_OutsideInLedgeDrifts[apertureIndex] = new List<GameObject> { lifted };
                s_OutsideInLedgeDriftBase[apertureIndex] = new List<Vector3> { lifted.transform.position };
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
                float widthWanted = (glass.y - glass.x) + 2f * (OUTSIDE_IN_DRIFT_PAST_GLASS + Mathf.Max(OutsideInDriftOverlap, 0f));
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
                    copy.transform.position += pane.Outward * OUTSIDE_IN_DRIFT_LEGACY_OFFSET;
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
            if (IsDriftSillOnly(instance.Config.ExteriorShellPrefabName, apertureIndex)) CropLedgeDriftToSill(copy, pane);

            copy.SetActive(false);
            copies.Add(copy);
            bases.Add(copy.transform.position);
            PerfProbe.Step("recess-drift-finish", stepStart);
        }

        private static void ReportLiftedWindowSnow(SeamlessInteriorInstance instance)
        {
            if (s_OutsideInLiftedSnowCount > 0 && ModLogger.IsVerbose)
                ModLogger.Info($"[OUTSIDE-IN] {instance.Config.ResolvedInstanceId}: {s_OutsideInLiftedSnowCount} windows' snow was part of the frame's own mesh in the room and was lifted out of it and set on the outside ({s_OutsideInLiftedBarCount} of them with snow on the center bar too).");
        }

        // ─── THE BAR CAPS ───

        private static void BuildOutsideInBarCaps()
        {
            DestroyOutsideInBarCaps();

            // The shell's wall mesh in world space, read once for all its windows (cached by TryGetShellWorldMesh).
            Vector3[] shellWorld; int[] shellTriangles;
            TryGetShellWorldMesh(s_OutsideInInstance, out shellWorld, out shellTriangles);

            for (int apertureIndex = 0; apertureIndex < s_OutsideInApertures.Count; apertureIndex++)
            {
                s_OutsideInBarCaps.Add(null);
                s_OutsideInBarFront.Add(0f);
                if (!s_OutsideInApertures[apertureIndex].Paired || s_OutsideInApertures[apertureIndex].Pretend || apertureIndex >= s_OutsideInApertureOpenings.Count) continue;

                var opening = s_OutsideInApertureOpenings[apertureIndex];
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
                if (TryMeasureShellBar(s_OutsideInApertures[apertureIndex], shellTriangles, shellWorld, out shellLow, out shellHigh))
                {
                    // The bar itself is brought to the same heights, using a private copy of the frame mesh that is given back on return; the game's shared mesh is never written to.
                    float wantedLow = shellLow + OUTSIDE_IN_BAR_UNDERSIDE_OVER_SHELL;
                    float wantedHigh = shellHigh - OUTSIDE_IN_BAR_TOP_UNDER_SHELL;
                    if (wantedHigh - wantedLow > 0.01f)
                    {
                        ResizeInteriorBar(frame, opening, low, high, wantedLow, wantedHigh);
                        low = wantedLow;
                        high = wantedHigh;
                    }
                }

                CreateBarCap(opening, left, low, high, rightMost, apertureIndex, frameRenderer, front);
            }

            s_OutsideInBarCapsApplied = float.NaN;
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

            s_OutsideInBarCaps[apertureIndex] = cap;
            s_OutsideInBarFront[apertureIndex] = front;
        }

        // A room whose window frames are not shown from outside: a private copy of the named object's mesh loses the triangles inside a box round each paired window; the game's own mesh is given back on the way in.
        private const float ROOM_FRAME_HIDDEN_PAST_GLASS = 0.17f;
        private const float ROOM_FRAME_HIDDEN_DEPTH = 0.08f;

        private static void HideRoomFramesFromOutside()
        {
            if (s_OutsideInInstance == null || s_OutsideInInstance.Config == null || s_OutsideInInstance.MasterInterior == null) return;
            BuildingWindowOverride byHand;
            if (!BuildingWindowOverrides.TryGetBuildingWindowOverride(s_OutsideInInstance.Config.ExteriorShellPrefabName, out byHand)) return;
            if (string.IsNullOrEmpty(byHand.RoomFramesHiddenFromOutside)) return;

            MeshFilter frames = null;
            var filters = s_OutsideInInstance.MasterInterior.GetComponentsInChildren<MeshFilter>(true);
            for (int index = 0; index < filters.Length && frames == null; index++)
                if (filters[index] != null && filters[index].gameObject.name == byHand.RoomFramesHiddenFromOutside) frames = filters[index];

            string instanceId = s_OutsideInInstance.Config.ResolvedInstanceId;
            if (frames == null || frames.sharedMesh == null || !frames.sharedMesh.isReadable)
            {
                ModLogger.Warning($"[OUTSIDE-IN] {instanceId}: the room's window frames '{byHand.RoomFramesHiddenFromOutside}' {(frames == null ? "were not found" : "cannot be read")}; they stay in the view from outside.");
                return;
            }
            if (s_OutsideInResizedFrames.Contains(frames)) return;

            Mesh original = frames.sharedMesh;
            Vector3[] vertices = original.vertices;
            Transform framesTransform = frames.transform;
            var world = new Vector3[vertices.Length];
            for (int vertexIndex = 0; vertexIndex < vertices.Length; vertexIndex++) world[vertexIndex] = framesTransform.TransformPoint(vertices[vertexIndex]);

            var byWindow = new bool[vertices.Length];
            int windows = 0;
            for (int apertureIndex = 0; apertureIndex < s_OutsideInApertures.Count && apertureIndex < s_OutsideInApertureOpenings.Count; apertureIndex++)
            {
                if (!s_OutsideInApertures[apertureIndex].Paired || s_OutsideInApertures[apertureIndex].Pretend) continue;
                var opening = s_OutsideInApertureOpenings[apertureIndex];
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
            s_OutsideInResizedFrames.Add(frames);
            s_OutsideInResizedFrameOriginals.Add(original);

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
            if (s_OutsideInResizedFrames.Contains(frame)) return;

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
            s_OutsideInResizedFrames.Add(frame);
            s_OutsideInResizedFrameOriginals.Add(original);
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
        private static void ApplyOutsideInBarCaps()
        {
            float key = Mathf.Max(OutsideInWindowRecess, 0f);
            if (key == s_OutsideInBarCapsApplied) return;
            s_OutsideInBarCapsApplied = key;

            for (int apertureIndex = 0; apertureIndex < s_OutsideInBarCaps.Count; apertureIndex++)
            {
                var cap = s_OutsideInBarCaps[apertureIndex];
                if (cap == null || apertureIndex >= s_OutsideInApertureOpenings.Count) continue;
                var opening = s_OutsideInApertureOpenings[apertureIndex];

                float viewStart = Vector3.Dot(opening.PortalCenter - opening.GlassCenter, opening.Outward) - key;
                float depth = Mathf.Min(s_OutsideInBarFront[apertureIndex], viewStart - OUTSIDE_IN_BAR_CAP_INSIDE_VIEW);
                cap.transform.position = opening.GlassCenter + opening.Outward * depth;
            }
        }

        private static void DestroyOutsideInBarCaps()
        {
            for (int index = 0; index < s_OutsideInBarCaps.Count; index++)
            {
                var cap = s_OutsideInBarCaps[index];
                if (cap == null) continue;
                var filter = cap.GetComponent<MeshFilter>();
                if (filter != null && filter.sharedMesh != null) Object.Destroy(filter.sharedMesh);
                Object.Destroy(cap);
            }
            s_OutsideInBarCaps.Clear();
            s_OutsideInBarFront.Clear();

            // Each frame gets the game's own mesh back, so from inside the room nothing has changed.
            for (int index = 0; index < s_OutsideInResizedFrames.Count && index < s_OutsideInResizedFrameOriginals.Count; index++)
            {
                var frame = s_OutsideInResizedFrames[index];
                if (frame == null) continue;
                Mesh copy = frame.sharedMesh;
                frame.sharedMesh = s_OutsideInResizedFrameOriginals[index];
                if (copy != null && copy != s_OutsideInResizedFrameOriginals[index]) Object.Destroy(copy);
            }
            s_OutsideInResizedFrames.Clear();
            s_OutsideInResizedFrameOriginals.Clear();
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

        private static bool TryGetShellTilt(SeamlessInteriorInstance instance, out Quaternion tilt, out float degrees)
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
                    if (materials[deepIndex] != null && (materials[deepIndex] == s_OutsideInHiddenPaneMaterial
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
        private static Vector3 CarryEyeIntoRoom(ShellAperture pane, Vector3 eye)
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
                    if (materials[deepIndex] != null && (materials[deepIndex] == s_OutsideInHiddenPaneMaterial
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
        private static void ApplyOutsideInRecess(SeamlessInteriorInstance instance)
        {
            float recess = Mathf.Max(OutsideInWindowRecess, 0f);
            float driftOffset = OutsideInDriftOffset;
            // The overlap changes the drifts' SIZE, not just where they stand, so they are rebuilt.
            // Eight small copies, and only on the frames the dial is being dragged.
            float driftOverlap = OutsideInDriftOverlap;
            if (driftOverlap != s_OutsideInAppliedDriftOverlap)
            {
                bool first = float.IsNaN(s_OutsideInAppliedDriftOverlap);
                s_OutsideInAppliedDriftOverlap = driftOverlap;
                if (!first) { BuildOutsideInRecessObjects(instance); s_OutsideInAppliedRecess = -1f; }
            }

            if (recess == s_OutsideInAppliedRecess && driftOffset == s_OutsideInAppliedDriftOffset) return;
            s_OutsideInAppliedRecess = recess;
            s_OutsideInAppliedDriftOffset = driftOffset;

            // The shell's painted panes stay hidden for as long as outside-in holds the building,
            // whatever the slider says, including zero. One path, no special case.
            if (!s_OutsideInShellPanesHidden) HideShellPanes(instance);

            for (int apertureIndex = 0; apertureIndex < s_OutsideInApertures.Count; apertureIndex++)
            {
                Vector3 outward = s_OutsideInApertures[apertureIndex].Outward;

                if (apertureIndex < s_OutsideInBackings.Count && s_OutsideInBackings[apertureIndex] != null)
                {
                    s_OutsideInBackings[apertureIndex].transform.position = -outward * (recess - s_OutsideInApertures[apertureIndex].Toward + OUTSIDE_IN_BACKING_BEHIND_QUAD);
                    bool backingOn = OutsideInBuildings.s_OutsideIn.CamerasOn && OutsideInBuildings.s_OutsideIn.Level >= 1f;
                    if (s_OutsideInBackings[apertureIndex].activeSelf != backingOn) s_OutsideInBackings[apertureIndex].SetActive(backingOn);
                }

                // A FIXED gap in front of the portal. This is the constant the stack is built round.
                if (apertureIndex < s_OutsideInFrostOverlays.Count && s_OutsideInFrostOverlays[apertureIndex] != null)
                    s_OutsideInFrostOverlays[apertureIndex].transform.position = -outward * (recess - s_OutsideInApertures[apertureIndex].Toward - OUTSIDE_IN_FROST_PROUD_OF_QUAD);

                if (apertureIndex < s_OutsideInLedgeDrifts.Count && s_OutsideInLedgeDrifts[apertureIndex] != null)
                    for (int deepIndex = 0; deepIndex < s_OutsideInLedgeDrifts[apertureIndex].Count; deepIndex++)
                        if (s_OutsideInLedgeDrifts[apertureIndex][deepIndex] != null)
                            s_OutsideInLedgeDrifts[apertureIndex][deepIndex].transform.position = s_OutsideInLedgeDriftBase[apertureIndex][deepIndex] - outward * (recess - driftOffset);
            }
        }

        private static void HideShellPanes(SeamlessInteriorInstance instance)
        {
            if (s_OutsideInShellPanesHidden || instance == null || instance.ExteriorShell == null) return;

            Shader shader = Shader.Find(OUTSIDE_IN_FROST_SHADER);
            if (shader == null) return;

            // Fully transparent. There is no way to switch off one submesh of a renderer, and the
            // panes share theirs with the walls, the door and the roof.
            s_OutsideInHiddenPaneMaterial = new Material(shader);
            s_OutsideInHiddenPaneMaterial.name = "SeamlessInteriors_HiddenPane";
            s_OutsideInHiddenPaneMaterial.color = new Color(0f, 0f, 0f, 0f);

            string shellName = instance.Config != null ? instance.Config.ExteriorShellPrefabName : null;
            bool anyLeftAlone = false;
            for (int apertureIndex = 0; apertureIndex < s_OutsideInApertures.Count && !anyLeftAlone; apertureIndex++) anyLeftAlone = WindowFitReader.IsLeftAloneAt(shellName, apertureIndex);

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
                    swapped[deepIndex] = s_OutsideInHiddenPaneMaterial;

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

                s_OutsideInPaneRenderers.Add(renderer);
                s_OutsideInPaneSavedMaterials.Add(current);
                OutsideInBuildings.s_OutsideIn.PaneSavedMeshes.Add(savedMesh);
                OutsideInBuildings.s_OutsideIn.PaneSplitMeshes.Add(splitMesh);
                renderer.sharedMaterials = swapped;
            }
            s_OutsideInShellPanesHidden = true;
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
                for (int apertureIndex = 0; apertureIndex < s_OutsideInApertures.Count && !left; apertureIndex++)
                {
                    if (!WindowFitReader.IsLeftAloneAt(shellName, apertureIndex)) continue;
                    var pane = s_OutsideInApertures[apertureIndex];
                    Vector3 fromCenter = middle - pane.BaseCenter;
                    left = Mathf.Abs(Vector3.Dot(fromCenter, pane.Right)) <= pane.BaseWidth * 0.5f + OUTSIDE_IN_FROST_PANE_MARGIN
                        && Mathf.Abs(Vector3.Dot(fromCenter, pane.Up)) <= pane.BaseHeight * 0.5f + OUTSIDE_IN_FROST_PANE_MARGIN
                        && Mathf.Abs(Vector3.Dot(fromCenter, pane.Outward)) <= OUTSIDE_IN_FROST_PANE_MARGIN;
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

        private static void RestoreShellPanes()
        {
            for (int index = 0; index < s_OutsideInPaneRenderers.Count && index < s_OutsideInPaneSavedMaterials.Count; index++)
            {
                var renderer = s_OutsideInPaneRenderers[index];
                if (renderer == null) continue;
                try
                {
                    // The building's own mesh first, so its materials go back onto the submeshes they belong to.
                    if (index < OutsideInBuildings.s_OutsideIn.PaneSavedMeshes.Count && OutsideInBuildings.s_OutsideIn.PaneSavedMeshes[index] != null)
                    {
                        var filter = renderer.GetComponent<MeshFilter>();
                        if (filter != null) filter.sharedMesh = OutsideInBuildings.s_OutsideIn.PaneSavedMeshes[index];
                    }
                    renderer.sharedMaterials = s_OutsideInPaneSavedMaterials[index];
                }
                catch (System.Exception exception) { ModLogger.ErrorOnce("[OUTSIDE-IN] A building's painted window pane could not be restored", exception); }
            }
            for (int index = 0; index < OutsideInBuildings.s_OutsideIn.PaneSplitMeshes.Count; index++)
                if (OutsideInBuildings.s_OutsideIn.PaneSplitMeshes[index] != null) Object.Destroy(OutsideInBuildings.s_OutsideIn.PaneSplitMeshes[index]);
            s_OutsideInPaneRenderers.Clear();
            s_OutsideInPaneSavedMaterials.Clear();
            OutsideInBuildings.s_OutsideIn.PaneSavedMeshes.Clear();
            OutsideInBuildings.s_OutsideIn.PaneSplitMeshes.Clear();
            s_OutsideInShellPanesHidden = false;
            OutsideInBuildings.s_OutsideIn.GlassShownPastRange = false;

            if (s_OutsideInHiddenPaneMaterial != null) Object.Destroy(s_OutsideInHiddenPaneMaterial);
            s_OutsideInHiddenPaneMaterial = null;
        }

        private static void DestroyOutsideInRecessObjects()
        {
            for (int index = 0; index < s_OutsideInBackings.Count; index++)
            {
                var backing = s_OutsideInBackings[index];
                if (backing == null) continue;
                var filter = backing.GetComponent<MeshFilter>();
                if (filter != null && filter.sharedMesh != null) Object.Destroy(filter.sharedMesh);
                Object.Destroy(backing);
            }
            s_OutsideInBackings.Clear();

            for (int index = 0; index < s_OutsideInLedgeDrifts.Count; index++)
                if (s_OutsideInLedgeDrifts[index] != null)
                    for (int deepIndex = 0; deepIndex < s_OutsideInLedgeDrifts[index].Count; deepIndex++)
                    {
                        var drift = s_OutsideInLedgeDrifts[index][deepIndex];
                        if (drift == null) continue;
                        // A cropped copy owns its mesh; an uncropped one shares the room's.
                        var filter = drift.GetComponentInChildren<MeshFilter>(true);
                        if (filter != null && filter.sharedMesh != null && filter.sharedMesh.name.EndsWith(LEDGE_DRIFT_SILL_ONLY_SUFFIX, System.StringComparison.Ordinal))
                            Object.Destroy(filter.sharedMesh);
                        Object.Destroy(drift);
                    }
            s_OutsideInLedgeDrifts.Clear();
            s_OutsideInLedgeDriftBase.Clear();

            if (s_OutsideInBackingMaterial != null) Object.Destroy(s_OutsideInBackingMaterial);
            s_OutsideInBackingMaterial = null;
            if (s_OutsideInBackingTexture != null) Object.Destroy(s_OutsideInBackingTexture);
            s_OutsideInBackingTexture = null;
        }

        // Snow by hand: a room copy cut to its sill and the game's own drift copied, each asked for building by building in s_BuildingWindowOverrides.

        private const string LEDGE_DRIFT_SILL_ONLY_SUFFIX = "_SillOnly";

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

        private static bool IsDriftSillOnly(string shellName, int window)
        {
            BuildingWindowOverride row;
            if (!BuildingWindowOverrides.TryGetBuildingWindowOverride(shellName, out row) || row.DriftSillOnly == null) return false;
            return System.Array.IndexOf(row.DriftSillOnly, window) >= 0;
        }

        // Keeps the triangles in the lower quarter of the window and drops the rest (the snow on a bar the building's window does not have); the copy gets its own mesh.
        private static void CropLedgeDriftToSill(GameObject copy, ShellAperture pane)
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

        private static void DestroyOutsideInFrostOverlays()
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
            RestoreShellPanes();
            DestroyOutsideInRecessObjects();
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

        private static void UpdateOutsideInRoomWindowSides(Vector3 eye)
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
                bool fromBehind = !fitted && Vector3.Dot(CarryEyeIntoRoom(s_OutsideInApertures[apertureIndex], eye) - opening.GlassCenter, opening.Outward) > 0f;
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
                if (s_OutsideInApertureDrifts[index] != null) WindowPortals.SetRenderersEnabled(s_OutsideInApertureDrifts[index], true);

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

            if (lastHeldRoom) { DestroyOutsideInSlots(); ViewFade.DestroyOutsideInFadeMaterials(); }
            DestroyOutsideInBarCaps();
            s_OutsideInBorrowed = false;
        }
    }
}
