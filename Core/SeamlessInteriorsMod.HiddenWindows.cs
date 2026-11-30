using System.Collections.Generic;
using UnityEngine;

namespace SeamlessInteriors
{
    public partial class SeamlessInteriorsMod
    {
        // A window on screen whose every sample point is behind the room's own walls gets no camera; any doubt counts as seen.
        internal static bool SkipWindowsBehindWalls = true;

        private const string ROOM_STRUCTURE_NAME_PREFIX = "STR_";
        private const string ROOM_GLASS_NAME_PART = "Glass";
        private const int WINDOW_SAMPLES_PER_SIDE = 7;
        private const int WINDOW_SAMPLE_COUNT = WINDOW_SAMPLES_PER_SIDE * WINDOW_SAMPLES_PER_SIDE;
        private const float WINDOW_SAMPLE_SCREEN_MARGIN = 0.05f;
        // The ray stops this short of the sample, so the window's own surround never counts as a wall in front of it.
        private const float WALL_RAY_STOPS_SHORT_BY = 0.35f;
        // A window must stay hidden this many frames in a row before its camera stops; seen once, it draws at once.
        private const int HIDDEN_FRAMES_BEFORE_SKIPPING = 6;
        // A sample with a clip depth below this is level with the eye or behind it.
        private const float NEAREST_CLIP_DEPTH = 1e-5f;
        // A ray this flat along an axis never leaves or enters that axis's slab.
        private const float PARALLEL_RAY_LIMIT = 1e-8f;

        private sealed class WallBlocker { public Collider Collider; public Vector3 Minimum, Maximum; }

        private static readonly List<WallBlocker> s_WallBlockers = new List<WallBlocker>();
        private static int[] s_WindowHiddenFrames = new int[0];
        private static int s_LastBlockingWall;
        private static bool s_HiddenWindowsFaulted;
        // The sample grid in the order it is tried, the middle first: a window in plain view is settled by its first ray.
        private static readonly int[] s_WindowSampleOrder = BuildWindowSampleOrder();

        private static int[] BuildWindowSampleOrder()
        {
            var order = new List<int>(WINDOW_SAMPLE_COUNT);
            for (int sample = 0; sample < WINDOW_SAMPLE_COUNT; sample++) order.Add(sample);
            int middle = WINDOW_SAMPLES_PER_SIDE / 2;
            order.Sort((first, second) =>
            {
                int firstAcross = first % WINDOW_SAMPLES_PER_SIDE - middle, firstUp = first / WINDOW_SAMPLES_PER_SIDE - middle;
                int secondAcross = second % WINDOW_SAMPLES_PER_SIDE - middle, secondUp = second / WINDOW_SAMPLES_PER_SIDE - middle;
                int byDistance = (firstAcross * firstAcross + firstUp * firstUp).CompareTo(secondAcross * secondAcross + secondUp * secondUp);
                return byDistance != 0 ? byDistance : first.CompareTo(second);
            });
            return order.ToArray();
        }

        // The walls that can hide a window: the room's solid structure colliders that are also drawn.
        private static void BeginSkippingHiddenWindows(SeamlessInteriorInstance instance, int windowCount)
        {
            EndSkippingHiddenWindows();
            if (s_HiddenWindowsFaulted || instance == null || instance.MasterInterior == null) return;
            foreach (var collider in instance.MasterInterior.GetComponentsInChildren<Collider>(false))
            {
                if (collider == null || !collider.enabled || collider.isTrigger) continue;
                string objectName = collider.gameObject.name;
                if (!objectName.StartsWith(ROOM_STRUCTURE_NAME_PREFIX) || objectName.IndexOf(ROOM_GLASS_NAME_PART, System.StringComparison.OrdinalIgnoreCase) >= 0) continue;
                // A collider with nothing drawn under it may stand across an opening the player sees through.
                var drawn = collider.GetComponentInChildren<MeshRenderer>(false);
                if (drawn == null || !drawn.enabled) continue;
                Bounds bounds = collider.bounds;
                s_WallBlockers.Add(new WallBlocker { Collider = collider, Minimum = bounds.min, Maximum = bounds.max });
            }
            if (s_WindowHiddenFrames.Length < windowCount) s_WindowHiddenFrames = new int[windowCount];
            if (s_DebugBounds)
                ModLogger.Info($"[HIDDEN-WINDOW] {instance.Config.ResolvedInstanceId}: {s_WallBlockers.Count} wall colliders can hide a window from the player.");
        }

        private static void EndSkippingHiddenWindows()
        {
            s_WallBlockers.Clear();
            System.Array.Clear(s_WindowHiddenFrames, 0, s_WindowHiddenFrames.Length);
            s_LastBlockingWall = 0;
        }

        // True when the window has been behind walls long enough to go without its camera this frame.
        private static bool IsWindowBehindWalls(int openingIndex, InteriorWindowOpening opening, Camera main, Vector3 eye)
        {
            if (!SkipWindowsBehindWalls || s_HiddenWindowsFaulted || s_WallBlockers.Count == 0 || openingIndex >= s_WindowHiddenFrames.Length) return false;
            try
            {
                if (!IsEverySampleBehindWalls(opening, main, eye))
                {
                    s_WindowHiddenFrames[openingIndex] = 0;
                    return false;
                }
                if (s_WindowHiddenFrames[openingIndex] < HIDDEN_FRAMES_BEFORE_SKIPPING) s_WindowHiddenFrames[openingIndex]++;
                return s_WindowHiddenFrames[openingIndex] >= HIDDEN_FRAMES_BEFORE_SKIPPING;
            }
            catch (System.Exception exception)
            {
                s_HiddenWindowsFaulted = true;
                ModLogger.Warning($"[HIDDEN-WINDOW] Turned off after an error, every window on screen is drawn again: {exception.Message}");
                return false;
            }
        }

        // Only samples on screen are asked about; a window with none of them on screen counts as seen.
        private static bool IsEverySampleBehindWalls(InteriorWindowOpening opening, Camera main, Vector3 eye)
        {
            Matrix4x4 viewProjection = s_FrustumCapturedLate ? s_LateViewProjection : NoGarbageMath.Mul(main.projectionMatrix, main.worldToCameraMatrix);
            int samplesOnScreen = 0;
            for (int orderIndex = 0; orderIndex < WINDOW_SAMPLE_COUNT; orderIndex++)
            {
                int sample = s_WindowSampleOrder[orderIndex];
                float across = (sample % WINDOW_SAMPLES_PER_SIDE) / (float)(WINDOW_SAMPLES_PER_SIDE - 1) - 0.5f;
                float upward = (sample / WINDOW_SAMPLES_PER_SIDE) / (float)(WINDOW_SAMPLES_PER_SIDE - 1) - 0.5f;
                Vector3 point = NoGarbageMath.AddScaled(NoGarbageMath.AddScaled(opening.PortalCenter, opening.Right, across * opening.Width), opening.Up, upward * opening.Height);

                Vector4 clip = NoGarbageMath.MulPoint4(viewProjection, point);
                if (clip.w <= NEAREST_CLIP_DEPTH) continue;
                float screenAcross = clip.x / clip.w, screenUp = clip.y / clip.w;
                const float SCREEN_EDGE = 1f + 2f * WINDOW_SAMPLE_SCREEN_MARGIN;
                if (screenAcross < -SCREEN_EDGE || screenAcross > SCREEN_EDGE || screenUp < -SCREEN_EDGE || screenUp > SCREEN_EDGE) continue;
                samplesOnScreen++;

                if (!IsWallBetween(eye, point)) return false;
            }
            return samplesOnScreen > 0;
        }

        private static bool IsWallBetween(Vector3 eye, Vector3 point)
        {
            Vector3 offset = NoGarbageMath.Sub(point, eye);
            float distance = NoGarbageMath.Length(offset);
            float rayLength = distance - WALL_RAY_STOPS_SHORT_BY;
            if (rayLength <= 0f) return false;
            Vector3 direction = new Vector3(offset.x / distance, offset.y / distance, offset.z / distance);
            Ray ray = new Ray();
            ray.m_Origin = eye;
            ray.m_Direction = direction;

            // The wall that blocked the last sample is asked first: its neighbours are mostly behind it too.
            int blockerCount = s_WallBlockers.Count;
            for (int step = 0; step < blockerCount; step++)
            {
                int index = (s_LastBlockingWall + step) % blockerCount;
                var blocker = s_WallBlockers[index];
                if (!DoesSegmentCrossBox(eye, direction, rayLength, blocker.Minimum, blocker.Maximum)) continue;
                if (!IsAliveDirect(blocker.Collider)) continue;
                RaycastHit hit;
                if (!blocker.Collider.Raycast(ray, out hit, rayLength)) continue;
                s_LastBlockingWall = index;
                return true;
            }
            return false;
        }

        // The slab test, so a wall whose box the ray misses costs no call into the game.
        private static bool DoesSegmentCrossBox(Vector3 origin, Vector3 direction, float length, Vector3 minimum, Vector3 maximum)
        {
            float entry = 0f, exit = length;
            return NarrowToSlab(origin.x, direction.x, minimum.x, maximum.x, ref entry, ref exit)
                && NarrowToSlab(origin.y, direction.y, minimum.y, maximum.y, ref entry, ref exit)
                && NarrowToSlab(origin.z, direction.z, minimum.z, maximum.z, ref entry, ref exit);
        }

        private static bool NarrowToSlab(float origin, float direction, float minimum, float maximum, ref float entry, ref float exit)
        {
            if (System.Math.Abs(direction) < PARALLEL_RAY_LIMIT) return origin >= minimum && origin <= maximum;
            float first = (minimum - origin) / direction, second = (maximum - origin) / direction;
            if (first > second) { float swapped = first; first = second; second = swapped; }
            if (first > entry) entry = first;
            if (second < exit) exit = second;
            return entry <= exit;
        }
    }
}
