using UnityEngine;

namespace AssetBundleLoadingTools.Rendering
{
    /// <summary>
    /// How to read the shadow map that URP made for the main light.
    /// </summary>
    internal struct MainLightShadows
    {
        public int Width;
        public int Height;
        public float Strength;
        public float FadeScale;
        public float FadeOffset;
        public int CascadeCount;
        public Vector4[] CascadeSpheres;
        public Matrix4x4[] WorldToShadow;
    }
}
