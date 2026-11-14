using System.Collections;
using System.Collections.Generic;
using MelonLoader;
using UnityEngine;

namespace SeamlessInteriors
{
    public partial class SeamlessInteriorsMod
    {
        // A parked room appears at once: LOD cross-fades are switched off only for the moment of arrival and restored afterwards.
        private const float PARKED_FADE_IN_HOLD_SECONDS = 1f;

        internal static void ArriveWithoutCrossFade(SeamlessInteriorInstance instance)
        {
            if (instance == null || instance.MasterInterior == null || instance.Config == null || !instance.Config.IsParked) return;

            var changed = new List<LODGroup>();
            foreach (var lodGroup in instance.MasterInterior.GetComponentsInChildren<LODGroup>(true))
            {
                if (lodGroup == null || !lodGroup.animateCrossFading) continue;
                lodGroup.animateCrossFading = false;
                changed.Add(lodGroup);
            }
            if (changed.Count > 0) MelonCoroutines.Start(RestoreCrossFadeLater(changed));
        }

        private static IEnumerator RestoreCrossFadeLater(List<LODGroup> changed)
        {
            yield return new WaitForSeconds(PARKED_FADE_IN_HOLD_SECONDS);
            foreach (var lodGroup in changed)
                if (lodGroup != null) lodGroup.animateCrossFading = true;
        }
    }
}
