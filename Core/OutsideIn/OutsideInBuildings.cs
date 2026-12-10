using MelonLoader;
using System.Collections.Generic;
using UnityEngine;

namespace SeamlessInteriors
{
    internal static class OutsideInBuildings
    {
        // How many rooms stay switched on for their windows.
        internal static void RegisterPreferences(MelonPreferences_Category category)
        {
            MaxHeldRoomsEntry = category.CreateEntry<int>(
                "WindowInteriorRoomsHeld", 3, "Rooms Kept Ready For Windows",
                "From outside, how many nearby buildings keep their rooms switched on at once so their windows can show them, 1 to 6. Buildings standing close together stop trading places as you walk between them. Lower it on a slow machine; 1 is one building at a time.");
        }

        // Several buildings at once: every supported shell in range stays dressed, the nearest few rooms are held open, and the statics forward to s_OutsideIn, the building currently bound.

        // A blank building is bound when there is none, so nothing here is ever null.
        internal static readonly OutsideInBuilding s_OutsideInNone = new OutsideInBuilding();
        internal static OutsideInBuilding s_OutsideIn = s_OutsideInNone;
        internal static readonly List<OutsideInBuilding> s_OutsideInBuildings = new List<OutsideInBuilding>();

        // Buildings whose setup failed, so they are not set up again every frame. Cleared with
        // everything else.
        private static readonly HashSet<string> s_OutsideInUnsupported = new HashSet<string>();

        // A dressed building is kept this much past the range it was dressed at, so a player pacing along the line does not dress and undress it repeatedly.
        private const float OUTSIDE_IN_DRESSING_RELEASE_MARGIN = 100f;

        // A room is held much further out than its windows are drawn, since a held room nobody looks into is nearly free and switching one on or off costs about 50 ms.
        private const float OUTSIDE_IN_ROOM_HOLD_RANGE = 100f;
        private const float OUTSIDE_IN_ROOM_RELEASE_MARGIN = 15f;

        // A held room defends its place against a nearer newcomer by this factor of distance, so the last place does not change hands on every step.
        private const float OUTSIDE_IN_HELD_ROOM_ADVANTAGE = 0.85f;

        internal static MelonPreferences_Entry<int> MaxHeldRoomsEntry { get; private set; }
        private static int OutsideInMaxHeldRooms
        {
            get { return MaxHeldRoomsEntry != null ? Mathf.Clamp(MaxHeldRoomsEntry.Value, 1, 6) : 3; }
            set { if (MaxHeldRoomsEntry != null) MaxHeldRoomsEntry.Value = value; }
        }

        // The private layer a room is drawn on while held for the views in from outside, or -1.
        internal static int OutsideInHeldRoomLayer(string instanceId)
        {
            for (int index = 0; index < s_OutsideInBuildings.Count; index++)
            {
                var building = s_OutsideInBuildings[index];
                if (building.Borrowed && building.InstanceId == instanceId) return building.Layer;
            }
            return -1;
        }

        internal sealed class OutsideInBuilding
        {
            // Decided each frame by ChooseOutsideInHeldRooms, acted on by the tick.
            public bool WantHeld;
            public bool CamerasOn;
            public float ShellDistance = float.MaxValue;
            // This room's layer while held (PickOutsideInRoomLayer); its cameras draw only this.
            public int Layer = 3;

            // Everything below was a static of the same name, s_OutsideIn + the name, when this
            // system served one building, and is documented where that static is still declared.
            public Material FrostMaterial;
            public bool FrostShadowed;
            public Texture FrostSheetSource;
            public float FrostContrastApplied = 1f;
            public List<GameObject> FrostOverlays = new List<GameObject>();
            public List<List<Renderer>> ApertureDrifts = new List<List<Renderer>>();
            public float AppliedDriftOffset = float.NaN;
            public float AppliedDriftOverlap = float.NaN;
            public float AppliedRecess = -1f;
            public bool ShellPanesHidden;
            public Material HiddenPaneMaterial;
            public Material BackingMaterial;
            public List<Renderer> PaneRenderers = new List<Renderer>();
            public List<Material[]> PaneSavedMaterials = new List<Material[]>();
            public List<Mesh> PaneSavedMeshes = new List<Mesh>();      // by PaneRenderers; null where the mesh was not split
            public List<Mesh> PaneSplitMeshes = new List<Mesh>();      // the clones, to destroy at restore
            public List<GameObject> Backings = new List<GameObject>();
            public List<InteriorWindowOpening> ApertureOpenings = new List<InteriorWindowOpening>();
            public List<int> ApertureRoomWindow = new List<int>();   // the paired room window's number, -1 for none
            public List<GameObject> BarCaps = new List<GameObject>();
            public List<float> BarFront = new List<float>();
            public float BarCapsApplied = float.NaN;
            public List<MeshFilter> ResizedFrames = new List<MeshFilter>();
            public List<Mesh> ResizedFrameOriginals = new List<Mesh>();
            public List<List<GameObject>> LedgeDrifts = new List<List<GameObject>>();
            // The frost and snow seen from outside, by aperture (WindowCoverOutside.cs).
            public List<CoverLayers.WindowCoverLayer> Covers = new List<CoverLayers.WindowCoverLayer>();
            public float CoversNextTick;
            public bool CoversLive;
            public int PairedCount;
            public float RetryAt;
            public List<ShellAperture> Apertures = new List<ShellAperture>();
            public string InstanceId;
            public SeamlessInteriorInstance Instance;
            public List<bool> WasDrawn = new List<bool>();
            public bool Borrowed;
            public bool ActivatedClone;
            public List<Renderer> Relayered = new List<Renderer>();
            public List<int> SavedLayers = new List<int>();
            public List<Light> MaskedLights = new List<Light>();
            public List<int> SavedLightMasks = new List<int>();
            public List<Collider> DisabledColliders = new List<Collider>();
            public HashSet<Collider> DisabledSet = new HashSet<Collider>();
            public Color AmbientDay;
            public Color AmbientNight;
            public bool AmbientValid;
            public float NextRelayerSweep;
            public List<Vector4> GlassRectangles = new List<Vector4>();
            public List<Vector4> FrostRectangles = new List<Vector4>();   // what each window's frost covers, from the pane's measured center
            public Texture2D BackingTexture;
            public List<Vector3> ApertureGlass = new List<Vector3>();
            public List<Vector2> ApertureInteriorSize = new List<Vector2>();
            public List<List<Vector3>> LedgeDriftBase = new List<List<Vector3>>();
            // The room's own window objects that may be hidden while seen from behind, by aperture
            // (null = never touched), and whether each is drawn now. See UpdateOutsideInRoomWindowSides.
            public List<List<Renderer>> RoomWindowRenderers = new List<List<Renderer>>();
            public List<bool> RoomWindowShown = new List<bool>();
            // The wall cameras for the views in, built on first need. See OutsideInWallCameras.cs.
            public List<OutsideInWallGroup> WallGroups;
            public int[] ApertureWallGroup;
            public OutsideInWallGrid[] WallGrids;
            public float WallBuiltFit = float.NaN, WallBuiltToward = float.NaN;
            public int WallBuiltPaired = -1, WallBuiltCount = -1;
            public float WallBuiltAcross = float.NaN, WallBuiltAlong = float.NaN, WallBuiltPlane = float.NaN;
            public bool WallBuiltSorted, WallBuiltHand;
            // The room's painted outside behind its windows, switched off while a view in draws.
            // Built on first need, per borrowing. See OutsideInBackdrops.
            public List<Renderer> Backdrops;
            // The building's window models held at their detailed version while its cameras are on.
            // See OutsideInWallCameras.PinOutsideInWindowModels.
            public List<LODGroup> PinnedWindowModels;
            // The building's own glass given back while its cameras are off. See ShowShellGlassPastRange.
            public bool GlassShownPastRange;
            // The fades (ViewFade.cs): the building's across the camera range, and each pane's.
            public float Level;
            public List<float> PaneLevel = new List<float>();
            public List<int> PaneDrawnFrame = new List<int>();
            public List<bool> PaneWanted = new List<bool>();
            public List<bool> PaneDrawnLastFrame = new List<bool>();
        }

        internal static void BindOutsideIn(OutsideInBuilding building)
        {
            s_OutsideIn = building ?? s_OutsideInNone;
        }

        internal static int CountOutsideInHeldRooms()
        {
            int held = 0;
            for (int buildingIndex = 0; buildingIndex < s_OutsideInBuildings.Count; buildingIndex++) if (s_OutsideInBuildings[buildingIndex].Borrowed) held++;
            return held;
        }

        internal static OutsideInBuilding NearestOutsideInBuilding()
        {
            OutsideInBuilding nearest = null;
            for (int buildingIndex = 0; buildingIndex < s_OutsideInBuildings.Count; buildingIndex++)
                if (nearest == null || s_OutsideInBuildings[buildingIndex].ShellDistance < nearest.ShellDistance) nearest = s_OutsideInBuildings[buildingIndex];
            return nearest;
        }

        // Everything, for when the system has nothing to say at all: switched off, the player
        // inside a building, or no camera.
        internal static void TeardownAllOutsideIn()
        {
            AbandonOutsideInDressing();
            for (int buildingIndex = s_OutsideInBuildings.Count - 1; buildingIndex >= 0; buildingIndex--)
            {
                BindOutsideIn(s_OutsideInBuildings[buildingIndex]);
                OutsideInPortals.TeardownOutsideInPortals();
            }
            BindOutsideIn(null);
            s_OutsideInUnsupported.Clear();
        }

        // Drops buildings that are out of range or gone, and dresses at most one new one per frame, nearest first.
        internal static void UpdateOutsideInBuildingSet(Vector3 eye)
        {
            float keepRange = OutsideInPortals.OUTSIDE_IN_DRESSING_RANGE + OUTSIDE_IN_DRESSING_RELEASE_MARGIN;

            for (int buildingIndex = s_OutsideInBuildings.Count - 1; buildingIndex >= 0; buildingIndex--)
            {
                var building = s_OutsideInBuildings[buildingIndex];
                var instance = building.Instance;

                // Unity's overloaded == is what notices a shell or a room destroyed with its scene,
                // and a region reloaded under the same id is a different instance object.
                SeamlessInteriorInstance current;
                bool alive = instance != null && instance.ExteriorShell != null && instance.MasterInterior != null
                             && building.InstanceId != null
                             && InteriorRegistry.ActiveInteriors.TryGetValue(building.InstanceId, out current) && current == instance;

                if (alive) building.ShellDistance = Environment.ShellDistanceFrom(instance, eye);

                if (!alive || building.ShellDistance > keepRange)
                {
                    string droppedId = building.InstanceId;
                    float droppedAt = building.ShellDistance;
                    var dropTimer = System.Diagnostics.Stopwatch.StartNew();

                    BindOutsideIn(building);
                    OutsideInPortals.TeardownOutsideInPortals();
                    if (droppedId != null) OutsideInPortals.s_OutsideInRetriesLeft.Remove(droppedId);

                    if (ModLogger.IsVerbose)
                        ModLogger.Info($"[OUTSIDE-IN] {droppedId}: window frost and snow taken down ({(alive ? $"building is {droppedAt:F0} m away" : "the building no longer exists")}, took {dropTimer.Elapsed.TotalMilliseconds:F1} ms). Buildings still set up: {s_OutsideInBuildings.Count}.");
                }
            }

            if (s_OutsideInDressing != null)
            {
                ContinueOutsideInDressing(eye, keepRange);
                return;
            }

            SeamlessInteriorInstance next = null;
            string nextId = null;
            float nextDistance = OutsideInPortals.OUTSIDE_IN_DRESSING_RANGE * OutsideInPortals.OUTSIDE_IN_DRESSING_RANGE;

            foreach (var pair in InteriorRegistry.ActiveInteriors)
            {
                var instance = pair.Value;
                if (instance == null || instance.ExteriorShell == null || instance.MasterInterior == null) continue;
                if (instance.Config == null || string.IsNullOrEmpty(instance.Config.ExteriorShellPrefabName)) continue;
                // A room still being built behind an early-opened loading screen is not shown yet.
                if (!SeamlessInteriorsMod.IsBuiltForPlay(instance)) continue;
                // The frame that finishes a build is long enough without its window setup.
                if (instance.BuiltAtFrame == Time.frameCount) continue;

                string id = instance.Config.ResolvedInstanceId;
                if (s_OutsideInUnsupported.Contains(id) || IsOutsideInBuilding(id)) continue;

                float distance = Environment.ShellDistanceFrom(instance, eye); distance *= distance;
                if (distance >= nextDistance) continue;

                // Measured from the shell's own mesh where the author's table has no entry, and only for the configured shell (a burnt cabin binds the ruin).
                WindowSpot[] unused;
                if (!ShellWindows.TryGetShellWindows(instance, out unused)) continue;

                nextDistance = distance;
                next = instance;
                nextId = id;
            }

            if (next == null) return;

            // The room's contents are filled in the background from here, so switching the room on at the closer range finds them ready.
            if (SeamlessInteriorsMod.IsLazyContentEnabled) Hydration.RequestHydration(next);

            long startTimestamp = System.Diagnostics.Stopwatch.GetTimestamp();
            var fresh = new OutsideInBuilding();
            fresh.ShellDistance = Mathf.Sqrt(nextDistance);
            BindOutsideIn(fresh);
            if (OutsideInPortals.SetupOutsideInPortals(next, nextId))
            {
                s_OutsideInDressing = fresh;
                s_OutsideInDressingStage = OutsideInDressingStage.Frost;
                s_OutsideInDressingWindow = 0;
                s_OutsideInDressingFrames = 1;
                System.Array.Clear(s_OutsideInDressingLongestMilliseconds, 0, s_OutsideInDressingLongestMilliseconds.Length);
                s_OutsideInDressingPairingMilliseconds = ElapsedMillisecondsSince(startTimestamp);
            }
            else
            {
                s_OutsideInUnsupported.Add(nextId);
            }
            BindOutsideIn(null);
        }

        // The building being dressed, one slice a frame, and joined to the set once every step is done; until then the tick leaves it alone and the shell looks as the game made it.
        private static OutsideInBuilding s_OutsideInDressing;
        private static OutsideInDressingStage s_OutsideInDressingStage;
        private static int s_OutsideInDressingWindow;
        private static int s_OutsideInDressingFrames;
        private static double s_OutsideInDressingPairingMilliseconds;
        private static readonly double[] s_OutsideInDressingLongestMilliseconds = new double[OutsideInPortals.OUTSIDE_IN_DRESSING_STAGE_COUNT];

        private static double ElapsedMillisecondsSince(long startTimestamp)
        {
            return (System.Diagnostics.Stopwatch.GetTimestamp() - startTimestamp) * 1000.0 / System.Diagnostics.Stopwatch.Frequency;
        }

        // One dressing slice for the building being dressed; it is given up if it went away or out of range meanwhile.
        private static void ContinueOutsideInDressing(Vector3 eye, float keepRange)
        {
            var building = s_OutsideInDressing;
            var instance = building.Instance;
            SeamlessInteriorInstance current;
            bool alive = instance != null && instance.ExteriorShell != null && instance.MasterInterior != null
                         && building.InstanceId != null
                         && InteriorRegistry.ActiveInteriors.TryGetValue(building.InstanceId, out current) && current == instance;
            if (alive) building.ShellDistance = Environment.ShellDistanceFrom(instance, eye);
            if (!alive || building.ShellDistance > keepRange)
            {
                AbandonOutsideInDressing();
                return;
            }

            long startTimestamp = System.Diagnostics.Stopwatch.GetTimestamp();
            BindOutsideIn(building);
            int stageIndex = (int)s_OutsideInDressingStage;
            OutsideInDressingStage ranStage = s_OutsideInDressingStage;
            bool finished = OutsideInPortals.DressOutsideInStep(instance, ref s_OutsideInDressingStage, ref s_OutsideInDressingWindow);
            s_OutsideInDressingFrames++;
            double sliceMilliseconds = ElapsedMillisecondsSince(startTimestamp);
            if (sliceMilliseconds > s_OutsideInDressingLongestMilliseconds[stageIndex]) s_OutsideInDressingLongestMilliseconds[stageIndex] = sliceMilliseconds;
            if (PerfProbe.On) PerfProbe.Step("window-dressing-" + ranStage, startTimestamp);
            if (!finished)
            {
                BindOutsideIn(null);
                return;
            }

            s_OutsideInDressing = null;
            s_OutsideInBuildings.Add(building);
            ModLogger.Info($"[OUTSIDE-IN] {building.InstanceId}: window frost and snow set up over {s_OutsideInDressingFrames} frames (building is {building.ShellDistance:F0} m away); longest frame in ms: pairing {s_OutsideInDressingPairingMilliseconds:F1}, frost {s_OutsideInDressingLongestMilliseconds[(int)OutsideInDressingStage.Frost]:F1}, recess {s_OutsideInDressingLongestMilliseconds[(int)OutsideInDressingStage.Recess]:F1}, drifts {s_OutsideInDressingLongestMilliseconds[(int)OutsideInDressingStage.Drifts]:F1}, covers {s_OutsideInDressingLongestMilliseconds[(int)OutsideInDressingStage.Covers]:F1}. Buildings set up so far: {s_OutsideInBuildings.Count}.");
        }

        private static void AbandonOutsideInDressing()
        {
            if (s_OutsideInDressing == null) return;
            BindOutsideIn(s_OutsideInDressing);
            s_OutsideInDressing = null;
            OutsideInPortals.TeardownOutsideInPortals();
        }

        private static bool IsOutsideInBuilding(string id)
        {
            if (s_OutsideInDressing != null && s_OutsideInDressing.InstanceId == id) return true;
            for (int buildingIndex = 0; buildingIndex < s_OutsideInBuildings.Count; buildingIndex++)
                if (s_OutsideInBuildings[buildingIndex].InstanceId == id) return true;
            return false;
        }

        // Which dressed buildings have rooms held open this frame (within hold range, nearest first, up to the preference) and which are near enough for their windows to be drawn.
        private static readonly List<OutsideInBuilding> s_OutsideInHeldOrder = new List<OutsideInBuilding>();

        internal static void ChooseOutsideInHeldRooms(Vector3 eye)
        {
            s_OutsideInHeldOrder.Clear();

            for (int buildingIndex = 0; buildingIndex < s_OutsideInBuildings.Count; buildingIndex++)
            {
                var building = s_OutsideInBuildings[buildingIndex];
                building.WantHeld = false;

                building.CamerasOn = building.ShellDistance
                                     <= OutsideInPortals.OutsideInPortalRange + (building.CamerasOn ? OutsideInPortals.OUTSIDE_IN_RELEASE_MARGIN : 0f);
                OutsideInWallCameras.PinOutsideInWindowModels(building, building.CamerasOn || building.Level > 0f);

                // Never nearer than the cameras need it, whatever the preference says.
                float reach = Mathf.Max(OUTSIDE_IN_ROOM_HOLD_RANGE, OutsideInPortals.OutsideInPortalRange)
                            + (building.Borrowed ? OUTSIDE_IN_ROOM_RELEASE_MARGIN : 0f);
                if (building.ShellDistance > reach) continue;

                // NEVER WITH THE PLAYER IN THE ROOM. Borrowing switches off every collider in the
                // interior, the floor included. See OutsideInPortals.PlayerMayBeInsideForOutsideIn.
                if (OutsideInPortals.PlayerMayBeInsideForOutsideIn(building.Instance, eye)) continue;

                s_OutsideInHeldOrder.Add(building);
            }

            int allowed = OutsideInMaxHeldRooms;
            s_OutsideInChosen.Clear();
            for (int taken = 0; taken < allowed && s_OutsideInHeldOrder.Count > 0; taken++)
            {
                int best = 0;
                for (int innerIndex = 1; innerIndex < s_OutsideInHeldOrder.Count; innerIndex++)
                    if (HeldRoomRank(s_OutsideInHeldOrder[innerIndex]) < HeldRoomRank(s_OutsideInHeldOrder[best])) best = innerIndex;

                var pick = s_OutsideInHeldOrder[best];
                s_OutsideInHeldOrder.RemoveAt(best);
                // Rooms that overlap at park height are never held together; the better-ranked one is held and the other keeps its dressing.
                if (OverlapsChosenRoom(pick)) { taken--; continue; }
                pick.WantHeld = true;
                s_OutsideInChosen.Add(pick);
            }
        }

        private static readonly List<OutsideInBuilding> s_OutsideInChosen = new List<OutsideInBuilding>();
        // Rooms closer than this to touching still count as apart (neighbors share no space).
        private const float OUTSIDE_IN_ROOM_OVERLAP_SLACK = 0.3f;

        private static bool OverlapsChosenRoom(OutsideInBuilding candidate)
        {
            Bounds mine;
            if (candidate.Instance == null || !candidate.Instance.TryGetRoomWorldBox(out mine)) return false;
            mine.Expand(-2f * OUTSIDE_IN_ROOM_OVERLAP_SLACK);
            for (int index = 0; index < s_OutsideInChosen.Count; index++)
            {
                Bounds other;
                if (s_OutsideInChosen[index].Instance != null && s_OutsideInChosen[index].Instance.TryGetRoomWorldBox(out other) && mine.Intersects(other))
                    return true;
            }
            return false;
        }

        // Cost report: this system's own tick averaged, with what it served, one line every 15 seconds while any room is held; only with Verbose Logging on.
        private const float OUTSIDE_IN_COST_REPORT_SECONDS = 15f;
        private static double s_OutsideInCostSum, s_OutsideInCostWorst;
        private static int s_OutsideInCostFrames, s_OutsideInCostCameras;

        // Counts whole-frame slow and very slow frames (over 25 ms and over 50 ms) and frames during which the content fill ran.
        private static int s_OutsideInCostSlowFrames, s_OutsideInCostVerySlowFrames, s_OutsideInCostFillFrames;
        private static float s_OutsideInCostLongestFrame;
        private static float s_OutsideInCostReportAt;

        internal static void ReportOutsideInCost(double tickMilliseconds)
        {
            int held = CountOutsideInHeldRooms();
            if (held == 0 && s_OutsideInCostFrames == 0) return;

            int cameras = 0;
            for (int slot = 0; slot < OutsideInPortals.s_OutsideInSlotAperture.Count; slot++) if (OutsideInPortals.s_OutsideInSlotAperture[slot] >= 0) cameras++;

            s_OutsideInCostSum += tickMilliseconds;
            if (tickMilliseconds > s_OutsideInCostWorst) s_OutsideInCostWorst = tickMilliseconds;
            s_OutsideInCostCameras += cameras;
            s_OutsideInCostFrames++;

            float frameMilliseconds = Time.unscaledDeltaTime * 1000f;
            if (frameMilliseconds > 25f) s_OutsideInCostSlowFrames++;
            if (frameMilliseconds > 50f) s_OutsideInCostVerySlowFrames++;
            if (frameMilliseconds > s_OutsideInCostLongestFrame) s_OutsideInCostLongestFrame = frameMilliseconds;
            if (Hydration.s_HydrationPumpRunning) s_OutsideInCostFillFrames++;

            if (Time.realtimeSinceStartup < s_OutsideInCostReportAt) return;
            s_OutsideInCostReportAt = Time.realtimeSinceStartup + OUTSIDE_IN_COST_REPORT_SECONDS;

            float fps = 1f / Mathf.Max(Time.smoothDeltaTime, 0.0001f);
            float meanCameras = (float)s_OutsideInCostCameras / s_OutsideInCostFrames;
            ModLogger.Info($"[OUTSIDE-IN] cost: window portals took {s_OutsideInCostSum / s_OutsideInCostFrames:F2} ms per frame on average over {s_OutsideInCostFrames} frames, worst single frame {s_OutsideInCostWorst:F1} ms; buildings with window frost and snow set up: {s_OutsideInBuildings.Count}, rooms switched on: {held}, window cameras drawing: {meanCameras:F1} on average; game running at {fps:F0} fps. WHOLE GAME in the same period: {s_OutsideInCostSlowFrames} frames over 25 ms, {s_OutsideInCostVerySlowFrames} over 50 ms, longest {s_OutsideInCostLongestFrame:F0} ms; room contents were being filled during {s_OutsideInCostFillFrames} of the frames.");

            s_OutsideInCostSum = 0; s_OutsideInCostWorst = 0; s_OutsideInCostFrames = 0; s_OutsideInCostCameras = 0;
            s_OutsideInCostSlowFrames = 0; s_OutsideInCostVerySlowFrames = 0; s_OutsideInCostFillFrames = 0; s_OutsideInCostLongestFrame = 0f;
        }

        private static float HeldRoomRank(OutsideInBuilding building)
        {
            return building.ShellDistance * (building.Borrowed ? OUTSIDE_IN_HELD_ROOM_ADVANTAGE : 1f);
        }
    }
}
