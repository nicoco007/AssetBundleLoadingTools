using AssetBundleLoadingTools.Models.Shaders;
using IPA.Utilities;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using UnityEngine;

namespace AssetBundleLoadingTools.Utilities
{
    /// <summary>
    /// Helpers to replace legacy shaders on loaded assets.
    /// </summary>
    public static class ShaderRepair
    {
        /// <summary>
        /// Replace legacy shaders on the given <see cref="GameObject"/>.
        /// </summary>
        /// <param name="gameObject">The <see cref="GameObject"/> on which to replace shaders.</param>
        /// <returns>A <see cref="ShaderReplacementInfo"/> instance containing information on the result of the operation.</returns>
        public static ShaderReplacementInfo FixShadersOnGameObject(GameObject gameObject)
        {
            MainThreadCheck();

            return FixShadersOnMaterials(GetMaterialsFromGameObjectRenderers(gameObject));
        }

        /// <summary>
        /// Replace legacy shaders on the given <see cref="GameObject"/> asynchronously.
        /// </summary>
        /// <param name="gameObject">The <see cref="GameObject"/> on which to replace shaders.</param>
        /// <returns>The task object representing the asynchronous operation.</returns>
        public static Task<ShaderReplacementInfo> FixShadersOnGameObjectAsync(GameObject gameObject)
        {
            MainThreadCheck();

            return FixShadersOnMaterialsAsync(GetMaterialsFromGameObjectRenderers(gameObject));
        }

        /// <summary>
        /// Replace the shader on the given <see cref="Material"/> if it is a legacy shader.
        /// </summary>
        /// <param name="material">The material on which the shader will be replaced, if necessary.</param>
        /// <returns>A <see cref="ShaderReplacementInfo"/> instance containing information on the result of the operation.</returns>
        public static ShaderReplacementInfo FixShaderOnMaterial(Material material)
        {
            MainThreadCheck();

            return new ShaderReplacementInfo(false, [material.shader.name]);
        }

        /// <summary>
        /// Replace legacy shaders on the given <see cref="Material"/>s.
        /// </summary>
        /// <param name="materials">The <see cref="Material"/>s on which to replace shaders.</param>
        /// <returns>A <see cref="ShaderReplacementInfo"/> instance containing information on the result of the operation.</returns>
        public static ShaderReplacementInfo FixShadersOnMaterials(List<Material> materials)
        {
            MainThreadCheck();

            return new ShaderReplacementInfo(false, [.. materials.Select(m => m.shader.name)]);
        }

        /// <summary>
        /// Replace the shader on the given <see cref="Material"/> if it is a legacy shader.
        /// </summary>
        /// <param name="material">The material on which the shader will be replaced, if necessary.</param>
        /// <returns>The task object representing the asynchronous operation.</returns>
        public static Task<ShaderReplacementInfo> FixShaderOnMaterialAsync(Material material)
        {
            MainThreadCheck();

            return Task.FromResult(new ShaderReplacementInfo(false, [material.shader.name]));
        }

        /// <summary>
        /// Replace legacy shaders on the given <see cref="Material"/>s.
        /// </summary>
        /// <param name="materials">The <see cref="Material"/>s on which to replace shaders.</param>
        /// <returns>The task object representing the asynchronous operation.</returns>
        public static Task<ShaderReplacementInfo> FixShadersOnMaterialsAsync(List<Material> materials)
        {
            MainThreadCheck();

            return Task.FromResult(new ShaderReplacementInfo(false, [.. materials.Select(m => m.shader.name)]));
        }

        /// <summary>
        /// Gets all the materials used by components on the given <see cref="GameObject"/>.
        /// </summary>
        /// <param name="gameObject">The <see cref="GameObject"/> on which to look for materials.</param>
        /// <returns>The list of <see cref="Material"/>s found.</returns>
        public static List<Material> GetMaterialsFromGameObjectRenderers(GameObject gameObject)
        {
            List<Material> sharedMaterials = [];

            // TODO: Is there anything that uses shaders that isn't a renderer?
            foreach (Renderer renderer in gameObject.GetComponentsInChildren<Renderer>(true))
            {
                if (renderer == null)
                {
                    continue;
                }

                foreach (Material material in renderer.sharedMaterials)
                {
                    if (material == null || material.shader == null)
                    {
                        continue;
                    }

                    if (!sharedMaterials.Contains(material))
                    {
                        sharedMaterials.Add(material);
                    }
                }
            }

            return sharedMaterials;
        }

        private static void MainThreadCheck()
        {
            if (!UnityGame.OnMainThread)
            {
                throw new InvalidOperationException("ShaderRepair methods must be called from the main thread.");
            }
        }
    }
}
