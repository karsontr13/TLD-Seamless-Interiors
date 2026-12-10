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
            ModSettingsRegistration.TryRegisterSettingsPage();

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

            KillerDisplay.RegisterPreferences(s_PrefCategory);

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

            // Tick down the on-screen notification timer.
            if (s_LightingModeMessageTimer > 0f)
                s_LightingModeMessageTimer -= UnityEngine.Time.deltaTime;

            Transform playerTransform = Il2Cpp.GameManager.GetPlayerTransform();
            if (!LiveObjectCheck.IsAlive(playerTransform)) { PerfProbe.FrameEnd(); return; }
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
            Environment.TickShellVariantGuard();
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
            WindowSashes.TickOutsideOpenWindows();  // open windows seen from outside, taken down first on the way in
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
            OpenWindowAir.TickOpenWindowAir();       // and the cold and wind they let in (OpenWindowAir.cs)
            tickStart = PerfProbe.Step("TickOpenWindowAir", tickStart);
            WindowSnowIngress.TickWindowDrifts();        // and the snow the wind blows in through them (WindowSnowIngress.cs)
            tickStart = PerfProbe.Step("TickWindowDrifts", tickStart);
            WindowGlassItem.TickWindowGlassWork();     // taking glass out and putting it back (WindowGlassItem.cs)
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
                ShowScreenNotice($"Interior Lighting: {modeName}", 4f);

                ModLogger.Info($"[SETTINGS] Interior Lighting Mode changed to: {modeName}");
                ModSettingsRegistration.RefreshSettingsPage();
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

                ShowScreenNotice($"Verbose Logging: {(ModLogger.IsVerbose ? "ON" : "OFF")}", 3f);
                ModLogger.Info($"[SETTINGS] Verbose Logging: {(ModLogger.IsVerbose ? "ON" : "OFF")}");
                ModSettingsRegistration.RefreshSettingsPage();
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
                    try { LegacyImport.DumpLegacySaveDiagnostics(); }
                    catch (System.Exception exception) { ModLogger.ErrorOnce("[LEGACY-DIAG] Error", exception); }

                    ShowScreenNotice("Legacy save diagnosis written to the log", 3f);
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
                            s_LightingModeMessage = screenText;
                        }
                        else
                        {
                            s_LightingModeMessage = "Temperature information is not ready yet";
                        }
                        s_LightingModeMessageTimer = 8f;
                    }
                    else
                    {
                        int repaired = Interactivity.RepairInteractivityForPlayerInstance(true);
                        ShowScreenNotice($"Interaction repair: {repaired} colliders switched back on", 4f);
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
            FrozenTime.TickClosedInteriorTime();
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
            ParkedRoomBody.TickParkedRoomBody();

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
            foreach (var instance in InteriorRegistry.ActiveInteriors.Values)
            {
                if (!instance.RunCompleted || !LiveObjectCheck.IsAlive(instance.MasterInterior)) continue;

                // Pre-filter: with the clone closed the player is not inside it and the terrain hole is not open, so nothing is entered.
                if (!instance.MasterInterior.activeSelf)
                {
                    if (TerrainHoles.IsTerrainHoleOpen(instance))
                        TerrainHoles.SetTerrainHoleState(instance, false);
                    continue;
                }

                // Only buildings with a hole; the door state answers first, rays at most four times a second.
                if (!TerrainHoles.IsTerrainHoleWanted(instance) && !TerrainHoles.IsTerrainHoleOpen(instance)) continue;
                TerrainHoles.SetTerrainHoleState(instance, TerrainHoles.IsPlayerInsideForTerrainHole(instance, position));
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
            KillerDisplay.TickSnowKillerDisplay();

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
        public static Dictionary<string, SeamlessInteriorInstance> ActiveInteriors = InteriorRegistry.ActiveInteriors;

        // Kept here for other mods that read them.
        public static List<InteriorConfig> SupportedInteriors = InteriorCatalog.SupportedInteriors;
        public static bool s_IsPlayerInsideClone => PlayerLocation.IsPlayerInside;
        public static SeamlessInteriorInstance FindInstanceOwning(Transform transform) => InteriorRegistry.FindInstanceOwning(transform);
        public static bool IsUnderAnyMasterInteriorPublic(Transform transform) => InteriorRegistry.IsUnderAnyMasterInterior(transform);

        // Loading screen extension: holds the screen black (CameraFade) until the mod has loaded every instance.
        public static bool s_ScreenHeldBlack = false;

        // LOADING OVERLAY: draws a "Loading..." label on top of the black screen (OnGUI).
        private static string s_LoadingDots = "Loading...";
        private static float s_LoadingDotsTimer = 0f;
        private static int s_LoadingDotsIndex = 0;

        // LIGHTING MODE NOTIFICATION (shown on screen when toggled with F8).
        private static string s_LightingModeMessage = "";
        private static float s_LightingModeMessageTimer = 0f;

        // Shows a short notice at the top of the screen.
        internal static void ShowScreenNotice(string message, float seconds)
        {
            s_LightingModeMessage = message;
            s_LightingModeMessageTimer = seconds;
        }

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

            ForgetSaveStateAtMainMenu(sceneName);

            // Is this a region scene the mod cares about?
            bool isSupportedExteriorScene = false;
            foreach (var config in InteriorCatalog.SupportedInteriors)
            {
                if (sceneName == config.ExteriorSceneName) { isSupportedExteriorScene = true; break; }
            }

            ResetCachesForNewScene(sceneName, isSupportedExteriorScene);

            bool looksLikeNewGame = ClearInsideStateOnNewGame(sceneName, isSupportedExteriorScene);

            string savedInsideId = FindBuildingPlayerAppearsIn(sceneName, isSupportedExteriorScene, looksLikeNewGame);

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

            HoldScreenForBuildings(expectedInstanceCount);

            StartInteriorsOfScene(sceneName, savedInsideId);

            if (expectedInstanceCount > 0 && IsEarlyScreenReleaseEnabled)
                MelonCoroutines.Start(ReleaseScreenWhenNearbyBuilt(sceneName, savedInsideId));
        }

        // Drops everything remembered about a save once the main menu is up.
        private static void ForgetSaveStateAtMainMenu(string sceneName)
        {
            // No save is loaded at the main menu, so anything the mod remembers about a save is dropped here (see SaveIdentity.ForgetSaveIdentity).
            if (!string.IsNullOrEmpty(sceneName)
                && sceneName.StartsWith("MainMenu", System.StringComparison.Ordinal))
            {
                SaveIdentity.ForgetSaveIdentity("returned to the main menu");

                // The last loaded save's fire records must not light the stoves of a new game.
                FireManagerStealerPatch.s_StolenFireData = "";

                // Which windows are frosted is remembered per building, not per save, so it goes
                // the same way. Every route to a different save passes through here.
                WindowFrostState.ForgetAllWindowStates();

                // The main menu is where deleted saves first show up as data without an owner; the sweep is tried here and again by the ticker in OnUpdate if the save list is still loading (see SaveDeletion.cs).
                SaveDeletion.SweepDeletedSaveData("main menu", true);
            }
        }

        // Resets the scan caches and cleanup state when a real new scene came up.
        private static void ResetCachesForNewScene(string sceneName, bool isSupportedExteriorScene)
        {
            // Reset the caches only on a real region change or while the load window is closed, since this callback also fires for the mod's own additive interior scenes.
            if (isSupportedExteriorScene || !SceneScan.InLoadPhase)
            {
                // An interior scene pulled in to build a room is no new region: the scan caches, the name index and the whole-world cleanups stay.
                bool cloneTemplateScene = !isSupportedExteriorScene && InteriorQueries.IsInteriorLoadedAsCloneTemplate(sceneName);
                if (!cloneTemplateScene) SceneScan.InvalidateAll();
                PlayerRefs.Reset();
                if (!cloneTemplateScene) Spawning.ResetSceneWideCleanupState();
            }
        }

        // Clears the inside state left by another save when this is a new game, and says whether it is.
        private static bool ClearInsideStateOnNewGame(string sceneName, bool isSupportedExteriorScene)
        {
            // New-game check: clear the "player is inside" data left over from the previous save, only in a real region scene and while no restore is in progress.
            bool restoreInProgress = false;
            try
            {
                restoreInProgress = SaveGameSystem.IsRestoreInProgress() || SaveGameSystem.IsSceneRestoreInProgress();
            }
            catch (System.Exception exception) { ModLogger.ErrorOnce("[NEW-GAME] Reading whether a restore is in progress failed", exception); }

            var timeOfDay = GameManager.GetTimeOfDayComponent();
            bool looksLikeNewGame = isSupportedExteriorScene && !restoreInProgress
                                    && timeOfDay != null && timeOfDay.GetHoursPlayedNotPaused() < 0.05f;

            if (!looksLikeNewGame && ModLogger.IsVerbose && timeOfDay != null && timeOfDay.GetHoursPlayedNotPaused() < 0.05f)
            {
                ModLogger.Info($"[NEW GAME] Cleanup SKIPPED (scene={sceneName}, supported={isSupportedExteriorScene}, restore={restoreInProgress}).");
            }

            if (looksLikeNewGame)
            {
                // The saved local position has to go too; clearing only insideKey would
                // leave the old clone-scene point in PlayerPrefs and teleport the player there.
                SaveData.ClearSavedPlayerInsideState();
                if (ModLogger.IsVerbose)
                    ModLogger.Info("[NEW GAME] PlayerInside data left over from a previous save was cleared.");
            }
            return looksLikeNewGame;
        }

        // The building the player is to appear inside in this scene, or an empty text.
        private static string FindBuildingPlayerAppearsIn(string sceneName, bool isSupportedExteriorScene, bool looksLikeNewGame)
        {
            // Find out which clone scene the player saved in (for the early activation).
            string savedInsideId = SaveData.GetSavedPlayerInsideInstanceId();

            // A mod loaded this scene while the player was inside a building. Like a vanilla door,
            // it puts the player somewhere itself, so the saved state must not pull them back in.
            if (VanillaView.TakeModSceneLoad(sceneName) && !string.IsNullOrEmpty(savedInsideId))
            {
                ModLogger.Info($"[MOD-TRANSITION] The saved 'player is inside {savedInsideId}' state was not used: the mod that loaded the scene decides where the player goes.");
                SaveData.ClearSavedPlayerInsideState();
                savedInsideId = "";
            }

            // Coming back from a scene SI does not clone (the concentrator's mine): the player
            // arrives inside the building, as if they had saved there.
            if (isSupportedExteriorScene && !string.IsNullOrEmpty(PlayerLocation.PendingArrivalInstance))
            {
                if (InsideFlag.SceneOwnsInstanceId(sceneName, PlayerLocation.PendingArrivalInstance)) savedInsideId = PlayerLocation.PendingArrivalInstance;
                else PlayerLocation.ForgetPendingArrival();
            }

            // Stale entry from another save: if no building in this region answers to the saved id, it cannot describe where the player stands now; tested only in a real region scene.
            if (isSupportedExteriorScene && !string.IsNullOrEmpty(savedInsideId)
                && !InsideFlag.SceneOwnsInstanceId(sceneName, savedInsideId))
            {
                ModLogger.Info($"[STALE-SAVE] The saved 'player inside' entry ({savedInsideId}) does not belong to this region ({sceneName}) - left over from another save, cleared.");
                SaveData.ClearSavedPlayerInsideState();
                savedInsideId = "";
            }

            // The save file outranks the record: a save that put the player in a parked room
            // means "inside that building", whatever the record says (see SaveData.cs).
            if (isSupportedExteriorScene && !looksLikeNewGame)
                savedInsideId = SaveData.RepairInsideRecordFromSavePosition(sceneName, savedInsideId);
            return savedInsideId;
        }

        // Blacks the screen out until the scene's buildings are ready, with a time limit.
        private static void HoldScreenForBuildings(int expectedInstanceCount)
        {
            // At least one instance to load: hold the screen black until the mod is done.
            if (expectedInstanceCount > 0)
            {
                // Open the load window: for its duration the expensive scene scans are shared by all buildings.
                SceneScan.SetLoadPhase(true);

                s_ScreenHeldBlack = true;
                CameraFade.FadeOut(0f, 0f, null);
                ShowLoadingOverlay();
                if (ModLogger.IsVerbose)
                    ModLogger.Info($"[SCREEN-HOLD] Screen blacked out, {expectedInstanceCount} instances will load.");

                // Safety: force the screen open if the mod is not done within 60 seconds.
                MelonCoroutines.Start(ScreenHoldFailsafe());
            }
        }

        // Builds or reattaches the player's building first and queues the others of this scene.
        private static void StartInteriorsOfScene(string sceneName, string savedInsideId)
        {
            // Separate the priority instance (the one the player is inside) from the rest.
            SeamlessInteriorInstance priorityInstance = null;
            var deferredConfigs = new List<InteriorConfig>();

            foreach (var config in InteriorCatalog.SupportedInteriors)
            {
                if (sceneName != config.ExteriorSceneName) continue;

                string key = config.ResolvedInstanceId;
                if (!InteriorRegistry.ActiveInteriors.ContainsKey(key))
                    InteriorRegistry.ActiveInteriors.Add(key, new SeamlessInteriorInstance(config));

                var instance = InteriorRegistry.ActiveInteriors[key];
                bool playerSavedInside = !string.IsNullOrEmpty(savedInsideId) && savedInsideId == key;

                if (playerSavedInside)
                {
                    // This instance has priority - start it immediately.
                    if (instance.InteriorPersisted && instance.MasterInterior != null)
                    {
                        instance.MasterInterior.SetActive(true);
                        if (ModLogger.IsVerbose)
                            ModLogger.Info($"[EARLY-ACTIVATE] Persist flow: {key} activated early (the player saved inside).");
                        MelonCoroutines.Start(ReattachPersistedInterior(instance, true));
                    }
                    else if (!instance.RunCompleted)
                    {
                        priorityInstance = instance;
                        instance.BuildQueued = true;
                        MelonCoroutines.Start(FadeScreenForInteriorLoad(instance));
                        MelonCoroutines.Start(WaitForPlayerThenRun(instance, true));
                    }
                }
                else
                {
                    // This instance is deferred.
                    deferredConfigs.Add(config);
                    if (!instance.RunCompleted && !instance.InteriorPersisted) instance.BuildQueued = true;

                    // Persist flows are never deferred.
                    if (instance.InteriorPersisted && instance.MasterInterior != null)
                    {
                        MelonCoroutines.Start(ReattachPersistedInterior(instance, false));
                        deferredConfigs.Remove(config);
                    }
                }
            }

            // Start the non-priority instances with a delay.
            if (deferredConfigs.Count > 0)
            {
                MelonCoroutines.Start(StartDeferredInstances(deferredConfigs, priorityInstance));
            }
        }

        private const float PRIORITY_INSTANCE_MAXIMUM_WAIT_SECONDS = 30f;
        private const float PLAYER_PLACEMENT_MAXIMUM_WAIT_SECONDS = 10f;

        private static IEnumerator StartDeferredInstances(List<InteriorConfig> configs, SeamlessInteriorInstance priorityInstance)
        {
            // Wait for the priority instance to finish, if there is one; asked every frame, since every half second of polling kept the loading screen up longer.
            if (priorityInstance != null)
            {
                float giveUpAt = Time.time + PRIORITY_INSTANCE_MAXIMUM_WAIT_SECONDS;
                while (!priorityInstance.RunCompleted && Time.time < giveUpAt)
                    yield return null;
            }

            // Nearest first: scene loads take turns, and the loading screen waits only for the buildings near the player.
            float placementGiveUpAt = Time.time + PLAYER_PLACEMENT_MAXIMUM_WAIT_SECONDS;
            Vector3 playerPosition;
            while (!TryGetPlacedPlayerPosition(out playerPosition) && Time.time < placementGiveUpAt)
                yield return null;
            bool playerPlaced = TryGetPlacedPlayerPosition(out playerPosition);
            int leftForLater = 0, started = 0;
            if (playerPlaced)
                configs.Sort((first, second) => NoGarbageMath.SquaredLength(NoGarbageMath.Sub(first.FallbackPosition, playerPosition))
                    .CompareTo(NoGarbageMath.SquaredLength(NoGarbageMath.Sub(second.FallbackPosition, playerPosition))));

            foreach (var config in configs)
            {
                string key = config.ResolvedInstanceId;
                if (!InteriorRegistry.ActiveInteriors.ContainsKey(key)) continue;
                var instance = InteriorRegistry.ActiveInteriors[key];
                if (!instance.RunCompleted && !instance.InteriorPersisted)
                {
                    // A far building is left for the distance check during play (OnDemandBuild.cs).
                    if (IsOnDemandBuildEnabled && playerPlaced && instance.DistanceFrom(playerPosition) > OnDemandBuild.OnDemandBuildRange)
                    {
                        instance.BuildQueued = false;
                        leftForLater++;
                        continue;
                    }
                    MelonCoroutines.Start(WaitForPlayerThenRun(instance, false));
                    started++;
                }
            }

            // The house types left for later are loaded now, behind the loading screen.
            if (IsOnDemandBuildEnabled && playerPlaced && leftForLater > 0 && configs.Count > 0)
                MelonCoroutines.Start(OnDemandBuild.PrewarmRegionTemplates(configs[0].ExteriorSceneName));

            // Nothing near the player to build: no Run will finish to close the load, so it is closed here.
            if (started == 0 && priorityInstance == null)
                MelonCoroutines.Start(Environment.TryBatchUpdateEnvironment());

            if (leftForLater > 0)
                ModLogger.Info($"[ON-DEMAND] {leftForLater} buildings farther than {OnDemandBuild.OnDemandBuildRange:F0} m are built when the player comes near them.");
        }

        internal static bool TryGetPlacedPlayerPosition(out Vector3 position)
        {
            position = Vector3.zero;
            Transform playerTransform = GameManager.GetPlayerTransform();
            if (playerTransform == null) return false;
            position = playerTransform.position;
            return NoGarbageMath.SquaredLength(position) > 1f;
        }

        internal static bool IsBuiltForPlay(SeamlessInteriorInstance instance)
        {
            return instance.RunCompleted && !instance.IsCloningRoutineActive && !instance.InteriorPersisted;
        }

        // The buildings within the window dressing range: the ones the player can see into or reach in the first seconds of play.
        private const float EARLY_RELEASE_NEARBY_RANGE = OutsideInPortals.OUTSIDE_IN_DRESSING_RANGE;
        private const float EARLY_RELEASE_MAXIMUM_WAIT_SECONDS = 60f;

        // Opens the loading screen once the player's own building and the nearby ones are built; the far ones finish behind it and the batch fix still runs when they are done.
        private static IEnumerator ReleaseScreenWhenNearbyBuilt(string regionSceneName, string savedInsideId)
        {
            float startedAt = Time.realtimeSinceStartup;
            float giveUpAt = Time.time + EARLY_RELEASE_MAXIMUM_WAIT_SECONDS;
            SeamlessInteriorInstance environmentSource = null;
            int stillBuilding = 0;
            while (s_ScreenHeldBlack && Time.time < giveUpAt)
            {
                if (NearbyBuildingsBuilt(regionSceneName, savedInsideId, out environmentSource, out stillBuilding)) break;
                yield return null;
            }

            // Every building done: the batch environment fix opens the screen as before.
            if (!s_ScreenHeldBlack || environmentSource == null || stillBuilding == 0) yield break;

            // A couple more frames, so the renderers come up.
            yield return null;
            yield return null;
            if (!s_ScreenHeldBlack) yield break;

            Environment.UpdateGlobalEnvironment(environmentSource);
            foreach (var instance in InteriorRegistry.ActiveInteriors.Values)
            {
                if (instance == null || instance.Config == null || instance.Config.ExteriorSceneName != regionSceneName) continue;
                if (!IsBuiltForPlay(instance) || instance.MasterInterior == null) continue;
                Environment.ShowCloneRenderers(instance);
                Interactivity.RestoreInteriorItemColliders(instance);
            }
            OutsideInPortals.PrewarmBuildingFrostSheet();

            ReleaseHeldScreen();
            CameraFade.FadeIn(0.5f, 0f, null);
            MelonCoroutines.Start(PlayerLocation.FinishPendingArrival());
            ModLogger.Info($"[SCREEN-RELEASE] Early: the player's building and those within {EARLY_RELEASE_NEARBY_RANGE:F0} m are built, opening the screen; {stillBuilding} far buildings finish behind it (waited {(Time.realtimeSinceStartup - startedAt) * 1000f:F0} ms).");
        }

        // True when the saved-inside building and every building near the player are built and at least one of them can lend the environment fix.
        private static bool NearbyBuildingsBuilt(string regionSceneName, string savedInsideId, out SeamlessInteriorInstance environmentSource, out int stillBuilding)
        {
            environmentSource = null;
            stillBuilding = 0;
            Vector3 playerPosition;
            if (!TryGetPlacedPlayerPosition(out playerPosition)) return false;

            float nearestBuilt = float.MaxValue;
            float nearbySquared = EARLY_RELEASE_NEARBY_RANGE * EARLY_RELEASE_NEARBY_RANGE;
            foreach (var instance in InteriorRegistry.ActiveInteriors.Values)
            {
                if (instance == null || instance.Config == null || instance.Config.ExteriorSceneName != regionSceneName) continue;
                bool savedInside = instance.Config.ResolvedInstanceId == savedInsideId;
                float squaredDistance = NoGarbageMath.SquaredLength(NoGarbageMath.Sub(instance.Config.FallbackPosition, playerPosition));
                if (IsBuiltForPlay(instance))
                {
                    if (savedInside) { environmentSource = instance; nearestBuilt = -1f; }
                    else if (squaredDistance < nearestBuilt) { environmentSource = instance; nearestBuilt = squaredDistance; }
                    continue;
                }
                // A building left for later (OnDemandBuild.cs) is not waited for; the templates prepared for it are.
                if (OnDemandBuild.s_TemplatePrewarmPending) return false;
                if (!savedInside && !instance.BuildQueued && !instance.IsCloningRoutineActive) continue;
                if (savedInside || squaredDistance <= nearbySquared) return false;
                stillBuilding++;
            }
            return environmentSource != null;
        }

        // Closes what OnSceneWasInitialized opened for the persist flow; one release is enough however many buildings the region reattached.
        private static bool s_PersistReleasePending = false;

        private static IEnumerator ReleaseLoadingScreenAfterPersist(string regionSceneName)
        {
            if (s_PersistReleasePending) yield break;
            s_PersistReleasePending = true;

            // Wait for every building in this region: some clones come from the persist cache, others are rebuilt by Run().
            float timeout = 30f;
            float elapsed = 0f;
            while (elapsed < timeout)
            {
                bool allDone = true;
                foreach (var instance in InteriorRegistry.ActiveInteriors.Values)
                {
                    if (instance.Config.ExteriorSceneName != regionSceneName) continue;

                    if (instance.IsCloningRoutineActive || instance.InteriorPersisted || instance.BuildQueued)
                    {
                        allDone = false;
                        break;
                    }
                }
                if (allDone) break;

                yield return new WaitForSeconds(0.25f);
                elapsed += 0.25f;
            }

            s_PersistReleasePending = false;

            // A Run() in flight owns the release: it calls Environment.TryBatchUpdateEnvironment when
            // it finishes, and that does the full job including the environment fix.
            if (Safehouse.IsAnyCloningActive()) yield break;

            SceneScan.SetLoadPhase(false);

            if (s_ScreenHeldBlack)
            {
                OutsideInPortals.PrewarmBuildingFrostSheet();
                ReleaseHeldScreen();
                CameraFade.FadeIn(0.5f, 0f, null);
                MelonCoroutines.Start(PlayerLocation.FinishPendingArrival());

                if (ModLogger.IsVerbose)
                    ModLogger.Info("[SCREEN-RELEASE] Persist flow: clones reattached, opening the screen.");
            }
        }

        private static IEnumerator ScreenHoldFailsafe()
        {
            float maximumWait = 60f;
            float waited = 0f;
            while (s_ScreenHeldBlack && waited < maximumWait)
            {
                yield return new WaitForSeconds(1f);
                waited += 1f;
            }

            if (s_ScreenHeldBlack)
            {
                ModLogger.Warning("[SCREEN-FAILSAFE] 60 seconds elapsed, force-opening the screen!");
                ReleaseHeldScreen();
                CameraFade.FadeIn(0.5f, 0f, null);
            }

            // An early-opened screen leaves far buildings building: their scans keep sharing the load window until they are done.
            while (Safehouse.IsAnyCloningActive() && waited < maximumWait)
            {
                yield return new WaitForSeconds(1f);
                waited += 1f;
            }

            // The load window has to be closed here too: if Environment.TryBatchUpdateEnvironment never
            // completes, stale scan results must not be used for the rest of the session.
            SceneScan.SetLoadPhase(false);
        }

        public override void OnSceneWasUnloaded(int buildIndex, string sceneName)
        {
            // Scene change: clear the screen blackout flag (it may have been left set).
            ReleaseHeldScreen();

            // The scene is being torn down so cached references are dead; the load window closes only when a real region scene unloads, not for the mod's own additive scenes.
            bool unloadedSupportedExterior = false;
            foreach (var config in InteriorCatalog.SupportedInteriors)
            {
                if (sceneName == config.ExteriorSceneName) { unloadedSupportedExterior = true; break; }
            }

            InvalidateCachesOnUnload(unloadedSupportedExterior);

            ForgetUnloadedRegionState(unloadedSupportedExterior);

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
            foreach (var instance in InteriorRegistry.ActiveInteriors.Values)
            {
                if (sceneName == instance.Config.ExteriorSceneName)
                {
                    if (instance.RunCompleted && instance.MasterInterior != null)
                    {
                        KeepFinishedInteriorAlive(instance);
                        continue;
                    }

                    ForgetDestroyedInterior(instance);
                }
            }

            // Clear the template snapshots: a load cut short by this unload never reached its own cleanup.
            Environment.DestroyPristineTemplates();
        }

        // Drops the cached scene references that the unload makes stale.
        private static void InvalidateCachesOnUnload(bool unloadedSupportedExterior)
        {
            if (unloadedSupportedExterior || !SceneScan.InLoadPhase)
            {
                SceneScan.InvalidateAll();
                PlayerRefs.Reset();
                Environment.PruneStrippedMaterialCache();
            }
            else
            {
                SceneScan.InvalidateVolatile();
            }
        }

        // Forgets what belonged to the region being torn down.
        private static void ForgetUnloadedRegionState(bool unloadedSupportedExterior)
        {
            // A queued gear restore describes the region being torn down and is dropped so it is not replayed into the next one.
            if (unloadedSupportedExterior)
                PreventGearManagerDuplicationPatch.DiscardDeferred();

            // Builds asked for in the region being torn down, and its one-time load batch, go with it (OnDemandBuild.cs).
            if (unloadedSupportedExterior)
            {
                OnDemandBuild.ResetPriorityBuild();
                Environment.ForgetRegionBatch();
                FrozenTime.ResetClosedInteriorClock();
            }

            // The game's "junk cleared" flag goes back to the region's own value before the
            // next scene's restore reads it. (see Junk.cs)
            if (unloadedSupportedExterior)
                Junk.EndJunkFlagView();

            // The chimneys and shell renderers the exterior fire effects were driving go with the
            // region. (see ExteriorFireEffects.cs)
            if (unloadedSupportedExterior)
                ExteriorFireEffects.ForgetExteriorFireEffects();

            // The shells measured for window dressing go with the region.
            if (unloadedSupportedExterior)
                OutsideInPortals.ForgetShellWorldMeshes();

            // The region records read for pre-mod save lookups go with the region.
            if (unloadedSupportedExterior)
                LegacyImport.ForgetLegacyRegionSaves();
        }

        // Moves a finished clone out of the scene so it survives the unload.
        private static void KeepFinishedInteriorAlive(SeamlessInteriorInstance instance)
        {
            // PERSIST: keep the finished clone alive across the scene change so
            // it does not have to be rebuilt from scratch on the way back.
            UnityEngine.Object.DontDestroyOnLoad(instance.MasterInterior);
            instance.MasterInterior.SetActive(false);
            instance.InteriorPersisted = true;

            if (ModLogger.IsVerbose)
                ModLogger.Info($"[PERSIST] {instance.Config.InteriorSceneBaseName} moved to DontDestroyOnLoad.");

            // Scene-bound references are dead; only the clone itself survives.
            instance.ExteriorShell = null;
            instance.ExteriorEffects = null;
            instance.WatchdogStarted = false;

            // Those objects belonged to the region being torn down, so the next show pass must look again instead of trusting dead references.
            instance.HiddenOutsiders.Clear();
            instance.OutsidersRecorded = false;

            // Retire the running watchdog by bumping WatchdogGeneration, so it does not keep ticking in the next scene next to a second one.
            instance.WatchdogGeneration++;

            if (instance.CustomKillers != null) instance.CustomKillers.Clear();
            instance.BuildQueued = false;

        }

        // Resets a building whose unfinished clone is destroyed with the scene.
        private static void ForgetDestroyedInterior(SeamlessInteriorInstance instance)
        {
            instance.RunCompleted = false;
            instance.ExteriorShell = null;
            instance.ExteriorEffects = null;
            instance.MasterInterior = null;
            instance.InteriorTrigger = null;
            instance.SceneDisabledRenderers.Clear();
            instance.WatchdogStarted = false;
            instance.WatchdogGeneration++;
            instance.InteriorPersisted = false;

            // The clone is gone and its contents with it, so the next Run() has to fill it again (the persist path deliberately does not reset this).
            instance.ContentHydrated = false;
            instance.HydrationInProgress = false;
            instance.FiresRestored = false;
            instance.BuildQueued = false;
            instance.SpawnedPlaceableGuids.Clear();
            instance.LegacyRemovedGuids.Clear();
            instance.SpawnedShouldBeActive.Clear();
            instance.ClearOrphans();
            instance.ClearLightingModeParts();
            instance.LegacyImport = LegacyImportState.Unknown;
            instance.LegacySource = LegacySourceKind.None;
            instance.LegacySourceId = null;
            instance.LegacyRawBlob = null;

            // The clone was destroyed, so the references to the hidden junk objects are dead and the new clone takes its state from the save file.
            instance.JunkCleared = false;
            instance.JunkClearedObjects.Clear();

            // See the persist path above: the objects this list names went with the
            // old scene.
            instance.HiddenOutsiders.Clear();
            instance.OutsidersRecorded = false;

            if (instance.CustomKillers != null) instance.CustomKillers.Clear();
        }


        // Cloning needs a valid player position, so it waits for the player to be placed
        // in the world before Run() starts.
        private static IEnumerator WaitForPlayerThenRun(SeamlessInteriorInstance instance, bool playerSavedInside = false)
        {
            // Shorter wait when the player is inside - start loading straight away.
            float timeout = playerSavedInside ? 2f : 10f;
            float elapsed = 0f;

            while (elapsed < timeout)
            {
                Transform playerTransform = GameManager.GetPlayerTransform();
                if (playerTransform != null && playerTransform.position.sqrMagnitude > 1f) break;

                yield return null;
                elapsed += 0.5f;
            }

            // A parked clone is not where the game put the player; hold them at the shell (real ground) until the early activation in Run moves them inside.
            if (playerSavedInside && instance.Config.IsParked)
            {
                var playerManager = GameManager.GetPlayerManagerComponent();
                Transform playerTransform = GameManager.GetPlayerTransform();

                if (playerManager != null && playerTransform != null)
                {
                    playerManager.TeleportPlayer(instance.Config.FallbackPosition, playerTransform.rotation);
                    ModLogger.Info($"[PARK] {instance.Config.ResolvedInstanceId}: player held at the shell until the parked clone is built.");
                }
            }

            // A door or another mod may have asked for this building first (OnDemandBuild.cs).
            if (instance.RunCompleted || instance.IsCloningRoutineActive)
            {
                if (instance.RunCompleted) instance.BuildQueued = false;
                yield break;
            }

            MelonCoroutines.Start(Run(instance, playerSavedInside));
        }

        private static IEnumerator FadeScreenForInteriorLoad(SeamlessInteriorInstance instance)
        {
            // Black out immediately; FadeOut after BurnInBlack is harmless, they stack.
            Il2Cpp.CameraFade.FadeOut(0f, 0f, null);

            if (ModLogger.IsVerbose)
                ModLogger.Info($"[FADE] {instance.Config.ResolvedInstanceId}: screen blacked out, loading the clone scene...");

            // Wait for Run() to complete.
            float maximumWait = 30f;
            float waited = 0f;
            while (!instance.RunCompleted && waited < maximumWait)
            {
                yield return new WaitForSeconds(0.2f);
                waited += 0.2f;
            }

            // A couple more frames, so the renderers come up.
            yield return null;
            yield return null;

            // Fade the screen back in - BUT only if s_ScreenHeldBlack is false.
            // If it is still true, Environment.TryBatchUpdateEnvironment will do it.
            if (!s_ScreenHeldBlack)
            {
                Il2Cpp.CameraFade.FadeIn(0.5f, 0f, null);

                if (ModLogger.IsVerbose)
                    ModLogger.Info($"[FADE] {instance.Config.ResolvedInstanceId}: clone scene ready, opening the screen.");
            }
            else if (ModLogger.IsVerbose)
            {
                ModLogger.Info($"[FADE] {instance.Config.ResolvedInstanceId}: clone scene ready but other instances are still pending, the screen was not opened.");
            }
        }

        // Brings a clone that survived the scene change (see PERSIST above) back into the
        // new region scene, instead of rebuilding it from scratch.
        private static IEnumerator ReattachPersistedInterior(SeamlessInteriorInstance instance, bool playerSavedInside = false)
        {
            // Keep the wait very short when the player is inside.
            float timeout = playerSavedInside ? 2f : 10f;
            float elapsed = 0f;
            while (elapsed < timeout)
            {
                Transform playerTransform = GameManager.GetPlayerTransform();
                if (playerTransform != null && playerTransform.position.sqrMagnitude > 1f) break;
                yield return null;
                elapsed += 0.5f;
            }

            var exteriorScene = SceneRootView.RealSceneByName(instance.Config.ExteriorSceneName);
            if (exteriorScene.isLoaded && instance.MasterInterior != null)
            {
                UnityEngine.SceneManagement.SceneManager.MoveGameObjectToScene(instance.MasterInterior, exteriorScene);
            }

            Environment.AlignWithExteriorShell(instance);

            // Player inside: activate immediately and close the shell.
            if (playerSavedInside && instance.MasterInterior != null)
            {
                instance.MasterInterior.SetActive(true);
                if (instance.ExteriorShell != null) instance.ExteriorShell.SetActive(false);

                // Back from another scene through one of the building's doors.
                if (PlayerLocation.TryTakePendingArrival(instance, out Vector3 arrival, false))
                {
                    yield return null;   // colliders up first
                    GameManager.GetPlayerManagerComponent().TeleportPlayer(InteriorQueries.EnsureAboveGround(arrival, instance), GameManager.GetPlayerTransform().rotation);
                }
            }

            RefreshPersistedInteriorBounds(instance);

            instance.InteriorPersisted = false;

            // Put this clone's fires back in front of FireManager: the persist path does not go through Run(), and a fire not in its lists is left out of the next save.
            SaveData.RegisterCloneFiresWithManager();

            // In the persist flow the clone survives, so the junk state is re-synchronised from the save file.
            Junk.RestoreJunkState(instance);

            // A persisted clone normally still holds its content, so this is a no-op except when the player never went near the building and is put straight back inside.
            if (playerSavedInside)
                Hydration.EnsureHydratedNow(instance, "persisted + player saved inside");

            Visibility.InitializeVisibilityAndWatchdog(instance);

            // Release the loading screen and the shared scan window on the persist path, which does not go through Run(); Environment.TryBatchUpdateEnvironment is avoided because its orphan cleanup would destroy objects the game is still restoring.
            MelonCoroutines.Start(ReleaseLoadingScreenAfterPersist(instance.Config.ExteriorSceneName));

            PutPlayerBackAfterPersist(instance);

            if (ModLogger.IsVerbose)
                ModLogger.Info($"[PERSIST] Clone interior reattached to {instance.Config.ExteriorSceneName}: {instance.Config.InteriorSceneBaseName}");
        }

        // Finds the kept clone's trigger again and refreshes its bounds and weather killers.
        private static void RefreshPersistedInteriorBounds(SeamlessInteriorInstance instance)
        {
            // The trigger reference was lost with the old scene; recover it from the clone.
            if (instance.InteriorTrigger == null && instance.MasterInterior != null)
            {
                var killer = instance.MasterInterior.transform.Find("ParticleKiller");
                if (killer != null)
                    instance.InteriorTrigger = killer.GetComponent<BoxCollider>();
            }

            Bounds interiorBounds = Environment.ComputeLocalInteriorBounds(instance.MasterInterior, instance.Config.BoundsRadius);

            // Refresh the InteriorTrigger bounds with the padded version too
            // (used by the IsPositionInside fallback).
            if (instance.InteriorTrigger != null)
            {
                Bounds expandedBounds = interiorBounds;
                expandedBounds.Expand(InteriorWeather.TRIGGER_PADDING);
                instance.InteriorTrigger.center = expandedBounds.center;
                instance.InteriorTrigger.size = expandedBounds.size;
            }

            InteriorWeather.SetupWeatherParticleKillersOnly(instance, interiorBounds);

            Safehouse.ApplySafehouseCustomizationFix(instance);
        }

        // Puts a player inside the kept clone at the saved spot, or lifts them above the floor.
        private static void PutPlayerBackAfterPersist(SeamlessInteriorInstance instance)
        {
            // After a persist the player may be below the floor - correct with the saved position.
            Transform fixedPlayerTransform = GameManager.GetPlayerTransform();
            if (fixedPlayerTransform != null && instance.MasterInterior != null && instance.MasterInterior.activeSelf)
            {
                if (instance.IsPositionInside(fixedPlayerTransform.position))
                {
                    // PRIORITY 1: use the saved local-space position
                    // (only when the save belongs to this instance - see SaveData.GetSavedPlayerLocalPosition)
                    string instanceId = instance.Config.ResolvedInstanceId;
                    Vector3? savedLocalPosition = SaveData.GetSavedPlayerLocalPosition(instanceId);
                    Quaternion? savedLocalRotation = SaveData.GetSavedPlayerLocalRotation(instanceId);

                    if (savedLocalPosition.HasValue)
                    {
                        Vector3 restoredWorldPosition = instance.MasterInterior.transform.TransformPoint(savedLocalPosition.Value);
                        Quaternion restoredWorldRotation = savedLocalRotation.HasValue
                            ? instance.MasterInterior.transform.rotation * savedLocalRotation.Value
                            : fixedPlayerTransform.rotation;

                        GameManager.GetPlayerManagerComponent().TeleportPlayer(restoredWorldPosition, restoredWorldRotation);
                        if (ModLogger.IsVerbose)
                            ModLogger.Info($"[PERSIST-FIX] Corrected using the saved local position: {restoredWorldPosition}");
                    }
                    else
                    {
                        // Fallback: EnsureAboveGround
                        Vector3 correctedPosition = InteriorQueries.EnsureAboveGround(fixedPlayerTransform.position, instance);
                        if (correctedPosition.y - fixedPlayerTransform.position.y > 0.1f)
                        {
                            fixedPlayerTransform.position = correctedPosition;
                            if (ModLogger.IsVerbose)
                                ModLogger.Info($"[PERSIST-FIX] Player Y corrected (fallback): {correctedPosition}");
                        }
                    }
                }
            }
        }

        // The full clone pipeline for one building: load the interior scene, clone it, align it with the shell, roll the loot, restore the saved data and hand it to the visibility watchdog.
        internal static IEnumerator Run(SeamlessInteriorInstance instance, bool playerSavedInside = false)
        {
            if (instance.IsCloningRoutineActive) yield break;
            instance.IsCloningRoutineActive = true;
            var trace = PerfTrace.Start();
            trace?.Begin();

            // First: does the data on disk belong to this playthrough? The game reuses slot names of deleted saves; runs once per save (see SaveIdentity.cs).
            SaveIdentity.EnsureSaveIdentity();

            Spawning.CheckNewGameLootLock(instance);
            trace?.End("identity");

            // Wait for the scene load lock through IsLoadingInteriorScene, so a lock left by an interrupted load cannot stop the remaining buildings from being cloned.
            while (IsLoadingInteriorScene || OnDemandBuild.IsWaitingBehindPriorityBuild(instance))
                yield return null;

            float sceneWait = Time.realtimeSinceStartup;
            TakeSceneLoadLock();
            OnDemandBuild.NotePriorityBuildTookLock(instance);
            yield return Environment.LoadInteriorScenes(instance);
            ReleaseSceneLoadLock();
            if (trace != null) trace.Add("scene-load(wall-clock)", (Time.realtimeSinceStartup - sceneWait) * 1000.0);
            trace?.Begin();

            // If the game tried to restore the region's loose gear while that scene was
            // coming in, it was turned away - run it now that the window has closed.
            PreventGearManagerDuplicationPatch.ReplayIfDeferred();

            // During play the strip is spread over frames; behind the loading screen or with the player inside it runs at once.
            bool spreadOverFrames = !playerSavedInside && !s_ScreenHeldBlack && !OnDemandBuild.IsDoorBuildHoldingScreen;
            yield return Environment.PrepareMasterInterior(instance, spreadOverFrames);
            if (instance.MasterInterior == null) { instance.IsCloningRoutineActive = false; instance.BuildQueued = false; OnDemandBuild.FinishPriorityBuild(instance); yield break; }
            if (spreadOverFrames) yield return null;
            long stepStart = PerfProbe.Begin();
            Environment.AlignWithExteriorShell(instance);
            PerfProbe.Step("align", stepStart);
            trace?.End("prepare");

            // Early activation: if the player saved inside this scene, activate MasterInterior right away and move the player to the spawn position.
            if (playerSavedInside && instance.MasterInterior != null)
            {
                instance.MasterInterior.SetActive(true);
                if (instance.ExteriorShell != null) instance.ExteriorShell.SetActive(false);

                // Move the player to the position they saved at (and keep them off the floor).
                Transform playerTransform = GameManager.GetPlayerTransform();
                if (playerTransform != null)
                {
                    // One frame, so the colliders become active.
                    yield return null;

                    PlacePlayerInSavedRoom(instance, playerTransform);
                }

                if (ModLogger.IsVerbose)
                    ModLogger.Info($"[EARLY-ACTIVATE] Run flow: {instance.Config.ResolvedInstanceId} activated early, the player was spawned inside.");
            }

            trace?.Begin();
            stepStart = PerfProbe.Begin();
            Spawning.HandleInitialPlaceables(instance);
            PerfProbe.Step("first-furniture", stepStart);
            trace?.End("first-furniture");
            // Behind the loading screen every building takes the short waits of the one the player loaded in: nobody sees it, and the long ones kept the screen black for seconds.
            if (!playerSavedInside && !s_ScreenHeldBlack && !OnDemandBuild.IsUrgentBuild(instance))
                yield return new WaitForSeconds(0.5f);
            else
                yield return null;

            ImportSavedContents(instance, trace);
            yield return null;
            ActivateInteriorUnseen(instance, trace);

            // Give container Awake time to fire.
            // Minimal wait when the player is inside or the loading screen is up; the normal delay otherwise.
            if (!playerSavedInside && !s_ScreenHeldBlack && !OnDemandBuild.IsUrgentBuild(instance))
                yield return new WaitForSeconds(3f);
            else
                yield return new WaitForSeconds(0.5f);

#if SI_MULTIPLAYER
            if (MultiplayerCompat.IsInstalled) Hydration.GuardedCall(() => SharedWorld.RememberAuthoredGuids(instance), instance.Config.ResolvedInstanceId, "authored ids");
#endif

            long stepStartAfterEnvironment = PrepareRoomEnvironment(instance, playerSavedInside, trace);

            long stepStartAfterHandover = HandOverBuiltBuilding(instance, trace, stepStartAfterEnvironment);

            FinishBuilding(instance, playerSavedInside, trace, stepStartAfterHandover);
        }

        // Puts the player back where they saved, or at the best spot known inside this building.
        private static void PlacePlayerInSavedRoom(SeamlessInteriorInstance instance, Transform playerTransform)
        {
            Vector3 safePosition;
            Quaternion safeRotation = playerTransform.rotation;

            // PRIORITY 1: the saved local-space position (most reliable)
            // (only when the save belongs to this instance - see SaveData.GetSavedPlayerLocalPosition)
            string instanceId = instance.Config.ResolvedInstanceId;
            Vector3? savedLocalPosition = SaveData.GetSavedPlayerLocalPosition(instanceId);
            Quaternion? savedLocalRotation = SaveData.GetSavedPlayerLocalRotation(instanceId);

            // PRIORITY 0: back from another scene through one of the building's doors.
            if (PlayerLocation.TryTakePendingArrival(instance, out Vector3 arrival, false))
            {
                safePosition = InteriorQueries.EnsureAboveGround(arrival, instance);
            }
            else if (savedLocalPosition.HasValue && instance.MasterInterior != null)
            {
                // Convert the local position into the current clone's world space.
                safePosition = instance.MasterInterior.transform.TransformPoint(savedLocalPosition.Value);
                if (savedLocalRotation.HasValue)
                    safeRotation = instance.MasterInterior.transform.rotation * savedLocalRotation.Value;

                if (ModLogger.IsVerbose)
                    ModLogger.Info($"[EARLY-ACTIVATE] Used the saved local position: local={savedLocalPosition.Value} -> world={safePosition}");
            }
            // Priority 1b: no record of where in the room, but the save's own position stands in this parked room, so that spot is where the player was (asked of the real box now that the shell is bound).
            else if (SaveData.s_SavePositionInParkedRoom.HasValue && SaveData.s_SavePositionInParkedRoomId == instanceId
                     && instance.IsPositionInParkedRoom(SaveData.s_SavePositionInParkedRoom.Value, 0f))
            {
                safePosition = InteriorQueries.EnsureAboveGround(SaveData.s_SavePositionInParkedRoom.Value, instance);
                var savedPlayerManager = GameManager.GetPlayerManagerComponent();
                if (savedPlayerManager != null) safeRotation = savedPlayerManager.m_SaveGameRotation;

                ModLogger.Info($"[EARLY-ACTIVATE] {instanceId}: player put back at the save file's own position in the room (X {safePosition.x:F1}, Z {safePosition.z:F1}).");
            }
            // PRIORITY 2: the EntrySpawnPosition fallback
            else if (instance.Config.EntrySpawnPosition != Vector3.zero)
            {
                safePosition = InteriorQueries.EnsureAboveGround(ParkedRoomYaw.ParkedInteriorPoint(instance, instance.Config.EntrySpawnPosition), instance);
            }
            // PRIORITY 3: lift the current position onto the floor
            else
            {
                safePosition = InteriorQueries.EnsureAboveGround(playerTransform.position, instance);
            }

            GameManager.GetPlayerManagerComponent().TeleportPlayer(safePosition, safeRotation);
        }

        // Checks for pre-mod data, rolls and deduplicates spawns and restores the scene's save data.
        private static void ImportSavedContents(SeamlessInteriorInstance instance, PerfTrace trace)
        {
            trace?.Begin();
            long stepStart = PerfProbe.Begin();
            // Pre-mod save check, before Spawning.ProcessSpawnsAndDeduplication: a building visited in the original interior must not roll fresh loot; the data is imported later during hydration.
            LegacyImport.ProbeLegacySave(instance);
            if (LegacyImport.IsLegacyImportPending(instance)) Spawning.SetLootGenerated(instance.Config, true);

            trace?.End("legacy-save");

            // The template's own ids, while it still has them (VanillaIndex.cs).
            VanillaIndex.CaptureVanillaFacts(instance);
#if SI_MULTIPLAYER
            if (MultiplayerCompat.IsInstalled) Hydration.GuardedCall(() => SharedLoot.RememberRoomLoot(instance), instance.Config.ResolvedInstanceId, "random sets");
#endif
            stepStart = PerfProbe.Step("legacy-check+facts", stepStart);
            trace?.Begin();
            Spawning.ProcessSpawnsAndDeduplication(instance, trace);
            stepStart = PerfProbe.Step("spawns+dedup", stepStart);

            trace?.Begin();
            SaveData.DisableInteriorContainerSerialization(instance.MasterInterior);
            SaveData.RestoreSceneSaveData(instance);
            PerfProbe.Step("scene-save-restore", stepStart);
            trace?.End("save-restore");
        }

        // Rolls the loot and switches the clone on with its renderers off, so container Awake runs.
        private static void ActivateInteriorUnseen(SeamlessInteriorInstance instance, PerfTrace trace)
        {
            long stepStart = PerfProbe.Begin();

            // Nothing saved yet: the interior loads for mods as on a first visit, before the spawn roll (SceneLoadReplay.cs).
            trace?.Begin();
            if (!Spawning.HasPersistedLootRecord(instance))
                SceneLoadReplay.LoadBuildingContentForMods(instance);
            stepStart = PerfProbe.Step("content-for-mods", stepStart);
            trace?.End("content-for-mods");
            trace?.Begin();

            // Activate the scene invisibly (so container Awake fires) with the renderers
            // switched off, so the player does not notice.
            if (instance.MasterInterior != null && !instance.MasterInterior.activeSelf)
            {
                // Loot roll before SetActive, while the clone scene is inactive; it only toggles candidate GameObjects and writes the "loot generated" flag.
                Spawning.PerformInitialLootRoll(instance);

                // The existence of the gear JSON (or a pending pre-mod import) decides whether this was saved before; this block must stay conditional, since destroying the component on the first generation crashed the game.
                bool hasExistingSave = Spawning.HasPersistedLootRecord(instance);

                // Last moment the random spawn filters still exist: replay what the player's own save chose before they are destroyed.
                LegacyImport.ApplyLegacyRandomSpawns(instance);

                if (hasExistingSave)
                {
                    var allRandomSpawnObjects = instance.MasterInterior.GetComponentsInChildren<Il2Cpp.RandomSpawnObject>(true);
                    int randomSpawnObjectCount = 0;
                    foreach (var randomSpawnObject in allRandomSpawnObjects)
                    {
                        if (randomSpawnObject != null)
                        {
                            UnityEngine.Object.DestroyImmediate(randomSpawnObject);
                            randomSpawnObjectCount++;
                        }
                    }
                    if (ModLogger.IsVerbose)
                        ModLogger.Info($"[RSO-CLEANUP] {instance.Config.InteriorSceneBaseName}: {randomSpawnObjectCount} RSO components destroyed before SetActive.");
                }

                foreach (var renderer in InteriorScan.Renderers(instance.MasterInterior))
                    if (renderer != null) renderer.enabled = false;

                // Its lights would shine through the walls onto the snow outside until the room closes again.
                OnDemandBuild.HoldLightsOffWhileBuilding(instance);
                stepStart = PerfProbe.Step("loot-roll+hide", stepStart);

                instance.MasterInterior.SetActive(true);
                stepStart = PerfProbe.Step("first-switch-on", stepStart);

                if (ModLogger.IsVerbose)
                    ModLogger.Info($"[GEAR-INIT] {instance.Config.InteriorSceneBaseName} activated invisibly (to trigger container Awake).");
            }
            // Template loot with live physics would fall once the room's colliders go off.
            GearLeak.FreezeGearPhysicsIn(instance.MasterInterior);
            PerfProbe.Step("freeze-physics", stepStart);
            trace?.End("loot-activation");
        }

        // Weather, perimeter and lightmaps of the room; returns the last step's timestamp.
        private static long PrepareRoomEnvironment(SeamlessInteriorInstance instance, bool playerSavedInside, PerfTrace trace)
        {
            // Do not enable the renderers yet: lightmap stripping and the environment fix come first.

            trace?.Begin();
            long stepStart = PerfProbe.Begin();
            Bounds interiorBounds = Environment.ComputeLocalInteriorBounds(instance.MasterInterior, instance.Config.BoundsRadius);

            InteriorWeather.SetupWeatherAndParticles(instance, interiorBounds);

            Environment.AutoResolveOverlappingExternalObjects(instance);

            Environment.SetupSolidPerimeter(instance, interiorBounds);

            // The environment fix itself runs in one batch once all buildings are built.
            Environment.StripBakedLightmaps(instance);
            stepStart = PerfProbe.Step("bounds-weather-perimeter-lightmaps", stepStart);

            // Player is in this scene: bring the renderers and the environment up
            // immediately, no waiting.
            if (playerSavedInside && instance.MasterInterior != null)
            {
                Environment.UpdateGlobalEnvironment(instance);
                Environment.ShowCloneRenderers(instance);

                // Renderers were enabled unconditionally, so the colliders must be too (see Interactivity.cs).
                Interactivity.RestoreInteriorItemColliders(instance);
            }
            trace?.End("light-weather-environment");
            trace?.Begin();
            return stepStart;
        }

        // Marks the building as built, runs the follow-up cleanups and returns the last step's timestamp.
        private static long HandOverBuiltBuilding(SeamlessInteriorInstance instance, PerfTrace trace, long stepStart)
        {
            // Otherwise the renderers stay off - they come up in the batched
            // Environment.UpdateGlobalEnvironment call.
            instance.IsCloningRoutineActive = false;
            instance.RunCompleted = true;
            instance.BuiltAtFrame = Time.frameCount;
            instance.BuildQueued = false;
            OnDemandBuild.FinishPriorityBuild(instance);
            Hydration.GuardedCall(() => SaveData.ClaimWaitingMoves(instance), instance.Config.ResolvedInstanceId, "moved object handover");
            VanillaIndex.UpdateVanillaFacts(instance);
            stepStart = PerfProbe.Step("handover+facts", stepStart);

            // Check whether all instances are ready; if so, run the batched environment fix.
            if (Environment.IsRegionBatchDone) OnDemandBuild.FinishBuildAfterLoad(instance);
            else MelonCoroutines.Start(Environment.TryBatchUpdateEnvironment());
            stepStart = PerfProbe.Step("finish-build", stepStart);

            // Scene-wide cleanups: these run once per scene, not once per building
            // (see Spawning.ResetSceneWideCleanupState).
            Spawning.CleanupOrphanPlaceables();
            stepStart = PerfProbe.Step("orphan-furniture-cleanup", stepStart);
            Spawning.CleanupLostAndFoundBoxes();
            stepStart = PerfProbe.Step("lost-and-found-cleanup", stepStart);

            Safehouse.ApplySafehouseCustomizationFix(instance);
            stepStart = PerfProbe.Step("safehouse-fix", stepStart);
            trace?.End("cleanup");
            trace?.Begin();
            return stepStart;
        }

        // Asks for the contents, starts the visibility watchdog and shows a building finished during play.
        private static void FinishBuilding(SeamlessInteriorInstance instance, bool playerSavedInside, PerfTrace trace, long stepStart)
        {
            // Content: placed furniture, loose items, container contents and the interaction and junk state, from the mod's own JSON per building; filled lazily (Hydration.cs) except for the building the player saved inside.
            if (IsLazyContentEnabled && !playerSavedInside)
            {
                // Covers the case where the player loaded in already standing next to the
                // building; otherwise the watchdog's distance check picks it up later.
                Transform hydratePlayerTransform = GameManager.GetPlayerTransform();
                if (hydratePlayerTransform != null)
                {
                    float distance = Vector3.Distance(hydratePlayerTransform.position, instance.Config.FallbackPosition);
                    Hydration.MaybeRequestHydrationByDistance(instance, distance);
                }
            }
            else
            {
                Hydration.EnsureHydratedNow(instance, playerSavedInside ? "player saved inside" : "lazy loading off");
            }

            stepStart = PerfProbe.Step("hydrate-request", stepStart);
            trace?.End("hydrate-request");
            trace?.Begin();
            Visibility.InitializeVisibilityAndWatchdog(instance);
            OnDemandBuild.ReleaseLightsHeldOffWhileBuilding(instance);
            stepStart = PerfProbe.Step("visibility-init", stepStart);

            // The screen is open, so the environment was already fixed for it: a building finished
            // behind it shows itself instead of waiting for the rest of the region.
            if (!s_ScreenHeldBlack && !playerSavedInside && instance.MasterInterior != null)
            {
                Environment.ShowCloneRenderers(instance);
                Interactivity.RestoreInteriorItemColliders(instance);
                PerfProbe.Step("show-renderers+colliders", stepStart);
            }

            // Fix the wind audio once Run() finishes in a new save.
            MelonCoroutines.Start(InteriorWeather.FixWindAfterRun(instance));

            if (trace != null)
            {
                trace.End("visibility-watchdog");
                trace.Log("PERF-LOAD", instance.Config.ResolvedInstanceId,
                    $"items={InteriorScan.Gear(instance.MasterInterior).Length} furniture={InteriorScan.Placeables(instance.MasterInterior).Length} inside={playerSavedInside}");
            }
        }

        // ─── LOADING OVERLAY (OnGUI based) ───

        // OnGUI runs twice per frame, so GUIStyle objects are built once and refreshed when the screen size changes.
        private static GUIStyle s_NotifyStyle;
        private static GUIStyle s_LoadingStyle;
        private static int s_GuiStyleScreenHeight = -1;

        private static void EnsureGuiStyles()
        {
            if (s_NotifyStyle != null && s_GuiStyleScreenHeight == Screen.height) return;
            s_GuiStyleScreenHeight = Screen.height;

            s_NotifyStyle = new GUIStyle(GUI.skin.label);
            s_NotifyStyle.fontSize = Mathf.RoundToInt(Screen.height * 0.022f);
            s_NotifyStyle.alignment = TextAnchor.UpperCenter;
            s_NotifyStyle.fontStyle = FontStyle.Bold;

            s_LoadingStyle = new GUIStyle(GUI.skin.label);
            s_LoadingStyle.fontSize = Mathf.RoundToInt(Screen.height * 0.026f); // ~28px @ 1080p
            s_LoadingStyle.normal.textColor = new Color(0.75f, 0.75f, 0.75f, 0.85f);
            s_LoadingStyle.alignment = TextAnchor.LowerRight;
            s_LoadingStyle.padding = new RectOffset(0, 30, 0, 20);
        }

        public override void OnGUI()
        {
            // Nothing to draw: bail out in a single line - the common case.
            bool showNotify = s_LightingModeMessageTimer > 0f && !string.IsNullOrEmpty(s_LightingModeMessage);
            bool showLoading = s_ScreenHeldBlack || OnDemandBuild.s_DoorBuildHeldBlack;
            if (!showNotify && !showLoading) return;

            EnsureGuiStyles();

            // ─── LIGHTING MODE NOTIFICATION ───
            if (showNotify)
            {
                float alpha = Mathf.Clamp01(s_LightingModeMessageTimer); // fades out over the last second
                GUIStyle notifyStyle = s_NotifyStyle;
                notifyStyle.normal.textColor = new Color(1f, 0.85f, 0.4f, alpha);

                float boxWidth = Screen.width * 0.4f;
                float boxHeight = Screen.height * 0.08f;
                float boxX = (Screen.width - boxWidth) / 2f;
                float boxY = Screen.height * 0.15f;

                // Semi-transparent background.
                GUI.color = new Color(0f, 0f, 0f, 0.6f * alpha);
                GUI.DrawTexture(new Rect(boxX, boxY, boxWidth, boxHeight), Texture2D.whiteTexture);
                GUI.color = Color.white;

                GUI.Label(new Rect(boxX, boxY + 5, boxWidth, boxHeight), s_LightingModeMessage, notifyStyle);
            }

            // ─── LOADING OVERLAY ───
            if (!showLoading) return;

            // Advance the dot animation (every 0.5 seconds).
            s_LoadingDotsTimer += Time.deltaTime;
            if (s_LoadingDotsTimer >= 0.5f)
            {
                s_LoadingDotsTimer = 0f;
                s_LoadingDotsIndex = (s_LoadingDotsIndex + 1) % 3;
                switch (s_LoadingDotsIndex)
                {
                    case 0: s_LoadingDots = "Loading."; break;
                    case 1: s_LoadingDots = "Loading.."; break;
                    case 2: s_LoadingDots = "Loading..."; break;
                }
            }

            // Full-screen black background.
            GUI.color = Color.black;
            GUI.DrawTexture(new Rect(0, 0, Screen.width, Screen.height), Texture2D.whiteTexture);

            // Text area - the whole screen, aligned to the bottom right corner.
            GUI.color = Color.white;
            GUI.Label(new Rect(0, 0, Screen.width, Screen.height), s_LoadingDots, s_LoadingStyle);
        }

        internal static void ShowLoadingOverlay()
        {
            s_LoadingDots = "Loading...";
            s_LoadingDotsTimer = 0f;
            s_LoadingDotsIndex = 0;
        }

        // Ends the black screen held during loading; the caller fades back in.
        internal static void ReleaseHeldScreen()
        {
            s_ScreenHeldBlack = false;
            HideLoadingOverlay();
        }

        internal static void HideLoadingOverlay()
        {
            s_LoadingDotsTimer = 0f;
            s_LoadingDotsIndex = 0;
        }
    }
}
