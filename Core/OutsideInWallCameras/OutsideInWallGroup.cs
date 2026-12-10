using Il2Cpp;
using Il2CppInterop.Runtime.InteropTypes.Arrays;
using MelonLoader;
using System.Collections.Generic;
using UnityEngine;

namespace SeamlessInteriors
{
    internal sealed class OutsideInWallGroup
    {
        public readonly List<int> Members = new List<int>();
        public Matrix4x4 BuildingToRoom;          // the carry, averaged over the members
        public Vector3 RoomOutward;
        public int ClaimedFrame = -1;
        public List<Renderer> Hidden;             // built on first draw, from the room's relayered renderers
        public float FitAcross = 1f, FitUp = 1f;  // the members' fits, averaged (they agree within 1%)
        public bool ScreenAligned;                // drawn by the screen-aligned camera in the postfix, whatever the mode
        public string[] HideByName;               // a hand-made group's room objects to switch off while it renders
        public OutsideInHandGroup HandRow;        // the row entry a hand-made group came from, or null
        public Renderer ClearOn;                  // the nearest copy whose materials are cleared while it renders, or null
        public int[] ClearSlots;                  // ClearOn's material slots drawn transparent while it renders
    }
}
