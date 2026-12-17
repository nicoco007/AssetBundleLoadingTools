using UnityEngine;
using UnityEngine.Rendering;

namespace AssetBundleLoadingTools.Rendering
{
    /// <summary>
    /// Sets what ShadowCaster passes made for the built-in render pipeline need when URP draws them in its shadow maps.
    /// </summary>
    internal static class LegacyShadowCasting
    {
        private const string Keyword = "SHADOWS_DEPTH";

        private static readonly int biasName = Shader.PropertyToID("unity_LightShadowBias");

        /// <summary>
        /// Called before a part of a shadow map is drawn.
        /// </summary>
        /// <param name="cmd">The command buffer that draws it.</param>
        /// <param name="urpBias">The distances along the light's direction and the object's normals that URP moves objects by. Both are negative.</param>
        /// <param name="projection">The light's projection matrix.</param>
        public static void Begin(CommandBuffer cmd, Vector4 urpBias, Matrix4x4 projection)
        {
            Vector4 bias = Vector4.zero;

            // Spot and point lights use a perspective projection, where only the bias that URP sets for everything is used
            if (projection.m33 != 0)
            {
                // The depth goes from -1 to 1 in this matrix, but from 1 to 0 on the GPU
                bias.x = urpBias.x * Mathf.Abs(projection.m22) * 0.5f;

                // Keeps objects that are behind the light's near plane
                bias.y = 1;
                bias.z = -urpBias.y;
            }

            cmd.EnableShaderKeyword(Keyword);
            cmd.SetGlobalVector(biasName, bias);
        }

        public static void End(CommandBuffer cmd) => cmd.DisableShaderKeyword(Keyword);
    }
}
