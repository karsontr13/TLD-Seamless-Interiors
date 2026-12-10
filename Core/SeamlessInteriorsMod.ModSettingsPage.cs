using MelonLoader;
using System.Runtime.CompilerServices;
using UnityEngine;

namespace SeamlessInteriors
{
    public partial class SeamlessInteriorsMod
    {
        // The in-game settings page (ModSettings): MelonPreferences stays the only store, only player-facing options are shown, and the library is optional.

        public static bool IsModSettingsLoaded()
        {
            foreach (var assembly in System.AppDomain.CurrentDomain.GetAssemblies())
                if (assembly.GetName().Name == "ModSettings") return true;
            return false;
        }

        private static void TryRegisterSettingsPage()
        {
            if (!IsModSettingsLoaded())
            {
                ModLogger.Info("[SETTINGS] ModSettings is not installed; the settings stay in MelonPreferences.cfg.");
                return;
            }
            try { RegisterSettingsPage(); }
            catch (System.Exception exception)
            {
                ModLogger.Warning($"[SETTINGS] The settings page could not be added: {exception.Message}");
            }
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void RegisterSettingsPage()
        {
            var page = new SettingsPage();
            page.CopyFromPreferences();
            page.AddToModSettings("Seamless Interiors");
            s_SettingsPage = page;
            ModLogger.Info("[SETTINGS] Settings page added (Options > Mod Settings).");
        }

        private static object s_SettingsPage;

        // Called where an entry may have changed behind the page (F7, F8, a scene load), so the page
        // shows the live value the next time it opens. Cheap: a handful of field copies.
        private static void RefreshSettingsPage()
        {
            if (s_SettingsPage == null) return;
            try { RefreshSettingsPageNow(); } catch (System.Exception exception) { ModLogger.ErrorOnce("[SETTINGS] RefreshSettingsPageNow failed", exception); }
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void RefreshSettingsPageNow()
        {
            ((SettingsPage)s_SettingsPage).CopyFromPreferences();
        }

        // Choice labels match an enum by position, so the order here is the order in the file.
        // The values are the integers InteriorLightingMode already stores.
        internal enum LightingChoice { OutdoorLighting = 0, DarkAtmosphere = 1 }

        internal class SettingsPage : ModSettings.ModSettingsBase
        {
            [ModSettings.Section("Doors")]
            [ModSettings.Name("Fade doors through black")]
            [ModSettings.Description("A door fades the screen to black and back, about three quarters of a second in all, instead of cutting straight to the other side.")]
            public bool DoorFade = true;

            [ModSettings.Name("Interior lighting")]
            [ModSettings.Description("Outdoor Lighting: rooms are lit to match the world outside. Dark Atmosphere: the game's original indoor mood. Takes effect at the next region load (F8 also switches it).")]
            [ModSettings.Choice(new string[] { "Outdoor Lighting", "Dark Atmosphere" })]
            public LightingChoice InteriorLighting = LightingChoice.OutdoorLighting;

            [ModSettings.Section("Building interiors")]
            [ModSettings.Name("Interior build distance (m)")]
            [ModSettings.Description("A building's interior is built once you are this close to it, and its windows show the real room from then on. Raise it on a strong PC to have buildings ready earlier, at the cost of a longer loading screen and more memory. 0: only when you use its door.")]
            [ModSettings.Slider(MINIMUM_BUILD_RANGE, MAXIMUM_BUILD_RANGE, BUILD_RANGE_SLIDER_STEPS, NumberFormat = "{0:F0}")]
            public float InteriorBuildDistance = DEFAULT_BUILD_RANGE;

            [ModSettings.Section("Windows")]
            [ModSettings.Name("See through windows")]
            [ModSettings.Description("Windows show the real world outside, and the real room from outside, instead of painted backdrops. Off is the cheapest setting on a slow machine.")]
            public bool SeeThroughWindows = true;

            [ModSettings.Name("Clean windows by hand")]
            [ModSettings.Description("Look at a frosted window up close and hold the interact button to scrape it clear. A cleaned window is clean from inside and outside, and is kept with your save.")]
            public bool CleanWindowsByHand = true;

            [ModSettings.Name("Openable windows")]
            [ModSettings.Description("Hold the interact button on a window that opens to open or shut it: cold air and wind come in, and you can shoot or throw through it. Off: every window stays shut, as in the base game.")]
            public bool OpenableWindows = true;

            [ModSettings.Name("Breakable glass")]
            [ModSettings.Description("Stones, torches, flares, arrows and bullets break the glass of closed windows; broken glass lets the cold in until it is replaced. Off: glass stops whatever hits it, and windows already broken stay as they are.")]
            public bool BreakableGlass = true;

            [ModSettings.Name("Door window cleaning key")]
            [ModSettings.Description("A door's window cannot be cleaned while the door takes the interact button. This key switches the doors with a window to cleaning; press it again to use the doors.")]
            public KeyCode DoorWindowCleanKey = KeyCode.Z;

            [ModSettings.Name("Window glass key")]
            [ModSettings.Description("Hold this key at a room window: with a prybar or a knife it takes out whole glass, with Window Glass in your pack it mends a broken window. None turns it off.")]
            public KeyCode WindowGlassKey = KeyCode.X;

            [ModSettings.Name("Frost and snow build up")]
            [ModSettings.Description("On: frost slowly grows back over a cleaned window and snow piles up against the glass while it snows. Off: windows look as in the base game until cleaned, and a cleaned window frosts over again all at once.")]
            public bool FrostAndSnowBuildUp = true;

            [ModSettings.Name("Windows frost over again after (hours)")]
            [ModSettings.Description("Game hours until a cleaned window frosts over again. A fire burning in the building holds the count at zero. Heavy snow and blizzards shorten it. 0: a cleaned window stays clean for ever.")]
            [ModSettings.Slider(0f, 240f, 21, NumberFormat = "{0:F0}")]
            public float WindowFrostReturnsAfter = 48f;

            [ModSettings.Name("Windows start clean")]
            [ModSettings.Description("Off, as in the base game: windows start frosted with snow in their frames. On: every window you have not touched starts clean.")]
            public bool WindowsStartClean = false;

            [ModSettings.Name("Snow in window frames")]
            [ModSettings.Description("Show the drift of snow sitting in a frosted window's frame, from both sides.")]
            public bool SnowInWindowFrames = true;

            [ModSettings.Section("Window performance")]
            [ModSettings.Name("Window view sharpness")]
            [ModSettings.Description("Resolution of the view through a window, as a fraction of the screen's. Lower it to win back frame rate.")]
            [ModSettings.Slider(0.25f, 1f, 16, NumberFormat = "{0:F2}")]
            public float WindowViewSharpness = 1f;

            [ModSettings.Name("Windows drawn at once")]
            [ModSettings.Description("The most windows that may show a real view in the same frame, nearest and largest first. Only windows you can see are drawn. A building with more windows in sight than this fades them in and out as you move. Fewer is cheaper.")]
            [ModSettings.Slider(1f, 16f)]
            public int WindowsDrawnAtOnce = 10;

            [ModSettings.Name("Rooms seen from outside within (m)")]
            [ModSettings.Description("How near a building must be before its windows show the real room. Past this a window keeps its frost and dark glass.")]
            [ModSettings.Slider(20f, 200f, 37, NumberFormat = "{0:F0}")]
            public float RoomsSeenWithin = 100f;

            [ModSettings.Name("Rooms kept ready")]
            [ModSettings.Description("How many nearby buildings keep their rooms ready to be seen through their windows at once. Fewer is cheaper.")]
            [ModSettings.Slider(1f, 6f)]
            public int RoomsKeptReady = 3;

            [ModSettings.Section("Window glow")]
            [ModSettings.Name("Window glow at night")]
            [ModSettings.Description("While a fire burns inside, the windows glow warm orange from dusk to dawn.")]
            public bool WindowGlow = true;

            [ModSettings.Name("Glow flicker")]
            [ModSettings.Description("A very slight firelight flicker in the glow.")]
            public bool GlowFlicker = true;

            [ModSettings.Name("Glow strength")]
            [ModSettings.Slider(0f, 2f, 21, NumberFormat = "{0:F1}")]
            public float GlowStrength = 1f;

            [ModSettings.Name("Glow on the ground")]
            [ModSettings.Description("Lit windows also throw a soft orange light onto the snow in front of them.")]
            public bool GroundGlow = true;

            [ModSettings.Name("Ground glow strength")]
            [ModSettings.Slider(0f, 2f, 21, NumberFormat = "{0:F1}")]
            public float GroundGlowStrength = 1f;

            [ModSettings.Section("Atmosphere")]
            [ModSettings.Name("Chimney smoke")]
            [ModSettings.Description("Smoke rises from a building's chimney while a stove or fireplace burns inside it.")]
            public bool ChimneySmoke = true;

            [ModSettings.Name("Moonlight indoors")]
            [ModSettings.Description("How bright the moonlight falling in through the windows is inside a building, as a share of its strength outside. The view out of the window keeps the full moonlight.")]
            [ModSettings.Slider(0f, 1f, 21, NumberFormat = "{0:F2}")]
            public float MoonlightIndoors = DEFAULT_INDOOR_MOONLIGHT_SHARE;

            [ModSettings.Section("Uninstall")]
            [ModSettings.Name("Prepare the save for uninstall")]
            [ModSettings.Description("Set to Yes and confirm while playing: every building of this mod, in every region, is saved the way the base game keeps its interiors, so your things are still there if you remove the mod. Then quit. Keep a copy of your save first.")]
            public bool PrepareForUninstall = false;

            [ModSettings.Section("Troubleshooting")]
            [ModSettings.Name("Verbose logging")]
            [ModSettings.Description("Writes a log line per object during save and load. Costs frame time; on only when reporting a problem (F7).")]
            public bool VerboseLogging = false;

            [ModSettings.Name("Performance report")]
            [ModSettings.Description("Writes a performance summary to the log every 5 seconds. Turn on when reporting frame drops.")]
            public bool PerformanceReport = false;

            // Slider ranges are checked when the page is added, so an out-of-range value in the file is shown clamped and written back clamped only on confirm.
            internal void CopyFromPreferences()
            {
                DoorFade = s_PrefDoorFade?.Value ?? true;
                InteriorLighting = (s_PrefInteriorLightingMode?.Value ?? 0) == 1 ? LightingChoice.DarkAtmosphere : LightingChoice.OutdoorLighting;
                InteriorBuildDistance = OnDemandBuildRange;
                SeeThroughWindows = s_PrefEnableWindowPortals?.Value ?? true;
                CleanWindowsByHand = s_PrefCleanWindowsByHand?.Value ?? true;
                OpenableWindows = s_PrefOpenableWindows?.Value ?? true;
                BreakableGlass = s_PrefBreakableGlass?.Value ?? true;
                DoorWindowCleanKey = s_PrefDoorWindowCleanKey?.Value ?? KeyCode.Z;
                WindowGlassKey = s_PrefWindowGlassKey?.Value ?? KeyCode.X;
                FrostAndSnowBuildUp = s_PrefWindowFrostSnowBuildUp?.Value ?? true;
                WindowFrostReturnsAfter = Mathf.Clamp(s_PrefWindowFrostReturnHours?.Value ?? 48f, 0f, 240f);
                WindowsStartClean = s_PrefClearWindowPanes?.Value ?? false;
                SnowInWindowFrames = s_PrefInsideOutShowSnowSlab?.Value ?? true;
                WindowViewSharpness = Mathf.Clamp(s_PrefWindowPortalResolutionScale?.Value ?? 1f, 0.25f, 1f);
                WindowsDrawnAtOnce = Mathf.Clamp(s_PrefWindowPortalLimit?.Value ?? 10, 1, 16);
                RoomsSeenWithin = Mathf.Clamp(s_PrefOutsideInPortalRange?.Value ?? 100f, 20f, 200f);
                RoomsKeptReady = Mathf.Clamp(s_PrefOutsideInMaxHeldRooms?.Value ?? 3, 1, 6);
                WindowGlow = s_PrefEnableWindowGlow?.Value ?? true;
                GlowFlicker = s_PrefWindowGlowFlicker?.Value ?? true;
                GlowStrength = Mathf.Clamp(s_PrefWindowGlowStrength?.Value ?? 1f, 0f, 2f);
                GroundGlow = s_PrefEnableWindowGroundGlow?.Value ?? true;
                GroundGlowStrength = Mathf.Clamp(s_PrefWindowGroundGlowStrength?.Value ?? 1f, 0f, 2f);
                ChimneySmoke = s_PrefEnableChimneySmoke?.Value ?? true;
                MoonlightIndoors = IndoorMoonlightShare;
                VerboseLogging = s_DebugBounds;
                PerformanceReport = PerfProbe.On;
                RefreshGUI();
            }

            protected override void OnConfirm()
            {
                Set(s_PrefDoorFade, DoorFade);
                Set(s_PrefInteriorLightingMode, InteriorLighting == LightingChoice.DarkAtmosphere ? 1 : 0);
                Set(s_PrefInteriorBuildRange, InteriorBuildDistance);
                Set(s_PrefEnableWindowPortals, SeeThroughWindows);
                Set(s_PrefCleanWindowsByHand, CleanWindowsByHand);
                Set(s_PrefOpenableWindows, OpenableWindows);
                Set(s_PrefBreakableGlass, BreakableGlass);
                Set(s_PrefDoorWindowCleanKey, DoorWindowCleanKey);
                Set(s_PrefWindowGlassKey, WindowGlassKey);
                if (s_PrefWindowFrostSnowBuildUp != null && s_PrefWindowFrostSnowBuildUp.Value != FrostAndSnowBuildUp) MarkWindowCoverDirty();
                Set(s_PrefWindowFrostSnowBuildUp, FrostAndSnowBuildUp);
                Set(s_PrefWindowFrostReturnHours, WindowFrostReturnsAfter);
                Set(s_PrefClearWindowPanes, WindowsStartClean);
                Set(s_PrefInsideOutShowSnowSlab, SnowInWindowFrames);
                Set(s_PrefWindowPortalResolutionScale, WindowViewSharpness);
                // The cameras for the views into rooms are made once at this size, so a changed limit makes them again on the next frame that needs them.
                bool limitChanged = s_PrefWindowPortalLimit != null && s_PrefWindowPortalLimit.Value != WindowsDrawnAtOnce;
                Set(s_PrefWindowPortalLimit, WindowsDrawnAtOnce);
                if (limitChanged) { DestroyOutsideInSlots(); DestroyOutsideInFadeMaterials(); }
                Set(s_PrefOutsideInPortalRange, RoomsSeenWithin);
                Set(s_PrefOutsideInMaxHeldRooms, RoomsKeptReady);
                Set(s_PrefEnableWindowGlow, WindowGlow);
                Set(s_PrefWindowGlowFlicker, GlowFlicker);
                Set(s_PrefWindowGlowStrength, GlowStrength);
                Set(s_PrefEnableWindowGroundGlow, GroundGlow);
                Set(s_PrefWindowGroundGlowStrength, GroundGlowStrength);
                Set(s_PrefEnableChimneySmoke, ChimneySmoke);
                Set(s_PrefIndoorMoonlightShare, MoonlightIndoors);

                // These two are held outside their entries while the game runs (F7, Shift+F6).
                s_DebugBounds = VerboseLogging;
                Set(s_PrefVerboseLogging, VerboseLogging);
                if (PerfProbe.On != PerformanceReport) PerfProbe.SetEnabled(PerformanceReport, false);
                Set(s_PrefEnablePerfProbe, PerformanceReport);

                MelonPreferences.Save();
                ModLogger.Info("[SETTINGS] Saved from the settings page.");

                // A one-off action, not a setting: it runs once and the switch goes back.
                if (PrepareForUninstall)
                {
                    PrepareForUninstall = false;
                    RefreshGUI();
                    RequestVanillaExport();
                }
            }

            private static void Set<T>(MelonPreferences_Entry<T> entry, T value)
            {
                if (entry != null && !Equals(entry.Value, value)) entry.Value = value;
            }
        }
    }
}
