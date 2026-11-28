using Il2Cpp;

namespace SeamlessInteriors
{
    public partial class SeamlessInteriorsMod
    {
        // What a co-op mod needs from SI: one world per region.

        internal static string RealActiveSceneName()
        {
            return ReadReal(() => GameManager.m_ActiveScene);
        }
    }
}
