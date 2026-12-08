using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Text;
using HarmonyLib;
using MelonLoader;
using UnityEngine;

namespace SeamlessInteriors
{
    public partial class SeamlessInteriorsMod
    {
        // SI's own cost and hot patch call counts, logged every 5 seconds. Shift+F6 toggles.
        internal static class PerfProbe
        {
            // Order is load-bearing: everything before PortalHydrate is added into the per-frame total, everything from PortalHydrate on is a breakdown of a section already counted.
            internal enum Section
            {
                LightGuard, FrameTicks, ClosedTime, ExteriorEffects, DoorlessExit, FlagGuard, TerrainHole, LateUpdate,
                WatchdogVisibility, WatchdogRepair, WatchdogSweep, InitialSync, PlaceContext, Save, Portal,
                // ─── breakdowns, not counted again ───
                PortalHydrate, PortalActivate, PortalForceRenderers, PortalColliders, PortalHideSync,
                PortalItemsVisible, PortalMarkInside, ExitItems, ExitAudio, ExitDeactivate, ExitAdopt, ExitPurge,
                SaveGear, SavePlaceables, SaveContainers, SaveState, SaveJunk,
                ModLoad, ModFirstBuild,
                CoverInside, CoverOutside, CoverFill, CoverBank, CoverBuild, CoverClean, CoverLight, Count
            }

            internal enum Hit
            {
                LightOwnerLookup, CustomizableSafehouse, DecorationInside, PlacementChecks, CoverFills, CoverBanks, Count
            }

            // Object searches counted apart from the sections that contain them, so a scan says which search spent the time.
            internal enum Scan
            {
                SceneGear, ScenePlaceables, SceneContainers, SceneRenderers,
                CloneGear, ClonePlaceables, CloneRenderers, CloneColliders, CloneComponents,
                ViewCaller, ViewFilter, RootView, Count
            }

#if SI_MULTIPLAYER
            // The co-op mod's whole update and what SI answers for it, reported apart: the first holds the others.
            internal enum CoopCall
            {
                ModUpdate, GuidOfObject, GuidSearch, GuidIndex, PresenceCheck, FireSearch, Count
            }

            private static readonly string[] s_CoopCallNames =
            {
                "13bit-update", "id-of-object", "id-search", "id-room-index", "present-check", "fire-search"
            };

            private static readonly long[] s_CoopCalls = new long[(int)CoopCall.Count];
            private static readonly long[] s_CoopTicks = new long[(int)CoopCall.Count];
            private static readonly long[] s_CoopMaximumTicks = new long[(int)CoopCall.Count];
#endif

            private static readonly string[] s_SectionNames =
            {
                "light-guard", "frame-ticks", "closed-time", "exterior-fx", "doorless-exit",
                "flag-guard", "terrain-hole", "late-update",
                "watchdog-visibility", "watchdog-repair", "watchdog-sweep", "initial-sync", "place-context",
                "save", "door-portal",
                "enter-hydrate", "enter-activate", "enter-renderers", "enter-colliders", "enter-hide-sync",
                "enter-items", "enter-mark-inside", "exit-items", "exit-audio", "exit-deactivate", "exit-adopt", "exit-purge",
                "save-items", "save-furniture", "save-containers", "save-state", "save-junk",
                "mod-load", "mod-first-build",
                "cover-inside", "cover-outside", "cover-frost", "cover-snow", "cover-build", "cover-clean", "cover-light"
            };

            private static readonly string[] s_HitNames =
            {
                "light-owner-lookup", "safehouse-hud", "decoration-inside", "placement-checks", "cover-frost-fill", "cover-snow-build"
            };

            private static readonly string[] s_ScanNames =
            {
                "scene-items", "scene-furniture", "scene-containers", "scene-renderers",
                "clone-items", "clone-furniture", "clone-renderers", "clone-colliders", "clone-components",
                "view-caller", "view-filter", "root-view"
            };

            private const float REPORT_SECONDS = 5f;

            // Single runs at least this long are reported with their maximum.
            private const double MAX_REPORT_MILLISECONDS = 5.0;

            // Shadow-casting lights listed by name when the probe is switched on.
            private const int LISTED_SHADOW_LIGHTS = 8;

            internal static bool On;

            private static readonly long[] s_Ticks = new long[(int)Section.Count];
            private static readonly long[] s_MaximumTicks = new long[(int)Section.Count];
            private static readonly long[] s_Hits = new long[(int)Hit.Count];
            private static readonly long[] s_ScanCalls = new long[(int)Scan.Count];
            private static readonly long[] s_ScanTicks = new long[(int)Scan.Count];
            private static readonly long[] s_ScanMaximumTicks = new long[(int)Scan.Count];
            private static readonly long[] s_ScanObjects = new long[(int)Scan.Count];
            private static int s_Frames;
            private static float s_FrameSeconds;
            private static float s_WorstFrame;
            private static float s_WindowStart;
            private static bool s_LoggedSceneStats;
            private static int s_Gc0, s_Gc1, s_Gc2;

            // Managed allocation: two counters say how much garbage is this mod's, taken between the first and last line of OnUpdate.
            private static long s_MemAtUpdateStart;
            private static long s_MemAtUpdateEnd;
            private static long s_BytesSelf;
            private static long s_BytesOther;

            internal static long Begin()
            {
                return On ? Stopwatch.GetTimestamp() : 0L;
            }

            // Frames at least this long are listed with the build steps that ran in them.
            private const double HITCH_REPORT_MILLISECONDS = 25.0;
            private const double LISTED_STEP_MILLISECONDS = 1.0;
            private const double HITCH_WATCH_SECONDS_AFTER_STEP = 3.0;

            private static readonly StringBuilder s_FrameSteps = new StringBuilder();
            private static readonly StringBuilder s_FrameSections = new StringBuilder();
            private static double s_FrameStepMilliseconds;
            private static long s_FrameStartTimestamp;
            private static long s_LastStepTimestamp;
            private static int s_FrameModCollections, s_FrameGameCollections;

            // Records the block since `start` for this frame and returns the start of the next block.
            internal static long Step(string name, long start)
            {
                if (start == 0L) return Begin();
                long now = Stopwatch.GetTimestamp();
                double milliseconds = (now - start) * 1000.0 / Stopwatch.Frequency;
                s_FrameStepMilliseconds += milliseconds;
                // A block too short to list, such as one run every frame, does not keep the frames watched.
                if (milliseconds < LISTED_STEP_MILLISECONDS) return Stopwatch.GetTimestamp();
                s_LastStepTimestamp = now;
                s_FrameSteps.Append(' ').Append(name).Append('=').Append(milliseconds.ToString("F1", CultureInfo.InvariantCulture));
                return Stopwatch.GetTimestamp();
            }

            // Writes the frame that just ended if it was long and a building was being prepared around it.
            private static void ReportHitch()
            {
                long now = Stopwatch.GetTimestamp();
                int modCollections = GC.CollectionCount(0);
                int gameCollections = Il2CppSystem.GC.CollectionCount(0);
                if (s_FrameStartTimestamp != 0L && !s_ScreenHeldBlack)
                {
                    double frameMilliseconds = (now - s_FrameStartTimestamp) * 1000.0 / Stopwatch.Frequency;
                    bool watched = IsAnyCloningActive()
                        || (s_LastStepTimestamp != 0L && (now - s_LastStepTimestamp) / (double)Stopwatch.Frequency <= HITCH_WATCH_SECONDS_AFTER_STEP);
                    if (watched && frameMilliseconds >= HITCH_REPORT_MILLISECONDS)
                        ModLogger.Info(FormattableString.Invariant(
                            $"[PERF-HITCH] frame {frameMilliseconds:F0} ms | building={CloningInstanceId() ?? "-"} sceneLoad={IsLoadingInteriorScene} | steps {s_FrameStepMilliseconds:F0} ms:{s_FrameSteps} | sections:{s_FrameSections} | gc mod +{modCollections - s_FrameModCollections} game +{gameCollections - s_FrameGameCollections}"));
                }
                s_FrameSteps.Clear();
                s_FrameSections.Clear();
                s_FrameStepMilliseconds = 0.0;
                s_FrameModCollections = modCollections;
                s_FrameGameCollections = gameCollections;
                s_FrameStartTimestamp = Stopwatch.GetTimestamp();
            }

            private static string CloningInstanceId()
            {
                foreach (var instance in ActiveInteriors.Values)
                    if (instance != null && instance.IsCloningRoutineActive) return instance.Config.ResolvedInstanceId;
                return null;
            }

            internal static void End(Section section, long start)
            {
                if (start == 0L) return;
                long elapsed = Stopwatch.GetTimestamp() - start;
                double sectionMilliseconds = elapsed * 1000.0 / Stopwatch.Frequency;
                if (sectionMilliseconds >= MAX_REPORT_MILLISECONDS)
                    s_FrameSections.Append(' ').Append(s_SectionNames[(int)section]).Append('=').Append(sectionMilliseconds.ToString("F1", CultureInfo.InvariantCulture));
                s_Ticks[(int)section] += elapsed;
                if (elapsed > s_MaximumTicks[(int)section]) s_MaximumTicks[(int)section] = elapsed;
            }

            // One log line per event (a building's load, a hydration, a door): which step
            // took how long. Only the synchronous blocks between yields are timed.
            internal sealed class Trace
            {
                private readonly StringBuilder m_Line = new StringBuilder();
                private long m_Start;
                private double m_Busy, m_Worst;

                internal static Trace Start() { return On ? new Trace() : null; }

                internal void Begin() { m_Start = Stopwatch.GetTimestamp(); }

                internal void End(string step)
                {
                    double milliseconds = (Stopwatch.GetTimestamp() - m_Start) * 1000.0 / Stopwatch.Frequency;
                    Add(step, milliseconds);
                }

                internal void Add(string step, double milliseconds)
                {
                    m_Busy += milliseconds;
                    if (milliseconds > m_Worst) m_Worst = milliseconds;
                    if (step == null) return;   // counted, not listed
                    m_Line.Append(' ').Append(step).Append('=').Append(milliseconds.ToString("F1", CultureInfo.InvariantCulture));
                }

                internal void Log(string tag, string id, string extra = null)
                {
                    ModLogger.Info(string.Format(CultureInfo.InvariantCulture,
                        "[{0}] {1}: mesgul {2:F1} ms, en uzun blok {3:F1} ms{4}{5}",
                        tag, id, m_Busy, m_Worst, m_Line.Length == 0 ? "" : " |" + m_Line,
                        extra == null ? "" : " | " + extra));
                }
            }

            // Breakdown sections that ran during one door interaction.
            internal static long[] SnapshotTicks() { return On ? (long[])s_Ticks.Clone() : null; }

            internal static void LogDoor(long[] before, long start)
            {
                if (before == null || start == 0L) return;
                double total = (Stopwatch.GetTimestamp() - start) * 1000.0 / Stopwatch.Frequency;
                var builder = new StringBuilder();
                for (int index = (int)Section.PortalHydrate; index < (int)Section.Count; index++)
                {
                    long ticks = s_Ticks[index] - before[index];
                    if (ticks <= 0) continue;
                    builder.Append(' ').Append(s_SectionNames[index]).Append('=')
                      .Append((ticks * 1000.0 / Stopwatch.Frequency).ToString("F1", CultureInfo.InvariantCulture));
                }
                ModLogger.Info(string.Format(CultureInfo.InvariantCulture, "[PERF-DOOR] {0:F1} ms |{1}", total, builder));
            }

            internal static void Count(Hit hit)
            {
                if (On) s_Hits[(int)hit]++;
            }

            // Last line of OnUpdate: everything since Frame() was this mod's doing.
            internal static void FrameEnd()
            {
                if (!On) return;

                s_MemAtUpdateEnd = GC.GetTotalMemory(false);
                long self = s_MemAtUpdateEnd - s_MemAtUpdateStart;
                if (self > 0 && s_MemAtUpdateStart > 0) s_BytesSelf += self;
            }

            // One object search: how long it took and how many objects it walked.
            // `start` comes from Begin(), so a switched-off probe costs one branch.
            internal static void Scanned(Scan kind, int objects, long start)
            {
                if (start == 0L) return;

                long elapsed = Stopwatch.GetTimestamp() - start;
                int index = (int)kind;
                s_ScanCalls[index]++;
                s_ScanTicks[index] += elapsed;
                s_ScanObjects[index] += objects;
                if (elapsed > s_ScanMaximumTicks[index]) s_ScanMaximumTicks[index] = elapsed;
            }

#if SI_MULTIPLAYER
            // Times one call; a long one is also listed among the steps of its frame.
            internal static void Timed(CoopCall kind, long start)
            {
                if (start == 0L) return;

                long elapsed = Stopwatch.GetTimestamp() - start;
                int index = (int)kind;
                s_CoopCalls[index]++;
                s_CoopTicks[index] += elapsed;
                if (elapsed > s_CoopMaximumTicks[index]) s_CoopMaximumTicks[index] = elapsed;

                if (elapsed * 1000.0 / Stopwatch.Frequency >= MAX_REPORT_MILLISECONDS) Step(s_CoopCallNames[index], start);
            }

            // "name = time per frame (calls per frame, worst single call)".
            private static void LogCoopCalls(double millisecondsPerTick)
            {
                var line = new StringBuilder();
                for (int index = 0; index < (int)CoopCall.Count; index++)
                {
                    if (s_CoopCalls[index] == 0) continue;
                    line.Append(' ').Append(s_CoopCallNames[index]).Append('=')
                        .Append((s_CoopTicks[index] * millisecondsPerTick / s_Frames).ToString("F3", CultureInfo.InvariantCulture)).Append("ms(")
                        .Append(((double)s_CoopCalls[index] / s_Frames).ToString("F2", CultureInfo.InvariantCulture)).Append("x, worst ")
                        .Append((s_CoopMaximumTicks[index] * millisecondsPerTick).ToString("F1", CultureInfo.InvariantCulture)).Append("ms)");
                }

                if (line.Length > 0) ModLogger.Info($"[PERF-MULTIPLAYER] per frame:{line}");
            }
#endif

            internal static void Toggle()
            {
                SetEnabled(!On, true);
            }

            // Also called from the settings at startup, where nothing may be drawn on
            // screen yet and the preference is the one doing the asking.
            internal static void SetEnabled(bool enabled, bool fromHotkey)
            {
                On = enabled;
                if (On)
                {
                    s_LoggedSceneStats = true;
                    LogSceneStats();
                }
                ResetWindow();

                if (fromHotkey)
                {
                    s_LightingModeMessage = On ? "Performance report ON (written to the log every 5 s)" : "Performance report OFF";
                    s_LightingModeMessageTimer = 3f;

                    if (s_PrefEnablePerfProbe != null && s_PrefEnablePerfProbe.Value != On)
                    {
                        s_PrefEnablePerfProbe.Value = On;
                        MelonPreferences.Save();
                    }
                }

                ModLogger.Info($"[PERF] Report {(On ? "ON" : "OFF")} (Shift+F6)");
            }

            // First thing in OnUpdate, once per frame.
            internal static void Frame()
            {
                if (!On) return;
                ReportHitch();

                // Switched on by the preference rather than the hotkey, so no window has been opened yet and a zero start would print a garbage line.
                if (s_WindowStart <= 0f)
                {
                    ResetWindow();
                    return;
                }

                // The scene stats are written once per session on the first frame with buildings, after the load has finished, since counts during the load are meaningless.
                if (!s_LoggedSceneStats && ActiveInteriors.Count > 0
                    && !s_ScreenHeldBlack && !IsAnyCloningActive())
                {
                    s_LoggedSceneStats = true;
                    LogSceneStats();
                    ResetWindow();
                    return;
                }

                float deltaTime = Time.unscaledDeltaTime;
                s_Frames++;
                s_FrameSeconds += deltaTime;
                if (deltaTime > s_WorstFrame) s_WorstFrame = deltaTime;

                // Everything since this mod's last line of OnUpdate belongs to somebody else; a frame that collected garbage is dropped rather than clamped.
                s_MemAtUpdateStart = GC.GetTotalMemory(false);
                long other = s_MemAtUpdateStart - s_MemAtUpdateEnd;
                if (other > 0 && s_MemAtUpdateEnd > 0) s_BytesOther += other;

                if (Time.realtimeSinceStartup - s_WindowStart >= REPORT_SECONDS) Report();
            }

            private static void Report()
            {
                if (s_Frames == 0 || s_FrameSeconds <= 0f)
                {
                    ResetWindow();
                    return;
                }

                double millisecondsPerTick = 1000.0 / Stopwatch.Frequency;
                double totalMilliseconds = 0.0;
                var sections = new StringBuilder();
                for (int index = 0; index < (int)Section.Count; index++)
                {
                    double milliseconds = s_Ticks[index] * millisecondsPerTick / s_Frames;
                    double maximumMilliseconds = s_MaximumTicks[index] * millisecondsPerTick;

                    // The door steps are already inside kapi-gecisi; counting them again would inflate the total.
                    if (index < (int)Section.PortalHydrate) totalMilliseconds += milliseconds;
                    if (milliseconds < 0.005 && maximumMilliseconds < MAX_REPORT_MILLISECONDS) continue;

                    sections.Append(' ').Append(s_SectionNames[index]).Append('=').Append(milliseconds.ToString("F3", CultureInfo.InvariantCulture));
                    if (maximumMilliseconds >= MAX_REPORT_MILLISECONDS) sections.Append("(max ").Append(maximumMilliseconds.ToString("F0", CultureInfo.InvariantCulture)).Append(')');
                }

                var hits = new StringBuilder();
                for (int index = 0; index < (int)Hit.Count; index++)
                {
                    if (s_Hits[index] == 0) continue;
                    double perFrame = (double)s_Hits[index] / s_Frames;
                    hits.Append(' ').Append(s_HitNames[index]).Append('=').Append(perFrame.ToString(perFrame < 0.1 ? "F3" : "F1", CultureInfo.InvariantCulture));
                }

                float fps = s_Frames / s_FrameSeconds;
                string place = PlayerInteriorId ?? "outside";
                int generationZeroCollections = GC.CollectionCount(0) - s_Gc0;
                int generationOneCollections = GC.CollectionCount(1) - s_Gc1;
                int generationTwoCollections = GC.CollectionCount(2) - s_Gc2;

                // The collider debt: what the repair pass actually has to walk.
                int debt = s_CollidersWeDisabled.Count;

                double selfKb = s_BytesSelf / 1024.0 / s_Frames;
                double otherKb = s_BytesOther / 1024.0 / s_Frames;
                long heapMb = GC.GetTotalMemory(false) / 1048576;

                ModLogger.Info(FormattableString.Invariant(
                    $"[PERF] {place} | fps {fps:F1} (en kotu kare {s_WorstFrame * 1000f:F1} ms) | SI {totalMilliseconds:F3} ms/kare:{sections} | cagri/kare:{hits} | collider-borc {debt} | gc {generationZeroCollections}/{generationOneCollections}/{generationTwoCollections}"));

                ModLogger.Info(FormattableString.Invariant(
                    $"[PERF-MEMORY] {selfKb + otherKb:F0} KB allocated per frame: SI {selfKb:F0} KB, others {otherKb:F0} KB | heap {heapMb} MB"));

                LogScans(millisecondsPerTick);
#if SI_MULTIPLAYER
                LogCoopCalls(millisecondsPerTick);
#endif

                s_LightingModeMessage = FormattableString.Invariant($"FPS {fps:F0} | SI {totalMilliseconds:F2} ms/kare | {place}");
                s_LightingModeMessageTimer = 3f;

                ResetWindow();
            }

            // Which object searches the window spent its time in, as "name = total ms (calls x average object count, worst single call)".
            private static void LogScans(double millisecondsPerTick)
            {
                double windowSeconds = Time.realtimeSinceStartup - s_WindowStart;
                if (windowSeconds <= 0.0) windowSeconds = REPORT_SECONDS;

                double scanMilliseconds = 0.0;
                var line = new StringBuilder();
                for (int index = 0; index < (int)Scan.Count; index++)
                {
                    if (s_ScanCalls[index] == 0) continue;

                    double milliseconds = s_ScanTicks[index] * millisecondsPerTick;
                    double maximumMilliseconds = s_ScanMaximumTicks[index] * millisecondsPerTick;
                    double averageObjects = (double)s_ScanObjects[index] / s_ScanCalls[index];
                    scanMilliseconds += milliseconds;

                    line.Append(' ').Append(s_ScanNames[index]).Append('=')
                        .Append(milliseconds.ToString("F1", CultureInfo.InvariantCulture)).Append("ms(")
                        .Append(s_ScanCalls[index].ToString(CultureInfo.InvariantCulture)).Append('x')
                        .Append(averageObjects.ToString("F0", CultureInfo.InvariantCulture)).Append(", en kotu ")
                        .Append(maximumMilliseconds.ToString("F1", CultureInfo.InvariantCulture)).Append("ms)");
                }

                if (line.Length == 0) return;

                double millisecondsPerSecond = scanMilliseconds / windowSeconds;
                ModLogger.Info(FormattableString.Invariant(
                    $"[PERF-SCAN] {scanMilliseconds:F1} ms in total over {windowSeconds:F1} s ({millisecondsPerSecond:F1} ms per second):{line}"));
            }

            private static void ResetWindow()
            {
                Array.Clear(s_Ticks, 0, s_Ticks.Length);
                Array.Clear(s_MaximumTicks, 0, s_MaximumTicks.Length);
                Array.Clear(s_Hits, 0, s_Hits.Length);
                Array.Clear(s_ScanCalls, 0, s_ScanCalls.Length);
                Array.Clear(s_ScanTicks, 0, s_ScanTicks.Length);
                Array.Clear(s_ScanMaximumTicks, 0, s_ScanMaximumTicks.Length);
                Array.Clear(s_ScanObjects, 0, s_ScanObjects.Length);
#if SI_MULTIPLAYER
                Array.Clear(s_CoopCalls, 0, s_CoopCalls.Length);
                Array.Clear(s_CoopTicks, 0, s_CoopTicks.Length);
                Array.Clear(s_CoopMaximumTicks, 0, s_CoopMaximumTicks.Length);
#endif
                s_BytesSelf = 0;
                s_BytesOther = 0;
                s_Frames = 0;
                s_FrameSeconds = 0f;
                s_WorstFrame = 0f;
                s_WindowStart = Time.realtimeSinceStartup;
                s_Gc0 = GC.CollectionCount(0);
                s_Gc1 = GC.CollectionCount(1);
                s_Gc2 = GC.CollectionCount(2);
            }

            // The rendering load, written when the probe is switched on. Only lights that are on count.
            private static void LogSceneStats()
            {
                try
                {
                    int renderers = UnityEngine.Object.FindObjectsOfType<Renderer>().Length;
                    int particles = UnityEngine.Object.FindObjectsOfType<ParticleSystem>().Length;

                    int litLights = 0, shadowLights = 0;
                    foreach (var light in UnityEngine.Object.FindObjectsOfType<Light>())
                    {
                        if (!IsLit(light)) continue;
                        litLights++;
                        if (light.shadows != LightShadows.None) shadowLights++;
                    }

                    int openBuildings = 0, openRenderers = 0, openLit = 0;
                    var openShadow = new List<Light>();
                    foreach (var instance in ActiveInteriors.Values)
                    {
                        if (instance == null || instance.MasterInterior == null || !instance.MasterInterior.activeInHierarchy) continue;
                        openBuildings++;
                        openRenderers += instance.MasterInterior.GetComponentsInChildren<Renderer>(false).Length;

                        foreach (var light in instance.MasterInterior.GetComponentsInChildren<Light>(false))
                        {
                            if (!IsLit(light)) continue;
                            openLit++;
                            if (light.shadows != LightShadows.None) openShadow.Add(light);
                        }
                    }

                    Camera camera = Il2Cpp.GameManager.GetMainCamera();
                    float far = camera != null ? camera.farClipPlane : -1f;
                    Terrain terrain = Terrain.activeTerrain;
                    float trees = terrain != null ? terrain.treeDistance : -1f;
                    float detail = terrain != null ? terrain.detailObjectDistance : -1f;
                    float pixelError = terrain != null ? terrain.heightmapPixelError : -1f;

                    ModLogger.Info(FormattableString.Invariant(
                        $"[PERF-SCENE] renderers={renderers} ({openRenderers} in {openBuildings} open buildings) lit lights={litLights} (shadowed {shadowLights}; lit in buildings {openLit}, shadowed {openShadow.Count}) particles={particles} | camera far={far:F0} | terrain trees={trees:F0} detail={detail:F0} pixelError={pixelError:F1} | shadows={QualitySettings.shadowDistance:F0}m lodBias={QualitySettings.lodBias:F2} pixelLights={QualitySettings.pixelLightCount}"));

                    LogBuildingContents();

                    openShadow.Sort((light, otherLight) => otherLight.range.CompareTo(light.range));
                    for (int index = 0; index < openShadow.Count && index < LISTED_SHADOW_LIGHTS; index++)
                    {
                        Light light = openShadow[index];
                        Transform parent = light.transform.parent;
                        ModLogger.Info(FormattableString.Invariant(
                            $"[PERF-LIGHT] '{light.gameObject.name}' (parent: {(parent != null ? parent.name : "-")}) type={light.type} range={light.range:F1} intensity={light.intensity:F2} shadows={light.shadows} mode={light.renderMode}"));
                    }
                }
                catch (Exception exception)
                {
                    ModLogger.Warning($"[PERF-SCENE] The scene count could not be taken: {exception.Message}");
                }
            }

            // How full each base is, the number every scan cost must be read against; deliberately expensive and run once when the probe is switched on.
            private static void LogBuildingContents()
            {
                int totalGear = 0, totalPlaceables = 0;

                foreach (var instance in ActiveInteriors.Values)
                {
                    if (instance == null || instance.MasterInterior == null) continue;

                    GameObject master = instance.MasterInterior;
                    int gear = master.GetComponentsInChildren<Il2Cpp.GearItem>(true).Length;
                    int placeables = master.GetComponentsInChildren<Il2CppTLD.Placement.Placeable>(true).Length;
                    int renderers = master.GetComponentsInChildren<Renderer>(true).Length;
                    int colliders = master.GetComponentsInChildren<Collider>(true).Length;

                    totalGear += gear;
                    totalPlaceables += placeables;

                    string state = master.activeInHierarchy ? "ON" : (instance.InteriorPersisted ? "parked" : "off");
                    string content = instance.ContentHydrated ? "filled" : "empty";
                    ModLogger.Info(FormattableString.Invariant(
                        $"[PERF-BUILDING] {instance.Config.ResolvedInstanceId} ({state}) items={gear} furniture={placeables} renderers={renderers} colliders={colliders} content={content}"));
                }

                ModLogger.Info(FormattableString.Invariant(
                    $"[PERF-BUILDING] {ActiveInteriors.Count} buildings in total: {totalGear} items, {totalPlaceables} furniture (the objects one full clone scan walks)."));
            }

            private static bool IsLit(Light light)
            {
                return light != null && light.enabled && light.intensity > 0f;
            }
        }
    }

    // Times a whole door interaction, including every other patch on it.
    [HarmonyPatch(typeof(Il2Cpp.LoadScene), nameof(Il2Cpp.LoadScene.PerformInteraction))]
    internal static class PortalTimingPatch
    {
        private static long[] s_Before;

        [HarmonyPriority(Priority.First)]
        private static void Prefix(out long __state)
        {
            __state = SeamlessInteriorsMod.PerfProbe.Begin();
            s_Before = SeamlessInteriorsMod.PerfProbe.SnapshotTicks();
        }

        [HarmonyPriority(Priority.Last)]
        private static void Postfix(long __state)
        {
            SeamlessInteriorsMod.PerfProbe.End(SeamlessInteriorsMod.PerfProbe.Section.Portal, __state);
            SeamlessInteriorsMod.PerfProbe.LogDoor(s_Before, __state);
            s_Before = null;
        }
    }
}
