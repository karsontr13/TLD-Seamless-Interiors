using Il2Cpp;
using Il2CppTLD.Interactions;
using MelonLoader;
using System.Collections.Generic;
using UnityEngine;

namespace SeamlessInteriors
{
    internal class CleanTarget
    {
        public GameObject GameObject;
        public bool Inside;     // a room window (index into s_WindowPortalOpenings) or a building window
        public int Index;
        public bool CleanOnly;  // over a hall window's whole glass: its sashes have targets of their own
        public int StateId = -1;  // the open state its hold toggles, when not its window's (hall casement)
        public TimedHoldInteraction Hold;
        public bool Cancelled;  // this hold was let go of; its end must not clean
        public uint SoundId;    // the playing sound, 0 when silent
        public bool SoundFading;
        public bool Frosted = true;
        public string HoverShown;   // the hover text last given to its hold
        public bool RightHeld;  // this hold was started with the right button: it cleans, whatever the window
        public Vector3 Position;
        public readonly List<Collider> Doors = new List<Collider>();   // door colliders over this glass
    }
}
