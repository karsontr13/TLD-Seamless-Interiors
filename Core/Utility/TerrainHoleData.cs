using UnityEngine;

namespace SeamlessInteriors
{
    // Backup of the terrain heights a hole overwrote, so it can be filled back in.
    public class TerrainHoleData
    {
        public int xBase;
        public int yBase;
        public int width;
        public int height;
        public float[] originalHeights;
    }
}
