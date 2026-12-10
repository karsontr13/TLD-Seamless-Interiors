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
    // The co-op mod's whole update and what SI answers for it, reported apart: the first holds the others.
    internal enum PerfCoopCall
    {
        ModUpdate, GuidOfObject, GuidSearch, GuidIndex, PresenceCheck, FireSearch, Count
    }
}
