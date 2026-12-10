using System.Collections.Generic;
using UnityEngine;

namespace SeamlessInteriors
{
    // Frame time budget: asks whether this frame's slice is used up instead of spreading a fixed item count; the first call in a frame always answers no so a loop never stalls.
    internal static class FrameBudget
    {
        // Milliseconds of a frame the mod may spend on background restore work; kept small because the check can only be made between items.
        public const float DEFAULT_MILLISECONDS = 2.5f;

        private static int s_Frame = -1;
        private static float s_StartedAt;

        public static bool Exceeded(float budgetMilliseconds = DEFAULT_MILLISECONDS)
        {
            int frame = Time.frameCount;
            if (frame != s_Frame)
            {
                s_Frame = frame;
                s_StartedAt = Time.realtimeSinceStartup;
                return false;
            }

            return (Time.realtimeSinceStartup - s_StartedAt) * 1000f >= budgetMilliseconds;
        }

        // Forget the current frame, so the next Exceeded() call starts a fresh slice.
        // Used right after a yield, where a new frame is guaranteed anyway.
        public static void Reset()
        {
            s_Frame = -1;
        }
    }
}
