using System;
using System.Runtime.InteropServices;

namespace AssetBundleLoadingTools.Rendering
{
    /// <summary>
    /// Memory for the contents of a constant buffer. The render thread reads it some time after it's written, so blocks are only reused much later.
    /// </summary>
    internal class ConstantBlocks(uint size)
    {
        private readonly IntPtr[] blocks = new IntPtr[256];
        private int currentBlock;

        public IntPtr GetNext()
        {
            currentBlock = (currentBlock + 1) % blocks.Length;
            if (blocks[currentBlock] == IntPtr.Zero) blocks[currentBlock] = Marshal.AllocHGlobal((int)size);

            return blocks[currentBlock];
        }
    }
}
