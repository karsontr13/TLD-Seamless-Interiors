using System.Collections.Generic;
using Il2Cpp;
using MelonLoader;
using UnityEngine;

namespace SeamlessInteriors
{
    // One window the player can open, by the room's window number (the cyan tags).
    internal sealed class OpenableWindow
    {
        public int RoomWindow;
        public WindowOpenKind Kind = WindowOpenKind.SlideUp;
    }
}
