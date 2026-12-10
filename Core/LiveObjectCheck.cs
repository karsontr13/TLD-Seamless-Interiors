using UnityEngine;

namespace SeamlessInteriors
{
    // A Unity object's "!= null" is a call into the game too, so liveness is read straight from the cached native pointer (m_CachedPtr).
    internal static class LiveObjectCheck
    {
        private const int OFFSET_NOT_RESOLVED = -2;
        private const int OFFSET_UNAVAILABLE = -1;

        private static int s_CachedPointerOffset = OFFSET_NOT_RESOLVED;

        internal static bool IsAlive(Object targetObject)
        {
            if ((object)targetObject == null) return false;
            if (s_CachedPointerOffset == OFFSET_NOT_RESOLVED)
            {
                s_CachedPointerOffset = OFFSET_UNAVAILABLE;
                try
                {
                    var field = Il2CppInterop.Runtime.IL2CPP.il2cpp_class_get_field_from_name(Il2CppInterop.Runtime.Il2CppClassPointerStore<Object>.NativeClassPtr, "m_CachedPtr");
                    if (field != System.IntPtr.Zero) s_CachedPointerOffset = (int)Il2CppInterop.Runtime.IL2CPP.il2cpp_field_get_offset(field);
                }
                catch (System.Exception exception) { ModLogger.ErrorOnce("[LIVE-CHECK] Reading the m_CachedPtr offset failed", exception); s_CachedPointerOffset = OFFSET_UNAVAILABLE; }
            }
            if (s_CachedPointerOffset <= 0) return targetObject != null;
            return System.Runtime.InteropServices.Marshal.ReadIntPtr(targetObject.Pointer, s_CachedPointerOffset) != System.IntPtr.Zero;
        }
    }
}
