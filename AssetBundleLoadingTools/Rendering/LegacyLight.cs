using Unity.Collections;
using UnityEngine;
using UnityEngine.Rendering;

namespace AssetBundleLoadingTools.Rendering
{
    /// <summary>
    /// A light in the form that shaders made for the built-in render pipeline expect, but with the falloff that it has in URP.
    /// </summary>
    internal readonly struct LegacyLight
    {
        // URP doesn't go lower than this
        private const float MinSpotAngle = 2.6f;

        private const string DirectionalKeyword = "DIRECTIONAL";
        private const string PointKeyword = "POINT";
        private const string SpotKeyword = "SPOT";

        private static readonly int colorName = Shader.PropertyToID("_LightColor0");
        private static readonly int positionName = Shader.PropertyToID("_WorldSpaceLightPos0");
        private static readonly int worldToLightName = Shader.PropertyToID("unity_WorldToLight");
        private static readonly int textureName = Shader.PropertyToID("_LightTexture0");
        private static readonly int spotAttenuationTextureName = Shader.PropertyToID("_LightTextureB0");

        private readonly LightType type;
        private readonly Color color;
        private readonly Vector4 position;
        private readonly Matrix4x4 worldToLight;
        private readonly Texture2D? distanceTexture;
        private readonly Texture2D? spotTexture;

        public LegacyLight(in VisibleLight light)
        {
            type = light.lightType;
            color = light.finalColor;

            Matrix4x4 transform = light.localToWorldMatrix;

            if (type == LightType.Directional)
            {
                // This is the direction towards the light
                position = -transform.GetColumn(2);
                position.w = 0;
                worldToLight = Matrix4x4.identity;
                return;
            }

            position = transform.GetColumn(3);
            position.w = 1;

            // The other part of the falloff is in the texture
            color *= 1 / (light.range * light.range);
            distanceTexture = FalloffTextures.GetDistance();
            worldToLight = Matrix4x4.TRS(position, transform.rotation, Vector3.one * light.range).inverse;

            if (type == LightType.Spot)
            {
                float outerAngle = Mathf.Max(light.spotAngle, MinSpotAngle);
                spotTexture = FalloffTextures.GetSpot(outerAngle, Mathf.Min(light.light.innerSpotAngle, outerAngle));

                // Shaders sample the spot's texture at xy / w + 0.5, so this makes the edge of the cone the edge of the texture
                Matrix4x4 projection = Matrix4x4.identity;
                projection.SetRow(3, new Vector4(0, 0, 2 * Mathf.Tan(outerAngle * 0.5f * Mathf.Deg2Rad), 0));
                worldToLight = projection * worldToLight;
            }
        }

        /// <summary>
        /// A directional light that doesn't light anything.
        /// </summary>
        public static LegacyLight None { get; } = new(LightType.Directional);

        private LegacyLight(LightType type)
        {
            this.type = type;
            color = Color.clear;
            position = new Vector4(0, 1, 0, 0);
            worldToLight = Matrix4x4.identity;
        }

        /// <summary>
        /// Finds the light that the ForwardBase pass uses, which is the brightest directional light.
        /// </summary>
        /// <returns>The index of the light, or -1 if there is none.</returns>
        public static int FindMain(NativeArray<VisibleLight> lights)
        {
            int main = -1;
            float mainBrightness = 0;

            for (int i = 0; i < lights.Length; i++)
            {
                VisibleLight light = lights[i];
                if (light.lightType != LightType.Directional || light.finalColor.maxColorComponent <= mainBrightness) continue;

                main = i;
                mainBrightness = light.finalColor.maxColorComponent;
            }

            return main;
        }

        /// <summary>
        /// Gets how bright a light is at a position, without the fade at the end of its range.
        /// </summary>
        public static float GetBrightness(in VisibleLight light, Vector3 position)
        {
            float brightness = light.finalColor.maxColorComponent;
            if (light.lightType == LightType.Directional) return brightness;

            float sqrDistance = ((Vector3)light.localToWorldMatrix.GetColumn(3) - position).sqrMagnitude;
            return brightness / Mathf.Max(sqrDistance, 0.0001f);
        }

        /// <summary>
        /// Makes shaders use this light.
        /// </summary>
        public void Apply(CommandBuffer cmd)
        {
            SetKeyword(cmd, DirectionalKeyword, type == LightType.Directional);
            SetKeyword(cmd, PointKeyword, type == LightType.Point);
            SetKeyword(cmd, SpotKeyword, type == LightType.Spot);

            cmd.SetGlobalVector(colorName, color);
            cmd.SetGlobalVector(positionName, position);

            if (type == LightType.Directional) return;

            cmd.SetGlobalMatrix(worldToLightName, worldToLight);
            cmd.SetGlobalTexture(textureName, type == LightType.Spot ? spotTexture : distanceTexture);
            cmd.SetGlobalTexture(spotAttenuationTextureName, distanceTexture);
        }

        private static void SetKeyword(CommandBuffer cmd, string keyword, bool enabled)
        {
            if (enabled) cmd.EnableShaderKeyword(keyword);
            else cmd.DisableShaderKeyword(keyword);
        }
    }
}
