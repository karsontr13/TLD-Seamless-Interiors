using Il2Cpp;
using MelonLoader;
using System.Collections.Generic;
using UnityEngine;

namespace SeamlessInteriors
{
    // The dressing after the pairing, one slice a frame: all in one frame it stalled the game for 75-630 ms on the way up to a building.
    internal enum OutsideInDressingStage
    {
        Frost,
        Recess,
        Drifts,
        Covers,
        Count
    }
}
