using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Text;
using HarmonyLib;
using Il2Cpp;
using MelonLoader;
using UnityEngine;

namespace SeamlessInteriors
{
    // Times a whole door interaction, including every other patch on it.
    [HarmonyPatch(typeof(Il2Cpp.LoadScene), nameof(Il2Cpp.LoadScene.PerformInteraction))]
    internal static class PortalTimingPatch
    {
        private static long[] s_Before;

        [HarmonyPriority(Priority.First)]
        private static void Prefix(out long __state)
        {
            __state = PerfProbe.Begin();
            s_Before = PerfProbe.SnapshotTicks();
        }

        [HarmonyPriority(Priority.Last)]
        private static void Postfix(long __state)
        {
            PerfProbe.End(PerfSection.Portal, __state);
            PerfProbe.LogDoor(s_Before, __state);
            s_Before = null;
        }
    }
}
