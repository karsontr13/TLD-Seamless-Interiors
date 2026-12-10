using System.Collections.Generic;
using UnityEngine;

namespace SeamlessInteriors
{
    // Which room window is which window of the building, decided for the whole building at once: the room's windows are slid as one pattern and the layout with the least disagreement wins.
    public partial class SeamlessInteriorsMod
    {
        private const float WINDOW_PATTERN_SAME_FACING = 0.85f;
        // Two layouts whose plan errors differ by less than this are a tie, and height decides.
        private const float WINDOW_PATTERN_PLAN_TIE = 0.005f;
        private const int WINDOW_PATTERN_SEARCH_BUDGET = 200000;

        // roomCenters are in the building's frame; roomToShell[i] is the building window for room window i or -1; the last fit is cached and reused when the windows agree to a millimetre.
        private static List<Vector3> s_LastFitRoom, s_LastFitRoomOutward, s_LastFitShell, s_LastFitShellOutward;
        private static int[] s_LastFitRoomToShell;
        private static bool s_LastFitResult, s_LastFitByNearness, s_FitByNearness;
        private const float WINDOW_PATTERN_SAME_INPUT = 0.001f;

        private static bool SameShape(List<Vector3> firstShape, List<Vector3> secondShape, bool relative)
        {
            if (firstShape == null || secondShape == null || firstShape.Count != secondShape.Count) return false;
            if (firstShape.Count == 0) return true;
            Vector3 firstOrigin = relative ? firstShape[0] : Vector3.zero, secondOrigin = relative ? secondShape[0] : Vector3.zero;
            for (int index = 0; index < firstShape.Count; index++)
            {
                Vector3 difference = (firstShape[index] - firstOrigin) - (secondShape[index] - secondOrigin);
                if (Mathf.Abs(difference.x) > WINDOW_PATTERN_SAME_INPUT || Mathf.Abs(difference.y) > WINDOW_PATTERN_SAME_INPUT || Mathf.Abs(difference.z) > WINDOW_PATTERN_SAME_INPUT) return false;
            }
            return true;
        }

        internal static bool FitWindowPattern(List<Vector3> roomCenters, List<Vector3> roomOutward,
                                              List<Vector3> shellCenters, List<Vector3> shellOutward,
                                              out int[] roomToShell, out Vector3 meanSlide)
        {
            if (s_LastFitRoomToShell != null
                && SameShape(roomCenters, s_LastFitRoom, !s_LastFitByNearness) && SameShape(roomOutward, s_LastFitRoomOutward, false)
                && SameShape(shellCenters, s_LastFitShell, false) && SameShape(shellOutward, s_LastFitShellOutward, false))
            {
                roomToShell = (int[])s_LastFitRoomToShell.Clone();
                meanSlide = Vector3.zero;
                if (!s_LastFitResult) return false;
                return MeanSlideOf(roomCenters, shellCenters, roomToShell, out meanSlide);
            }

            s_FitByNearness = false;
            bool fitted = FitWindowPatternFresh(roomCenters, roomOutward, shellCenters, shellOutward, out roomToShell, out meanSlide);
            s_LastFitByNearness = s_FitByNearness;
            s_LastFitRoom = new List<Vector3>(roomCenters); s_LastFitRoomOutward = new List<Vector3>(roomOutward);
            s_LastFitShell = new List<Vector3>(shellCenters); s_LastFitShellOutward = new List<Vector3>(shellOutward);
            s_LastFitRoomToShell = (int[])roomToShell.Clone();
            s_LastFitResult = fitted;
            return fitted;
        }

        private static bool FitWindowPatternFresh(List<Vector3> roomCenters, List<Vector3> roomOutward,
                                                  List<Vector3> shellCenters, List<Vector3> shellOutward,
                                                  out int[] roomToShell, out Vector3 meanSlide)
        {
            roomToShell = new int[roomCenters.Count];
            for (int index = 0; index < roomToShell.Length; index++) roomToShell[index] = -1;
            meanSlide = Vector3.zero;
            if (roomCenters.Count == 0 || shellCenters.Count == 0) return false;

            // A big building is not searched exhaustively; the exact search is only for small window counts.
            if (roomCenters.Count * shellCenters.Count > WINDOW_PATTERN_EXHAUSTIVE_UP_TO)
            {
                if (!FitWindowPatternByGuesses(roomCenters, roomOutward, shellCenters, shellOutward, roomToShell)) return false;
                return MeanSlideOf(roomCenters, shellCenters, roomToShell, out meanSlide);
            }

            var search = new PatternSearch
            {
                RoomCenters = roomCenters, RoomOutward = roomOutward, ShellCenters = shellCenters, ShellOutward = shellOutward,
                Current = new int[roomCenters.Count], Best = new int[roomCenters.Count], Used = new bool[shellCenters.Count],
                BestPairs = -1, BestError = float.MaxValue, Budget = WINDOW_PATTERN_SEARCH_BUDGET
            };
            search.Step(0, 0);

            if (search.Budget <= 0 || search.BestPairs <= 0)
            {
                // Too many same-facing windows for every layout: nearest first, re-paired after the implied slide until stable (no guarantee).
                s_FitByNearness = true;
                if (!FitWindowPatternBySteps(roomCenters, roomOutward, shellCenters, shellOutward, roomToShell)) return false;
            }
            else
            {
                for (int index = 0; index < roomToShell.Length; index++) roomToShell[index] = search.Best[index];
            }

            int pairs = 0;
            for (int index = 0; index < roomToShell.Length; index++)
            {
                if (roomToShell[index] < 0) continue;
                meanSlide += roomCenters[index] - shellCenters[roomToShell[index]];
                pairs++;
            }
            if (pairs == 0) return false;
            meanSlide /= pairs;
            return true;
        }

        private const int WINDOW_PATTERN_EXHAUSTIVE_UP_TO = 100;     // room windows x panes; the Camp Office is 8 x 8

        // A row's PairInPlaceWithinCm: a room already standing on its building, each window paired with the
        // nearest same-facing one, nearest pairs first. The mine's 86 windows defeated the pattern search.
        internal static bool PairWindowsInPlace(List<Vector3> roomCenters, List<Vector3> roomOutward,
                                                List<Vector3> shellCenters, List<Vector3> shellOutward, float within,
                                                out int[] roomToShell, out Vector3 meanSlide)
        {
            int rooms = roomCenters.Count, shells = shellCenters.Count;
            roomToShell = new int[rooms];
            for (int index = 0; index < rooms; index++) roomToShell[index] = -1;
            meanSlide = Vector3.zero;

            // Plain floats: Vector3 arithmetic calls into native code in this interop build (see below).
            var roomXs = new float[rooms]; var roomYs = new float[rooms]; var roomZs = new float[rooms];
            for (int index = 0; index < rooms; index++) { Vector3 center = roomCenters[index]; roomXs[index] = center.x; roomYs[index] = center.y; roomZs[index] = center.z; }
            var shellXs = new float[shells]; var shellYs = new float[shells]; var shellZs = new float[shells];
            for (int shellIndex = 0; shellIndex < shells; shellIndex++) { Vector3 center = shellCenters[shellIndex]; shellXs[shellIndex] = center.x; shellYs[shellIndex] = center.y; shellZs[shellIndex] = center.z; }

            var pairs = new List<KeyValuePair<float, int>>();
            float limit = within * within;
            for (int index = 0; index < rooms; index++)
                for (int shellIndex = 0; shellIndex < shells; shellIndex++)
                {
                    if (Vector3.Dot(shellOutward[shellIndex], roomOutward[index]) < WINDOW_PATTERN_SAME_FACING) continue;
                    float deltaX = roomXs[index] - shellXs[shellIndex], deltaY = roomYs[index] - shellYs[shellIndex], deltaZ = roomZs[index] - shellZs[shellIndex];
                    float squaredDistance = deltaX * deltaX + deltaY * deltaY + deltaZ * deltaZ;
                    if (squaredDistance <= limit) pairs.Add(new KeyValuePair<float, int>(squaredDistance, index * shells + shellIndex));
                }
            pairs.Sort((pair, otherPair) => pair.Key != otherPair.Key ? pair.Key.CompareTo(otherPair.Key) : pair.Value.CompareTo(otherPair.Value));

            var shellUsed = new bool[shells];
            foreach (var pair in pairs)
            {
                int index = pair.Value / shells, shellIndex = pair.Value % shells;
                if (roomToShell[index] >= 0 || shellUsed[shellIndex]) continue;
                roomToShell[index] = shellIndex; shellUsed[shellIndex] = true;
            }
            return MeanSlideOf(roomCenters, shellCenters, roomToShell, out meanSlide);
        }

        internal static bool MeanSlideOf(List<Vector3> roomCenters, List<Vector3> shellCenters, int[] roomToShell, out Vector3 meanSlide)
        {
            meanSlide = Vector3.zero; int pairs = 0;
            for (int index = 0; index < roomToShell.Length; index++)
            {
                if (roomToShell[index] < 0) continue;
                meanSlide += roomCenters[index] - shellCenters[roomToShell[index]];
                pairs++;
            }
            if (pairs == 0) return false;
            meanSlide /= pairs;
            return true;
        }

        // Each "room window is that pane" guess gives a slide; windows are paired nearest first with plain floats and one sort, and guesses whose first pairing was already seen are skipped.
        private static bool FitWindowPatternByGuesses(List<Vector3> roomCenters, List<Vector3> roomOutward,
                                                      List<Vector3> shellCenters, List<Vector3> shellOutward, int[] roomToShell)
        {
            int rooms = roomCenters.Count, shells = shellCenters.Count;

            // Every allowed pair, room window major, which is the order the old nested scan used.
            var pairRoomList = new List<int>(); var pairShellList = new List<int>();
            for (int index = 0; index < rooms; index++)
                for (int shellIndex = 0; shellIndex < shells; shellIndex++)
                    if (Vector3.Dot(shellOutward[shellIndex], roomOutward[index]) >= WINDOW_PATTERN_SAME_FACING) { pairRoomList.Add(index); pairShellList.Add(shellIndex); }
            int pairCount = pairRoomList.Count;
            int[] pairRoom = pairRoomList.ToArray(), pairShell = pairShellList.ToArray();

            Vector3[] room = roomCenters.ToArray(), shell = shellCenters.ToArray();
            var roomXs = new float[rooms]; var roomYs = new float[rooms]; var roomZs = new float[rooms];
            for (int index = 0; index < rooms; index++) { roomXs[index] = room[index].x; roomYs[index] = room[index].y; roomZs[index] = room[index].z; }
            var shellXs = new float[shells]; var shellYs = new float[shells]; var shellZs = new float[shells];
            for (int shellIndex = 0; shellIndex < shells; shellIndex++) { shellXs[shellIndex] = shell[shellIndex].x; shellYs[shellIndex] = shell[shellIndex].y; shellZs[shellIndex] = shell[shellIndex].z; }

            var order = new int[pairCount]; var distance = new float[pairCount];
            var map = new int[rooms]; var next = new int[rooms]; var roomUsed = new bool[rooms]; var used = new bool[shells];
            var seenFirstPairings = new HashSet<string>(); var key = new System.Text.StringBuilder();
            int bestPairs = -1; float bestError = float.MaxValue, bestErrorUp = float.MaxValue;

            for (int guessIndex = 0; guessIndex < pairCount; guessIndex++)
            {
                Vector3 slide = room[pairRoom[guessIndex]] - shell[pairShell[guessIndex]];
                bool have = false, repeat = false;

                for (int pass = 0; pass < 4; pass++)
                {
                    float slideX = slide.x, slideY = slide.y, slideZ = slide.z;
                    for (int deepIndex = 0; deepIndex < pairCount; deepIndex++)
                    {
                        int index = pairRoom[deepIndex], shellIndex = pairShell[deepIndex];
                        order[deepIndex] = deepIndex;
                        float deltaX = (roomXs[index] - slideX) - shellXs[shellIndex], deltaY = (roomYs[index] - slideY) - shellYs[shellIndex], deltaZ = (roomZs[index] - slideZ) - shellZs[shellIndex];
                        distance[deepIndex] = deltaX * deltaX + deltaY * deltaY + deltaZ * deltaZ;
                    }
                    System.Array.Sort(distance, order);
                    for (int runStart = 0; runStart < pairCount; )
                    {
                        int runEnd = runStart + 1;
                        while (runEnd < pairCount && distance[runEnd] == distance[runStart]) runEnd++;
                        if (runEnd - runStart > 1) System.Array.Sort(order, runStart, runEnd - runStart);
                        runStart = runEnd;
                    }

                    for (int deepIndex = 0; deepIndex < rooms; deepIndex++) { next[deepIndex] = -1; roomUsed[deepIndex] = false; }
                    for (int shellIndex = 0; shellIndex < shells; shellIndex++) used[shellIndex] = false;
                    for (int deepIndex = 0; deepIndex < pairCount; deepIndex++)
                    {
                        int pairIndex = order[deepIndex], index = pairRoom[pairIndex], shellIndex = pairShell[pairIndex];
                        if (roomUsed[index] || used[shellIndex]) continue;
                        next[index] = shellIndex; roomUsed[index] = true; used[shellIndex] = true;
                    }

                    if (pass == 0)
                    {
                        key.Clear();
                        for (int deepIndex = 0; deepIndex < rooms; deepIndex++) key.Append(next[deepIndex]).Append(',');
                        if (!seenFirstPairings.Add(key.ToString())) { repeat = true; break; }
                    }

                    bool same = have;
                    for (int deepIndex = 0; deepIndex < rooms; deepIndex++) { if (map[deepIndex] != next[deepIndex]) same = false; map[deepIndex] = next[deepIndex]; }
                    have = true;
                    if (same) break;

                    Vector3 total = Vector3.zero; int counted = 0;
                    for (int deepIndex = 0; deepIndex < rooms; deepIndex++) if (map[deepIndex] >= 0) { total += room[deepIndex] - shell[map[deepIndex]]; counted++; }
                    if (counted == 0) break;
                    slide = total / counted;
                }
                if (repeat) continue;

                int pairs = 0; Vector3 mean = Vector3.zero;
                for (int innerIndex = 0; innerIndex < rooms; innerIndex++) if (map[innerIndex] >= 0) { mean += room[innerIndex] - shell[map[innerIndex]]; pairs++; }
                if (pairs == 0) continue;
                mean /= pairs;
                float error = 0f, errorUp = 0f;
                for (int innerIndex = 0; innerIndex < rooms; innerIndex++)
                {
                    if (map[innerIndex] < 0) continue;
                    Vector3 off = room[innerIndex] - shell[map[innerIndex]] - mean;
                    errorUp += Mathf.Abs(off.y);
                    off.y = 0f; error += off.magnitude;
                }
                error /= pairs; errorUp /= pairs;

                bool better = pairs > bestPairs
                           || (pairs == bestPairs && error < bestError - WINDOW_PATTERN_PLAN_TIE)
                           || (pairs == bestPairs && Mathf.Abs(error - bestError) <= WINDOW_PATTERN_PLAN_TIE && errorUp < bestErrorUp);
                if (!better) continue;
                bestPairs = pairs; bestError = error; bestErrorUp = errorUp;
                for (int innerIndex = 0; innerIndex < rooms; innerIndex++) roomToShell[innerIndex] = map[innerIndex];
            }

            return bestPairs > 0;
        }

        internal sealed class PatternSearch
        {
            public List<Vector3> RoomCenters, RoomOutward, ShellCenters, ShellOutward;
            public int[] Current, Best;
            public bool[] Used;
            public int BestPairs, Budget;
            public float BestError;
            public float BestErrorUp = float.MaxValue;

            public void Step(int room, int pairsSoFar)
            {
                if (Budget-- <= 0) return;

                // Cannot beat the best count of pairs any more.
                if (pairsSoFar + (RoomCenters.Count - room) < BestPairs) return;

                if (room == RoomCenters.Count)
                {
                    if (pairsSoFar == 0) return;
                    Vector3 total = new Vector3(0f, 0f, 0f);
                    for (int index = 0; index < Current.Length; index++) if (Current[index] >= 0) total = NoGarbageMath.Add(total, FlatOffset(index));
                    Vector3 mean = new Vector3(total.x / pairsSoFar, total.y / pairsSoFar, total.z / pairsSoFar);
                    float error = 0f;
                    for (int index = 0; index < Current.Length; index++) if (Current[index] >= 0) error += NoGarbageMath.Length(NoGarbageMath.Sub(FlatOffset(index), mean));
                    error /= pairsSoFar;

                    // Height breaks a tie on the plan, and only a tie: between layouts equal on the plan, the one whose heights agree better wins.
                    float meanUp = 0f;
                    for (int index = 0; index < Current.Length; index++) if (Current[index] >= 0) meanUp += RoomCenters[index].y - ShellCenters[Current[index]].y;
                    meanUp /= pairsSoFar;
                    float errorUp = 0f;
                    for (int index = 0; index < Current.Length; index++) if (Current[index] >= 0) errorUp += System.Math.Abs(RoomCenters[index].y - ShellCenters[Current[index]].y - meanUp);
                    errorUp /= pairsSoFar;

                    // More pairs first; between equal counts, the layout that agrees best.
                    bool better = pairsSoFar > BestPairs
                               || (pairsSoFar == BestPairs && error < BestError - WINDOW_PATTERN_PLAN_TIE)
                               || (pairsSoFar == BestPairs && System.Math.Abs(error - BestError) <= WINDOW_PATTERN_PLAN_TIE && errorUp < BestErrorUp);
                    if (better)
                    {
                        BestPairs = pairsSoFar; BestError = error; BestErrorUp = errorUp;
                        for (int index = 0; index < Current.Length; index++) Best[index] = Current[index];
                    }
                    return;
                }

                for (int shellIndex = 0; shellIndex < ShellCenters.Count; shellIndex++)
                {
                    if (Used[shellIndex]) continue;
                    if (NoGarbageMath.Dot(ShellOutward[shellIndex], RoomOutward[room]) < WINDOW_PATTERN_SAME_FACING) continue;
                    Used[shellIndex] = true; Current[room] = shellIndex;
                    Step(room + 1, pairsSoFar + 1);
                    Used[shellIndex] = false;
                }

                // A room window with no window on the building (Lake Cabin D: 4 in the room, 3 outside).
                Current[room] = -1;
                Step(room + 1, pairsSoFar);
            }

            // On the plan, from this room window to the building window it is paired with. NoGarbageMath: the search runs this very often.
            private Vector3 FlatOffset(int room)
            {
                Vector3 offset = NoGarbageMath.Sub(RoomCenters[room], ShellCenters[Current[room]]);
                offset.y = 0f;
                return offset;
            }
        }

        private static bool FitWindowPatternBySteps(List<Vector3> roomCenters, List<Vector3> roomOutward,
                                                    List<Vector3> shellCenters, List<Vector3> shellOutward, int[] roomToShell)
        {
            Vector3 slide = Vector3.zero;
            bool any = false;
            for (int pass = 0; pass < 6; pass++)
            {
                var used = new bool[shellCenters.Count];
                var next = new int[roomCenters.Count];
                Vector3 total = Vector3.zero; int pairs = 0;
                for (int innerIndex = 0; innerIndex < roomCenters.Count; innerIndex++)
                {
                    next[innerIndex] = -1; float bestDistance = float.MaxValue;
                    for (int shellIndex = 0; shellIndex < shellCenters.Count; shellIndex++)
                    {
                        if (used[shellIndex] || Vector3.Dot(shellOutward[shellIndex], roomOutward[innerIndex]) < WINDOW_PATTERN_SAME_FACING) continue;
                        float distance = (roomCenters[innerIndex] - slide - shellCenters[shellIndex]).sqrMagnitude;
                        if (distance < bestDistance) { bestDistance = distance; next[innerIndex] = shellIndex; }
                    }
                    if (next[innerIndex] < 0) continue;
                    used[next[innerIndex]] = true; total += roomCenters[innerIndex] - shellCenters[next[innerIndex]]; pairs++;
                }
                if (pairs == 0) return any;

                bool same = any;
                for (int innerIndex = 0; innerIndex < next.Length; innerIndex++) { if (roomToShell[innerIndex] != next[innerIndex]) same = false; roomToShell[innerIndex] = next[innerIndex]; }
                any = true;
                if (same) break;
                slide = total / pairs;
            }
            return any;
        }
    }
}
