using System.Collections.Generic;
using UnityEngine;

namespace SeamlessInteriors
{
    // The pane and grid a bank of window snow is built on.
    internal struct SnowBank
    {
        public WindowCoverLayer Layer;
        public float PaneLeft;
        public float PaneBottom;
        public float PaneWidth;
        public int ColumnCount;
        public int Columns;
        public int Rows;
        public int NoiseBase;
        public float[] Tops;
    }
}
