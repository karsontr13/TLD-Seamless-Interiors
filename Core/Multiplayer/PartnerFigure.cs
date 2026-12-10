#if SI_MULTIPLAYER
using Il2Cpp;
using System.Collections.Generic;
using UnityEngine;

namespace SeamlessInteriors
{
    internal sealed class PartnerFigure
    {
        internal int RootInstanceId;
        internal readonly List<Renderer> Renderers = new List<Renderer>();
        internal readonly List<int> SavedLayers = new List<int>();
        internal bool Altered;
        internal int Layer = -1;
        internal bool Hidden;
        internal float NextRefresh;
    }
}
#endif
