using System.Collections.Generic;
using System.Linq;
using UnityEngine.Rendering;

namespace AssetBundleLoadingTools.Rendering
{
    /// <summary>
    /// LightModes whose passes are all drawn together. Each can only draw one pass per shader, so <see cref="LightModeTable"/> gives new ones to the others.
    /// </summary>
    internal class LightModeGroup
    {
        private readonly HashSet<int> ids;

        /// <param name="name">A name for the new LightModes.</param>
        /// <param name="count">The number of new LightModes of each kind. DrawingSettings only supports 16 in total, including those that URP uses.</param>
        /// <param name="lightModes">The names that shaders use.</param>
        public LightModeGroup(string name, int count, params string[] lightModes)
        {
            Original = lightModes.Select(static l => new ShaderTagId(l)).ToArray();
            Repeated = Enumerable.Range(1, count).Select(i => new ShaderTagId($"{name} Repeated {i}")).ToArray();
            GrabPass = Enumerable.Range(1, count).Select(i => new ShaderTagId($"{name} GrabPass {i}")).ToArray();
            ids = [.. Original.Select(static l => l.m_Id)];
        }

        public IReadOnlyList<ShaderTagId> Original { get; }

        /// <summary>For passes that have the same LightMode as a previous one.</summary>
        public IReadOnlyList<ShaderTagId> Repeated { get; }

        /// <summary>For all passes, in order, of shaders that use GrabPass. This allows drawing them separately.</summary>
        public IReadOnlyList<ShaderTagId> GrabPass { get; }

        public bool Contains(int lightMode) => ids.Contains(lightMode);
    }
}
