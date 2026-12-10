#if SI_MULTIPLAYER
using Il2Cpp;
using MelonLoader;
using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;
using UnityEngine;

namespace SeamlessInteriors
{
    // A door another player moved while its room was switched off, waiting for the room to show.
    internal struct WaitingDoor
    {
        internal OpenClose Door;
        internal bool Open;
    }
}
#endif
