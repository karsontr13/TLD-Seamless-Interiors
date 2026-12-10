using MelonLoader;
using System.Collections.Generic;
using UnityEngine;

namespace SeamlessInteriors
{
    internal class ShellWindowCluster
    {
        public Vector3 Normal;
        public float Plane, ULo, UHi, VLo, VHi;
        public int Triangles;
        public List<Vector2> Corners = new List<Vector2>();   // the glass's corners across and up, for its outline
    }
}
