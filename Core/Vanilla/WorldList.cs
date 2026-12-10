using System;
using System.Collections;
using System.Reflection;
using Il2Cpp;
using Il2CppInterop.Runtime.InteropTypes;
using MelonLoader;
using UnityEngine;

namespace SeamlessInteriors
{
    // One filtered copy per list, refilled at most once a frame; mods always get the same object.
    internal sealed class WorldList<T> where T : Component
    {
        private Il2CppSystem.Collections.Generic.List<T> m_View;
        private int m_Frame = -1;
        private string m_Building;

        internal Il2CppSystem.Collections.Generic.List<T> Filter(Il2CppSystem.Collections.Generic.List<T> real)
        {
            if (real == null || VanillaView.IsSceneViewBypassed || VanillaView.s_WorldViewFailed || ModServices.InteriorRegistry.ActiveInteriors.Count == 0) return real;

            string building = PlaceContext.ViewBuilding();
            int frame = Time.frameCount;
            if (m_View != null && m_Frame == frame && m_Building == building) return m_View;

            try
            {
                if (m_View == null) m_View = new Il2CppSystem.Collections.Generic.List<T>();
                m_View.Clear();
                int count = real.Count;
                for (int index = 0; index < count; index++)
                {
                    T item = real[index];
                    Component component = item;
                    if (component != null && VanillaView.BuildingOf(component.transform) == building) m_View.Add(item);
                }
                m_Frame = frame;
                m_Building = building;
                return m_View;
            }
            catch (Exception exception)
            {
                VanillaView.s_WorldViewFailed = true;
                ModLogger.ErrorOnce("[WORLD-VIEW] Switched off, mods now see the full list", exception);
                return real;
            }
        }
    }
}
