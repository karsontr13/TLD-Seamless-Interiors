using Il2Cpp;
using MelonLoader;
using UnityEngine;

namespace SeamlessInteriors
{
    // Every resume of the game's audio, menu or window focus; only a call that ended a pause counts.
    [HarmonyLib.HarmonyPatch(typeof(GameAudioManager), nameof(GameAudioManager.UnPauseAudio))]
    public class GameAudioUnpausePatch
    {
        public static void Prefix(out bool __state) => __state = GameAudioManager.m_AudioPaused;

        public static void Postfix(bool __state)
        {
            if (__state) SeamlessInteriorsMod.OnGameAudioResumed();
        }
    }
}
