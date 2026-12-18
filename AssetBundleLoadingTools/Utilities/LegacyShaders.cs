using AssetBundleLoadingTools.Models.Shaders;
using AssetBundleLoadingTools.Rendering;
using System.Collections.Generic;
using UnityEngine;

namespace AssetBundleLoadingTools.Utilities
{
    /// <summary>
    /// Tells whether shaders made for the built-in render pipeline work, and which settings they need. Everything is found when a shader is loaded,
    /// so this works whether legacy shader support is turned on or not.
    /// </summary>
    public static class LegacyShaders
    {
        /// <summary>
        /// Gets the parts of legacy shader support that are working. Changes to the settings only apply after restarting the game.
        /// </summary>
        public static LegacyShaderFeatures EnabledFeatures => LegacyShaderSupport.EnabledFeatures;

        /// <summary>
        /// Gets what a shader needs from legacy shader support.
        /// </summary>
        /// <param name="shader">A shader that was loaded after AssetBundleLoadingTools started.</param>
        /// <param name="legacyShaderInfo">What the shader needs, or the default value if it isn't known.</param>
        /// <returns>
        /// Whether the shader is known. Shaders that weren't seen being loaded aren't, like those that were destroyed or that the game had already loaded.
        /// </returns>
        public static bool TryGetInfo(Shader shader, out LegacyShaderInfo legacyShaderInfo)
        {
            legacyShaderInfo = default;

            if (shader == null)
            {
                return false;
            }
            
            if (!LoadedShaders.TryGet(shader, out LegacyShaderFeatures required, out bool patched))
            {
                return false;
            }

            legacyShaderInfo = new LegacyShaderInfo(required, EnabledFeatures, patched);
            return true;
        }

        /// <summary>
        /// Gets what the shaders of the materials used by components on a <see cref="GameObject"/> need from legacy shader support. This has to be called
        /// from the main thread.
        /// </summary>
        /// <param name="gameObject">The <see cref="GameObject"/> on which to look for materials.</param>
        /// <param name="unknownShaders">
        /// The shaders that weren't seen being loaded, which aren't included in the result. Those are usually ones that the game had already loaded.
        /// </param>
        /// <returns>Everything that the known shaders need.</returns>
        public static LegacyShaderInfo GetInfo(GameObject gameObject, out List<Shader> unknownShaders)
        {
            LegacyShaderFeatures objectRequired = LegacyShaderFeatures.None;
            bool objectPatched = false;
            unknownShaders = new List<Shader>();

            foreach (Material material in ShaderRepair.GetMaterialsFromGameObjectRenderers(gameObject))
            {
                Shader shader = material.shader;

                if (LoadedShaders.TryGet(shader, out LegacyShaderFeatures required, out bool patched))
                {
                    objectRequired |= required;
                    objectPatched |= patched;
                }
                else
                {
                    unknownShaders.Add(shader);
                }
            }

            return new LegacyShaderInfo(objectRequired, EnabledFeatures, objectPatched);
        }
    }
}
