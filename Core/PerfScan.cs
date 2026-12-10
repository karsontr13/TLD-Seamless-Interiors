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
    // Object searches counted apart from the sections that contain them, so a scan says which search spent the time.
    internal enum PerfScan
    {
        SceneGear, ScenePlaceables, SceneContainers, SceneRenderers,
        CloneGear, ClonePlaceables, CloneRenderers, CloneColliders, CloneComponents,
        ViewCaller, ViewFilter, RootView, Count
    }
}
