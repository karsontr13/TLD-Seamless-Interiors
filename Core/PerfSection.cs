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
    // Order is load-bearing: everything before PortalHydrate is added into the per-frame total, everything from PortalHydrate on is a breakdown of a section already counted.
    internal enum PerfSection
    {
        LightGuard, FrameTicks, ClosedTime, ExteriorEffects, DoorlessExit, FlagGuard, TerrainHole, LateUpdate,
        WatchdogVisibility, WatchdogRepair, WatchdogSweep, InitialSync, PlaceContext, Save, Portal,
        // ─── breakdowns, not counted again ───
        PortalHydrate, PortalActivate, PortalForceRenderers, PortalColliders, PortalHideSync,
        PortalItemsVisible, PortalMarkInside, ExitItems, ExitAudio, ExitDeactivate, ExitAdopt, ExitPurge,
        SaveGear, SavePlaceables, SaveContainers, SaveState, SaveJunk,
        ModLoad, ModFirstBuild,
        CoverInside, CoverOutside, CoverFill, CoverBank, CoverBuild, CoverClean, CoverLight, Count
    }
}
