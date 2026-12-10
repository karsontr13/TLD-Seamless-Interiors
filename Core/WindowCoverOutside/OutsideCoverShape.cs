using System.Collections.Generic;
using MelonLoader;
using UnityEngine;

namespace SeamlessInteriors
{
    // What a building window's frame makes of the bank, measured once a session: the shell does not change,
    // and its dressing is made again each time the player comes near.
    internal sealed class OutsideCoverShape
    {
        public float BankDepth, BankReach, BankUnderBar;
        public float[] FrostMask;
        public List<float[]> Panes;
    }
}
