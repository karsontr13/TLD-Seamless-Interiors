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
}
