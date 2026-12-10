using System.Collections.Generic;
using UnityEngine;

namespace SeamlessInteriors
{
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
                           || (pairsSoFar == BestPairs && error < BestError - WindowPairing.WINDOW_PATTERN_PLAN_TIE)
                           || (pairsSoFar == BestPairs && System.Math.Abs(error - BestError) <= WindowPairing.WINDOW_PATTERN_PLAN_TIE && errorUp < BestErrorUp);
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
                if (NoGarbageMath.Dot(ShellOutward[shellIndex], RoomOutward[room]) < WindowPairing.WINDOW_PATTERN_SAME_FACING) continue;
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
}
