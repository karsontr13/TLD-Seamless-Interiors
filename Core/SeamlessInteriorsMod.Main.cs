using Il2Cpp;
using MelonLoader;
using System.Collections;
using System.Collections.Generic;
using UnityEngine;

[assembly: MelonInfo(typeof(SeamlessInteriors.SeamlessInteriorsMod), "SeamlessInteriors", "2.6.0", "Hamsi Buglama")]
[assembly: MelonGame("Hinterland", "TheLongDark")]
// The in-game settings page needs ModSettings; without it the mod runs on its preferences file alone.
[assembly: MelonOptionalDependencies("ModSettings")]
[assembly: MelonAdditionalDependencies("ComplexLogger", "ModData")]

namespace SeamlessInteriors
{
    public partial class SeamlessInteriorsMod : MelonMod
    {
        // Interior lighting mode option: 0 = Outdoor (lit by the outside world, the default), 1 = Dark Atmosphere (the original dark interior).
        private static MelonPreferences_Category s_PrefCategory;
        internal static MelonPreferences_Entry<int> s_PrefInteriorLightingMode;

        // Whether the clone scene's initial loot roll (RandomSpawnObject) is performed; can be turned off for troubleshooting.
        private static MelonPreferences_Entry<bool> s_PrefEnableInitialLootRoll;

        public static bool IsInitialLootRollEnabled => s_PrefEnableInitialLootRoll?.Value ?? true;

        // Gear save filter: keeps container contents, looted items and eliminated loot candidates out of the gear JSON; can be turned off for troubleshooting.
        private static MelonPreferences_Entry<bool> s_PrefEnableGearSaveFilter;

        public static bool IsGearSaveFilterEnabled => s_PrefEnableGearSaveFilter?.Value ?? true;

        // Whether a save made before the mod was installed has its interior history imported (once per building per save; see LegacyImport.cs).
        private static MelonPreferences_Entry<bool> s_PrefEnableLegacySaveImport;

        public static bool IsLegacySaveImportEnabled => s_PrefEnableLegacySaveImport?.Value ?? true;

        // Whether the mod checks that the data on disk belongs to the playthrough that is loaded (see SaveIdentity.cs).
        private static MelonPreferences_Entry<bool> s_PrefEnableSaveIdentityGuard;

        public static bool IsSaveIdentityGuardEnabled => s_PrefEnableSaveIdentityGuard?.Value ?? true;

        // Whether the mod's own files for a save are removed when that save is deleted (see SaveDeletion.cs).
        private static MelonPreferences_Entry<bool> s_PrefDeleteDataWithSave;

        public static bool IsDeleteDataWithSaveEnabled => s_PrefDeleteDataWithSave?.Value ?? true;

        // Whether a building's contents are restored only when the player comes near (see Hydration.cs).
        private static MelonPreferences_Entry<bool> s_PrefEnableLazyInteriorContent;

        public static bool IsLazyContentEnabled => !MultiplayerCompat.IsInstalled && (s_PrefEnableLazyInteriorContent?.Value ?? true);

        // Whether the loading screen opens once the player's own and nearby buildings are built, the far ones finishing behind it.
        private static MelonPreferences_Entry<bool> s_PrefEarlyScreenRelease;

        public static bool IsEarlyScreenReleaseEnabled => !MultiplayerCompat.IsInstalled && (s_PrefEarlyScreenRelease?.Value ?? true);

        // Whether only the buildings near the player are built, the others as the player comes near them.
        private static MelonPreferences_Entry<bool> s_PrefBuildNearbyInteriorsOnly;

        public static bool IsOnDemandBuildEnabled => !MultiplayerCompat.IsInstalled && (s_PrefBuildNearbyInteriorsOnly?.Value ?? true);

        // How close the player comes before a building is built, in metres.
        internal static MelonPreferences_Entry<float> s_PrefInteriorBuildRange;
        internal const float DEFAULT_BUILD_RANGE = 30f;

        // Whether the import switches off scene furniture the game's save lists as "Removed"; off is the safer direction if the flag is ever read wrong.
        private static MelonPreferences_Entry<bool> s_PrefApplyLegacyRemovedObjects;

        public static bool IsLegacyRemovedHandlingEnabled => s_PrefApplyLegacyRemovedObjects?.Value ?? true;

        // Exterior fire effects: chimney smoke and, between dusk and dawn, a glow in the windows and on the snow in front of them while a fire burns inside (see ExteriorFireEffects.cs).
        internal static MelonPreferences_Entry<bool> s_PrefEnableChimneySmoke;
        internal static MelonPreferences_Entry<bool> s_PrefEnableWindowGlow;
        internal static MelonPreferences_Entry<bool> s_PrefWindowGlowFlicker;
        internal static MelonPreferences_Entry<float> s_PrefWindowGlowStrength;
        internal static MelonPreferences_Entry<bool> s_PrefEnableWindowGroundGlow;
        internal static MelonPreferences_Entry<float> s_PrefWindowGroundGlowStrength;

        internal static MelonPreferences_Entry<bool> s_PrefEnableWindowPortals;
        internal static MelonPreferences_Entry<bool> s_PrefWindowFrostSnowBuildUp;
        internal static MelonPreferences_Entry<int> s_PrefWindowPortalLimit;
        internal static MelonPreferences_Entry<float> s_PrefWindowPortalResolutionScale;
        internal static MelonPreferences_Entry<bool> s_PrefClearWindowPanes;
        internal static MelonPreferences_Entry<bool> s_PrefCleanWindowsByHand;
        internal static MelonPreferences_Entry<bool> s_PrefOpenableWindows;
        internal static bool OpenableWindows => s_PrefOpenableWindows?.Value ?? true;
        internal static MelonPreferences_Entry<bool> s_PrefBreakableGlass;
        internal static bool BreakableGlass => s_PrefBreakableGlass?.Value ?? true;
        internal const float DEFAULT_INDOOR_MOONLIGHT_SHARE = 0.35f;
        internal static MelonPreferences_Entry<float> s_PrefIndoorMoonlightShare;
        internal static float IndoorMoonlightShare => Mathf.Clamp01(s_PrefIndoorMoonlightShare?.Value ?? DEFAULT_INDOOR_MOONLIGHT_SHARE);
        internal static MelonPreferences_Entry<KeyCode> s_PrefDoorWindowCleanKey;
        internal static MelonPreferences_Entry<KeyCode> s_PrefWindowGlassKey;

        public static bool IsChimneySmokeEnabled => s_PrefEnableChimneySmoke?.Value ?? true;
        public static bool IsWindowGlowEnabled => s_PrefEnableWindowGlow?.Value ?? true;
        public static bool IsWindowGlowFlickerEnabled => s_PrefWindowGlowFlicker?.Value ?? true;
        public static float WindowGlowStrength => s_PrefWindowGlowStrength?.Value ?? 1f;
        public static bool IsWindowGroundGlowEnabled => s_PrefEnableWindowGroundGlow?.Value ?? true;
        public static float WindowGroundGlowStrength => s_PrefWindowGroundGlowStrength?.Value ?? 1f;

        // Verbose logging, off by default because the log writes synchronously and allocates per line; toggled by preference or F7.
        internal static MelonPreferences_Entry<bool> s_PrefVerboseLogging;

        // Whether the door skips switching the building's contents' renderers and colliders off and on again, since deactivating MasterInterior already hides the subtree (see SetInteriorItemsVisibleCore).
        private static MelonPreferences_Entry<bool> s_PrefFastInteriorToggle;

        public static bool IsFastInteriorToggleEnabled => s_PrefFastInteriorToggle?.Value ?? true;
        internal static MelonPreferences_Entry<bool> s_PrefDoorFade;
        public static bool IsDoorFadeEnabled => s_PrefDoorFade?.Value ?? true;

        // Performance report: writes a summary to the log every 5 seconds (frame time, what the mod spends it on, object-search costs); off by default; Shift+F6 toggles it in developer builds.
        internal static MelonPreferences_Entry<bool> s_PrefEnablePerfProbe;

        public static int InteriorLightingMode => s_PrefInteriorLightingMode?.Value ?? 0;

        public static bool IsDarkAtmosphereMode => InteriorLightingMode == 1;

        // Every mod's early step runs before any mod's main one, so the item package is on disk before ModComponent reads the folder.
        public override void OnEarlyInitializeMelon()
        {
            EmbeddedItems.WriteItemPackages(LoggerInstance);
        }

        public override void OnInitializeMelon()
        {
            s_PrefCategory = MelonPreferences.CreateCategory("SeamlessInteriors", "Seamless Interiors Settings");
            RegisterSaveAndLoadingPreferences();
            RegisterExteriorFirePreferences();
            RegisterWindowViewPreferences();
            RegisterWindowUsePreferences();
            WindowFrostState.RegisterPreferences(s_PrefCategory);
            OutsideInPortals.RegisterPreferences(s_PrefCategory);
            OutsideInBuildings.RegisterPreferences(s_PrefCategory);
            WindowPortals.RegisterPreferences(s_PrefCategory);
            RegisterLoggingAndDoorPreferences();

            // The in-game settings page has to be added before the game builds its custom-mode menu.
            ModServices.ModSettingsRegistration.TryRegisterSettingsPage();

            // Removes the timestamped fire dump files from the data folder.
            FireDiagnostics.CleanUpOldFireDumps();

            // Flush the settings to disk right away, otherwise new keys reach MelonPreferences.cfg only on a clean shutdown.
            MelonPreferences.Save();

            LogSettings();
        }

        // Lighting mode, loot, save data and how buildings are loaded.
        private static void RegisterSaveAndLoadingPreferences()
        {
            s_PrefInteriorLightingMode = s_PrefCategory.CreateEntry<int>(
                "InteriorLightingMode",
                0,
                "Interior Lighting Mode",
                "0 = Outdoor Lighting (bright, exterior-synced) | 1 = Dark Atmosphere (original indoor ambiance)"
            );

            s_PrefEnableInitialLootRoll = s_PrefCategory.CreateEntry<bool>(
                "EnableInitialLootRoll",
                true,
                "Enable Initial Loot Roll",
                "Runs the game's own RandomSpawnObject elimination once per save so cloned interiors get the correct amount of loot. Turn off only for troubleshooting."
            );

            s_PrefEnableGearSaveFilter = s_PrefCategory.CreateEntry<bool>(
                "EnableGearSaveFilter",
                true,
                "Enable Gear Save Filter",
                "Keeps container contents, looted items and eliminated loot candidates out of the cloned-interior gear save file. Turn off only for troubleshooting."
            );

            s_PrefEnableLegacySaveImport = s_PrefCategory.CreateEntry<bool>(
                "EnableLegacySaveImport",
                true,
                "Import Pre-Mod Save Data",
                "Carries what the player did in the ORIGINAL interior scenes (items, containers, harvested objects, placed furniture, cleared junk) into the cloned interior the first time an existing save is loaded with the mod. Runs once per building per save."
            );

            s_PrefEnableSaveIdentityGuard = s_PrefCategory.CreateEntry<bool>(
                "EnableSaveIdentityGuard",
                true,
                "Guard Against Another Game's Interior Data",
                "Stamps every save with an id of its own and refuses interior data carrying a different one. The game reuses the slot names of deleted saves, so without this a new game can inherit the previous one's furniture, containers and harvested objects. Mismatched data is moved to Mods\\SeamlessInteriorsData\\BayatVeri, never deleted."
            );

            s_PrefDeleteDataWithSave = s_PrefCategory.CreateEntry<bool>(
                "DeleteDataWithSave",
                true,
                "Delete Interior Data With The Save",
                "Removes this mod's files and loot flags for a save the moment that save is deleted, and clears out data left behind by saves that no longer exist. The game reuses the slot names of deleted saves, so leftovers would otherwise be handed to the next new game. Turn off to keep every file forever - the Save Identity Guard above then quarantines the leftovers instead."
            );

            s_PrefEnableLazyInteriorContent = s_PrefCategory.CreateEntry<bool>(
                "EnableLazyInteriorContent",
                true,
                "Lazy Interior Content",
                "Restores a building's items and container contents only when the player comes near it, instead of filling every building in the region during the loading screen. Turn off to go back to the old, eager behaviour."
            );

            s_PrefBuildNearbyInteriorsOnly = s_PrefCategory.CreateEntry<bool>(
                "BuildNearbyInteriorsOnly",
                true,
                "Build Nearby Interiors Only",
                "Builds only the interiors near the player at load and the others as the player comes near them, which shortens loading and keeps the frame rate up. Turn off to build every interior of the region at load."
            );

            s_PrefInteriorBuildRange = s_PrefCategory.CreateEntry<float>(
                "InteriorBuildRange",
                DEFAULT_BUILD_RANGE,
                "Interior Build Range",
                "How close, in metres, the player comes before a building's interior is built (0 to 500). Small values are fastest; the views through windows only appear within this range. 0 builds an interior only when its door is used."
            );

            s_PrefEarlyScreenRelease = s_PrefCategory.CreateEntry<bool>(
                "EarlyScreenRelease",
                true,
                "Early Loading Screen Release",
                "Opens the loading screen as soon as the building the player is in and the buildings near the player are built; the far ones finish in the first seconds of play. Turn off to keep the screen black until every building of the region is built."
            );

            s_PrefApplyLegacyRemovedObjects = s_PrefCategory.CreateEntry<bool>(
                "ApplyLegacyRemovedObjects",
                true,
                "Apply Removed Objects From Pre-Mod Save",
                "Switches off scene furniture the pre-mod save records as removed, so a stripped interior is imported stripped. Turn off if furniture that should be there is coming in dark."
            );
        }

        // Chimney smoke and the window glow seen from outside while a fire burns.
        private static void RegisterExteriorFirePreferences()
        {
            s_PrefEnableChimneySmoke = s_PrefCategory.CreateEntry<bool>(
                "EnableChimneySmoke",
                true,
                "Chimney Smoke",
                "Smoke rises from a building's chimney for as long as a stove or fireplace burns inside it - the game's own chimney effect, which the seamless doors would otherwise never trigger."
            );

            s_PrefEnableWindowGlow = s_PrefCategory.CreateEntry<bool>(
                "EnableWindowGlow",
                true,
                "Window Glow At Night",
                "While a fire burns inside, the building's windows glow warm orange from dusk to dawn, the way Grey Mother's house looks in Wintermute. Never in daylight."
            );

            s_PrefWindowGlowFlicker = s_PrefCategory.CreateEntry<bool>(
                "WindowGlowFlicker",
                true,
                "Window Glow Flicker",
                "Adds a very slight firelight flicker to the window glow. Turn off for a steady glow."
            );

            s_PrefWindowGlowStrength = s_PrefCategory.CreateEntry<float>(
                "WindowGlowStrength",
                1f,
                "Window Glow Strength",
                "Brightness multiplier for the window glow. 1 = the value Wintermute uses."
            );

            s_PrefEnableWindowGroundGlow = s_PrefCategory.CreateEntry<bool>(
                "EnableWindowGroundGlow",
                true,
                "Window Glow On The Ground",
                "Lit windows also throw a soft orange light onto the snow in front of the ground floor. Uses a few real-time lights per building, only while you are nearby."
            );

            s_PrefWindowGroundGlowStrength = s_PrefCategory.CreateEntry<float>(
                "WindowGroundGlowStrength",
                1f,
                "Window Ground Glow Strength",
                "Brightness multiplier for the light the windows throw onto the ground."
            );
        }

        // What the windows show and how it is drawn.
        private static void RegisterWindowViewPreferences()
        {
            s_PrefEnableWindowPortals = s_PrefCategory.CreateEntry<bool>(
                "EnableWindowPortals",
                true,
                "See Through Windows",
                "Windows show the real view from where the building stands, instead of a painted backdrop. Costs one extra render of the world for each window you can actually see at that moment."
            );

            // Off brings back the game's own frosted panes; a cleaned pane still gets the clean glass.
            s_PrefWindowFrostSnowBuildUp = s_PrefCategory.CreateEntry<bool>(
                "WindowFrostSnowBuildUp",
                true,
                "Frost And Snow Build Up On Windows",
                "On: frost grows back over a cleaned window and snow piles up against it while it snows. Off: windows wear the game's own painted frost until cleaned, and a cleaned window frosts over again all at once."
            );

            // The key's meaning differs from the older "MaxWindowPortals", so it has a name of its own.
            s_PrefWindowPortalLimit = s_PrefCategory.CreateEntry<int>(
                "WindowPortalLimit",
                10,     // The Pleasant Valley farmhouse shows more than 8 at once. An existing file keeps its own number.
                "Windows Drawn At Once",
                "Upper limit on how many windows may show the real view in the same frame. Only the windows you can actually see are ever drawn, so this is a safety cap rather than a cost you pay. Lower it to reclaim frame rate in a building with many windows."
            );

            WallCameras.RegisterPreferences(s_PrefCategory);

            OutsideInWallCameras.RegisterPreferences(s_PrefCategory);

            // A fraction of the screen's resolution, not a pixel count.
            s_PrefWindowPortalResolutionScale = s_PrefCategory.CreateEntry<float>(
                "WindowPortalResolutionScale",
                1f,
                "Window View Sharpness",
                "Resolution of the view through a window, as a fraction of the game's own. 1 matches the screen exactly, so a window looks as sharp as standing in the doorway next to it. Lower it to reclaim frame rate."
            );

            // A window is clear once something cleans it, recorded per window per save.
            s_PrefClearWindowPanes = s_PrefCategory.CreateEntry<bool>(
                "WindowsStartCleaned",
                false,
                "Windows Start Cleaned",
                "Off, the default: windows are frosted over and carry a snow drift, as in the base game, until they are cleaned. On: every window nobody has touched starts clean, from both sides."
            );
        }

        // Cleaning, opening, breaking and mending windows, and the moonlight through them.
        private static void RegisterWindowUsePreferences()
        {
            // The player's own way to clean one window (WindowClearing.cs).
            s_PrefCleanWindowsByHand = s_PrefCategory.CreateEntry<bool>(
                "CleanWindowsByHand",
                true,
                "Clean Windows By Hand",
                "Look at a frosted window up close and hold the interact button to scrape it clear. A cleaned window is clean from inside and outside, is kept with the save, and frosts over again after a while (see Windows Frost Over Again After)."
            );

            // Windows that open and shut by a hold (WindowSashes.cs); a new key so it is the player's choice.
            s_PrefOpenableWindows = s_PrefCategory.CreateEntry<bool>(
                "OpenableWindows",
                true,
                "Openable Windows",
                "Hold the interact button on a window that opens to open or shut it: cold air and wind come in, and you can shoot or throw through it. Off: every window stays shut, as in the base game."
            );

            // A door's own collider covers its window (WindowClearing.cs).
            s_PrefDoorWindowCleanKey = s_PrefCategory.CreateEntry<KeyCode>(
                "DoorWindowCleanKey",
                KeyCode.Z,
                "Door Window Cleaning Key",
                "A door's window cannot be cleaned while the door takes the interact button. This key switches the doors with a window to cleaning; press it again to use the doors."
            );

            // Glass that shots and throws break (BrokenGlass.cs); a new key so it is the player's choice.
            s_PrefBreakableGlass = s_PrefCategory.CreateEntry<bool>(
                "BreakableGlass",
                true,
                "Breakable Glass",
                "Stones, torches, flares, arrows and bullets break the glass of closed windows; broken glass lets the cold in until it is replaced. Off: glass stops whatever hits it, and windows already broken stay as they are."
            );

            // The moonlight's share inside a room, for the player's own view only (IndoorMoonlight.cs).
            s_PrefIndoorMoonlightShare = s_PrefCategory.CreateEntry<float>(
                "IndoorMoonlightShare",
                DEFAULT_INDOOR_MOONLIGHT_SHARE,
                "Moonlight Indoors",
                "How bright the moonlight falling in through the windows is inside a building, as a share of its strength outside. The view out of the window keeps the full moonlight."
            );

            // Taking glass out of a window and putting it back (WindowGlassItem.cs).
            s_PrefWindowGlassKey = s_PrefCategory.CreateEntry<KeyCode>(
                "WindowGlassKey",
                KeyCode.X,
                "Window Glass Key",
                "Hold this key at a room window: with a prybar or a knife it takes out whole glass, with Window Glass in your pack it mends a broken window. None turns it off."
            );
        }

        // Verbose logging, door transitions and the performance report.
        private static void RegisterLoggingAndDoorPreferences()
        {
            s_PrefVerboseLogging = s_PrefCategory.CreateEntry<bool>(
                "VerboseLogging",
                false,
                "Verbose Logging",
                "Writes a log line per object during save/load. Costs noticeable frame time on maps with many interiors - turn on only for troubleshooting (F7 toggles it in-game)."
            );
            ModLogger.IsVerbose = s_PrefVerboseLogging.Value;

            ModServices.KillerDisplay.RegisterPreferences(s_PrefCategory);

            s_PrefFastInteriorToggle = s_PrefCategory.CreateEntry<bool>(
                "FastInteriorToggle",
                true,
                "Fast Door Transitions",
                "Lets deactivating the building hide its contents, instead of switching every item's renderers and colliders off and on again one by one. On a base with thousands of items this is the difference between a door taking most of a second and taking a few milliseconds. Turn off only if items go missing or become impossible to pick up after walking through a door."
            );

            s_PrefDoorFade = s_PrefCategory.CreateEntry<bool>(
                "DoorFade",
                true,
                "Fade Doors Through Black",
                "A building's door fades the screen to black and back (a quarter of a second each way, a quarter held black) instead of cutting straight to the other side, so the last things to switch on at the door are not seen appearing. Turn off for an instant cut."
            );

            s_PrefEnablePerfProbe = s_PrefCategory.CreateEntry<bool>(
                "EnablePerformanceReport",
                false,
                "Performance Report",
                "Writes a performance summary to the log every 5 seconds: frame time, what the mod spends it on, and how much each object search costs against how full every building is. Turn this on if you are reporting frame drops."
            );

            // Applied without the scene stats, which need a loaded region.
            PerfProbe.On = s_PrefEnablePerfProbe.Value;
        }

        // Writes the settings in force to the log.
        private static void LogSettings()
        {
            ModLogger.Info($"[SETTINGS] Interior Lighting Mode: {(IsDarkAtmosphereMode ? "Dark Atmosphere" : "Outdoor Lighting")}");
            ModLogger.Info($"[SETTINGS] Initial Loot Roll: {(IsInitialLootRollEnabled ? "ON" : "OFF")}");
            ModLogger.Info($"[SETTINGS] Gear Save Filter: {(IsGearSaveFilterEnabled ? "ON" : "OFF")}");
            ModLogger.Info($"[SETTINGS] Legacy Save Import: {(IsLegacySaveImportEnabled ? "ON" : "OFF")} (F6 diagnostics)");
            ModLogger.Info($"[SETTINGS] Save Identity Guard: {(IsSaveIdentityGuardEnabled ? "ON" : "OFF")}");
            ModLogger.Info($"[SETTINGS] Delete Data With Save: {(IsDeleteDataWithSaveEnabled ? "ON" : "OFF")}");
            ModLogger.Info($"[SETTINGS] Lazy Interior Content: {(IsLazyContentEnabled ? "ON" : "OFF")}");
            ModLogger.Info($"[SETTINGS] Apply Removed Objects: {(IsLegacyRemovedHandlingEnabled ? "ON" : "OFF")}");
            ModLogger.Info($"[SETTINGS] Chimney Smoke: {(IsChimneySmokeEnabled ? "ON" : "OFF")}");
            ModLogger.Info($"[SETTINGS] Window Glow: {(IsWindowGlowEnabled ? "ON" : "OFF")} (flicker {(IsWindowGlowFlickerEnabled ? "ON" : "OFF")}, strength {WindowGlowStrength:F2}) (Shift+F9 preview)");
            ModLogger.Info($"[SETTINGS] Window Ground Glow: {(IsWindowGroundGlowEnabled ? "ON" : "OFF")} (strength {WindowGroundGlowStrength:F2})");
            ModLogger.Info($"[SETTINGS] Verbose Logging: {(ModLogger.IsVerbose ? "ON" : "OFF")} (F7)");
            ModLogger.Info($"[SETTINGS] Fast Door Transitions: {(IsFastInteriorToggleEnabled ? "ON" : "OFF")}");
            ModLogger.Info($"[SETTINGS] Fade Doors Through Black: {(IsDoorFadeEnabled ? "ON" : "OFF")}");
            ModLogger.Info($"[SETTINGS] Performance Report: {(PerfProbe.On ? "ON" : "OFF")}");
        }

        // Runs once every mod has been initialised, before any gameplay code of those mods has
        // run: early enough that the views are in place before other mods' gameplay code asks.
        public override void OnLateInitializeMelon()
        {
            // Template scene loads stay between this mod and MelonLoader; mods see the interior scene
            // and only its fires, and cannot save under its name (see VanillaView.cs).
            VanillaView.InstallSceneEventShield(this);
            VanillaView.InstallSceneView();

            // FindObjectsOfType searches from mods find only the player's place (ObjectView.cs),
            // and their components elsewhere keep running in their own place (PlaceContext.cs).
            ObjectView.InstallObjectView();
            PlaceContext.InstallPlaceContext(HarmonyInstance);

            // The two cases no vanilla answer can cover (see Compat/ModExceptions.cs).
            ModExceptions.Install(HarmonyInstance);
            MultiplayerCompat.Install(HarmonyInstance);

            // Which mods' scene load hooks a building's load will run (SceneLoadReplay.cs).
            SceneLoadReplay.ReportBuildingLoadHooks();
        }

        public override void OnUpdate()
        {
            PerfProbe.Frame();

            // Determine the owner of the global lighting (the clone the player is inside) every frame; the light patches consult it to decide who may write the global ambient.
            long perf = PerfProbe.Begin();
            ClonedInteriorLightingGuard.Tick();
            PerfProbe.End(PerfSection.LightGuard, perf);

            perf = PerfProbe.Begin();

            long tickStart = TickWorldGuards();

            TickWindowSystems(tickStart);

            PerfProbe.End(PerfSection.FrameTicks, perf);

            // Every built clone follows the lighting mode the moment it changes (F8 or settings).
            LightingModeSwitch.TickLightingModeSwitch();
            InteriorProbes.TickInteriorProbes();

            HandleSettingsKeys();

#if SI_DEV
            HandleDeveloperKeys();
#endif

            LoadingScreen.TickNotice();

            Transform playerTransform = Il2Cpp.GameManager.GetPlayerTransform();
            if (!ModServices.LiveObjectCheck.IsAlive(playerTransform)) { PerfProbe.FrameEnd(); return; }
            Vector3 position = playerTransform.position;

            TickPlayerSystems(position);

            TickTerrainHoles(position);
            PerfProbe.FrameEnd();
        }

        // Per-frame guards over saves, decorations and buildings; returns the last step's timestamp.
        private static long TickWorldGuards()
        {
            // A region gear restore the mod turned away must always be replayed.
            long tickStart = PerfProbe.Begin();
            TickDeferredGearRestore();
            tickStart = PerfProbe.Step("TickDeferredGearRestore", tickStart);

            // Removes the data of saves that no longer exist, from the main menu.
            SaveDeletion.TickDeletedSaveSweep();
            tickStart = PerfProbe.Step("TickDeletedSaveSweep", tickStart);

            // A decoration in the backpack must not also be standing in the world (CarriedDecorations.cs).
            CarriedDecorations.TickCarriedDecorationGuard();
            tickStart = PerfProbe.Step("TickCarriedDecorationGuard", tickStart);

            // Safehouse Customization+ objects standing in a parked room show and hide with it.
            ModExceptions.TickSafehouseCustomizationPlus();
            tickStart = PerfProbe.Step("TickSafehouseCustomizationPlus", tickStart);

            // A shell left in a RandomBurnedHouses group the game switched off after the load.
            ShellMatching.TickShellVariantGuard();
            tickStart = PerfProbe.Step("TickShellVariantGuard", tickStart);

            // While customizing inside a building, the "junk cleared" flag answers for it (Junk.cs).
            Junk.TickJunkFlagView();
            tickStart = PerfProbe.Step("TickJunkFlagView", tickStart);
            return tickStart;
        }

        // Per-frame work of the windows: frost, covers, sashes, throws, air, snow and glass.
        private static void TickWindowSystems(long tickStart)
        {
            // The player cleaning one window by hand (WindowClearing.cs).
            WindowClearing.TickWindowClearing();
            tickStart = PerfProbe.Step("TickWindowClearing", tickStart);

            // Heavy weather brings the frost back sooner and a fire holds it off (WindowFrostState.cs).
            WindowFrostState.TickWindowFrostWeather();
            tickStart = PerfProbe.Step("TickWindowFrostWeather", tickStart);
            WindowFrostState.TickWindowFrostFires();
            tickStart = PerfProbe.Step("TickWindowFrostFires", tickStart);
            WindowFrostState.TickWindowFrostReturn();
            tickStart = PerfProbe.Step("TickWindowFrostReturn", tickStart);
            OutsideSashes.TickOutsideOpenWindows();  // open windows seen from outside, taken down first on the way in
            tickStart = PerfProbe.Step("TickOutsideOpenWindows", tickStart);
            CoverLayers.TickWindowCoverLayers();   // the frost and snow drawn on the room's glass
            tickStart = PerfProbe.Step("TickWindowCoverLayers", tickStart);
            WindowSashes.TickWindowSashes();        // windows that open (see WindowSashes.cs)
            tickStart = PerfProbe.Step("TickWindowSashes", tickStart);
            ShootThroughWindow.TickShotWindowColliders(); // and their glass let shots through while open (ShootThroughWindow.cs)
            tickStart = PerfProbe.Step("TickShotWindowColliders", tickStart);
            ShootThroughWindow.TickThrownThroughWindows(); // and thrown torches and flares out
            tickStart = PerfProbe.Step("TickThrownThroughWindows", tickStart);
            ShootThroughWindow.TickThrownIn();            // and what was thrown in from outside settles on a solid floor
            tickStart = PerfProbe.Step("TickThrownIn", tickStart);
            ModServices.OpenWindowAir.TickOpenWindowAir();       // and the cold and wind they let in (OpenWindowAir.cs)
            tickStart = PerfProbe.Step("TickOpenWindowAir", tickStart);
            WindowSnowIngress.TickWindowDrifts();        // and the snow the wind blows in through them (WindowSnowIngress.cs)
            tickStart = PerfProbe.Step("TickWindowDrifts", tickStart);
            ModServices.WindowGlassItem.TickWindowGlassWork();     // taking glass out and putting it back (WindowGlassItem.cs)
            WindowClimb.TickWindowClimbs();        // and climbing through them (WindowClimb.cs)
            tickStart = PerfProbe.Step("TickWindowClimbs", tickStart);
            BrokenGlass.TickGlassBreakSound();     // and the sound of glass breaking (BrokenGlass.cs)

            // Room objects a building's row hides stay hidden. (see HideRoomObjectsByRow)
            WindowPortals.KeepRowHiddenRoomObjectsOff();
            tickStart = PerfProbe.Step("KeepRowHiddenRoomObjectsOff", tickStart);
        }

        // F8 switches the interior lighting mode, F7 verbose logging.
        private static void HandleSettingsKeys()
        {
            // ─── F8: SWITCH INTERIOR LIGHTING MODE ───
            if (UnityEngine.Input.GetKeyDown(UnityEngine.KeyCode.F8))
            {
                int newMode = IsDarkAtmosphereMode ? 0 : 1;
                s_PrefInteriorLightingMode.Value = newMode;
                MelonPreferences.Save();

                string modeName = newMode == 1 ? "Dark Atmosphere" : "Outdoor Lighting";
                LoadingScreen.ShowScreenNotice($"Interior Lighting: {modeName}", 4f);

                ModLogger.Info($"[SETTINGS] Interior Lighting Mode changed to: {modeName}");
                ModServices.ModSettingsRegistration.RefreshSettingsPage();
            }

            // F7: toggle verbose logging.
            if (UnityEngine.Input.GetKeyDown(UnityEngine.KeyCode.F7))
            {
                ModLogger.IsVerbose = !ModLogger.IsVerbose;
                if (s_PrefVerboseLogging != null)
                {
                    s_PrefVerboseLogging.Value = ModLogger.IsVerbose;
                    MelonPreferences.Save();
                }

                LoadingScreen.ShowScreenNotice($"Verbose Logging: {(ModLogger.IsVerbose ? "ON" : "OFF")}", 3f);
                ModLogger.Info($"[SETTINGS] Verbose Logging: {(ModLogger.IsVerbose ? "ON" : "OFF")}");
                ModServices.ModSettingsRegistration.RefreshSettingsPage();
            }
        }

#if SI_DEV
        // Diagnostic keys F6, F9 and F10 of developer builds.
        private static void HandleDeveloperKeys()
        {
            // Developer keys, left out of player builds.
            // F6: pre-mod save diagnostics (lists the scene keys and what the mod resolved per building); Shift+F6 toggles the performance probe.
            if (UnityEngine.Input.GetKeyDown(UnityEngine.KeyCode.F6))
            {
                if (UnityEngine.Input.GetKey(UnityEngine.KeyCode.LeftShift) || UnityEngine.Input.GetKey(UnityEngine.KeyCode.RightShift))
                {
                    PerfProbe.Toggle();
                }
                else
                {
                    try { LegacyImportDiagnostics.DumpLegacySaveDiagnostics(); }
                    catch (System.Exception exception) { ModLogger.ErrorOnce("[LEGACY-DIAG] Error", exception); }

                    LoadingScreen.ShowScreenNotice("Legacy save diagnosis written to the log", 3f);
                }
            }

            // F9: interaction diagnostics (colliders in front of the crosshair and nearby items' state); Shift+F9 previews the exterior fire effects.
            if (UnityEngine.Input.GetKeyDown(UnityEngine.KeyCode.F9))
            {
                bool shift = UnityEngine.Input.GetKey(UnityEngine.KeyCode.LeftShift)
                          || UnityEngine.Input.GetKey(UnityEngine.KeyCode.RightShift);
                if (shift)
                {
                    try { ExteriorFireEffects.ToggleExteriorEffectsPreview(); }
                    catch (System.Exception exception) { ModLogger.ErrorOnce("[EXT-FX] Preview error", exception); }
                }
                else
                {
                    try { Interactivity.DiagnoseInteractivity(); }
                    catch (System.Exception exception) { ModLogger.ErrorOnce("[DIAG] Error", exception); }
                }
            }

            // F10: manual interaction repair (re-enables item colliders left disabled in the current clone); Shift+F10 shows the indoor temperatures.
            if (UnityEngine.Input.GetKeyDown(UnityEngine.KeyCode.F10))
            {
                bool shiftHeld = UnityEngine.Input.GetKey(UnityEngine.KeyCode.LeftShift)
                              || UnityEngine.Input.GetKey(UnityEngine.KeyCode.RightShift);
                try
                {
                    if (shiftHeld)
                    {
                        string screenText;
                        string logLine = VanillaView.DescribeIndoorState(out screenText);
                        if (logLine != null)
                        {
                            ModLogger.Info($"[HEAT] (Shift+F10) {logLine}");
                            LoadingScreen.ShowScreenNotice(screenText, 8f);
                        }
                        else
                        {
                            LoadingScreen.ShowScreenNotice("Temperature information is not ready yet", 8f);
                        }
                    }
                    else
                    {
                        int repaired = Interactivity.RepairInteractivityForPlayerInstance(true);
                        LoadingScreen.ShowScreenNotice($"Interaction repair: {repaired} colliders switched back on", 4f);
                    }
                }
                catch (System.Exception exception) { ModLogger.ErrorOnce("[F10] Error", exception); }
            }
        }
#endif

        // Per-frame work that follows where the player is.
        private static void TickPlayerSystems(Vector3 position)
        {
            // Keep the cooking pots and fires in closed clones running, since Unity stops their Update once MasterInterior is inactive (see FrozenTime.cs).
            long perf = PerfProbe.Begin();
            ModServices.FrozenTime.TickClosedInteriorTime();
            PerfProbe.End(PerfSection.ClosedTime, perf);

            // Chimney smoke and window glow for buildings with a fire burning inside; runs after the closed-clone time step.
            perf = PerfProbe.Begin();
            ExteriorFireEffects.TickExteriorFireEffects(position);
            PerfProbe.End(PerfSection.ExteriorEffects, perf);

            // A player something moved out of a building without a door (sleepwalking, a teleport) is taken out of its inside state here (see PlayerLocation.cs).
            perf = PerfProbe.Begin();
            PlayerLocation.TickDoorlessExitDetection(position);
            PerfProbe.End(PerfSection.DoorlessExit, perf);

            // Objects the game put back where a closed building stands are pulled under its clone, in one pass for the whole region (see Visibility.cs).
            Visibility.TickStraySweep(position);

            // Buildings the player comes near are built one at a time (OnDemandBuild.cs).
            OnDemandBuild.TickOnDemandBuilds(position);

            // The game's own indoor space follows the building the player is recorded in; a load may build it late.
            VanillaView.SyncVanillaIndoorSpace();
            VanillaView.TickIndoorReadout();

            // Inside a building the player gets the vanilla indoor capsule (IndoorMovement.cs).
            IndoorMovement.TickIndoorPlayerCapsule();

            // Runs other mods' components in the context of their own place (PlaceContext.cs).
            perf = PerfProbe.Begin();
            PlaceContext.TickPlaceContext();
            PerfProbe.End(PerfSection.PlaceContext, perf);

            // Window light shafts follow the time of day (LightShafts.cs).
            LightShafts.TickWindowLightShafts();

            // Safety net for "sheltered from wind and stuck at indoor temperature while standing in the open" (see InsideFlag.cs).
            perf = PerfProbe.Begin();
            InsideFlag.TickPlayerInsideCloneFlagGuard();
            PerfProbe.End(PerfSection.FlagGuard, perf);

            // Tell the game the player is in an indoor space, after the guard above so a flag it just cleared releases the registration on the same tick (see IndoorState.cs).
            IndoorState.TickIndoorSpaceRegistration();

            // Keep the sound engine's scene and interior states at the region's own values and play the room's own sounds, once a second (see RoomSound).
            RoomSound.TickRoomSound();

            // Give the player the indoor body while the flag says inside and hand the outdoor one back, after the guard (see ParkedRoomBody.cs).
            ModServices.ParkedRoomBody.TickParkedRoomBody();

            // Inside a parked clone the game culls instanced trees and rocks for the player's camera, so a stand-in eye on the ground is given to that cull, released on the tick the guard clears the flag (see ParkedCullEye.cs).
            ParkedCullEye.TickParkedCullEye();

            // The room's own fog pass goes off and on with the stand-in eye (ParkedWeather.cs).
            ParkedWeather.TickParkedRoomFog(ParkedCullEye.ParkedCullEyeInForce ? GameManager.GetMainCamera() : null);
        }

        // Keeps each building's terrain hole in step with whether the player is inside it.
        private static void TickTerrainHoles(Vector3 position)
        {
            // Keep each building's terrain hole in sync with whether the player is inside it.
            long perf = PerfProbe.Begin();
            foreach (var instance in ModServices.InteriorRegistry.ActiveInteriors.Values)
            {
                if (!instance.RunCompleted || !ModServices.LiveObjectCheck.IsAlive(instance.MasterInterior)) continue;

                // Pre-filter: with the clone closed the player is not inside it and the terrain hole is not open, so nothing is entered.
                if (!instance.MasterInterior.activeSelf)
                {
                    if (ModServices.TerrainHoles.IsTerrainHoleOpen(instance))
                        ModServices.TerrainHoles.SetTerrainHoleState(instance, false);
                    continue;
                }

                // Only buildings with a hole; the door state answers first, rays at most four times a second.
                if (!ModServices.TerrainHoles.IsTerrainHoleWanted(instance) && !ModServices.TerrainHoles.IsTerrainHoleOpen(instance)) continue;
                ModServices.TerrainHoles.SetTerrainHoleState(instance, ModServices.TerrainHoles.IsPlayerInsideForTerrainHole(instance, position));
            }
            PerfProbe.End(PerfSection.TerrainHole, perf);
        }

        public override void OnLateUpdate()
        {
            long perf = PerfProbe.Begin();
            ClonedInteriorLightingGuard.EnforceOwnerAmbient();

            // A snowed-up window's light shaft stays off every frame. (see LightShafts.cs)
            LightShafts.HoldSnowedUpShaftsDark();

            // In a parked room the game's snow is born at the ground, below the room.
            // (see ParkedWeather.cs)
            ParkedWeather.TickParkedSnowEmitters();

            // In a parked room the game's snow planes are off; they stood in the room.
            // (see ParkedWeather.cs)
            ParkedWeather.TickParkedSnowPlanes();

            // Developer display of the game's snow killers, off unless ShowSnowKillers is set.
            // (see KillerDisplay.cs)
            ModServices.KillerDisplay.TickSnowKillerDisplay();

            // The window views' targets kept after a visit are released after two minutes away.
            // (see WindowPortals.cs)
            WindowPortals.TickKeptWindowTargets();

            // Draw the real outside view into the interior's windows here, not in OnUpdate: hand-driven renders must come after the game settles its terrain objects; the inside-out and outside-in systems tear each other down in a fixed order across the door.
            if (PlayerLocation.IsPlayerInside)
            {
                OutsideInPortals.TickOutsideInPortals();
                long viewsStart = PerfProbe.Begin();
                WindowPortals.TickWindowPortals();
                PerfProbe.Step("windows-from-inside", viewsStart);
            }
            else
            {
                long viewsStart = PerfProbe.Begin();
                WindowPortals.TickWindowPortals();
                PerfProbe.Step("windows-from-inside", viewsStart);
                OutsideInPortals.TickOutsideInPortals();
            }
            PerfProbe.End(PerfSection.LateUpdate, perf);
        }

        // Safety net for the deferred region gear restore: whatever the game's GearManager.Deserialize replay queued runs the moment nothing is loading, one bool read per frame otherwise.
        private static float s_LastDeferredGearReplayCheck = -1f;

        private static void TickDeferredGearRestore()
        {
            if (!PreventGearManagerDuplicationPatch.HasDeferred) return;
            if (IsLoadingInteriorScene) return;

            // Do not hammer it: a replay can itself take a while.
            if (s_LastDeferredGearReplayCheck >= 0f
                && Time.realtimeSinceStartup - s_LastDeferredGearReplayCheck < 0.5f) return;

            s_LastDeferredGearReplayCheck = Time.realtimeSinceStartup;
            PreventGearManagerDuplicationPatch.ReplayIfDeferred();
        }

        // Every building handled by the mod, keyed by InstanceId.
        // For other mods that read it; SI itself uses InteriorRegistry.
        public static Dictionary<string, SeamlessInteriorInstance> ActiveInteriors = ModServices.InteriorRegistry.ActiveInteriors;

        // Kept here for other mods that read them.
        public static List<InteriorConfig> SupportedInteriors = InteriorCatalog.SupportedInteriors;
        public static bool s_IsPlayerInsideClone => PlayerLocation.IsPlayerInside;
        public static SeamlessInteriorInstance FindInstanceOwning(Transform transform) => ModServices.InteriorRegistry.FindInstanceOwning(transform);
        public static bool IsUnderAnyMasterInteriorPublic(Transform transform) => ModServices.InteriorRegistry.IsUnderAnyMasterInterior(transform);

        // Loading screen extension: holds the screen black (CameraFade) until the mod has loaded every instance.
        public static bool s_ScreenHeldBlack = false;

        // The SupportedInteriors config list lives in InteriorCatalog.cs.

        // GENERAL SETTINGS (shared by all interiors).
        // After a door transition the watchdog stays out of the way for this long.
        public const float PORTAL_SUPPRESS_WINDOW = 2f;
        public static float s_LastPortalUseTime = -10f;

        // Authority over "is the player inside" after a load: in the first seconds the saved record is more reliable than the geometric test, until a door is used or the window expires.
        private const float LOAD_STATE_AUTHORITY_WINDOW = 20f;
        private static bool s_LoadStateAuthorityActive = false;
        private static float s_LoadStateAuthorityExpireTime = 0f;

        public static void NotifyPortalUsed()
        {
            s_LastPortalUseTime = Time.time;
            s_LoadStateAuthorityActive = false;

            // Make the clone solid again before the door transition measures it, since SnapToGround needs the floor colliders that the outside-in system keeps disabled; safe to over-call.
            OutsideInPortals.RestoreOutsideInCollisionNow();
        }

        internal static bool IsLoadStateAuthoritative()
        {
            if (!s_LoadStateAuthorityActive) return false;

            if (Time.time > s_LoadStateAuthorityExpireTime)
            {
                s_LoadStateAuthorityActive = false;
                return false;
            }

            return SaveData.HasSavedPlayerInsideState();
        }

        // The door is the toggle and position is the backstop: at a load the saved record answers first, and position overrides it only when the record says outside while the player stands in a parked room.
        public static bool ResolvePlayerInside(SeamlessInteriorInstance instance, Vector3 position)
        {
            if (PlayerLocation.PlayerIsInAnotherParkedBuilding(instance)) return false;
            bool recorded = ResolvePlayerInsideAsRecorded(instance, position);
            if (recorded) return true;

            if (instance != null && instance.IsPositionInParkedRoom(position, 0f))
            {
                ModLogger.Warning($"[LOAD-STATE] {instance.Config.ResolvedInstanceId}: the save says 'outside' but the player is standing in the parked room - going by where the player is.");
                return true;
            }
            return false;
        }

        private static bool ResolvePlayerInsideAsRecorded(SeamlessInteriorInstance instance, Vector3 position)
        {
            bool geometric = instance.IsPositionInside(position);

            // Already inside this building and within its volume: a missed ray (the conveyor pipe) must not close it,
            // nor a save made elsewhere (the mine) before arriving here.
            if (PlayerLocation.PlayerInteriorId == instance.Config.ResolvedInstanceId && (geometric || instance.IsPositionInVolume(position, 2.0f)))
                return true;

            if (!IsLoadStateAuthoritative()) return geometric;

            if (SaveData.GetSavedPlayerInsideInstanceId() == instance.Config.ResolvedInstanceId)
            {
                // The save says the player was inside this building: count them inside even if geometry misses, but only when near the building.
                return geometric || instance.IsPositionInVolume(position, 2.0f);
            }

            // The save says the player was NOT inside this building. Do not trust the
            // doorway bounds false positive - the save file is right.
            if (geometric && ModLogger.IsVerbose)
                ModLogger.Info($"[LOAD-STATE] {instance.Config.ResolvedInstanceId}: the geometry said 'inside' but the save says 'outside', following the save.");

            return false;
        }

        // Optimization: cache UniStorm instead of calling FindObjectOfType every frame.
        private static Il2Cpp.UniStormWeatherSystem s_CachedUniStorm = null;
        public static Il2Cpp.UniStormWeatherSystem GetCachedUniStorm()
        {
            if (s_CachedUniStorm == null)
                s_CachedUniStorm = UnityEngine.Object.FindObjectOfType<Il2Cpp.UniStormWeatherSystem>();
            return s_CachedUniStorm;
        }

        // Lock that stops several scene-loading coroutines from running at once; instances sharing an InteriorSceneBaseName load one after another.
        private static bool s_SceneLoadLock = false;
        private static float s_SceneLoadLockTakenAt = 0f;

        // A single Addressables scene load takes seconds; anything holding the lock longer was interrupted and is treated as over.
        internal const float SCENE_LOAD_LOCK_MAXIMUM_SECONDS = 45f;

        internal static void TakeSceneLoadLock()
        {
            s_SceneLoadLock = true;
            s_SceneLoadLockTakenAt = Time.realtimeSinceStartup;
        }

        internal static void ReleaseSceneLoadLock() => s_SceneLoadLock = false;

        // Read by the patches: is an interior scene being pulled in right now? A narrower window than the cloning flag; the lock self-heals after the cap.
        public static bool IsLoadingInteriorScene
        {
            get
            {
                if (!s_SceneLoadLock) return false;

                if (Time.realtimeSinceStartup - s_SceneLoadLockTakenAt <= SCENE_LOAD_LOCK_MAXIMUM_SECONDS)
                    return true;

                s_SceneLoadLock = false;
                ModLogger.Warning($"[SCENE-LOCK] The interior scene load lock has been held for more than {SCENE_LOAD_LOCK_MAXIMUM_SECONDS:F0} seconds (an interrupted load), force released.");
                return false;
            }
        }

        public override void OnSceneWasInitialized(int buildIndex, string sceneName)
        {
            // A new scene is up, so whatever was being torn down is gone. See
            // SuspendParkedCullEyeForSceneExit.
            ParkedCullEye.ResumeParkedCullEye();

            RegionLifecycle.ForgetSaveStateAtMainMenu(sceneName);

            // Is this a region scene the mod cares about?
            bool isSupportedExteriorScene = false;
            foreach (var config in InteriorCatalog.SupportedInteriors)
            {
                if (sceneName == config.ExteriorSceneName) { isSupportedExteriorScene = true; break; }
            }

            RegionLifecycle.ResetCachesForNewScene(sceneName, isSupportedExteriorScene);

            bool looksLikeNewGame = RegionLifecycle.ClearInsideStateOnNewGame(sceneName, isSupportedExteriorScene);

            string savedInsideId = RegionLifecycle.FindBuildingPlayerAppearsIn(sceneName, isSupportedExteriorScene, looksLikeNewGame);

            // Inside the post-load window the saved state outranks the geometric test.
            s_LoadStateAuthorityActive = true;
            s_LoadStateAuthorityExpireTime = Time.time + LOAD_STATE_AUTHORITY_WINDOW;

            // If the player saved inside a clone scene, set the inside flags immediately (Wind.Start and other patches read them), only in the region scene that owns the saved building.
            if (isSupportedExteriorScene && InsideFlag.SceneOwnsInstanceId(sceneName, savedInsideId))
            {
                PlayerLocation.MarkPlayerInside(savedInsideId, "early flag: saved inside");
                PlayerAudio.SetAudioOcclusion(true);
                if (ModLogger.IsVerbose)
                    ModLogger.Info($"[EARLY-FLAG] The player saved inside ({savedInsideId}), flags were set early.");
            }

            // Count how many instances this scene will load - needed for the screen blackout.
            int expectedInstanceCount = 0;
            foreach (var config in InteriorCatalog.SupportedInteriors)
            {
                if (sceneName == config.ExteriorSceneName)
                    expectedInstanceCount++;
            }

            RegionLifecycle.HoldScreenForBuildings(expectedInstanceCount);

            RegionLifecycle.StartInteriorsOfScene(sceneName, savedInsideId);

            if (expectedInstanceCount > 0 && IsEarlyScreenReleaseEnabled)
                MelonCoroutines.Start(RegionLifecycle.ReleaseScreenWhenNearbyBuilt(sceneName, savedInsideId));
        }

        public override void OnSceneWasUnloaded(int buildIndex, string sceneName)
        {
            // Scene change: clear the screen blackout flag (it may have been left set).
            LoadingScreen.ReleaseHeldScreen();

            // The scene is being torn down so cached references are dead; the load window closes only when a real region scene unloads, not for the mod's own additive scenes.
            bool unloadedSupportedExterior = false;
            foreach (var config in InteriorCatalog.SupportedInteriors)
            {
                if (sceneName == config.ExteriorSceneName) { unloadedSupportedExterior = true; break; }
            }

            RegionLifecycle.InvalidateCachesOnUnload(unloadedSupportedExterior);

            RegionLifecycle.ForgetUnloadedRegionState(unloadedSupportedExterior);

            // Reset the light ownership state: nobody owns it in the new scene, the outside
            // world writes.
            ClonedInteriorLightingGuard.Reset();

            // Pending hydration requests point at clones about to be torn down or parked; the new scene's watchdog requests again what is needed.
            Hydration.ResetHydrationQueue();

            // The stray sweep's item counts and its backoff describe the region being torn
            // down; the next one has never been swept. (see Visibility.cs)
            Visibility.ResetStraySweep();

            // On a scene change reset the mod's occlusion bool and GameAudioManager's occlusion counters, since the manager survives scene changes.
            PlayerAudio.ResetAudioOcclusionCounters("unload");

            // What mods made while a building of this region was loaded for them goes with the region.
            if (unloadedSupportedExterior)
                SceneLoadReplay.ForgetBuildingLoads();

            // A mod-triggered load takes the player out of the building, whatever the save says.
            string savedIdOnUnload = VanillaView.IsModSceneLoadPending() ? "" : SaveData.GetSavedPlayerInsideInstanceId();
            if (string.IsNullOrEmpty(savedIdOnUnload))
            {
                PlayerLocation.MarkPlayerOutside("scene unloaded: " + sceneName);
            }
            else if (ModLogger.IsVerbose)
            {
                ModLogger.Info($"[UNLOAD] The player saved inside ({savedIdOnUnload}), PlayerLocation.IsPlayerInside was preserved.");
            }

            s_CachedUniStorm = null;

            // Handle only the buildings that belong to this scene.
            foreach (var instance in ModServices.InteriorRegistry.ActiveInteriors.Values)
            {
                if (sceneName == instance.Config.ExteriorSceneName)
                {
                    if (instance.RunCompleted && instance.MasterInterior != null)
                    {
                        RegionLifecycle.KeepFinishedInteriorAlive(instance);
                        continue;
                    }

                    RegionLifecycle.ForgetDestroyedInterior(instance);
                }
            }

            // Clear the template snapshots: a load cut short by this unload never reached its own cleanup.
            InteriorTemplates.DestroyPristineTemplates();
        }

        public override void OnGUI()
        {
            LoadingScreen.Draw();
        }
    }
}
