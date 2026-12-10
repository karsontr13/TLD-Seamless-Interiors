using System.Collections.Generic;
using UnityEngine;

namespace SeamlessInteriors
{
    internal sealed class PlayerRefs
    {
        public const string PLAYER_ROOT_NAME = "CHARACTER_FPSPlayer";

        private int s_PlayerRootId;
        private float s_ResolvedAt = -999f;

        // Resolve interval: the throttle applies in both cases, so the name test is used while there is no player yet.
        private const float RESOLVE_INTERVAL = 1f;

        public void Reset()
        {
            s_PlayerRootId = 0;
            s_ResolvedAt = -999f;
        }

        private void Resolve()
        {
            if (Time.time - s_ResolvedAt < RESOLVE_INTERVAL) return;
            s_ResolvedAt = Time.time;

            Transform playerTransform = Il2Cpp.GameManager.GetPlayerTransform();
            if (playerTransform == null) { s_PlayerRootId = 0; return; }

            Transform root = playerTransform.root;
            s_PlayerRootId = (root != null) ? root.GetInstanceID() : 0;
        }

        public bool IsPlayerRoot(Transform root)
        {
            if (root == null) return false;

            Resolve();
            if (s_PlayerRootId != 0)
                return root.GetInstanceID() == s_PlayerRootId;

            // Cache could not be built (no player yet) - fall back to the name test.
            return root.name.IndexOf(PLAYER_ROOT_NAME, System.StringComparison.Ordinal) >= 0;
        }

        public bool IsUnderPlayer(Transform transform)
        {
            if (transform == null) return false;
            return IsPlayerRoot(transform.root);
        }
    }
}
