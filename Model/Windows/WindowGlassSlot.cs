using System.Collections.Generic;
using Il2Cpp;
using MelonLoader;
using UnityEngine;

namespace SeamlessInteriors
{
    // One window glass material slot on one shell renderer.
    public class WindowGlassSlot
    {
        public Renderer Renderer;
        public int MaterialIndex;
        public string MaterialName;
        public Color BaseColor;
        public float BaseEmissive;

        // Only for glass whose material ships without an emissive texture (see CollectWindowGlassSlots).
        public Texture EmissiveTexture;

        public MaterialPropertyBlock Block;
    }
}
