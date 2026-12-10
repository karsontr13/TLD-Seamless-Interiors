using UnityEngine;

namespace SeamlessInteriors
{
    // A turned rectangle of terrain sunk under one part of a building.
    public class TerrainHoleRectangle
    {
        public Vector3 Offset;   // world centre; y = height the terrain is sunk to
        public Vector3 Size;     // x/z footprint in the rectangle's own axes
        public float Yaw;

        public TerrainHoleRectangle(Vector3 offset, Vector3 size, float yaw) { Offset = offset; Size = size; Yaw = yaw; }
    }
}
