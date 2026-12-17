using System;
using static AssetBundleLoadingTools.Rendering.Dxbc.DxbcInstructions;

namespace AssetBundleLoadingTools.Rendering.Dxbc
{
    /// <summary>
    /// Helpers to write and read the operands of instructions in a compiled Direct3D 11 shader.
    /// </summary>
    internal static class DxbcOperands
    {
        public const int X = 0;
        public const int Y = 1;
        public const int Z = 2;
        public const int W = 3;

        public const int MaskX = 1;
        public const int MaskY = 2;
        public const int MaskZ = 4;
        public const int MaskW = 8;
        public const int MaskXY = MaskX | MaskY;
        public const int MaskXYZ = MaskXY | MaskZ;
        public const int MaskXYZW = MaskXYZ | MaskW;

        private const uint ExtendedBit = 1u << 31;
        private const uint NegateModifier = 0x41;
        private const uint FourComponents = 2;
        private const uint SwizzleMode = 1 << 2;
        private const uint SelectMode = 2 << 2;
        private const uint OneIndex = 1 << 20;
        private const uint TwoIndices = 2 << 20;
        private const uint SecondIndexIsRelative = 3 << 25;

        /// <summary>The four components of a register that an operand reads.</summary>
        public enum Swizzle : uint
        {
            XXXX = X | (X << 2) | (X << 4) | (X << 6),
            XYZW = X | (Y << 2) | (Z << 4) | (W << 6),
            XZXX = X | (Z << 2) | (X << 4) | (X << 6),
            YWYY = Y | (W << 2) | (Y << 4) | (Y << 6),
            ZZZZ = Z | (Z << 2) | (Z << 4) | (Z << 6),
        }

        public static uint[] TempDestination(uint register, int mask) => [FourComponents | ((uint)mask << 4) | OneIndex, register];

        public static uint[] Temp(uint register, Swizzle swizzle) => [Read(OperandTemp, swizzle) | OneIndex, register];

        public static uint[] Temp(uint register, int component) => [Read(OperandTemp, component) | OneIndex, register];

        public static uint[] Input(uint register, Swizzle swizzle) => [Read(OperandInput, swizzle) | OneIndex, register];

        public static uint[] Input(uint register, int component) => [Read(OperandInput, component) | OneIndex, register];

        public static uint[] Resource(uint register, Swizzle swizzle) => [Read(OperandResource, swizzle) | OneIndex, register];

        public static uint[] Constant(uint slot, uint row, Swizzle swizzle) => [Read(OperandConstantBuffer, swizzle) | TwoIndices, slot, row];

        public static uint[] Constant(uint slot, uint row, int component) => [Read(OperandConstantBuffer, component) | TwoIndices, slot, row];

        /// <summary>
        /// A whole row of a constant buffer, after adding a component of a temporary register to its index.
        /// </summary>
        public static uint[] ConstantAt(uint slot, uint row, uint offsetRegister, int offsetComponent) =>
            [Read(OperandConstantBuffer, Swizzle.XYZW) | TwoIndices | SecondIndexIsRelative, slot, row, .. Temp(offsetRegister, offsetComponent)];

        public static uint[] Immediate(uint value) => [1 | (OperandImmediate32 << 12), value];

        public static uint[] Immediate(uint x, uint y, uint z, uint w) => [FourComponents | (OperandImmediate32 << 12), x, y, z, w];

        public static uint[] Negate(uint[] operand) => [operand[0] | ExtendedBit, NegateModifier, .. operand.AsSpan(1).ToArray()];

        /// <summary>
        /// Whether an operand is a register with a number that's known at compile time.
        /// </summary>
        public static bool IsRegister(uint[] instruction, int operand, uint type, out uint register)
        {
            uint token = instruction[operand];
            register = 0;
            if (OperandType(token) != type || Dimensions(token) != 1 || Representation(token, 0) != 0) return false;

            register = instruction[SkipExtended(instruction, operand)];
            return true;
        }

        public static bool IsMask(uint token) => (token & 3) == FourComponents && ((token >> 2) & 3) == 0;

        public static int GetMask(uint token) => (int)((token >> 4) & 0xF);

        /// <summary>
        /// Gets the component of the register that an operand uses as its first, second, third, or fourth.
        /// </summary>
        public static int GetComponent(uint token, int index) => ((token >> 2) & 3) switch
        {
            1 => (int)((token >> (4 + (index * 2))) & 3),
            2 => (int)((token >> 4) & 3),
            _ => index,
        };

        private static uint Read(uint type, Swizzle swizzle) => FourComponents | SwizzleMode | ((uint)swizzle << 4) | (type << 12);

        private static uint Read(uint type, int component) => FourComponents | SelectMode | ((uint)component << 4) | (type << 12);
    }
}
