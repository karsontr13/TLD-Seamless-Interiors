using System.Collections.Generic;
using Il2Cpp;
using MelonLoader;
using UnityEngine;

namespace SeamlessInteriors
{
    // One window pane of a shell: centre and outward direction in the shell root's local space, pane
    // size in metres. Plain floats on purpose - this is static data, built before Unity is up.
    public struct WindowSpot
    {
        public float X, Y, Z, NormalX, NormalZ, Width, Height;

        public WindowSpot(float positionX, float positionY, float positionZ, float normalX, float normalZ, float width, float height)
        {
            X = positionX; Y = positionY; Z = positionZ; NormalX = normalX; NormalZ = normalZ; Width = width; Height = height;
        }
    }
}
