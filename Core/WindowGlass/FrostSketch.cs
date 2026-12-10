using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using MelonLoader;
using UnityEngine;

namespace SeamlessInteriors
{
    // Frost ferns: stems grow in from every edge with side branches, each pixel noting when growth reaches it.
    // Runs off the main thread, so plain managed code only.
    internal class FrostSketch
    {
        public int Size;
        public float Aspect;
        public System.Random Rng;
        public float[] Time, Vein;

        private float NextRandomFraction() { return (float)Rng.NextDouble(); }

        private void Splat(float pointX, float pointY, float radius, float strength, float startTime)
        {
            float radiusX = radius / Aspect;
            int minimumX = CoverLayers.FloorToWholeNumber(pointX - radiusX - 1), maximumX = CoverLayers.FloorToWholeNumber(pointX + radiusX + 1), minimumY = CoverLayers.FloorToWholeNumber(pointY - radius - 1), maximumY = CoverLayers.FloorToWholeNumber(pointY + radius + 1);
            for (int pixelY = minimumY; pixelY <= maximumY; pixelY++)
            {
                if (pixelY < 0 || pixelY >= Size) continue;
                for (int pixelX = minimumX; pixelX <= maximumX; pixelX++)
                {
                    if (pixelX < 0 || pixelX >= Size) continue;
                    float deltaX = (pixelX + 0.5f - pointX) * Aspect, deltaY = pixelY + 0.5f - pointY;
                    float falloff = 1f - (float)System.Math.Sqrt(deltaX * deltaX + deltaY * deltaY) / radius;
                    if (falloff <= 0f) continue;
                    int index = pixelY * Size + pixelX;
                    if (falloff * strength > Vein[index]) Vein[index] = falloff * strength;
                    if (startTime < Time[index]) Time[index] = startTime;
                }
            }
        }

        public void Branch(float pointX, float pointY, float angle, float length, float startTime, float timePerStep, int depth, float width, float strength)
        {
            int side = Rng.Next(2) == 0 ? 1 : -1;
            float next = 2f + NextRandomFraction() * 4f;
            for (float travelledDistance = 0; travelledDistance < length; travelledDistance += 1f)
            {
                angle += (NextRandomFraction() - 0.5f) * 0.10f;
                pointX += (float)System.Math.Cos(angle) / Aspect; pointY += (float)System.Math.Sin(angle);
                if (pointX < 0 || pointY < 0 || pointX >= Size || pointY >= Size) break;
                float stepTime = startTime + travelledDistance * timePerStep;
                Splat(pointX, pointY, width * (1f - 0.55f * travelledDistance / length), strength, stepTime);
                if (depth <= 0 || travelledDistance < next) continue;
                float subLength = (length - travelledDistance) * (0.18f + NextRandomFraction() * 0.22f);
                if (subLength > 3f) Branch(pointX, pointY, angle + side * (0.95f + NextRandomFraction() * 0.25f), subLength, stepTime, timePerStep * 1.15f, depth - 1, width * 0.62f, strength * 0.85f);
                if (NextRandomFraction() < 0.45f) Branch(pointX, pointY, angle - side * (0.95f + NextRandomFraction() * 0.25f), subLength * (0.6f + NextRandomFraction() * 0.5f), stepTime, timePerStep * 1.15f, depth - 1, width * 0.62f, strength * 0.85f);
                else side = -side;
                next = travelledDistance + (depth == 2 ? 3f : 2f) + NextRandomFraction() * (depth == 2 ? 6f : 4f);
            }
        }

        // Every edge gets stems in proportion to its length.
        public void Grow()
        {
            const float piConstant = 3.14159f;
            float step = 1f / Size;
            int across = 3 + (int)(6 * Aspect), down = 3 + (int)(6 / Aspect);
            for (int deepIndex = 0; deepIndex < across; deepIndex++) Branch(NextRandomFraction() * Size, 1f, piConstant / 2 + (NextRandomFraction() - 0.5f) * 1.2f, Size * (0.3f + NextRandomFraction() * 0.4f), NextRandomFraction() * 0.2f, step, 2, 1.6f, 1f);
            for (int deepIndex = 0; deepIndex < across; deepIndex++) Branch(NextRandomFraction() * Size, Size - 1.5f, -piConstant / 2 + (NextRandomFraction() - 0.5f) * 1.2f, Size * (0.3f + NextRandomFraction() * 0.4f), NextRandomFraction() * 0.2f, step, 2, 1.6f, 1f);
            for (int deepIndex = 0; deepIndex < down; deepIndex++) Branch(1f, NextRandomFraction() * Size, (NextRandomFraction() - 0.5f) * 1.2f, Size * (0.3f + NextRandomFraction() * 0.4f) * Aspect, NextRandomFraction() * 0.2f, step, 2, 1.6f, 1f);
            for (int deepIndex = 0; deepIndex < down; deepIndex++) Branch(Size - 1.5f, NextRandomFraction() * Size, piConstant + (NextRandomFraction() - 0.5f) * 1.2f, Size * (0.3f + NextRandomFraction() * 0.4f) * Aspect, NextRandomFraction() * 0.2f, step, 2, 1.6f, 1f);
            // A few stars that start later out on the glass.
            for (int deepIndex = 0; deepIndex < 6; deepIndex++)
            {
                float starCenterX = (0.15f + NextRandomFraction() * 0.7f) * Size, starCenterY = (0.15f + NextRandomFraction() * 0.7f) * Size, starStartTime = 0.35f + NextRandomFraction() * 0.4f, starStartAngle = NextRandomFraction() * 6.28f;
                int arms = 3 + Rng.Next(4);
                for (int armIndex = 0; armIndex < arms; armIndex++) Branch(starCenterX, starCenterY, starStartAngle + armIndex * 6.283f / arms + (NextRandomFraction() - 0.5f) * 0.4f, Size * (0.06f + NextRandomFraction() * 0.12f), starStartTime, step * 1.3f, 1, 1.1f, 0.85f);
            }
        }
    }
}
