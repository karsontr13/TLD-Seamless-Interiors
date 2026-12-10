using System.Collections.Generic;
using Il2Cpp;
using MelonLoader;
using UnityEngine;
using UnityEngine.Rendering;

namespace SeamlessInteriors
{
    // Sets the door frame's ambient light for the side the player is going to, in Camera.onPreCull, from values remembered at the door.
    internal struct DoorLighting
    {
        public Color Ambient;
        public SphericalHarmonicsL2 Probe;
        public bool HasProbe;
    }
}
