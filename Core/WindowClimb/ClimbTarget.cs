using System.Collections.Generic;
using Il2Cpp;
using Il2CppTLD.Interactions;
using UnityEngine;

namespace SeamlessInteriors
{
    internal class ClimbTarget
    {
        public bool FromOutside;
        public string InstanceId;
        public int RoomWindow;
        public int Aperture;
        public int StateKey;
        public ClimbGap Gap;   // the gap it was made for; a changed gap gets a new target
        public GameObject GameObject;
        public TimedHoldInteraction Hold;
        public bool Cancelled;
        public bool Seen;
    }
}
