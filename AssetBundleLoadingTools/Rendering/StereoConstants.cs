using System;
using UnityEngine;

namespace AssetBundleLoadingTools.Rendering
{
    /// <summary>
    /// The contents of the constant buffer that shaders changed by <see cref="LegacyShaderPatcher"/> read from.
    /// </summary>
    internal static unsafe class StereoConstants
    {
        /// <summary>The last slot that's available to shaders. Unity assigns them from 0.</summary>
        public const uint Slot = 13;

        // A row is 4 floats
        public const uint FlagRow = 0;
        public const uint EyesRow = 1;
        public const uint Rows = EyesRow + (2 << RowsPerEyeShift);
        public const uint Size = Rows * 16;

        /// <summary>What an eye's rows start with. The rest isn't used.</summary>
        public const uint ProjectionRow = 0;
        public const uint ViewRow = 4;
        public const uint InverseViewRow = 8;
        public const uint ViewProjectionRow = 12;
        public const uint PositionRow = 16;

        /// <summary>How to read an eye from the copy of the screen, which has one eye per slice: scale, then offset, with the slice in Z.</summary>
        public const uint GrabScaleRow = 17;
        public const uint GrabOffsetRow = 18;

        /// <summary>The number of rows for each eye, as a power of 2.</summary>
        public const int RowsPerEyeShift = 5;

        private static readonly ConstantBlocks blocks = new(Size);

        /// <summary>
        /// Writes the constants to memory that stays valid long enough for the render thread to use it.
        /// </summary>
        public static IntPtr Write(Matrix4x4[] projection, Matrix4x4[] view, Matrix4x4[] inverseView, Matrix4x4[] viewProjection, Vector4[] positions)
        {
            IntPtr block = blocks.GetNext();
            Vector4* rows = (Vector4*)block;

            rows[FlagRow] = default;
            *(int*)&rows[FlagRow] = -1;

            for (int eye = 0; eye < 2; eye++)
            {
                Vector4* eyeRows = &rows[EyesRow + (eye << RowsPerEyeShift)];
                *(Matrix4x4*)&eyeRows[ProjectionRow] = projection[eye];
                *(Matrix4x4*)&eyeRows[ViewRow] = view[eye];
                *(Matrix4x4*)&eyeRows[InverseViewRow] = inverseView[eye];
                *(Matrix4x4*)&eyeRows[ViewProjectionRow] = viewProjection[eye];
                eyeRows[PositionRow] = positions[eye];
                eyeRows[GrabScaleRow] = new Vector4(1, 1, 0, 0);
                eyeRows[GrabOffsetRow] = new Vector4(0, 0, eye, 0);
            }

            return block;
        }
    }
}
