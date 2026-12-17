using System;
using UnityEngine;

namespace AssetBundleLoadingTools.Rendering
{
    /// <summary>
    /// The contents of the constant buffer that shadow lookups changed by <see cref="LegacyShadowLookup"/> read from.
    /// </summary>
    internal static unsafe class ShadowConstants
    {
        public const uint Slot = StereoConstants.Slot - 1;

        // A row is 4 floats
        public const uint ParametersRow = 0;
        public const uint SizeRow = 1;
        public const uint CameraPositionRow = 2;
        public const uint CascadeSpheresRow = 3;
        public const uint CascadeSqrRadiiRow = CascadeSpheresRow + MaxCascades;
        public const uint CascadesRow = CascadeSqrRadiiRow + 1;
        public const uint EyesRow = CascadesRow + ((MaxCascades + 1) * 4);
        public const uint Rows = EyesRow + (2 * 4);
        public const uint Size = Rows * 16;

        public const int MaxCascades = 4;

        private static readonly ConstantBlocks blocks = new(Size);

        /// <summary>
        /// Writes the constants to memory that stays valid long enough for the render thread to use it.
        /// </summary>
        /// <param name="shadows">The shadow map.</param>
        /// <param name="cameraPosition">Where distances are measured from.</param>
        /// <param name="screenToWorld">For each eye, what turns a screen position into a world position. See <see cref="GetScreenToWorld"/>.</param>
        public static IntPtr Write(in MainLightShadows shadows, Vector3 cameraPosition, Matrix4x4[] screenToWorld)
        {
            IntPtr block = blocks.GetNext();
            Vector4* rows = (Vector4*)block;

            rows[ParametersRow] = new Vector4(shadows.Strength, shadows.FadeScale, shadows.FadeOffset, 0);
            rows[SizeRow] = new Vector4(shadows.Width, shadows.Height, 0, 0);
            ((int*)&rows[SizeRow])[2] = -1;
            rows[CameraPositionRow] = cameraPosition;

            for (int i = 0; i < MaxCascades; i++)
            {
                bool used = i < shadows.CascadeCount;
                Vector4 sphere = used ? shadows.CascadeSpheres[i] : Vector4.zero;
                rows[CascadeSpheresRow + i] = sphere;

                // URP doesn't limit the size when there's only one cascade
                rows[CascadeSqrRadiiRow][i] = used ? (shadows.CascadeCount == 1 ? float.MaxValue : sphere.w * sphere.w) : 0;
                if (used) WriteMatrix(&rows[CascadesRow + (i * 4)], shadows.WorldToShadow[i]);
            }

            // What's outside of all cascades is always as close to the light as possible
            for (int i = shadows.CascadeCount; i <= MaxCascades; i++)
            {
                Matrix4x4 lit = Matrix4x4.zero;
                lit.m23 = 1;
                WriteMatrix(&rows[CascadesRow + (i * 4)], lit);
            }

            for (int eye = 0; eye < 2; eye++) WriteMatrix(&rows[EyesRow + (eye * 4)], screenToWorld[eye]);

            return block;
        }

        /// <summary>
        /// Gets what turns (x, y, w, 1) of the result of ComputeScreenPos into a world position. It only works with perspective projections.
        /// </summary>
        /// <param name="view">The view matrix.</param>
        /// <param name="projection">The projection matrix from the camera, not the one for the GPU.</param>
        public static Matrix4x4 GetScreenToWorld(Matrix4x4 view, Matrix4x4 projection)
        {
            // ComputeScreenPos undoes the vertical flip, so it doesn't matter if there is one
            Matrix4x4 screenToView = Matrix4x4.zero;
            screenToView.SetRow(0, new Vector4(2, 0, projection.m02 - 1, 0) / projection.m00);
            screenToView.SetRow(1, new Vector4(0, 2, projection.m12 - 1, 0) / projection.m11);
            screenToView.m22 = -1;
            screenToView.m33 = 1;

            return view.inverse * screenToView;
        }

        private static void WriteMatrix(Vector4* rows, Matrix4x4 matrix)
        {
            for (int i = 0; i < 4; i++) rows[i] = matrix.GetRow(i);
        }
    }
}
