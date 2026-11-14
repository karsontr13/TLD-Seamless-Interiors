using System.Collections.Generic;

namespace SeamlessInteriors
{
    // Everything about one building's windows that was set BY HAND, in one row. A field left at its
    // default means "measure it", which is what happens for every building with no row at all.
    internal sealed class BuildingWindowOverride
    {
        // Where a view from outside starts, in centimetres from the room's own glass (+ toward outdoors); NaN means the mod decides.
        public float ViewFromOutsideStartsCentimeters = float.NaN;

        // The room object that holds its window frames when they are not to be seen from outside; only the mesh pieces round paired windows are left out, only while shown from outside.
        public string RoomFramesHiddenFromOutside;

        // Windows left alone completely, by the mod's window index for the shell: no view, no dark
        // sheet, no frost of the mod's; the building's OWN pane, as the game made it.
        public int[] WindowsLeftAlone;

        // Windows fitted by hand, in centimeters. See WindowFit.
        public WindowFit[] Fits;

        // The room has openings with no glass, only a painted outside behind a hole, that are to be windows; asked for building by building.
        public bool OpeningsWithNoGlass;

        // Name prefixes of the building's glass objects, each one a window, for buildings whose glass is spread over many objects; null means one mesh.
        public string[] ShellGlassObjects;

        // The ShellGlassObjects' glass is on meshes the game does not let the CPU read: it is read back from the
        // GPU instead (TryReadSlot). Off everywhere else, so no building already looked at gains a window.
        public bool ShellGlassFromGpu;

        // Windows, by building index, too tall to clean all the way up: a clean wipes only the lowest third of the glass.
        public int[] WindowsCleanedLowerThirdOnly;

        // Bands of glass in the ROOM that are several windows each. See RoomWindowBand.
        public RoomWindowBand[] RoomBands;

        // Glass objects in the room whose windows are taken from the building's: building windows that land inside these boxes become room windows there.
        public string[] RoomWindowsFromBuilding;

        // Glass objects in the room read as many windows from their own geometry (read back from the GPU when unreadable); asked for building by building.
        public string[] RoomManyPaneObjects;

        // Pieces of a many-pane sheet side by side on one wall are joined into one window when the gap is at most this many centimetres; NaN means the ordinary joining.
        public float RoomManyPaneJoinWithinCentimeters = float.NaN;
        // Where the room's views out stand, cm outside the room's glass; NaN = as measured. Far enough out for
        // the thick window snow to stand in front of the picture.
        public float RoomViewOutsideGlassCentimeters = float.NaN;

        // Building glass objects, by name, measured one window each and added after the windows the building's own mesh gives, so those keep their numbers.
        public string[] ExtraShellGlassObjects;

        // Room panes, by object name, that are windows although the game put no painted outside behind them; added after the rule-found windows, each taking its outside from the nearest window on the same wall.
        public string[] RoomWindowsWithoutBackdrop;

        // Room glass, by object name, that gets a view out and nothing else: never paired with a building window and no view in is made for it.
        public string[] RoomGlassViewOutOnly;

        // Room window objects (by name prefix) the rule misses: glass in a slot beside the frame, or not
        // STR_WindowGlassMix. Read from the glass submesh, facing away from the room's middle.
        public string[] RoomGlassSlotObjects;

        // Panes of one glass object further apart than this (centimetres) are separate windows; NaN means 1 m in the room and one window per object outside.
        public float GlassSlotJoinWithinCentimeters = float.NaN;

        // The room already stands on its building: each building window is paired with the nearest
        // same-facing room window within this distance, instead of the whole-pattern fit (the mine).
        public float PairInPlaceWithinCentimeters = float.NaN;

        // Seen from inside, the room's glass keeps the game's own material: SI's frost layer draws the
        // glass texture's dirt past the frame where its UVs run along a strip.
        public bool RoomGlassKeepsOwnMaterial;
        // Room glass, by object name, joined into one window per set however far apart the pieces stand; the outside comes from the nearest window on the same wall.
        public string[][] RoomWindowJoins;

        // The room behind the glass is drawn at this percent of its fitted size when seen from outside (NaN = 100); a per-building tune.
        public float ViewRoomSizePercent = float.NaN;

        // Panes forced onto one camera for the views in by hand: drawn by the screen-aligned wall camera from the mean of the panes' eyes while the named room objects are switched off.
        public OutsideInHandGroup[] ViewInGroups;

        // The same for the views out: room windows forced onto one wall camera by room window number; the building's pieces in the way are hidden as for every wall group.
        public int[][] ViewOutGroups;

        // Each ViewOutGroups camera slid along its wall from the members' mean, in centimetres (+ right as seen from inside); same order as ViewOutGroups, missing = 0.
        public float[] ViewOutGroupSidewaysCentimeters;

        // Where a view from outside is drawn, cm in front of the building's glass (- behind it), for the whole building and per window; NaN uses the global value.
        public float PicturePlaneCentimeters = float.NaN;
        public float[] PicturePlaneCentimetersByWindow;

        // Outdoor snow touching a window is drawn on the glass for the views out; off unless asked for because the search scans the snow round the building.
        public bool GlassSnow;

        // Windows whose snow copied from the room keeps only its sill piece, since the building's window has no bar under it.
        public int[] DriftSillOnly;

        // Snow the game placed over one window of the BUILDING, copied onto another that has none.
        // See CopiedShellDrift.
        public CopiedShellDrift[] CopiedDrifts;

        // The turn that brings the parked room square to its building, in degrees about up, where the automatic rule refuses; NaN means use the rule.
        public float RoomTurnDegrees = float.NaN;

        // Which room window stands behind each building window, by hand: index = building window, value = room window, -1 = none; replaces the automatic pairing for the listed windows.
        public int[] PairedRoomWindows;

        // Where a room window with no building window looks out from, moved by hand (see RoomWindowViewOut).
        public RoomWindowViewOut[] ViewOutOffsets;

        // World objects a room window's view out does not draw: named by prefix, within WithinMeters of the glass, hidden from that window's camera only.
        public RoomWindowViewOutHide[] ViewOutHides;

        // Room objects, by exact name, switched off while the room is set up and back on at teardown.
        public string[] RoomObjectsHidden;

        // Room openings with no glass at all, placed by hand beside a found room window. See RoomHandOpening.
        public RoomHandOpening[] RoomOpeningsByHand;

        // Room windows the player can open beyond those whose model opens anyway (SLIDE_UP_WINDOW_MODELS). See WindowSashes.cs.
        public OpenableWindow[] OpenableWindows;
    }

    // A hole in the room's wall with no glass (boards only), on LikeRoomWindow's wall, width and facing;
    // its bottom and top in cm from that window's glass middle. Numbered after every found window.
    internal sealed class RoomHandOpening
    {
        public int LikeRoomWindow;
        public float BottomCentimeters, TopCentimeters;
        // Its middle slid along the wall (+ = the room window's Right), and its width; NaN = as LikeRoomWindow's.
        public float AcrossCentimeters, WidthCentimeters = float.NaN;
        // The picture's plane, cm out from the glass plane (past boards nailed outside it); NaN = as LikeRoomWindow's.
        public float PictureOutCentimeters = float.NaN;
    }

    // One room window's view out moved from the agreed spot: right as seen from inside looking out,
    // up, and out through the glass, in centimeters. By the room's window numbers (the cyan tags).
    internal sealed class RoomWindowViewOut
    {
        public int RoomWindow;
        public float RightCentimeters, UpCentimeters, OutCentimeters;
    }

    internal sealed class RoomWindowViewOutHide
    {
        public int[] RoomWindows;
        public string[] NamePrefixes;
        public float WithinMeters = 8f;
    }

    // A copy of one of the game's snow objects set over another window in that window's own frame; made once per scene and left on the building like the original.
    internal sealed class CopiedShellDrift
    {
        public string SourceObject;     // the game's snow object on the shell, by name ("TRN_SnowA_Prefab")
        public int FromWindow;          // the window it stands over; the nearest such object to that window's top is copied
        public int ToWindow;
        public float AcrossCentimeters, UpCentimeters, OutCentimeters;  // where it goes, from ToWindow's measured center along its right, up and outward
    }

    // One hand-made camera group for the views in. See BuildingWindowOverride.ViewInGroups.
    internal sealed class OutsideInHandGroup
    {
        public int[] Panes;                 // the mod's pane indices for the shell (the dev tags' numbers)
        public string[] HideWhileRendering; // room objects switched off for this camera: a name, or a name and its "(n)" clones

        // For a room piece with several copies, the copy nearest this group's room glass is the one whose named children and materials are hidden while this camera renders.
        public string NearestCopyOf;
        public string[] NearestCopyHideChildren;
        public string[] NearestCopyClearMaterials;
    }

    // One room object that glazes a whole wall, read as several equal windows: its box is cut into Windows strips of WindowWidthCentimeters.
    internal sealed class RoomWindowBand
    {
        public string Object;           // the window root's name in the room starts with this
        public int Windows;
        public float WindowWidthCentimeters;
    }

    public partial class SeamlessInteriorsMod
    {
        // Every exception the windows make for a building, in one place, keyed by ExteriorShellPrefabName; a building with no row, and any unset field, is measured.
        private static readonly Dictionary<string, BuildingWindowOverride> s_BuildingWindowOverrides = new Dictionary<string, BuildingWindowOverride>
        {
            // Safe House A (Trapper's Cabin): window 0's glass is doubled and measures too wide; the fit is set by hand, the other six are as measured.
            {
                "STRSPAWN_CabinAExterior_Prefab", new BuildingWindowOverride
                {
                    Fits = new[]
                    {
                        new WindowFit(0, 0f, 0f, 68f, 134f, 0f, 0f, 69f, 135f, 3),
                    },
                }
            },
            // Barn A: the room is turned and its windows paired by hand (see RoomTurnDegrees and PairedRoomWindows).
            {
                "STRSPAWN_BarnHouseA_Prefab", new BuildingWindowOverride
                {
                    RoomTurnDegrees = -109.1f,
                    PairedRoomWindows = new[] { 2, 3, 4, 10, 8, 9, 5, 6, 7, 1 },
                    // Room windows 11 and 12 have no barn window, so their view-out offsets are set by hand.
                    ViewOutOffsets = new[]
                    {
                        new RoomWindowViewOut { RoomWindow = 11, RightCentimeters = 0f, UpCentimeters = 112f, OutCentimeters = -150f },
                        new RoomWindowViewOut { RoomWindow = 12, RightCentimeters = 320f, UpCentimeters = 94.8f, OutCentimeters = -150f },
                    },
                }
            },

            // The Small Barn (BarnHouseB): names the panes that have no painted outside, joins the loft row into one window, and unpairs barn window 4 from the low side window.
            {
                "STR_BarnSmallA_Exterior_Prefab", new BuildingWindowOverride
                {
                    // Mesh013, the high window in the end wall, is also a window: room window 7 paired with barn window 4.
                    RoomWindowsWithoutBackdrop = new[] { "Mesh012", "Mesh013" },
                    RoomWindowJoins = new[] { new[] { "Mesh001", "Mesh002", "Mesh003", "Mesh004", "Mesh005", "Mesh006" } },
                    PairedRoomWindows = new[] { 6, 0, 1, 2, 7 },
                    // Room windows 3 and 4 have no barn window, so their view-out offset moves their glass onto the wall plane, measured from barn window 4.
                    ViewOutOffsets = new[]
                    {
                        new RoomWindowViewOut { RoomWindow = 3, RightCentimeters = 0f, UpCentimeters = 0f, OutCentimeters = -275f },
                        new RoomWindowViewOut { RoomWindow = 4, RightCentimeters = 0f, UpCentimeters = 0f, OutCentimeters = -275f },
                    },
                    // Their camera hides the whole barn including the porch; the porch icicles and the leaning plank are hidden too.
                    ViewOutHides = new[]
                    {
                        new RoomWindowViewOutHide { RoomWindows = new[] { 3, 4 }, NamePrefixes = new[] { "TRN_Icicle", "OBJ_SchoolHousePlank" }, WithinMeters = 8f },
                    },
                    // Hides the barn's one painted outside (GLB_GlowExt_A01), which shone through gaps around the shuttered window and door.
                    RoomObjectsHidden = new[] { "STR_Barn_B_GlassGlow" },
                    // Views in from outside start just behind each room window's frame so only the barn's frame shows; depths were read back from the GPU.
                    Fits = new[]
                    {
                        new WindowFit(0, 0f, 0f, 75.95f, 130.33f, -0.01f, -0f, 75.95f, 130.33f, -1, -7.2f),
                        new WindowFit(1, 0f, 0f, 75.95f, 130.33f, -0.01f, -0f, 75.95f, 130.33f, -1, -7.2f),
                        new WindowFit(2, 0f, 0f, 75.94f, 130.33f, 0f, 0f, 75.94f, 130.33f, -1, -4.1f),
                        new WindowFit(3, 0f, 0f, 75.94f, 130.33f, 0f, 0f, 75.94f, 130.33f, -1, -5.5f),
                        new WindowFit(4, 0f, 0f, 109.25f, 163.5f, 0f, 0f, 109.25f, 163.5f, -1, -9f),
                    },
                }
            },

            // The Camp Office: hand-set fits so the room's frames sit flush behind the building's (sizes, slides and view starts per window; window 0 has a different shape from the room's window).
            {
                "STRSPAWN_CampOffice_Prefab", new BuildingWindowOverride
                {
                    ViewFromOutsideStartsCentimeters = 9.5f,
                    // Window 0 is short and has no bar; its room window has one.
                    DriftSillOnly = new[] { 0 },
                    // The game put a drift over window 5 and none over window 7, the same size on the
                    // opposite wall. Measured on window 5 and passed as is: "Looks perfect".
                    CopiedDrifts = new[]
                    {
                        new CopiedShellDrift { SourceObject = "TRN_SnowA_Prefab", FromWindow = 5, ToWindow = 7, AcrossCentimeters = -3.9f, UpCentimeters = 62.3f, OutCentimeters = -0.9f },
                    },
                    Fits = new[]
                    {
                        new WindowFit(0, 0f, 0f, 0f, 0f, 0f, 0f, 0f, 0f, -1, 2.5f, -2.3f, 25.6f, roomTallerPercent: 79f),
                        new WindowFit(1, 0f, 0f, 97f, 104f, -0.01f, -0.01f, 96.84f, 103.72f, -1, roomTallerPercent: 3f, roomWiderPercent: 1f),
                        new WindowFit(4, -1f, 0f, 96.9f, 107f, -0.04f, 0.05f, 96.84f, 103.72f, -1, roomWiderPercent: 2f),
                        new WindowFit(5, 0f, 0f, 97f, 104f, -0.04f, -0.01f, 96.84f, 103.72f, -1, float.NaN, -1.6f, 0f, roomWiderPercent: 1f),
                        new WindowFit(6, 0f, 0f, 96.9f, 104.5f, 0f, -0.03f, 96.83f, 103.72f, -1, float.NaN, -1.6f, 0.4f, roomWiderPercent: 2f),
                        new WindowFit(7, 0f, 0f, 98.4f, 105.1f, -0.01f, -0.01f, 96.84f, 103.72f, -1),
                    },
                }
            },

            // The Pleasant Valley farmhouse: windows 3 and 21 have no counterpart in the room, so they are left alone (see SplitLeftAloneGlass).
            {
                "STRSPAWN_FarmHouseA_Prefab", new BuildingWindowOverride
                {
                    WindowsLeftAlone = new[] { 3, 21 },
                    ViewRoomSizePercent = 97f,
                }
            },

            // The Airfield hangar: the building's glass is named by object (eight door windows, one window each) and the room's end wall glass is one band cut into eight windows.
            {
                "STR_AF_Hangar_Prefab", new BuildingWindowOverride
                {
                    // The hangar sides are on again, from the room's own glass: the building's other window kinds and the room's side sheets go in together.
                    ShellGlassObjects = new[]
                    {
                        "STR_AF_Hangar_DoorBig_Prefab",
                        "STR_AF_Hangar_Window0_Prefab",
                        "STR_AF_Hangar_Window1_Prefab",
                        "STR_AF_Hangar_Window2_Prefab",
                        "STR_AF_Hangar_Window3_Prefab",
                        "STR_AF_Hangar_Window4_Prefab",
                    },
                    RoomBands = new[]
                    {
                        new RoomWindowBand { Object = "STR_AF_Hangar_Interior_Main_Split_Prefab", Windows = 8, WindowWidthCentimeters = 121f },
                    },
                    // Each side sheet is 104 vertices, 26 quads, 17 windows, read from the GPU and cut by its own geometry.
                    RoomManyPaneObjects = new[] { "STR_AF_Hangar_Interior_Side_Windows_Prefab" },
                    // The eight front doors are three equal glass sections tall and the player reaches only the lowest, so cleaning wipes the lower third.
                    WindowsCleanedLowerThirdOnly = new[] { 0, 35, 36, 37, 38, 39, 40, 41 },
                    // THE WHOLE FRONT ON ONE CAMERA, his rule: "The goal is to use a wall
                    // camera for the entire front face." Mirror pairs 35+0, 37+36, 38+40, 39+41.
                    ViewInGroups = new[]
                    {
                        new OutsideInHandGroup
                        {
                            Panes = new[] { 0, 35, 36, 37, 38, 39, 40, 41 },
                            HideWhileRendering = new[] { "STR_AF_Hangar_Interior_Main_Door_Prefab", "STR_AF_Hangar_Interior_Main_Windows_Prefab" },
                        },
                        // Each hangar side on one camera for the views in: both rows (13 panes) from the mean of their eyes, with the side copy's red metal material drawn clear and its glass and glow sheets off.
                        new OutsideInHandGroup
                        {
                            Panes = new[] { 1, 2, 3, 4, 5, 10, 11, 12, 22, 23, 27, 28, 29 },
                            NearestCopyOf = "STR_AF_Hangar_Interior_Side_Prefab",
                            NearestCopyHideChildren = new[] { "STR_AF_Hangar_Interior_Side_Windows_Prefab", "STR_AF_Hangar_Interior_Side_Window_Glow_Prefab" },
                            NearestCopyClearMaterials = new[] { "GLB_MetalRed_A01" },
                        },
                        new OutsideInHandGroup
                        {
                            Panes = new[] { 13, 18, 19, 20, 21, 24, 25, 26, 30, 31, 32, 33, 34 },
                            NearestCopyOf = "STR_AF_Hangar_Interior_Side_Prefab",
                            NearestCopyHideChildren = new[] { "STR_AF_Hangar_Interior_Side_Windows_Prefab", "STR_AF_Hangar_Interior_Side_Window_Glow_Prefab" },
                            NearestCopyClearMaterials = new[] { "GLB_MetalRed_A01" },
                        },
                    },
                    // And looking out: the front door windows and each side's 17 room windows each on one camera.
                    ViewOutGroups = new[]
                    {
                        new[] { 0, 1, 2, 3, 4, 5, 6, 7 },
                        new[] { 8, 9, 10, 11, 12, 13, 14, 15, 16, 17, 18, 19, 20, 21, 22, 23, 24 },
                        new[] { 25, 26, 27, 28, 29, 30, 31, 32, 33, 34, 35, 36, 37, 38, 39, 40, 41 },
                    },
                    // The 34 side windows' views from outside start 3.8 cm behind the room's glass, so the room's side frames are never drawn.
                    Fits = ViewStartsFor(1, 34, -3.8f),
                }
            },

            // Grey Mother's house: window 5 is left alone, and window 1, the opening over the front door, is read as a real window.
            {
                "STR_GreyMothersHouse_Prefab", new BuildingWindowOverride
                {
                    OpeningsWithNoGlass = true,
                    WindowsLeftAlone = new[] { 5 },
                }
            },

            // The Radio Control Hut: three end-wall panes with no painted outside are named, two triangles cut to the glass outline and one rectangle.
            {
                "STRSPAWN_RadioControlHut_Prefab", new BuildingWindowOverride
                {
                    RoomWindowsWithoutBackdrop = new[] { "STR_RadioControlHutInteriorGlassA_05_Prefab", "STR_RadioControlHutInteriorGlassA_04_Prefab", "STR_RadioControlHutInteriorGlassA_06_Prefab" },
                    // Window 2: the view starts 3 cm into the room, past the room's centre board that does not match the building's divider.
                    Fits = new[]
                    {
                        new WindowFit(2, 0f, 0f, 0f, 0f, 0f, 0f, 0f, 0f, -1, -3f),
                    },
                }
            },
            // The Coastal Highway gas station: room frames are cut out of the views from outside and the views start 1 cm outside the room's glass. The Community Hall: its single glass sheet is read as panes and joined into eight windows, with each wall's camera set along the wall.
            {
                "STR_Thompson_Store_Prefab", new BuildingWindowOverride
                {
                    // The room's window glass is one sheet round the whole room, so it is named as sheet glass, giving 6 room windows; the pane with no painted outside is the 7th.
                    RoomManyPaneObjects = new[] { "STR_RuralStoreAInteriorWindowsGlass_Prefab", "STR_RuralStoreAInteriorDoors_Prefab" },
                    RoomWindowsWithoutBackdrop = new[] { "STR_RuralStoreAInteriorWindowsGlass_Prefab", "STR_RuralStoreAInteriorDoors_Prefab" },
                    // The glass at the top of the room's two doors: a view out each, never paired, no view in.
                    RoomGlassViewOutOnly = new[] { "STR_RuralStoreAInteriorDoors_Prefab" },
                    // The three tall front windows (room windows 3, 4 and 5) look out through one camera.
                    ViewOutGroups = new[] { new[] { 3, 4, 5 } },
                    // The turn is pinned to 13.7 degrees, the value the rule gave from two windows, since naming the glass makes the rule answer 0.
                    RoomTurnDegrees = 13.748832f,
                    // The three tall front windows stay on their own cameras for the views in, and the room's frames are not hidden; the view's start is fitted instead.
                }
            },
            {
                "STR_CommunityHallA_Exterior_Prefab (1)", new BuildingWindowOverride
                {
                    // Every view from outside starts 10 cm into the room, past the room's one-sided window frames.
                    ViewFromOutsideStartsCentimeters = -10f,
                    // The door, building window 7: its picture stands 1.5 cm behind the glass so it does not cover the back of the door frame.
                    PicturePlaneCentimetersByWindow = new[] { float.NaN, float.NaN, float.NaN, float.NaN, float.NaN, float.NaN, float.NaN, -1.5f },
                    // The door's panes wear a piece of window 1's frost, the nearest in shape; window 2's room camera stands 6.5 cm higher.
                    Fits = new[]
                    {
                        new WindowFit(2, 0f, 0f, 0f, 0f, 0f, 0f, 0f, 0f, -1, float.NaN, 0f, 6.5f),
                        new WindowFit(7, 0f, 0f, 0f, 0f, 0f, 0f, 0f, 0f, 1),
                    },
                    RoomManyPaneObjects = new[] { "STR_CommunityHallA_GlassWin" },
                    RoomManyPaneJoinWithinCentimeters = 50f,
                    RoomViewOutsideGlassCentimeters = 10.25f,
                    ExtraShellGlassObjects = new[] { "STR_CommunityHallDoorsA_Glass" },
                    // The door (room window 7) looks out through its own camera, not in a group.
                    ViewOutGroups = new[] { new[] { 3, 4 }, new[] { 2, 6 }, new[] { 0, 1, 5 } },
                    ViewOutGroupSidewaysCentimeters = new[] { -5f, 31f, -12f },
                }
            },
            // Milton bank. Pane5 holds the doors and three transoms, so it is cut by its own pieces;
            // Pane4's two halves (34 cm post) are one window. Pane3 has no backdrop. 4 is a 1 cm sliver.
            {
                "STR_BankA_Prefab (1)", new BuildingWindowOverride
                {
                    RoomManyPaneObjects = new[] { "STR_BankAGlassPane" },
                    RoomManyPaneJoinWithinCentimeters = 40f,
                    RoomWindowsWithoutBackdrop = new[] { "STR_BankAGlassPane3_Prefab" },
                    WindowsLeftAlone = new[] { 4 },
                    // Under Pane3 (room window 5) the bay is boards with no glass, so a view is placed behind the boards, down to the doors' sill.
                    RoomOpeningsByHand = new[] { new RoomHandOpening { LikeRoomWindow = 5, BottomCentimeters = -212f, TopCentimeters = -22f, PictureOutCentimeters = 14f } },
                }
            },
            // Milton post office. Its room glass is two sheets (A: five windows); read whole, the room was
            // turned 90 degrees on two windows. Unturned, A pairs with the side row; the transom (1) stays out.
            {
                "STR_PostOfficeA_Prefab", new BuildingWindowOverride
                {
                    RoomManyPaneObjects = new[] { "STR_PostOfficeMainRoomWindowsAGlass_Prefab", "STR_PostOfficeMainRoomWindowsBGlass_Prefab" },
                    RoomTurnDegrees = 0f,
                    PairedRoomWindows = new[] { 6, -1, 3, 4, 1, 2, 0, 5, -1, -1, -1, -1, -1, -1 },
                    // No room behind these: their pretend views met void or the inside of a wall.
                    WindowsLeftAlone = new[] { 1, 8, 9, 10, 11, 12, 13 },
                }
            },
            // FarmHouseB (Mountain Town): the room is turned by hand because the rule found the angle but counted too few windows and refused.
            {
                "STR_FarmHouseB_Prefab", new BuildingWindowOverride
                {
                    RoomTurnDegrees = -46.9f,
                }
            },
            // Orca gas station store. The room's window frames (-5 to +5 cm) showed off-line behind the
            // building's bars, so views start behind them; the door's frame reaches 19 cm in.
            {
                "STR_ConvenienceStoreA_Prefab", new BuildingWindowOverride
                {
                    ViewFromOutsideStartsCentimeters = -6f,
                    Fits = new[]
                    {
                        new WindowFit(0, 0f, 0f, 0f, 0f, 0f, 0f, 0f, 0f, -1, -20f),
                    },
                    // Room window 0 glazes only part of its strip and the door's glass stops under its frame, so hand-made openings add views for the bare parts.
                    RoomOpeningsByHand = new[]
                    {
                        new RoomHandOpening { LikeRoomWindow = 0, BottomCentimeters = -22f, TopCentimeters = 22f, AcrossCentimeters = -161.5f, WidthCentimeters = 107f, PictureOutCentimeters = 1f },
                        // From the glass's top, 1 cm behind the door's own view, so the two never z-fight.
                        new RoomHandOpening { LikeRoomWindow = 7, BottomCentimeters = 117f, TopCentimeters = 130f, PictureOutCentimeters = 1f },
                    },
                    // The door's view out starts 15 cm further out: the building's 95 cm door frame showed
                    // inside the room's 110 cm one on both sides, and the near plane now cuts it.
                    ViewOutOffsets = new[] { new RoomWindowViewOut { RoomWindow = 7, OutCentimeters = 15f } },
                }
            },
            // Milton house A. Window 7 has no room window; its pretend eye stood in the shower's wall, so
            // it is slid 40 cm right into the bathroom.
            {
                "STRSPAWN_HouseExteriorAMilton_Prefab", new BuildingWindowOverride
                {
                    Fits = new[]
                    {
                        // Right is counted as seen from inside looking out, as for a room window (PretendWindowHandMove).
                        new WindowFit(7, 0f, 0f, 0f, 0f, 0f, 0f, 0f, 0f, -1, float.NaN, -40f, 0f),
                    },
                }
            },
            // Milton house F, all three variants. See MiltonHouseFRow.
            { "STRSPAWN_HouseExteriorFMilton_Prefab_1", MiltonHouseFRow() },
            { "STRSPAWN_HouseExteriorFMilton_Prefab_2", MiltonHouseFRow() },
            { "STRSPAWN_HouseExteriorFMilton_Prefab_3", MiltonHouseFRow() },
            // Milton house D. Windows 3 (tall) and 6 (wide, above it) took each other's room window; and
            // the room's 56 x 105 panes were squeezed 1.19x into the 57 x 88 holes.
            {
                "STRSPAWN_HouseExteriorDMilton_Prefab", new BuildingWindowOverride
                {
                    PairedRoomWindows = new[] { 3, 2, 1, 4, 5, 0, 6 },
                    Fits = new[]
                    {
                        new WindowFit(0, 0f, 0f, 0f, 0f, 0f, 0f, 0f, 0f, -1, roomTallerPercent: 19f),
                        new WindowFit(1, 0f, 0f, 0f, 0f, 0f, 0f, 0f, 0f, -1, roomTallerPercent: 19f),
                        new WindowFit(2, 0f, 0f, 0f, 0f, 0f, 0f, 0f, 0f, -1, roomTallerPercent: 19f),
                        new WindowFit(3, 0f, 0f, 0f, 0f, 0f, 0f, 0f, 0f, -1, roomTallerPercent: 19f),
                        new WindowFit(4, 0f, 0f, 0f, 0f, 0f, 0f, 0f, 0f, -1, roomTallerPercent: 19f),
                        new WindowFit(5, 0f, 0f, 0f, 0f, 0f, 0f, 0f, 0f, -1, roomTallerPercent: 19f),
                        new WindowFit(6, 0f, 0f, 0f, 0f, 0f, 0f, 0f, 0f, -1, roomWiderPercent: 19f),
                    },
                }
            },
            // Milton house H. Room windows 66 x 137 behind 45 x 111; the room's frames (-5 to +6 cm)
            // showed off-line, so views from outside start behind them.
            {
                "STRSPAWN_HouseExteriorHMilton_Prefab (3)", new BuildingWindowOverride
                {
                    ViewFromOutsideStartsCentimeters = -6f,
                }
            },
            // Coastal house C. Its north-wall window has no glass object in the room (frame + glow only):
            // a hand opening 699 cm left of room window 4, paired with building window 3.
            {
                "STRSPAWN_HouseExteriorC_Prefab", new BuildingWindowOverride
                {
                    RoomOpeningsByHand = new[] { new RoomHandOpening { LikeRoomWindow = 4, BottomCentimeters = -52.1f, TopCentimeters = 62f, AcrossCentimeters = -699f, WidthCentimeters = 58f } },
                    PairedRoomWindows = new[] { 2, 1, 0, 6, 4, 3, 5 },
                }
            },
            // Coastal house D. The rule paired building window 2 with the upstairs room window and 6 with a
            // ground-floor one; swapped back by hand.
            {
                "STRSPAWN_HouseExteriorD_Prefab", new BuildingWindowOverride
                {
                    PairedRoomWindows = new[] { 1, 0, 4, 3, 2, 5, 6 },
                }
            },
            // Lighthouse. Only the lantern glass was measured; the tower (6) and ground (2) windows are prefabs
            // of their own. With them the room turns +10.65 (the rule found -11.2 from the lantern).
            {
                "STRSPAWN_LighthouseExt_Prefab", new BuildingWindowOverride
                {
                    ExtraShellGlassObjects = new[] { "STR_LighthouseWindowExtA_Prefab", "STR_LighthouseWindowExtB_Prefab" },
                    RoomTurnDegrees = 10.65f,
                    // The two ground-floor room windows carry their glass in slot 1 beside the frame.
                    RoomGlassSlotObjects = new[] { "STR_LighthouseWindowInteriorA_Prefab" },
                }
            },
            // Iron Road lighthouse keeper cabin: the building's glass is one unreadable object and the room's windows use the lighthouse's own prefabs.
            {
                "STR_IronRoad_LighthouseKeeperCabin", new BuildingWindowOverride
                {
                    ShellGlassObjects = new[] { "STR_IronRoad_LighthouseKeeperCabin_Windows" },
                    ShellGlassFromGpu = true,
                    GlassSlotJoinWithinCentimeters = 40f,
                    // Only the cabin's own: the lighthouse's switched-off rooms in the scene carry the same names.
                    RoomGlassSlotObjects = new[] { "STR_IronRoad_LighthouseKeeperCabin_Int/STR_LighthouseB_IntWindow_" },
                }
            },
            // Whaling warehouse. Room glass wears STR_DamControlRoomGlass, so the rule found no window. Panes
            // 13 and 14 sit in the office's inner walls and are left out.
            {
                "STR_WarehouseA_Prefab", new BuildingWindowOverride
                {
                    RoomGlassSlotObjects = new[]
                    {
                        "STR_WarehouseWindowPane1_Prefab", "STR_WarehouseWindowPane2_Prefab", "STR_WarehouseWindowPane3_Prefab",
                        "STR_WarehouseWindowPane4_Prefab", "STR_WarehouseWindowPane5_Prefab", "STR_WarehouseWindowPane6_Prefab",
                        "STR_WarehouseWindowPane7_Prefab", "STR_WarehouseWindowPane8_Prefab", "STR_WarehouseWindowPane9_Prefab",
                        "STR_WarehouseWindowPane10_Prefab", "STR_WarehouseWindowPane11_Prefab", "STR_WarehouseWindowPane12_Prefab",
                    },
                }
            },
            // Broken Railroad maintenance shed. The building's two windows are the garage doors' pane strips,
            // glass in the room's one big mesh beside its roof lights.
            {
                "STR_MaintenanceShedA_Prefab", new BuildingWindowOverride
                {
                    RoomGlassSlotObjects = new[] { "STR_MaintenanceShedAMetal_Prefab" },
                    // Door 2's end pane has no glass in the room: a hole beside room window 1.
                    RoomOpeningsByHand = new[] { new RoomHandOpening { LikeRoomWindow = 1, BottomCentimeters = -30f, TopCentimeters = 30f, AcrossCentimeters = -184f, WidthCentimeters = 84f } },
                }
            },
            // Bleak Inlet maintenance shed B. The windows are in the room's one big mesh; its office glass
            // (STR_MaintenanceShedBInt_Glass) is an inner window and stays out.
            {
                "STR_MaintenanceShedB_Prefab", new BuildingWindowOverride
                {
                    RoomGlassSlotObjects = new[] { "STR_MaintenanceShedBInt_Base_Prefab" },
                    RoomGlassKeepsOwnMaterial = true,
                }
            },
            // Blackrock power plant. Its panes all hang under one parent on three walls, which the rule reads as a
            // house and skips. The door's two panes are one glass object on both sides, 0.8 m apart.
            {
                "STR_Powerplant_Ext_Prefab", new BuildingWindowOverride
                {
                    RoomManyPaneObjects = new[] { "STR_Powerplant_IntWindow00" },
                    RoomGlassSlotObjects = new[] { "STR_MetalDoorExt_C_Double_Window" },
                    ExtraShellGlassObjects = new[] { "STR_MetalDoorExt_C_Double_Window" },
                    GlassSlotJoinWithinCentimeters = 40f,
                }
            },
            // Sundered Pass radar station: all room windows in one unreadable glass object, which the rule
            // never read (0 of the building's 7). InteriorWindowGlass_B is inner office glass.
            {
                "STR_RadarStation_Prefab", new BuildingWindowOverride
                {
                    RoomManyPaneObjects = new[] { "STR_RadarStation_InteriorWindowGlass_A" },
                }
            },
            // Mountain Town church: both side walls' windows are one glass object, read as two 5.75 m windows
            // whose view stood in the middle of the nave. Read pane by pane instead.
            {
                "STR_ChurchB_Prefab", new BuildingWindowOverride
                {
                    RoomManyPaneObjects = new[] { "STR_ChurchBGlass_Prefab" },
                }
            },
            // Zone of Contamination pump house: all room windows in one unreadable glass object the rule never
            // read (0 of the building's 5).
            {
                "STR_PumpHouse_Ext_Prefab", new BuildingWindowOverride
                {
                    RoomManyPaneObjects = new[] { "PumpHouse_InteriorWindowGlass" },
                }
            },
            // Zone of Contamination mine: the concentrator, conveyor building and headframe are one room, and
            // one shell group (Mine_Buildings, see IsShellGroup). Their glass is on six objects.
            {
                "Mine_Buildings", new BuildingWindowOverride
                {
                    ShellGlassObjects = new[] { "OBJ_MineBuildingWindow_Ext_LOD0", "STR_ConveyorBuilding_Ext_Windows",
                        "STR_ConveyorBuilding_Ext_Connector_A_Windows", "STR_ConveyorBuilding_Ext_Connector_B_Windows",
                        "STR_ConveyorBuilding_Ext_Connector_C_Windows", "STR_Headframe_Ext_Windows" },
                    GlassSlotJoinWithinCentimeters = 30f,
                    RoomManyPaneObjects = new[] { "STR_MineConcentratorWindow_Int_" },
                    RoomWindowsWithoutBackdrop = new[] { "STR_MineConcentratorWindow_Int_A_LOD0", "STR_MineConcentratorWindow_Int_E_LOD0" },
                    RoomGlassSlotObjects = new[] { "STR_ConveyorBuilding_Int_Connector_" },
                    RoomTurnDegrees = 0f,
                    PairInPlaceWithinCentimeters = 550f,
                    // No room behind these: the garage door's strip and the concentrator's top floor are wall inside.
                    WindowsLeftAlone = new[] { 15, 17, 18, 19, 23, 24 },
                }
            },
            // Hunting Lodge: every room window is in one glass object, read as 2 windows of 16 m and the room
            // left unturned. Cut by its own geometry it gives the building's 16.
            {
                "STR_HuntingLodgeA_Prefab", new BuildingWindowOverride
                {
                    RoomManyPaneObjects = new[] { "STR_HuntingLodgeAIntGlass_Prefab" },
                }
            },
            {
                "STRSPAWN_QuonsetGasStation_Prefab", new BuildingWindowOverride
                {
                    ViewFromOutsideStartsCentimeters = 1.0f,
                    RoomFramesHiddenFromOutside = "STR_GarageWindowsDoors_Prefab",
                    // The ground drift against its windows, the reason glass snow exists.
                    GlassSnow = true,
                }
            },
        };

        // Milton house F: the room does not match its building, so it stays unturned and the two windows beside the door have no room window.
        private static BuildingWindowOverride MiltonHouseFRow()
        {
            return new BuildingWindowOverride
            {
                RoomTurnDegrees = 0f,
                WindowsLeftAlone = new[] { 1, 2 },
                Fits = new[]
                {
                    new WindowFit(0, 0f, 0f, 0f, 0f, 0f, 0f, 0f, 0f, -1, roomTallerPercent: 7f, roomWiderPercent: 12f),
                    new WindowFit(3, 0f, 0f, 0f, 0f, 0f, 0f, 0f, 0f, -1, roomTallerPercent: 28f, roomWiderPercent: 21f),
                    new WindowFit(4, 0f, 0f, 0f, 0f, 0f, 0f, 0f, 0f, -1, roomTallerPercent: 26f, roomWiderPercent: 2f),
                    new WindowFit(5, 0f, 0f, 0f, 0f, 0f, 0f, 0f, 0f, -1, roomTallerPercent: 26f, roomWiderPercent: 2f),
                    new WindowFit(6, 0f, 0f, 0f, 0f, 0f, 0f, 0f, 0f, -1, roomTallerPercent: 23f, roomWiderPercent: 13f),
                },
            };
        }

        // One neutral fit per window in [first, last] that only sets where its view from outside starts:
        // sizes 0 (as measured), frost 0 (as built), FrostSource -1 (the mod decides), no room slide.
        private static WindowFit[] ViewStartsFor(int first, int last, float viewStartCentimeters)
        {
            var fits = new WindowFit[last - first + 1];
            for (int windowIndex = first; windowIndex <= last; windowIndex++) fits[windowIndex - first] = new WindowFit(windowIndex, 0f, 0f, 0f, 0f, 0f, 0f, 0f, 0f, -1, viewStartCentimeters);
            return fits;
        }

        internal static bool TryGetBuildingWindowOverride(string shellName, out BuildingWindowOverride row)
        {
            row = null;
            if (string.IsNullOrEmpty(shellName)) return false;
            return s_BuildingWindowOverrides.TryGetValue(shellName, out row) && row != null;
        }
    }
}
