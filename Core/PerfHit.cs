using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Text;
using HarmonyLib;
using MelonLoader;
using UnityEngine;

namespace SeamlessInteriors
{
    internal enum PerfHit
    {
        LightOwnerLookup, CustomizableSafehouse, DecorationInside, PlacementChecks, CoverFills, CoverBanks, Count
    }
}
