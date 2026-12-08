using System.Collections.Generic;
using Il2Cpp;
using Il2CppTLD.Interactions;
using UnityEngine;

namespace SeamlessInteriors
{
    public partial class SeamlessInteriorsMod
    {
        // Snow the wind blows in through an open window gathers on the floor in front of it, from 0 (none) to 1 (a full drift); kept per building by room window.
        private static readonly Dictionary<string, Dictionary<int, float>> s_RoomWindowDrift = new Dictionary<string, Dictionary<int, float>>();

        // Game hours of heavy snow blown straight in that fill a drift; other snow counts by its window snow weight.
        private const float DRIFT_FULL_HOURS = 6f;
        // At this wind speed into the window the snow comes in at the full rate; slower wind brings in less.
        private const float DRIFT_FULL_WIND_MILES_PER_HOUR = 30f;
        // Game hours a full drift takes to melt behind a shut window at the reference temperature; warmer melts faster.
        private const float DRIFT_MELT_HOURS = 4f;
        private const float DRIFT_MELT_REFERENCE_CELSIUS = 10f;
        // A longer step between two looks is a load or a jump, not time the window stood open.
        private const float DRIFT_LONGEST_STEP_HOURS = 6f;
        private const float DRIFT_TICK_SECONDS = 1f;
        private const float DRIFT_SHOWN_FROM = 0.01f;
        private const float DRIFT_SHOWN_STEP = 0.002f;

        // The full drift: as wide as the window and a little more, reaching into the room, and low.
        private const float DRIFT_WIDTH_PER_WINDOW_WIDTH = 1.16f;
        private const float DRIFT_FULL_DEPTH_METRES = 1.6f;
        private const float DRIFT_FULL_HEIGHT_METRES = 0.19f;
        // A fresh drift covers this share of the full width and depth and spreads as it grows.
        private const float DRIFT_SMALLEST_SPREAD = 0.5f;
        // From the glass into the room to the middle of the drift.
        private const float DRIFT_INWARD_METRES = 0.75f;
        private const float DRIFT_FLOOR_SEARCH_METRES = 4f;
        private const float DRIFT_FLOOR_PROBE_SHARE = 0.4f;

        // The game's own snow patch; when no loaded scene holds it a mound of the same size is made.
        private const string DRIFT_MESH_NAME = "TRN_SnowPatchMedD_LOD0";
        private const string DRIFT_PREFERRED_MATERIAL = "TRN_Snow_A11";
        private const string DRIFT_SNOW_SHADER = "TLD_StandardSnow";
        private static readonly Vector3 DRIFT_MOUND_SIZE = new Vector3(1.67f, 0.35f, 1f);
        private const int DRIFT_MOUND_STEPS = 12;
        // Higher keeps the mound fuller towards its edge.
        private const float DRIFT_MOUND_ROUNDNESS = 1.5f;
        private const int DRIFT_FLOOR_PROBES = 5;

        private const float DRIFT_CLEAR_HOLD_SECONDS = 3f;
        private const float DRIFT_CLEAR_FULL_HOLD_SHARE = 0.98f;
        private const string DRIFT_HOVER_TEXT = "Blown-in snow";
        private const string DRIFT_CLEAR_HOLD_TEXT = "Clearing snow";

        private class WindowDrift
        {
            public int Opening;
            public bool Unplaceable;
            public GameObject GameObject;
            public TimedHoldInteraction Hold;
            public Vector3 FloorPoint;
            public Quaternion Rotation;
            public Vector3 FullScale;
            public float ShownDrift = -1f;
            public bool Cancelled;
        }

        private static readonly List<WindowDrift> s_WindowDrifts = new List<WindowDrift>();
        private static string s_WindowDriftInstance;
        private static float s_DriftNextTick;
        private static float s_DriftLastHours = -1f;
        private static bool s_DriftFailed;
        private static Mesh s_DriftMesh;
        private static Material s_DriftMaterial;

        // Snow the wind would have blown in through a window facing each direction, in weighted hours, for the whole save. A window
        // keeps the value it was last brought up to, so snow that fell while nobody was there is added when its building is next seen.
        private const int DRIFT_WIND_DIRECTIONS = 16;
        private static readonly float[] s_WindowDriftHours = new float[DRIFT_WIND_DIRECTIONS];
        private static readonly float[] s_WindowDriftRate = new float[DRIFT_WIND_DIRECTIONS];
        private static readonly Dictionary<string, Dictionary<int, float>> s_RoomWindowDriftFrom = new Dictionary<string, Dictionary<int, float>>();

        private static void ResetWindowDriftWeather()
        {
            for (int index = 0; index < DRIFT_WIND_DIRECTIONS; index++) { s_WindowDriftHours[index] = 0f; s_WindowDriftRate[index] = 0f; }
        }

        private static bool HasWindowDriftWeather()
        {
            for (int index = 0; index < DRIFT_WIND_DIRECTIONS; index++) if (s_WindowDriftHours[index] > 0f) return true;
            return false;
        }

        private static void ReadWindowDriftWeather(string json)
        {
            int at = json.IndexOf("\"driftHours\"", System.StringComparison.Ordinal);
            int open = at < 0 ? -1 : json.IndexOf('[', at);
            int close = open < 0 ? -1 : json.IndexOf(']', open);
            if (open < 0 || close < 0) return;
            string[] parts = json.Substring(open + 1, close - open - 1).Split(',');
            var invariant = System.Globalization.CultureInfo.InvariantCulture;
            for (int index = 0; index < parts.Length && index < DRIFT_WIND_DIRECTIONS; index++)
            {
                float hours;
                if (float.TryParse(parts[index].Trim(), System.Globalization.NumberStyles.Float, invariant, out hours) && hours > 0f) s_WindowDriftHours[index] = hours;
            }
        }

        private static string WriteWindowDriftWeather()
        {
            var invariant = System.Globalization.CultureInfo.InvariantCulture;
            var parts = new string[DRIFT_WIND_DIRECTIONS];
            for (int index = 0; index < DRIFT_WIND_DIRECTIONS; index++) parts[index] = s_WindowDriftHours[index].ToString("0.###", invariant);
            return string.Join(",", parts);
        }

        // Once a second from the window weather check: the hours passed count at the rate that held over them, then the rate is read again.
        private static void TickWindowDriftWeather(float passedHours, float snowWeight)
        {
            if (passedHours > 0f)
                for (int index = 0; index < DRIFT_WIND_DIRECTIONS; index++) s_WindowDriftHours[index] += passedHours * s_WindowDriftRate[index];

            Wind wind = GameManager.GetWindComponent();
            Vector3 travel = IsAliveDirect(wind) ? wind.m_CurrentDirection : Vector3.zero;
            float flatLength = (float)System.Math.Sqrt(travel.x * travel.x + travel.z * travel.z);
            float windShare = flatLength < WIND_DIRECTION_MINIMUM_LENGTH ? 0f : Mathf.Clamp01(wind.m_CurrentMPH / DRIFT_FULL_WIND_MILES_PER_HOUR);
            for (int index = 0; index < DRIFT_WIND_DIRECTIONS; index++)
            {
                if (snowWeight <= 0f || windShare <= 0f) { s_WindowDriftRate[index] = 0f; continue; }
                Vector3 outward = DriftDirectionOutward(index);
                float alignment = -(travel.x * outward.x + travel.z * outward.z) / flatLength;
                s_WindowDriftRate[index] = alignment < WIND_INTO_WINDOW_MINIMUM_ALIGNMENT ? 0f : snowWeight * windShare;
            }
        }

        private static Vector3 DriftDirectionOutward(int direction)
        {
            float angle = direction * (2f * Mathf.PI / DRIFT_WIND_DIRECTIONS);
            return new Vector3((float)System.Math.Sin(angle), 0f, (float)System.Math.Cos(angle));
        }

        // The direction a room window faces, rounded to the nearest counted one, or -1 when unpaired.
        private static int DriftDirectionOf(int openingIndex)
        {
            if (openingIndex < 0 || openingIndex >= s_WindowPortalWorldOutward.Count) return -1;
            Vector3 outward = s_WindowPortalWorldOutward[openingIndex];
            if (outward.x == 0f && outward.z == 0f) return -1;
            float angle = (float)System.Math.Atan2(outward.x, outward.z);
            int direction = (int)System.Math.Round(angle / (2f * Mathf.PI / DRIFT_WIND_DIRECTIONS));
            return ((direction % DRIFT_WIND_DIRECTIONS) + DRIFT_WIND_DIRECTIONS) % DRIFT_WIND_DIRECTIONS;
        }

        private static float DriftOf(string instanceId, int opening)
        {
            Dictionary<int, float> drifts;
            float drift;
            return instanceId != null && s_RoomWindowDrift.TryGetValue(instanceId, out drifts) && drifts.TryGetValue(opening, out drift) ? drift : 0f;
        }

        private static void SetDrift(string instanceId, int opening, float drift)
        {
            Dictionary<int, float> drifts;
            if (!s_RoomWindowDrift.TryGetValue(instanceId, out drifts))
            {
                if (drift <= 0f) return;
                drifts = new Dictionary<int, float>();
                s_RoomWindowDrift[instanceId] = drifts;
            }
            if (drift <= 0f) drifts.Remove(opening); else drifts[opening] = drift;
        }

        // Every frame from OnUpdate: once a second the drifts grow or melt with the game time passed, and are drawn.
        private static void TickWindowDrifts()
        {
            if (s_DriftFailed) return;
            try
            {
                string instanceId = s_WindowPortalInstanceId;
                if (instanceId != s_WindowDriftInstance || (instanceId != null && s_WindowDrifts.Count != s_WindowPortalOpenings.Count))
                {
                    TeardownWindowDrifts();
                    s_WindowDriftInstance = instanceId;
                    if (instanceId != null) for (int index = 0; index < s_WindowPortalOpenings.Count; index++) s_WindowDrifts.Add(null);
                }
                if (instanceId == null || s_WindowPortalOpenings.Count == 0) return;

                float real = Time.realtimeSinceStartup;
                if (real < s_DriftNextTick) return;
                s_DriftNextTick = real + DRIFT_TICK_SECONDS;

                EnsureWindowStateLoaded(instanceId);
                float hoursNow = WindowGameHoursNow();
                float passedHours = s_DriftLastHours < 0f ? 0f : hoursNow - s_DriftLastHours;
                s_DriftLastHours = hoursNow;
                if (passedHours < 0f || passedHours > DRIFT_LONGEST_STEP_HOURS) passedHours = 0f;
                GrowAndMeltDrifts(instanceId, passedHours);

                for (int index = 0; index < s_WindowDrifts.Count; index++) ShowDrift(instanceId, index, DriftOf(instanceId, index));
            }
            catch (System.Exception exception)
            {
                s_DriftFailed = true;
                try { TeardownWindowDrifts(); } catch { }
                ModLogger.Warning($"[WINDOW-DRIFT] Turned off after an error: {exception.Message}");
            }
        }

        private static void GrowAndMeltDrifts(string instanceId, float passedHours)
        {
            var weather = GameManager.GetWeatherComponent();
            if (!IsAliveDirect(weather)) return;
            // The room's warmth is only known while the player stands in it.
            bool warmthKnown = s_IsPlayerInsideClone && PlayerInteriorId == instanceId;
            float roomCelsius = warmthKnown ? weather.GetCurrentTemperature() : 0f;

            Dictionary<int, float> from;
            if (!s_RoomWindowDriftFrom.TryGetValue(instanceId, out from))
            {
                from = new Dictionary<int, float>();
                s_RoomWindowDriftFrom[instanceId] = from;
            }
            for (int index = 0; index < s_WindowPortalOpenings.Count; index++)
            {
                float drift = DriftOf(instanceId, index);
                float next = drift;
                bool open = IsOpeningOpenToAir(index);

                // Everything blown in since this window was last brought up to date, here or while nobody was.
                int direction = DriftDirectionOf(index);
                if (direction >= 0)
                {
                    float blownHours = s_WindowDriftHours[direction];
                    float lastHours;
                    if (open && from.TryGetValue(index, out lastHours) && blownHours > lastHours) next += (blownHours - lastHours) / DRIFT_FULL_HOURS;
                    // Kept only for open windows, so a building whose windows are shut writes nothing for it.
                    if (open) from[index] = blownHours; else from.Remove(index);
                }
                if (!open && drift > 0f && roomCelsius > 0f && passedHours > 0f)
                {
                    next -= passedHours * (roomCelsius / DRIFT_MELT_REFERENCE_CELSIUS) / DRIFT_MELT_HOURS;
                }
                next = Mathf.Clamp01(next);
                if (next != drift) SetDrift(instanceId, index, next);
            }
        }

        private static void ShowDrift(string instanceId, int index, float drift)
        {
            var windowDrift = s_WindowDrifts[index];
            // Gone with its scene: made again below.
            if (windowDrift != null && !windowDrift.Unplaceable && !IsAliveDirect(windowDrift.GameObject)) { windowDrift = null; s_WindowDrifts[index] = null; }

            if (drift < DRIFT_SHOWN_FROM)
            {
                if (windowDrift != null && !windowDrift.Unplaceable && windowDrift.GameObject.activeSelf) windowDrift.GameObject.SetActive(false);
                return;
            }
            if (windowDrift == null)
            {
                windowDrift = BuildDrift(instanceId, index);
                s_WindowDrifts[index] = windowDrift;
            }
            if (windowDrift.Unplaceable) return;
            if (!windowDrift.GameObject.activeSelf) windowDrift.GameObject.SetActive(true);
            if (System.Math.Abs(windowDrift.ShownDrift - drift) < DRIFT_SHOWN_STEP) return;
            windowDrift.ShownDrift = drift;

            // It spreads and rises as it grows, its base kept on the floor.
            float spread = Mathf.Lerp(DRIFT_SMALLEST_SPREAD, 1f, drift);
            var scale = new Vector3(windowDrift.FullScale.x * spread, windowDrift.FullScale.y * drift, windowDrift.FullScale.z * spread);
            Transform driftTransform = windowDrift.GameObject.transform;
            Transform parent = driftTransform.parent;
            Vector3 parentScale = parent != null ? parent.lossyScale : Vector3.one;
            driftTransform.localScale = new Vector3(scale.x / parentScale.x, scale.y / parentScale.y, scale.z / parentScale.z);
            Bounds bounds = s_DriftMesh.bounds;
            driftTransform.position = windowDrift.FloorPoint - windowDrift.Rotation * Vector3.Scale(scale, new Vector3(bounds.center.x, bounds.min.y, bounds.center.z));
        }

        private static WindowDrift BuildDrift(string instanceId, int index)
        {
            var windowDrift = new WindowDrift { Opening = index, Unplaceable = true };
            if (!FindDriftAssets()) return windowDrift;

            var opening = s_WindowPortalOpenings[index];
            Vector3 inward = new Vector3(-opening.Outward.x, 0f, -opening.Outward.z);
            if (inward.sqrMagnitude < WIND_DIRECTION_MINIMUM_LENGTH) return windowDrift;
            inward.Normalize();
            Vector3 across = Vector3.Cross(Vector3.up, inward);
            Transform root = opening.PaneRoot != null ? opening.PaneRoot.root : null;

            // The floor is the lowest of five rays over the drift, so a chair under the window does not lift it.
            float fullWidth = opening.Width * DRIFT_WIDTH_PER_WINDOW_WIDTH;
            Vector3 middle = opening.GlassCenter + inward * DRIFT_INWARD_METRES;
            float floorHeight = float.MaxValue;
            for (int probe = 0; probe < DRIFT_FLOOR_PROBES; probe++)
            {
                float acrossShare = probe == 1 ? -1f : probe == 2 ? 1f : 0f;
                float inwardShare = probe == 3 ? -1f : probe == 4 ? 1f : 0f;
                Vector3 start = middle + across * (acrossShare * fullWidth * DRIFT_FLOOR_PROBE_SHARE) + inward * (inwardShare * DRIFT_FULL_DEPTH_METRES * DRIFT_FLOOR_PROBE_SHARE);
                float hitHeight;
                if (FindRoomFloor(start, root, out hitHeight) && hitHeight < floorHeight) floorHeight = hitHeight;
            }
            if (floorHeight == float.MaxValue) return windowDrift;

            var gameObject = new GameObject("SI_WindowDrift_" + index);
            if (root != null) gameObject.transform.SetParent(root, false);
            gameObject.layer = vp_Layer.InteractivePropNoCollidePlayer;
            windowDrift.Rotation = Quaternion.LookRotation(inward, Vector3.up);
            gameObject.transform.rotation = windowDrift.Rotation;
            gameObject.AddComponent<MeshFilter>().sharedMesh = s_DriftMesh;
            gameObject.AddComponent<MeshRenderer>().sharedMaterial = s_DriftMaterial;

            Bounds bounds = s_DriftMesh.bounds;
            var box = gameObject.AddComponent<BoxCollider>();
            box.center = bounds.center;
            box.size = bounds.size;

            var hold = gameObject.AddComponent<TimedHoldInteraction>();
            hold.m_DefaultHoverText = new LocalizedString { m_LocalizationID = DRIFT_HOVER_TEXT };
            hold.m_DefaultHoldText = new LocalizedString { m_LocalizationID = DRIFT_CLEAR_HOLD_TEXT };
            hold.m_DefaultHoldTime = DRIFT_CLEAR_HOLD_SECONDS;
            System.Action<BaseInteraction> begin = (baseInteraction) => { windowDrift.Cancelled = false; };
            System.Action<BaseInteraction> cancelled = (baseInteraction) => { windowDrift.Cancelled = true; };
            System.Action<BaseInteraction> done = (baseInteraction) => OnDriftCleared(instanceId, windowDrift);
            hold.AddEventCallback(InteractionEventType.HoldBegin, begin);
            hold.AddEventCallback(InteractionEventType.HoldCancelled, cancelled);
            hold.AddEventCallback(InteractionEventType.HoldEnd, done);

            windowDrift.GameObject = gameObject;
            windowDrift.Hold = hold;
            windowDrift.FloorPoint = new Vector3(middle.x, floorHeight, middle.z);
            windowDrift.FullScale = new Vector3(fullWidth / bounds.size.x, DRIFT_FULL_HEIGHT_METRES / bounds.size.y, DRIFT_FULL_DEPTH_METRES / bounds.size.z);
            windowDrift.Unplaceable = false;
            return windowDrift;
        }

        // The first solid surface of the room straight down from a point.
        private static bool FindRoomFloor(Vector3 start, Transform root, out float height)
        {
            height = 0f;
            float nearest = float.MaxValue;
            foreach (var hit in Physics.RaycastAll(start, Vector3.down, DRIFT_FLOOR_SEARCH_METRES, ~0, QueryTriggerInteraction.Ignore))
            {
                if (hit.distance >= nearest || hit.collider == null) continue;
                if (root != null && !hit.collider.transform.IsChildOf(root)) continue;
                if (hit.collider.gameObject.layer == vp_Layer.InteractivePropNoCollidePlayer) continue;
                nearest = hit.distance;
                height = hit.point.y;
            }
            return nearest < float.MaxValue;
        }

        private static void OnDriftCleared(string instanceId, WindowDrift windowDrift)
        {
            // HoldEnd also fires on a cancelled hold; only a full hold clears.
            if (windowDrift.Cancelled || (windowDrift.Hold != null && windowDrift.Hold.NormalizedProgress < DRIFT_CLEAR_FULL_HOLD_SHARE)) { windowDrift.Cancelled = false; return; }
            SetDrift(instanceId, windowDrift.Opening, 0f);
            if (IsAliveDirect(windowDrift.GameObject)) windowDrift.GameObject.SetActive(false);
            windowDrift.ShownDrift = -1f;
        }

        // Looked up once and kept: the patch and its material belong to scenes that come and go.
        private static bool FindDriftAssets()
        {
            if (!IsAliveDirect(s_DriftMaterial))
            {
                s_DriftMaterial = null;
                Material fallback = null;
                foreach (var material in Resources.FindObjectsOfTypeAll<Material>())
                {
                    if (material == null || material.shader == null || !material.shader.name.Contains(DRIFT_SNOW_SHADER)) continue;
                    if (material.name == DRIFT_PREFERRED_MATERIAL) { fallback = material; break; }
                    if (fallback == null) fallback = material;
                }
                if (fallback != null)
                {
                    s_DriftMaterial = new Material(fallback) { name = "SI_WindowDrift" };
                    Object.DontDestroyOnLoad(s_DriftMaterial);
                }
            }
            if (!IsAliveDirect(s_DriftMesh))
            {
                s_DriftMesh = null;
                foreach (var mesh in Resources.FindObjectsOfTypeAll<Mesh>())
                    if (mesh != null && mesh.name == DRIFT_MESH_NAME) { s_DriftMesh = Object.Instantiate(mesh); break; }
                if (s_DriftMesh == null) s_DriftMesh = BuildDriftMound();
                s_DriftMesh.name = "SI_WindowDrift";
                Object.DontDestroyOnLoad(s_DriftMesh);
            }
            return s_DriftMaterial != null && s_DriftMesh != null;
        }

        // A smooth low mound the size of the game's patch, for when that patch is not loaded.
        private static Mesh BuildDriftMound()
        {
            int side = DRIFT_MOUND_STEPS + 1;
            var vertices = new Vector3[side * side];
            var textureCoordinates = new Vector2[side * side];
            for (int row = 0; row < side; row++)
                for (int column = 0; column < side; column++)
                {
                    float acrossShare = column / (float)DRIFT_MOUND_STEPS * 2f - 1f, depthShare = row / (float)DRIFT_MOUND_STEPS * 2f - 1f;
                    float fromMiddle = Mathf.Clamp01(acrossShare * acrossShare + depthShare * depthShare);
                    float rise = Mathf.Pow(1f - fromMiddle, DRIFT_MOUND_ROUNDNESS);
                    int vertex = row * side + column;
                    vertices[vertex] = new Vector3(acrossShare * DRIFT_MOUND_SIZE.x * 0.5f, rise * DRIFT_MOUND_SIZE.y, depthShare * DRIFT_MOUND_SIZE.z * 0.5f);
                    textureCoordinates[vertex] = new Vector2(column / (float)DRIFT_MOUND_STEPS, row / (float)DRIFT_MOUND_STEPS);
                }
            var triangles = new int[DRIFT_MOUND_STEPS * DRIFT_MOUND_STEPS * 6];
            int triangle = 0;
            for (int row = 0; row < DRIFT_MOUND_STEPS; row++)
                for (int column = 0; column < DRIFT_MOUND_STEPS; column++)
                {
                    int corner = row * side + column;
                    triangles[triangle++] = corner; triangles[triangle++] = corner + side; triangles[triangle++] = corner + 1;
                    triangles[triangle++] = corner + 1; triangles[triangle++] = corner + side; triangles[triangle++] = corner + side + 1;
                }
            var mesh = new Mesh { vertices = vertices, uv = textureCoordinates, triangles = triangles };
            mesh.RecalculateNormals();
            mesh.RecalculateBounds();
            return mesh;
        }

        private static void TeardownWindowDrifts()
        {
            foreach (var windowDrift in s_WindowDrifts)
                if (windowDrift != null && IsAliveDirect(windowDrift.GameObject)) Object.Destroy(windowDrift.GameObject);
            s_WindowDrifts.Clear();
            s_WindowDriftInstance = null;
            s_DriftLastHours = -1f;
            s_DriftNextTick = 0f;
        }
    }
}
