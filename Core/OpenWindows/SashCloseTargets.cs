using System.Collections.Generic;
using Il2Cpp;
using Il2CppTLD.Interactions;
using UnityEngine;

namespace SeamlessInteriors
{
    internal static class SashCloseTargets
    {
        // An open sash carries a hold target of its own, so looking at the sash shuts it while its gap is left to the climb.
        private const string SASH_CLOSE_HOLD = "Closing";
        private const float SASH_CLOSE_FULL_HOLD_SHARE = 0.98f;
        // A little larger than the sash and thicker than its solid box, so the crosshair finds it first.
        private const float SASH_CLOSE_MARGIN = 0.03f;
        private const float SASH_CLOSE_DEPTH = 0.08f;

        internal static readonly List<SashCloseTarget> s_SashCloseTargets = new List<SashCloseTarget>();

        // From the climb tick: a target on every sash standing open in the room the player is in, none on the others.
        internal static void KeepSashCloseTargets()
        {
            for (int index = s_SashCloseTargets.Count - 1; index >= 0; index--)
            {
                var closeTarget = s_SashCloseTargets[index];
                bool sashAlive = WindowSashes.s_WindowSashes.Contains(closeTarget.Sash) && LiveObjectCheck.IsAlive(closeTarget.Sash.GameObject);
                if (sashAlive && LiveObjectCheck.IsAlive(closeTarget.GameObject)) continue;
                DropSashCloseTarget(index);
            }
            if (!SeamlessInteriorsMod.s_IsPlayerInsideClone || SeamlessInteriorsMod.s_WindowPortalInstanceId == null) return;
            foreach (var sash in WindowSashes.s_WindowSashes)
            {
                if (!LiveObjectCheck.IsAlive(sash.GameObject) || sash.Opening >= SeamlessInteriorsMod.s_WindowPortalOpenings.Count) continue;
                bool open = sash.Shown >= WindowClimb.CLIMB_OPEN_SHOWN && WindowSashes.IsRoomWindowOpen(SeamlessInteriorsMod.s_WindowPortalInstanceId, WindowSashes.StateOf(sash));
                SashCloseTarget closeTarget = null;
                foreach (var existing in s_SashCloseTargets) if (existing.Sash == sash) { closeTarget = existing; break; }
                bool cleaning = SeamlessInteriorsMod.RightCleanHoldsOwnTarget(sash.Opening);
                if (closeTarget == null)
                {
                    if (!open || cleaning) continue;
                    closeTarget = AddSashCloseTarget(sash);
                }
                if (open && cleaning && !closeTarget.GameObject.activeSelf) continue;
                if (closeTarget.GameObject.activeSelf != open) closeTarget.GameObject.SetActive(open);
            }
        }

        private static SashCloseTarget AddSashCloseTarget(WindowSash sash)
        {
            var gameObject = new GameObject("SI_SashClose");
            gameObject.layer = vp_Layer.InteractivePropNoCollidePlayer;
            var box = gameObject.AddComponent<BoxCollider>();
            ShootThroughWindow.PlaceOnSash(sash, gameObject, box, SASH_CLOSE_MARGIN, SASH_CLOSE_DEPTH);

            var hold = gameObject.AddComponent<TimedHoldInteraction>();
            hold.m_DefaultHoverText = new LocalizedString { m_LocalizationID = SeamlessInteriorsMod.CLOSE_WINDOW_HOVER_WITH_CLEAN };
            hold.m_DefaultHoldText = new LocalizedString { m_LocalizationID = SASH_CLOSE_HOLD };
            hold.m_DefaultHoldTime = WindowSashes.SASH_OPEN_HOLD_SECONDS;

            var closeTarget = new SashCloseTarget { Sash = sash, GameObject = gameObject, Hold = hold };
            System.Action<BaseInteraction> begin = (baseInteraction) => { closeTarget.Cancelled = false; };
            System.Action<BaseInteraction> cancelled = (baseInteraction) => { closeTarget.Cancelled = true; };
            System.Action<BaseInteraction> done = (baseInteraction) => OnSashCloseHeld(closeTarget);
            hold.AddEventCallback(InteractionEventType.HoldBegin, begin);
            hold.AddEventCallback(InteractionEventType.HoldCancelled, cancelled);
            hold.AddEventCallback(InteractionEventType.HoldEnd, done);

            s_SashCloseTargets.Add(closeTarget);
            SeamlessInteriorsMod.s_ExtraCrosshairTargets.Add(gameObject);
            return closeTarget;
        }

        private static void OnSashCloseHeld(SashCloseTarget closeTarget)
        {
            // HoldEnd also fires on a cancelled hold; only a full hold shuts the window.
            bool full = !closeTarget.Cancelled && (closeTarget.Hold == null || closeTarget.Hold.NormalizedProgress >= SASH_CLOSE_FULL_HOLD_SHARE);
            closeTarget.Cancelled = false;
            // Started with the right button, the hold cleans the window instead.
            if (SeamlessInteriorsMod.FinishBorrowedRightClean(closeTarget, full)) return;
            if (!full || SeamlessInteriorsMod.s_WindowPortalInstanceId == null) return;
            int state = WindowSashes.StateOf(closeTarget.Sash);
            if (WindowSashes.IsRoomWindowOpen(SeamlessInteriorsMod.s_WindowPortalInstanceId, state)) WindowSashes.ToggleWindowOpen(state, closeTarget.GameObject);
            if (LiveObjectCheck.IsAlive(closeTarget.GameObject)) closeTarget.GameObject.SetActive(false);
        }

        // The sash-close target's own hold text and time, after the right button borrowed it for cleaning.
        internal static void RestoreSashCloseHold(SashCloseTarget closeTarget)
        {
            if (closeTarget.Hold == null) return;
            closeTarget.Hold.HoldText = SASH_CLOSE_HOLD;
            closeTarget.Hold.HoldTime = WindowSashes.SASH_OPEN_HOLD_SECONDS;
        }

        internal static void DropSashCloseTarget(int index)
        {
            var closeTarget = s_SashCloseTargets[index];
            if (SeamlessInteriorsMod.s_RightCleanBorrowedFrom == closeTarget && SeamlessInteriorsMod.s_RightCleanTarget != null) SeamlessInteriorsMod.EndRightClean(SeamlessInteriorsMod.s_RightCleanTarget);
            s_SashCloseTargets.RemoveAt(index);
            if (closeTarget.GameObject == null) return;
            SeamlessInteriorsMod.s_ExtraCrosshairTargets.Remove(closeTarget.GameObject);
            if (LiveObjectCheck.IsAlive(closeTarget.GameObject)) Object.Destroy(closeTarget.GameObject);
        }
    }
}
