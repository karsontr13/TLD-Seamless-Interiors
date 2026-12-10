using Il2Cpp;
using MelonLoader;
using System.Collections.Generic;
using UnityEngine;

namespace SeamlessInteriors
{
    // An open window seen from outside: the raised sash stands behind the upper pane, so the outside frost is cut between the building's two panes.
    // Seam: up the texture, 0..1; Mask: the hall's open panes
    internal class OutsideOpenCut
    {
        public GameObject Frost;
        public Mesh Own, Cut;
        public float Seam;
        public int Mask;
    }
}
