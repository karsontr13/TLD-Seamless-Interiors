using System.Collections.Generic;
using Il2Cpp;
using Il2CppTLD.Interactions;
using UnityEngine;

namespace SeamlessInteriors
{
    internal class SashCloseTarget
    {
        public WindowSash Sash;
        public GameObject GameObject;
        public TimedHoldInteraction Hold;
        public bool Cancelled;
    }
}
