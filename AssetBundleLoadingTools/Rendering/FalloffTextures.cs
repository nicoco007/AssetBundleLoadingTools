using System.Collections.Generic;
using UnityEngine;

namespace AssetBundleLoadingTools.Rendering
{
    /// <summary>
    /// Textures that make shaders made for the built-in render pipeline use the same light falloff as URP, since they read it from textures.
    /// </summary>
    internal static class FalloffTextures
    {
        // Shaders use the square of the distance, so few pixels are close to the light where it changes the most
        private const int DistanceSize = 4096;
        private const int SpotSize = 128;
        private const int SpotRings = 256;
        private const int MaxSpotTextures = 64;
        private const float AngleStep = 0.1f;

        private static readonly List<(Vector2Int Angles, Texture2D Texture)> spotTextures = [];

        // The falloff only depends on the distance from the center, so it's calculated once for each ring. The last one is everything past the edge
        private static readonly ulong[] spotRings = new ulong[SpotRings + 1];
        private static readonly ushort[] spotPixelRings = GetSpotPixelRings();
        private static readonly ulong[] spotPixels = new ulong[SpotSize * SpotSize];

        private static Texture2D? distanceTexture;

        /// <summary>
        /// Gets how bright a light is at a distance, which goes from the light on the left to its range on the right. This has to be multiplied by 1 / range².
        /// </summary>
        public static Texture2D GetDistance()
        {
            if (distanceTexture != null) return distanceTexture;

            // Everything past the range gets the value of the last pixel, so that one stays at 0
            ulong[] pixels = new ulong[DistanceSize];
            for (int i = 0; i < DistanceSize - 1; i++) pixels[i] = GetPixel(GetDistanceFalloff((i + 0.5f) / DistanceSize));

            distanceTexture = Create(DistanceSize, 1, pixels);
            return distanceTexture;
        }

        /// <summary>
        /// Gets how bright a spot light is at an angle, with the edge of the cone at the edge of the texture.
        /// </summary>
        /// <param name="outerAngle">The whole angle of the cone in degrees.</param>
        /// <param name="innerAngle">The whole angle of the part of the cone that has the full brightness in degrees.</param>
        public static Texture2D GetSpot(float outerAngle, float innerAngle)
        {
            // Lights can be animated, and a difference this small can't be seen
            Vector2Int angles = new(Mathf.RoundToInt(outerAngle / AngleStep), Mathf.RoundToInt(innerAngle / AngleStep));

            for (int i = spotTextures.Count - 1; i >= 0; i--)
            {
                (Vector2Int Angles, Texture2D Texture) existing = spotTextures[i];
                if (existing.Angles != angles) continue;

                // The ones that were used last are at the end
                spotTextures.RemoveAt(i);
                spotTextures.Add(existing);
                return existing.Texture;
            }

            if (spotTextures.Count >= MaxSpotTextures)
            {
                Object.Destroy(spotTextures[0].Texture);
                spotTextures.RemoveAt(0);
            }

            Texture2D texture = CreateSpot(angles.x * AngleStep, angles.y * AngleStep);
            spotTextures.Add((angles, texture));
            return texture;
        }

        private static Texture2D CreateSpot(float outerAngle, float innerAngle)
        {
            float halfOuter = outerAngle * 0.5f * Mathf.Deg2Rad;
            float edge = Mathf.Tan(halfOuter);
            float cosOuter = Mathf.Cos(halfOuter);
            float cosInner = Mathf.Cos(innerAngle * 0.5f * Mathf.Deg2Rad);

            for (int i = 0; i < SpotRings; i++) spotRings[i] = GetPixel(GetSpotFalloff((i + 0.5f) / SpotRings * edge, cosOuter, cosInner));
            for (int i = 0; i < spotPixels.Length; i++) spotPixels[i] = spotRings[spotPixelRings[i]];

            return Create(SpotSize, SpotSize, spotPixels);
        }

        private static ushort[] GetSpotPixelRings()
        {
            ushort[] rings = new ushort[SpotSize * SpotSize];

            for (int y = 0; y < SpotSize; y++)
            {
                for (int x = 0; x < SpotSize; x++)
                {
                    // Everything outside of the texture gets the value of the pixels at its edge, so those have to be past the edge of the cone
                    bool isEdge = x is 0 or SpotSize - 1 || y is 0 or SpotSize - 1;
                    float radius = new Vector2(((x + 0.5f) / SpotSize * 2) - 1, ((y + 0.5f) / SpotSize * 2) - 1).magnitude;
                    rings[(y * SpotSize) + x] = (ushort)(isEdge ? SpotRings : Mathf.Min((int)(radius * SpotRings), SpotRings));
                }
            }

            return rings;
        }

        // Same as DistanceAttenuation in URP's RealtimeLights.hlsl, but relative to the range
        private static float GetDistanceFalloff(float sqrDistance)
        {
            float fade = 1 - (sqrDistance * sqrDistance);
            return fade * fade / sqrDistance;
        }

        // Same as AngleAttenuation in URP's RealtimeLights.hlsl
        private static float GetSpotFalloff(float tangent, float cosOuter, float cosInner)
        {
            float cos = 1 / Mathf.Sqrt(1 + (tangent * tangent));
            float falloff = Mathf.Clamp01((cos - cosOuter) / Mathf.Max(0.001f, cosInner - cosOuter));
            return falloff * falloff;
        }

        // Shaders don't all read the same component, so the value is in all 4
        private static ulong GetPixel(float value) => Mathf.FloatToHalf(value) * 0x0001_0001_0001_0001ul;

        private static Texture2D Create(int width, int height, ulong[] pixels)
        {
            Texture2D texture = new(width, height, TextureFormat.RGBAHalf, false, true) { wrapMode = TextureWrapMode.Clamp, hideFlags = HideFlags.HideAndDontSave };
            texture.SetPixelData(pixels, 0);
            texture.Apply(false, true);
            return texture;
        }
    }
}
