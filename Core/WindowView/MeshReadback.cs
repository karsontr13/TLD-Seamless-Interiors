using System.Collections.Generic;
using System.Runtime.InteropServices;
using MelonLoader;
using UnityEngine;
using UnityEngine.Rendering;

namespace SeamlessInteriors
{
    internal sealed class MeshReadback
    {
        // Reads a mesh the game marked unreadable by asynchronous GPU readback, checked against mesh.bounds, and cached by instance id.

        private readonly Dictionary<int, ReadMesh> s_ReadMeshCache = new Dictionary<int, ReadMesh>();

        // A readable mesh answers from itself; an unreadable one is read back from the GPU. Returns
        // false when neither works, and the caller then does what it did before this existed.
        internal bool TryReadMesh(Mesh mesh, out Vector3[] vertices, out int[] triangles)
        {
            vertices = null;
            triangles = null;
            if (mesh == null) return false;

            if (mesh.isReadable)
            {
                vertices = mesh.vertices;
                triangles = mesh.triangles;
                return vertices != null && triangles != null && triangles.Length >= 3;
            }

            int unityId = mesh.GetInstanceID();
            ReadMesh cached;
            if (s_ReadMeshCache.TryGetValue(unityId, out cached))
            {
                if (cached == null) return false;          // a failed read is remembered too
                vertices = cached.Vertices;
                triangles = cached.Triangles;
                return true;
            }

            Vector3[] readVertices;
            int[] readTriangles;
            bool succeeded = TryReadMeshFromGpu(mesh, out readVertices, out readTriangles);

            s_ReadMeshCache[unityId] = succeeded ? new ReadMesh { Vertices = readVertices, Triangles = readTriangles } : null;
            if (!succeeded) return false;

            vertices = readVertices;
            triangles = readTriangles;
            return true;
        }

        // Dropped when a scene unloads: the ids belong to meshes that may be gone.
        private void ClearReadMeshCache()
        {
            s_ReadMeshCache.Clear();
        }

        private static bool TryReadMeshFromGpu(Mesh mesh, out Vector3[] vertices, out int[] triangles)
        {
            vertices = null;
            triangles = null;

            GraphicsBuffer vertexBuffer = null;
            GraphicsBuffer indexBuffer = null;
            try
            {
                // Position is float32x3 at offset 0, but the stride varies, so both are asked of the mesh.
                vertexBuffer = mesh.GetVertexBuffer(0);
                if (vertexBuffer == null) return false;

                int vertexCount = vertexBuffer.count;
                int stride = vertexBuffer.stride;
                if (vertexCount <= 0 || stride < 12) return false;

                byte[] raw = ReadBuffer(vertexBuffer, vertexCount * stride);
                if (raw == null) return false;

                var read = new Vector3[vertexCount];
                for (int index = 0; index < vertexCount; index++)
                {
                    int byteOffset = index * stride;
                    read[index] = new Vector3(System.BitConverter.ToSingle(raw, byteOffset),
                                          System.BitConverter.ToSingle(raw, byteOffset + 4),
                                          System.BitConverter.ToSingle(raw, byteOffset + 8));
                }

                // Positive control: the read positions must span exactly the mesh's bounds, otherwise the read is refused.
                Vector3 minimumCorner = read[0], maximumCorner = read[0];
                for (int index = 1; index < vertexCount; index++) { minimumCorner = Vector3.Min(minimumCorner, read[index]); maximumCorner = Vector3.Max(maximumCorner, read[index]); }
                Bounds bounds = mesh.bounds;
                if ((minimumCorner - bounds.min).sqrMagnitude > READBACK_BOUNDS_TOLERANCE_SQUARED
                 || (maximumCorner - bounds.max).sqrMagnitude > READBACK_BOUNDS_TOLERANCE_SQUARED)
                {
                    ModLogger.Info($"[MESH-READ] '{mesh.name}': the corners read from the GPU do not match mesh.bounds, so the read was refused.");
                    return false;
                }

                indexBuffer = mesh.GetIndexBuffer();
                if (indexBuffer == null) return false;
                int indexCount = indexBuffer.count;
                int indexStride = indexBuffer.stride;
                if (indexCount < 3 || (indexStride != 2 && indexStride != 4)) return false;

                byte[] rawIndices = ReadBuffer(indexBuffer, indexCount * indexStride);
                if (rawIndices == null) return false;

                var otherTriangles = new int[indexCount];
                for (int index = 0; index < indexCount; index++)
                {
                    otherTriangles[index] = indexStride == 2
                        ? System.BitConverter.ToUInt16(rawIndices, index * 2)
                        : System.BitConverter.ToInt32(rawIndices, index * 4);
                    if (otherTriangles[index] < 0 || otherTriangles[index] >= vertexCount) return false;
                }

                vertices = read;
                triangles = otherTriangles;

                if (ModLogger.IsVerbose)
                    ModLogger.Info($"[MESH-READ] '{mesh.name}': {vertexCount} corners and {indexCount / 3} triangles were read from the GPU.");
                return true;
            }
            catch (System.Exception exception)
            {
                ModLogger.Info($"[MESH-READ] '{(mesh != null ? mesh.name : "null")}' could not be read from the GPU: {exception.Message}");
                return false;
            }
            finally
            {
                if (vertexBuffer != null) vertexBuffer.Release();
                if (indexBuffer != null) indexBuffer.Release();
            }
        }

        // A readable copy of an unreadable mesh with normals, colours, two texture channels and the first parts; null when the layout is not supported.
        internal static Mesh ReadableCopyFromGpu(Mesh mesh, int subMeshes)
        {
            if (mesh == null) return null;
            GraphicsBuffer vertexBuffer = null, indexBuffer = null;
            try
            {
                if (mesh.vertexBufferCount != 1) return null;
                vertexBuffer = mesh.GetVertexBuffer(0);
                if (vertexBuffer == null) return null;
                int count = vertexBuffer.count, stride = vertexBuffer.stride;
                byte[] raw = ReadBuffer(vertexBuffer, count * stride);
                if (raw == null) return null;

                var position = new Vector3[count];
                Vector3[] normals = null;
                Color32[] colors = null;
                Vector2[] firstTextureCoordinates = null, secondTextureCoordinates = null;
                int offset = 0;
                foreach (var vertexAttributeDescriptor in mesh.GetVertexAttributes())
                {
                    if (vertexAttributeDescriptor.stream != 0) return null;
                    int size = FormatSize(vertexAttributeDescriptor.format) * vertexAttributeDescriptor.dimension;
                    if (size <= 0) return null;
                    int attributeOffset = offset;
                    if (vertexAttributeDescriptor.attribute == VertexAttribute.Position)
                    {
                        if (vertexAttributeDescriptor.format != VertexAttributeFormat.Float32 || vertexAttributeDescriptor.dimension < 3) return null;
                        for (int innerIndex = 0; innerIndex < count; innerIndex++) position[innerIndex] = new Vector3(ReadValue(raw, innerIndex * stride + attributeOffset, vertexAttributeDescriptor.format), ReadValue(raw, innerIndex * stride + attributeOffset + 4, vertexAttributeDescriptor.format), ReadValue(raw, innerIndex * stride + attributeOffset + 8, vertexAttributeDescriptor.format));
                    }
                    else if (vertexAttributeDescriptor.attribute == VertexAttribute.Normal && vertexAttributeDescriptor.dimension >= 3)
                    {
                        int step = FormatSize(vertexAttributeDescriptor.format);
                        normals = new Vector3[count];
                        for (int innerIndex = 0; innerIndex < count; innerIndex++) normals[innerIndex] = new Vector3(ReadValue(raw, innerIndex * stride + attributeOffset, vertexAttributeDescriptor.format), ReadValue(raw, innerIndex * stride + attributeOffset + step, vertexAttributeDescriptor.format), ReadValue(raw, innerIndex * stride + attributeOffset + 2 * step, vertexAttributeDescriptor.format));
                    }
                    else if (vertexAttributeDescriptor.attribute == VertexAttribute.Color && vertexAttributeDescriptor.format == VertexAttributeFormat.UNorm8 && vertexAttributeDescriptor.dimension == 4)
                    {
                        colors = new Color32[count];
                        for (int innerIndex = 0; innerIndex < count; innerIndex++) { int byteOffset = innerIndex * stride + attributeOffset; colors[innerIndex] = new Color32(raw[byteOffset], raw[byteOffset + 1], raw[byteOffset + 2], raw[byteOffset + 3]); }
                    }
                    else if ((vertexAttributeDescriptor.attribute == VertexAttribute.TexCoord0 || vertexAttributeDescriptor.attribute == VertexAttribute.TexCoord1) && vertexAttributeDescriptor.dimension >= 2)
                    {
                        int step = FormatSize(vertexAttributeDescriptor.format);
                        var textureCoordinates = new Vector2[count];
                        for (int innerIndex = 0; innerIndex < count; innerIndex++) textureCoordinates[innerIndex] = new Vector2(ReadValue(raw, innerIndex * stride + attributeOffset, vertexAttributeDescriptor.format), ReadValue(raw, innerIndex * stride + attributeOffset + step, vertexAttributeDescriptor.format));
                        if (vertexAttributeDescriptor.attribute == VertexAttribute.TexCoord0) firstTextureCoordinates = textureCoordinates; else secondTextureCoordinates = textureCoordinates;
                    }
                    offset += size;
                }
                if (offset > stride) return null;

                indexBuffer = mesh.GetIndexBuffer();
                if (indexBuffer == null) return null;
                int indexStride = indexBuffer.stride;
                if (indexStride != 2 && indexStride != 4) return null;
                byte[] rawIndices = ReadBuffer(indexBuffer, indexBuffer.count * indexStride);
                if (rawIndices == null) return null;

                var copy = new Mesh { name = mesh.name + "_SI" };
                if (count > 65535) copy.indexFormat = IndexFormat.UInt32;
                copy.vertices = position;
                if (normals != null) copy.normals = normals;
                if (colors != null) copy.colors32 = colors;
                if (firstTextureCoordinates != null) copy.uv = firstTextureCoordinates;
                if (secondTextureCoordinates != null) copy.uv2 = secondTextureCoordinates;
                // The parts the renderer draws, as one list: a copy with more parts than materials would draw the rest too.
                var triangles = new List<int>();
                for (int subMeshIndex = 0; subMeshIndex < Mathf.Min(subMeshes, mesh.subMeshCount); subMeshIndex++)
                {
                    var sub = mesh.GetSubMesh(subMeshIndex);
                    if (sub.topology != MeshTopology.Triangles) return null;
                    for (int deepIndex = 0; deepIndex < sub.indexCount; deepIndex++)
                    {
                        int byteAt = (sub.indexStart + deepIndex) * indexStride;
                        int index = (indexStride == 2 ? System.BitConverter.ToUInt16(rawIndices, byteAt) : System.BitConverter.ToInt32(rawIndices, byteAt)) + sub.baseVertex;
                        if (index < 0 || index >= count) return null;
                        triangles.Add(index);
                    }
                }
                copy.triangles = triangles.ToArray();
                copy.RecalculateBounds();
                // POSITIVE CONTROL, as for a read: the copy spans the original.
                if ((copy.bounds.size - mesh.bounds.size).sqrMagnitude > READBACK_BOUNDS_TOLERANCE_SQUARED * 4f) { Object.Destroy(copy); return null; }
                return copy;
            }
            catch (System.Exception exception)
            {
                ModLogger.Info($"[MESH-READ] '{mesh.name}' could not be copied: {exception.Message}");
                return null;
            }
            finally
            {
                if (vertexBuffer != null) vertexBuffer.Release();
                if (indexBuffer != null) indexBuffer.Release();
            }
        }

        private static int FormatSize(VertexAttributeFormat format)
        {
            switch (format)
            {
                case VertexAttributeFormat.Float32: case VertexAttributeFormat.UInt32: case VertexAttributeFormat.SInt32: return 4;
                case VertexAttributeFormat.Float16: case VertexAttributeFormat.UNorm16: case VertexAttributeFormat.SNorm16:
                case VertexAttributeFormat.UInt16: case VertexAttributeFormat.SInt16: return 2;
                case VertexAttributeFormat.UNorm8: case VertexAttributeFormat.SNorm8: case VertexAttributeFormat.UInt8: case VertexAttributeFormat.SInt8: return 1;
            }
            return 0;
        }

        private static float ReadValue(byte[] raw, int byteOffset, VertexAttributeFormat format)
        {
            switch (format)
            {
                case VertexAttributeFormat.Float32: return System.BitConverter.ToSingle(raw, byteOffset);
                case VertexAttributeFormat.Float16: return HalfToFloat(raw[byteOffset] | (raw[byteOffset + 1] << 8));
                case VertexAttributeFormat.UNorm8: return raw[byteOffset] / 255f;
                case VertexAttributeFormat.SNorm8: return Mathf.Max((sbyte)raw[byteOffset] / 127f, -1f);
                case VertexAttributeFormat.UNorm16: return System.BitConverter.ToUInt16(raw, byteOffset) / 65535f;
                case VertexAttributeFormat.SNorm16: return Mathf.Max(System.BitConverter.ToInt16(raw, byteOffset) / 32767f, -1f);
            }
            return 0f;
        }

        private static float HalfToFloat(int halfBits)
        {
            int sign = (halfBits >> 15) & 1, exponent = (halfBits >> 10) & 31, mantissa = halfBits & 1023;
            float value = exponent == 0 ? mantissa / 1024f * 6.103515625e-05f : (1f + mantissa / 1024f) * Mathf.Pow(2f, exponent - 15);
            return sign == 1 ? -value : value;
        }

        // One centimetre, squared: the read and the bounds agree to well under that in practice.
        private const float READBACK_BOUNDS_TOLERANCE_SQUARED = 0.0001f;

        private static byte[] ReadBuffer(GraphicsBuffer buffer, int wanted)
        {
            var request = AsyncGPUReadback.Request(buffer, null);
            request.WaitForCompletion();
            if (request.hasError) return null;

            int available = request.layerDataSize;
            if (available < wanted) return null;

            System.IntPtr pointer = request.GetDataRaw(0);
            if (pointer == System.IntPtr.Zero) return null;

            var bytes = new byte[wanted];
            Marshal.Copy(pointer, bytes, 0, wanted);
            return bytes;
        }
    }
}
