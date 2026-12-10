using System;

namespace SeamlessInteriors
{
    // Frame time budget: asks whether this frame's slice is used up instead of spreading a fixed item count; the first call in a frame always answers no so a loop never stalls.
    internal sealed class FrameBudget
    {
        // Milliseconds of a frame the mod may spend on background restore work; kept small because the check can only be made between items.
        public const float DEFAULT_MILLISECONDS = 2.5f;

        private const float MILLISECONDS_PER_SECOND = 1000f;

        private readonly Func<int> readFrame;
        private readonly Func<float> readSeconds;
        private int currentFrame = -1;
        private float startedAtSeconds;

        internal FrameBudget(Func<int> readFrame, Func<float> readSeconds)
        {
            this.readFrame = readFrame;
            this.readSeconds = readSeconds;
        }

        public bool Exceeded(float budgetMilliseconds = DEFAULT_MILLISECONDS)
        {
            int frame = readFrame();
            if (frame != currentFrame)
            {
                currentFrame = frame;
                startedAtSeconds = readSeconds();
                return false;
            }

            return (readSeconds() - startedAtSeconds) * MILLISECONDS_PER_SECOND >= budgetMilliseconds;
        }

        // Forget the current frame, so the next Exceeded() call starts a fresh slice.
        // Used right after a yield, where a new frame is guaranteed anyway.
        public void Reset()
        {
            currentFrame = -1;
        }
    }
}
