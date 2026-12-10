using System.Collections.Generic;
using Il2Cpp;
using MelonLoader;
using UnityEngine;

namespace SeamlessInteriors
{
    // What one building's shell offers for the exterior fire effects and which fire feeds which chimney; thrown away together with the shell.
    public class ExteriorFireEffect
    {
        public GameObject Shell;

        public readonly List<Il2Cpp.Chimney> Chimneys = new List<Il2Cpp.Chimney>();

        // Remaining burn time of the longest-burning fire behind each chimney, by chimney index.
        public float[] ChimneyMinutes = new float[0];

        // Every fire inside the clone, and the index into Chimneys it smokes through
        // (-1: the building has no chimney). Kept in step by index.
        public readonly List<Il2Cpp.Fire> Fires = new List<Il2Cpp.Fire>();
        public readonly List<int> FireChimney = new List<int>();

        // Chimneys Chimney.FindByGuid has found, by guid.
        public readonly Dictionary<string, int> ChimneyByGuid = new Dictionary<string, int>();

        public readonly List<WindowGlassSlot> Windows = new List<WindowGlassSlot>();

        // Spot lights in front of the ground-floor windows that throw the glow onto the snow, and how
        // much of it each one gets (a bay of windows throws more than a single narrow pane).
        public readonly List<Light> GroundLights = new List<Light>();
        public readonly List<float> GroundLightWeights = new List<float>();
        public bool GroundLightsOn;

        public float NextFireRescan;
        public bool SummaryLogged;

        public float GlowTarget;
        public float GlowLevel;
        public float AppliedLevel;
        public bool GlowApplied;
        public float LastGlowUpdate = -1f;
        public float NextGlowApply;
        public float FlickerSeed;

        public bool Failed;
    }
}
