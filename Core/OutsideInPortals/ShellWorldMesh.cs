using Il2Cpp;
using MelonLoader;
using System.Collections.Generic;
using UnityEngine;

namespace SeamlessInteriors
{
    // A shell's wall mesh in world space, kept while the mesh and the shell's placement stay the same: each read copies every vertex out of the engine.
    internal sealed class ShellWorldMesh
    {
        public Mesh Source;
        public Matrix4x4 LocalToWorld;
        public Vector3[] World;
        public int[] Triangles;
    }
}
