using System.Collections.Generic;
using MelonLoader;
using UnityEngine;

namespace SeamlessInteriors
{
    internal class GlassSnowSource
    {
        public Material Material;
        public Vector3[] FirstPoints, SecondPoints, ThirdPoints;          // world corners
        public Vector3[] FirstNormals, SecondNormals, ThirdNormals;       // world normals
        public Vector2[] FirstTextureCoordinates, SecondTextureCoordinates, ThirdTextureCoordinates;       // texture coordinates
        public float TextureCoordinatesPerMetre;
    }
}
