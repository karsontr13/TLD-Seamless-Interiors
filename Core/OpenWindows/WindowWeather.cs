using Il2Cpp;
using UnityEngine;

namespace SeamlessInteriors
{
    internal static class WindowWeather
    {
        // The wind counts as blowing into a window when its flat direction is at most about 70 degrees off the window's inward direction.
        internal const float WIND_INTO_WINDOW_MINIMUM_ALIGNMENT = 0.35f;
        // Below this flat length the wind direction is treated as unknown.
        internal const float WIND_DIRECTION_MINIMUM_LENGTH = 0.01f;

        // Whether a room window lets the outdoor air in.
        internal static bool IsSashOpenToAir(WindowSash sash)
        {
            return WindowSashes.IsRoomWindowOpen(SeamlessInteriorsMod.s_WindowPortalInstanceId, WindowSashes.StateOf(sash));
        }

        // Whether any sash of a room window lets the outdoor air in.
        internal static bool IsOpeningOpenToAir(int openingIndex)
        {
            if (SeamlessInteriorsMod.IsPaneBroken(openingIndex)) return true;
            foreach (var sash in WindowSashes.s_WindowSashes)
                if (sash.Opening == openingIndex && IsSashOpenToAir(sash)) return true;
            return false;
        }

        // The wind speed in miles per hour when the wind blows in through a room window, as the game measures it outdoors; zero when it blows along or away from it.
        private static float WindMilesPerHourIntoWindow(int openingIndex)
        {
            if (openingIndex < 0 || openingIndex >= SeamlessInteriorsMod.s_WindowPortalWorldOutward.Count) return 0f;
            Vector3 outward = SeamlessInteriorsMod.s_WindowPortalWorldOutward[openingIndex];
            if (outward.x == 0f && outward.z == 0f) return 0f;

            Wind wind = GameManager.GetWindComponent();
            if (!LiveObjectCheck.IsAlive(wind)) return 0f;
            Vector3 travel = wind.m_CurrentDirection;
            float flatLength = (float)System.Math.Sqrt(travel.x * travel.x + travel.z * travel.z);
            if (flatLength < WIND_DIRECTION_MINIMUM_LENGTH) return 0f;

            // The wind travels in, so it runs against the window's outward direction.
            float alignment = -(travel.x * outward.x + travel.z * outward.z) / flatLength;
            if (alignment < WIND_INTO_WINDOW_MINIMUM_ALIGNMENT) return 0f;
            return wind.m_CurrentMPH;
        }

        // A torch this close to the glass of an open window feels the wind coming in through it.
        private const float TORCH_WINDOW_REACH_METRES = 4f;

        // The game blows a burning torch out outdoors when the wind passes its limit; indoors this does the same beside an open window the wind blows into.
        internal static void MaybeBlowOutTorchAtWindow(TorchItem torch)
        {
            if (!SeamlessInteriorsMod.s_IsPlayerInsideClone || SeamlessInteriorsMod.s_WindowPortalOpenings.Count == 0) return;
            if (torch.m_State != TorchState.Burning) return;

            Vector3 torchPosition = torch.transform.position;
            for (int index = 0; index < SeamlessInteriorsMod.s_WindowPortalOpenings.Count; index++)
            {
                if (!SeamlessInteriorsMod.IsPaneBroken(index)) continue;
                if (NoGarbageMath.Distance(torchPosition, SeamlessInteriorsMod.s_WindowPortalOpenings[index].GlassCenter) > TORCH_WINDOW_REACH_METRES) continue;
                if (WindMilesPerHourIntoWindow(index) <= torch.m_WindSpeedExtinguish) continue;
                torch.Extinguish(TorchState.BlownOut);
                return;
            }
            foreach (var sash in WindowSashes.s_WindowSashes)
            {
                if (sash.Opening < 0 || sash.Opening >= SeamlessInteriorsMod.s_WindowPortalOpenings.Count || !IsSashOpenToAir(sash)) continue;
                if (NoGarbageMath.Distance(torchPosition, SeamlessInteriorsMod.s_WindowPortalOpenings[sash.Opening].GlassCenter) > TORCH_WINDOW_REACH_METRES) continue;
                if (WindMilesPerHourIntoWindow(sash.Opening) <= torch.m_WindSpeedExtinguish) continue;
                torch.Extinguish(TorchState.BlownOut);
                return;
            }
        }
    }
}
