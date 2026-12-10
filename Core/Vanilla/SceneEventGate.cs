using System;
using System.Collections;
using System.Reflection;
using Il2Cpp;
using Il2CppInterop.Runtime.InteropTypes;
using MelonLoader;
using UnityEngine;

namespace SeamlessInteriors
{
    // Exceptions pass through, so MelonLoader still reports them under the mod they came from.
    internal sealed class SceneEventGate
    {
        private readonly LemonAction<int, string> m_Inner;
        private readonly string m_EventName;
        private readonly object m_OneShotEvent;

        internal SceneEventGate(LemonAction<int, string> inner, string eventName, object oneShotEvent)
        {
            m_Inner = inner;
            m_EventName = eventName;
            m_OneShotEvent = oneShotEvent;
        }

        internal void Forward(int buildIndex, string sceneName)
        {
            if (VanillaView.IsShieldedTemplate(sceneName, m_EventName)) return;

            // While a mod handles a scene event it sees the real scene, not the building's interior.
            VanillaView.s_DispatchingSceneEvents++;
            try
            {
                if (m_OneShotEvent == null)
                {
                    m_Inner(buildIndex, sceneName);
                    return;
                }

                // A one-shot subscriber leaves only after a scene it was allowed to see.
                try { m_Inner(buildIndex, sceneName); }
                finally { VanillaView.s_EventUnsubscribe.Invoke(m_OneShotEvent, new object[] { new LemonAction<int, string>(Forward) }); }
            }
            finally
            {
                VanillaView.s_DispatchingSceneEvents--;
            }
        }
    }
}
