using UnityEngine;

namespace SeamlessInteriors
{
    // ─── VECTOR AND MATRIX MATH THAT LEAVES NO GARBAGE IN THE GAME ───
    //
    // In this game every one of Unity's own math operations is a call into the game that comes back boxed:
    // Vector3 +, -, *, Dot, Cross, magnitude, normalized, Mathf.Max, Matrix4x4 * Vector4 or * Matrix4x4,
    // Quaternion * Vector3, even Vector3.zero and Matrix4x4.identity each leave one object for the game's
    // collector. The views out of the windows did about 1,900 of them a frame at the hangar, a collection
    // every few seconds and a dropped frame with each, seen as a jump (owner, 2026-10-24). Measured with the
    // runtime's own count of objects created: one per operation; none for `new Vector3(...)`, for reading
    // or writing a field (.x, .m03), or for System.Math (2026-10-24, LOG 1024-21 and 1024-22).
    //
    // So per-frame code does its arithmetic here, on the fields, and calls Unity only to read or set state.
    internal static class NoGarbageMath
    {
        internal static Vector3 Add(Vector3 firstVector, Vector3 secondVector) { return new Vector3(firstVector.x + secondVector.x, firstVector.y + secondVector.y, firstVector.z + secondVector.z); }
        internal static Vector3 Sub(Vector3 firstVector, Vector3 secondVector) { return new Vector3(firstVector.x - secondVector.x, firstVector.y - secondVector.y, firstVector.z - secondVector.z); }
        internal static Vector3 Scale(Vector3 vector, float scalar) { return new Vector3(vector.x * scalar, vector.y * scalar, vector.z * scalar); }
        internal static Vector3 Neg(Vector3 vector) { return new Vector3(-vector.x, -vector.y, -vector.z); }
        // a + b * s
        internal static Vector3 AddScaled(Vector3 baseVector, Vector3 addedVector, float scale) { return new Vector3(baseVector.x + addedVector.x * scale, baseVector.y + addedVector.y * scale, baseVector.z + addedVector.z * scale); }
        internal static float Dot(Vector3 firstVector, Vector3 secondVector) { return firstVector.x * secondVector.x + firstVector.y * secondVector.y + firstVector.z * secondVector.z; }
        internal static Vector3 Cross(Vector3 firstVector, Vector3 secondVector) { return new Vector3(firstVector.y * secondVector.z - firstVector.z * secondVector.y, firstVector.z * secondVector.x - firstVector.x * secondVector.z, firstVector.x * secondVector.y - firstVector.y * secondVector.x); }
        internal static float Length(Vector3 vector) { return (float)System.Math.Sqrt(vector.x * vector.x + vector.y * vector.y + vector.z * vector.z); }
        internal static float SquaredLength(Vector3 vector) { return vector.x * vector.x + vector.y * vector.y + vector.z * vector.z; }
        internal static float Distance(Vector3 firstPoint, Vector3 secondPoint) { return Length(Sub(firstPoint, secondPoint)); }
        // Unity's normalized: zero below 1e-5.
        internal static Vector3 Normalized(Vector3 vector)
        {
            float length = Length(vector);
            return length > 1e-5f ? new Vector3(vector.x / length, vector.y / length, vector.z / length) : new Vector3(0f, 0f, 0f);
        }
        internal static Vector3 Lerp(Vector3 startVector, Vector3 endVector, float blendFactor)
        {
            blendFactor = Clamp01(blendFactor);
            return new Vector3(startVector.x + (endVector.x - startVector.x) * blendFactor, startVector.y + (endVector.y - startVector.y) * blendFactor, startVector.z + (endVector.z - startVector.z) * blendFactor);
        }

        internal static float Clamp01(float inputValue) { return inputValue < 0f ? 0f : (inputValue > 1f ? 1f : inputValue); }
        internal static float Clamp(float inputValue, float lowerBound, float upperBound) { return inputValue < lowerBound ? lowerBound : (inputValue > upperBound ? upperBound : inputValue); }
        internal static int Clamp(int inputValue, int lowerBound, int upperBound) { return inputValue < lowerBound ? lowerBound : (inputValue > upperBound ? upperBound : inputValue); }

        internal static Vector4 Mul(Matrix4x4 matrix, Vector4 vector)
        {
            return new Vector4(matrix.m00 * vector.x + matrix.m01 * vector.y + matrix.m02 * vector.z + matrix.m03 * vector.w,
                               matrix.m10 * vector.x + matrix.m11 * vector.y + matrix.m12 * vector.z + matrix.m13 * vector.w,
                               matrix.m20 * vector.x + matrix.m21 * vector.y + matrix.m22 * vector.z + matrix.m23 * vector.w,
                               matrix.m30 * vector.x + matrix.m31 * vector.y + matrix.m32 * vector.z + matrix.m33 * vector.w);
        }

        // m * (p, 1)
        internal static Vector4 MulPoint4(Matrix4x4 matrix, Vector3 point)
        {
            return new Vector4(matrix.m00 * point.x + matrix.m01 * point.y + matrix.m02 * point.z + matrix.m03,
                               matrix.m10 * point.x + matrix.m11 * point.y + matrix.m12 * point.z + matrix.m13,
                               matrix.m20 * point.x + matrix.m21 * point.y + matrix.m22 * point.z + matrix.m23,
                               matrix.m30 * point.x + matrix.m31 * point.y + matrix.m32 * point.z + matrix.m33);
        }

        // Matrix4x4.MultiplyVector: the upper 3x3 only.
        internal static Vector3 MulDirection(Matrix4x4 matrix, Vector3 direction)
        {
            return new Vector3(matrix.m00 * direction.x + matrix.m01 * direction.y + matrix.m02 * direction.z,
                               matrix.m10 * direction.x + matrix.m11 * direction.y + matrix.m12 * direction.z,
                               matrix.m20 * direction.x + matrix.m21 * direction.y + matrix.m22 * direction.z);
        }

        internal static Matrix4x4 Mul(Matrix4x4 leftMatrix, Matrix4x4 rightMatrix)
        {
            Matrix4x4 product = new Matrix4x4();
            product.m00 = leftMatrix.m00 * rightMatrix.m00 + leftMatrix.m01 * rightMatrix.m10 + leftMatrix.m02 * rightMatrix.m20 + leftMatrix.m03 * rightMatrix.m30;
            product.m01 = leftMatrix.m00 * rightMatrix.m01 + leftMatrix.m01 * rightMatrix.m11 + leftMatrix.m02 * rightMatrix.m21 + leftMatrix.m03 * rightMatrix.m31;
            product.m02 = leftMatrix.m00 * rightMatrix.m02 + leftMatrix.m01 * rightMatrix.m12 + leftMatrix.m02 * rightMatrix.m22 + leftMatrix.m03 * rightMatrix.m32;
            product.m03 = leftMatrix.m00 * rightMatrix.m03 + leftMatrix.m01 * rightMatrix.m13 + leftMatrix.m02 * rightMatrix.m23 + leftMatrix.m03 * rightMatrix.m33;
            product.m10 = leftMatrix.m10 * rightMatrix.m00 + leftMatrix.m11 * rightMatrix.m10 + leftMatrix.m12 * rightMatrix.m20 + leftMatrix.m13 * rightMatrix.m30;
            product.m11 = leftMatrix.m10 * rightMatrix.m01 + leftMatrix.m11 * rightMatrix.m11 + leftMatrix.m12 * rightMatrix.m21 + leftMatrix.m13 * rightMatrix.m31;
            product.m12 = leftMatrix.m10 * rightMatrix.m02 + leftMatrix.m11 * rightMatrix.m12 + leftMatrix.m12 * rightMatrix.m22 + leftMatrix.m13 * rightMatrix.m32;
            product.m13 = leftMatrix.m10 * rightMatrix.m03 + leftMatrix.m11 * rightMatrix.m13 + leftMatrix.m12 * rightMatrix.m23 + leftMatrix.m13 * rightMatrix.m33;
            product.m20 = leftMatrix.m20 * rightMatrix.m00 + leftMatrix.m21 * rightMatrix.m10 + leftMatrix.m22 * rightMatrix.m20 + leftMatrix.m23 * rightMatrix.m30;
            product.m21 = leftMatrix.m20 * rightMatrix.m01 + leftMatrix.m21 * rightMatrix.m11 + leftMatrix.m22 * rightMatrix.m21 + leftMatrix.m23 * rightMatrix.m31;
            product.m22 = leftMatrix.m20 * rightMatrix.m02 + leftMatrix.m21 * rightMatrix.m12 + leftMatrix.m22 * rightMatrix.m22 + leftMatrix.m23 * rightMatrix.m32;
            product.m23 = leftMatrix.m20 * rightMatrix.m03 + leftMatrix.m21 * rightMatrix.m13 + leftMatrix.m22 * rightMatrix.m23 + leftMatrix.m23 * rightMatrix.m33;
            product.m30 = leftMatrix.m30 * rightMatrix.m00 + leftMatrix.m31 * rightMatrix.m10 + leftMatrix.m32 * rightMatrix.m20 + leftMatrix.m33 * rightMatrix.m30;
            product.m31 = leftMatrix.m30 * rightMatrix.m01 + leftMatrix.m31 * rightMatrix.m11 + leftMatrix.m32 * rightMatrix.m21 + leftMatrix.m33 * rightMatrix.m31;
            product.m32 = leftMatrix.m30 * rightMatrix.m02 + leftMatrix.m31 * rightMatrix.m12 + leftMatrix.m32 * rightMatrix.m22 + leftMatrix.m33 * rightMatrix.m32;
            product.m33 = leftMatrix.m30 * rightMatrix.m03 + leftMatrix.m31 * rightMatrix.m13 + leftMatrix.m32 * rightMatrix.m23 + leftMatrix.m33 * rightMatrix.m33;
            return product;
        }

        internal static Matrix4x4 Identity()
        {
            Matrix4x4 identityMatrix = new Matrix4x4();
            identityMatrix.m00 = 1f; identityMatrix.m11 = 1f; identityMatrix.m22 = 1f; identityMatrix.m33 = 1f;
            return identityMatrix;
        }

        internal static Matrix4x4 Translation(Vector3 offset)
        {
            Matrix4x4 translationMatrix = Identity();
            translationMatrix.m03 = offset.x; translationMatrix.m13 = offset.y; translationMatrix.m23 = offset.z;
            return translationMatrix;
        }

        // Matrix4x4.GetRow
        internal static Vector4 Row(Matrix4x4 matrix, int index)
        {
            switch (index)
            {
                case 0: return new Vector4(matrix.m00, matrix.m01, matrix.m02, matrix.m03);
                case 1: return new Vector4(matrix.m10, matrix.m11, matrix.m12, matrix.m13);
                case 2: return new Vector4(matrix.m20, matrix.m21, matrix.m22, matrix.m23);
                default: return new Vector4(matrix.m30, matrix.m31, matrix.m32, matrix.m33);
            }
        }

        internal static Vector4 Add4(Vector4 firstVector, Vector4 secondVector) { return new Vector4(firstVector.x + secondVector.x, firstVector.y + secondVector.y, firstVector.z + secondVector.z, firstVector.w + secondVector.w); }
        internal static Vector4 Sub4(Vector4 firstVector, Vector4 secondVector) { return new Vector4(firstVector.x - secondVector.x, firstVector.y - secondVector.y, firstVector.z - secondVector.z, firstVector.w - secondVector.w); }

        // Mathf.Lerp on floats: t clamped to [0, 1].
        internal static float Lerp(float startValue, float endValue, float blendFactor) { return startValue + (endValue - startValue) * Clamp01(blendFactor); }

        // Mathf.Approximately; Mathf.Epsilon taken as the smallest normal float, as in the game's build.
        internal static bool Approximately(float firstValue, float secondValue)
        {
            return System.Math.Abs(secondValue - firstValue) < System.Math.Max(1E-06f * System.Math.Max(System.Math.Abs(firstValue), System.Math.Abs(secondValue)), 1.17549435E-38f * 8f);
        }

        // Unity's `obj != null` (false for C# null and for a destroyed object) without the call into the game,
        // for classes outside SeamlessInteriorsMod; the same reading of m_CachedPtr as its IsAliveDirect.
        private static int s_CachedPointerOffset = -2;

        internal static bool IsAlive(Object targetObject)
        {
            if ((object)targetObject == null) return false;
            if (s_CachedPointerOffset == -2)
            {
                s_CachedPointerOffset = -1;
                try
                {
                    var field = Il2CppInterop.Runtime.IL2CPP.il2cpp_class_get_field_from_name(Il2CppInterop.Runtime.Il2CppClassPointerStore<Object>.NativeClassPtr, "m_CachedPtr");
                    if (field != System.IntPtr.Zero) s_CachedPointerOffset = (int)Il2CppInterop.Runtime.IL2CPP.il2cpp_field_get_offset(field);
                }
                catch { s_CachedPointerOffset = -1; }
            }
            if (s_CachedPointerOffset <= 0) return targetObject != null;
            return System.Runtime.InteropServices.Marshal.ReadIntPtr(targetObject.Pointer, s_CachedPointerOffset) != System.IntPtr.Zero;
        }

        // Unity's `a == b` on two objects: both gone (C# null or destroyed) counts as equal, as there.
        internal static bool SameObject(Object firstObject, Object secondObject)
        {
            bool firstAlive = IsAlive(firstObject), secondAlive = IsAlive(secondObject);
            if (!firstAlive || !secondAlive) return firstAlive == secondAlive;
            return firstObject.Pointer == secondObject.Pointer;
        }
    }
}
