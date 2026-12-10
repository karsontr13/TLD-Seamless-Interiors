using Il2Cpp;
using Il2CppInterop.Runtime.InteropTypes.Arrays;
using MelonLoader;
using System.Collections.Generic;
using UnityEngine;

namespace SeamlessInteriors
{
    internal sealed class OutsideInWallGrid
    {
        public GameObject Quad;
        public MeshRenderer Renderer;
        public bool Plain;                        // a four-corner quad for the plane camera, not a grid
        public Mesh Mesh;
        public float[] VertexXs, VertexYs, VertexZs, UVF;
        public Il2CppStructArray<Vector2> TextureCoordinates;
    }
}
