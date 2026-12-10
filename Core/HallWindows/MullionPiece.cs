using MelonLoader;
using System.Collections.Generic;
using UnityEngine;

namespace SeamlessInteriors
{
    // The mullion's upper part outside, a triangle list.
    internal sealed class MullionPiece
    {
        public readonly List<Vector3> World = new List<Vector3>();
        public readonly List<Vector2> Uv = new List<Vector2>();
        public int Vertex;
    }
}
