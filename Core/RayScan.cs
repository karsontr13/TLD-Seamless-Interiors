using System.Collections.Generic;
using UnityEngine;

namespace SeamlessInteriors
{
    internal static class RayScan
    {
        private const int INITIAL_CAPACITY = 64;
        private const int MAXIMUM_CAPACITY = 1024;

        private static Il2CppInterop.Runtime.InteropTypes.Arrays.Il2CppStructArray<RaycastHit> s_Buffer;
        private static bool[] s_Consumed = new bool[INITIAL_CAPACITY];
        private static int s_Count;

        private static void EnsureCapacity(int capacity)
        {
            if (s_Buffer != null && s_Buffer.Length >= capacity) return;

            s_Buffer = new Il2CppInterop.Runtime.InteropTypes.Arrays.Il2CppStructArray<RaycastHit>(capacity);
            if (s_Consumed.Length < capacity) s_Consumed = new bool[capacity];
        }

        public static int Cast(Vector3 origin, Vector3 direction, float maximumDistance,
                               int layerMask, QueryTriggerInteraction triggerInteraction)
        {
            EnsureCapacity(INITIAL_CAPACITY);

            while (true)
            {
                int count = Physics.RaycastNonAlloc(origin, direction, s_Buffer, maximumDistance, layerMask, triggerInteraction);

                if (count < s_Buffer.Length || s_Buffer.Length >= MAXIMUM_CAPACITY)
                {
                    if (count > s_Buffer.Length) count = s_Buffer.Length;
                    s_Count = count;

                    for (int innerIndex = 0; innerIndex < count; innerIndex++) s_Consumed[innerIndex] = false;
                    return count;
                }

                EnsureCapacity(s_Buffer.Length * 2);
            }
        }

        public static RaycastHit Get(int index)
        {
            return s_Buffer[index];
        }

        public static int NextClosest()
        {
            int best = -1;
            float bestDistance = float.MaxValue;

            for (int index = 0; index < s_Count; index++)
            {
                if (s_Consumed[index]) continue;

                float distance = s_Buffer[index].distance;
                if (distance < bestDistance)
                {
                    bestDistance = distance;
                    best = index;
                }
            }

            if (best >= 0) s_Consumed[best] = true;
            return best;
        }
    }
}
