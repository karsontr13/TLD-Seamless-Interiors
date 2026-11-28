using Il2Cpp;

namespace SeamlessInteriors
{
    public partial class SeamlessInteriorsMod
    {
        // What a co-op mod needs from SI: one world per region, with every building's content in it.

        internal static string RealActiveSceneName()
        {
            return ReadReal(() => GameManager.m_ActiveScene);
        }

        // True when every building of the loaded region is built and filled; otherwise names the first one that is not.
        internal static bool AreRegionRoomsReady(string region, out string waitingFor)
        {
            waitingFor = null;
            bool regionHasBuildings = false;

            for (int index = 0; index < SupportedInteriors.Count; index++)
            {
                InteriorConfig config = SupportedInteriors[index];
                if (config == null || config.ExteriorSceneName != region) continue;
                regionHasBuildings = true;

                SeamlessInteriorInstance instance;
                if (ActiveInteriors.TryGetValue(config.ResolvedInstanceId, out instance) && instance != null
                    && IsBuiltForPlay(instance) && instance.ContentHydrated) continue;

                waitingFor = config.ResolvedInstanceId;
                return false;
            }

            if (!regionHasBuildings || s_RegionBatchDone) return true;
            waitingFor = "the end of the region load";
            return false;
        }
    }
}
