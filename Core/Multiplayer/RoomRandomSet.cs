#if SI_MULTIPLAYER
using System.Collections.Generic;
using UnityEngine;

namespace SeamlessInteriors
{
    // One of a room's random sets that holds containers, noted while the room still has its component.
    internal sealed class RoomRandomSet
    {
        internal string Key;
        internal List<GameObject> Candidates;
        internal List<int> Weights;
        internal int EnableCount;
    }
}
#endif
