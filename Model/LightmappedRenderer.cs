using System.Collections.Generic;
using MelonLoader;
using UnityEngine;
using UnityEngine.Rendering;

namespace SeamlessInteriors
{
    public class LightmappedRenderer
    {
        public Renderer Renderer;
        public int Index;
        public Material[] Baked;
        public Material[] Stripped;   // null when no material had LIGHTMAP_ON
    }
}
