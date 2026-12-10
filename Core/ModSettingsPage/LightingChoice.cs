using MelonLoader;
using System.Runtime.CompilerServices;
using UnityEngine;

namespace SeamlessInteriors
{
    // Choice labels match an enum by position, so the order here is the order in the file.
    // The values are the integers InteriorLightingMode already stores.
    internal enum LightingChoice
    {
        OutdoorLighting = 0,
        DarkAtmosphere = 1
    }
}
