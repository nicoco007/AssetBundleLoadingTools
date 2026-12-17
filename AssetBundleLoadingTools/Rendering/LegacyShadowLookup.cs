using System.Collections.Generic;
using System.Linq;
using AssetBundleLoadingTools.Rendering.Dxbc;
using static AssetBundleLoadingTools.Rendering.Dxbc.DxbcInstructions;
using static AssetBundleLoadingTools.Rendering.Dxbc.DxbcOperands;

namespace AssetBundleLoadingTools.Rendering
{
    /// <summary>
    /// Makes shaders read the main light's shadows from URP's shadow map. The built-in render pipeline applies it to the whole screen first, so
    /// its shaders read a texture that already has the result at the position on the screen.
    /// </summary>
    internal static class LegacyShadowLookup
    {
        /// <summary>How many temporary registers <see cref="Write"/> needs.</summary>
        public const uint Temps = 4;

        private const uint OpAdd = 0;
        private const uint OpAnd = 1;
        private const uint OpDiv = 14;
        private const uint OpDp3 = 16;
        private const uint OpDp4 = 17;
        private const uint OpElse = 18;
        private const uint OpEndIf = 21;
        private const uint OpFtoI = 27;
        private const uint OpGe = 29;
        private const uint OpIf = 31;
        private const uint OpIshl = 41;
        private const uint OpLd = 45;
        private const uint OpLt = 49;
        private const uint OpMad = 50;
        private const uint OpMax = 52;
        private const uint OpMov = 54;
        private const uint OpMovc = 55;
        private const uint OpMul = 56;
        private const uint OpRoundNi = 65;
        private const uint OpSample = 69;

        private const uint Saturate = 1u << 13;
        private const uint TestNonZero = 1u << 18;
        private const uint Extended = 1u << 31;
        private const uint SampleOffset = 1;

        private const uint One = 0x3F800000;
        private const uint MinusHalf = 0xBF000000;

        /// <summary>
        /// Finds instructions that read the shadow texture at a position on the screen.
        /// </summary>
        /// <returns>The instructions, and the input register with the position.</returns>
        public static Dictionary<uint[], uint> Find(List<uint[]> instructions, uint texture)
        {
            Dictionary<uint[], uint> lookups = [];

            for (int i = 0; i < instructions.Count; i++)
            {
                uint[] sample = instructions[i];
                if (Opcode(sample[0]) != OpSample || (sample[0] & Extended) != 0) continue;

                List<int> operands = new(Operands(sample));
                if (operands.Count != 4 || !IsRegister(sample, operands[1], OperandTemp, out uint coordinates) || !IsRegister(sample, operands[2], OperandResource, out uint resource) || resource != texture) continue;
                if (FindScreenPosition(instructions, i, coordinates, sample[operands[1]]) is not { } input) continue;

                lookups[sample] = input;
            }

            return lookups;
        }

        /// <summary>
        /// Writes the code that replaces a lookup.
        /// </summary>
        /// <param name="result">Where to add the code.</param>
        /// <param name="sample">The original instruction.</param>
        /// <param name="input">The input register with the position on the screen.</param>
        /// <param name="eye">The temporary register with the eye.</param>
        /// <param name="firstTemp">The first of <see cref="Temps"/> temporary registers that can be used.</param>
        public static void Write(List<uint> result, uint[] sample, uint input, uint eye, uint firstTemp)
        {
            List<int> operands = new(Operands(sample));
            uint texture = sample[SkipExtended(sample, operands[2])];
            uint a = firstTemp;
            uint b = firstTemp + 1;
            uint c = firstTemp + 2;
            uint d = firstTemp + 3;

            void Add(uint opcode, params uint[][] parts)
            {
                int start = result.Count;
                result.Add(opcode);
                foreach (uint[] part in parts) result.AddRange(part);
                result[start] |= (uint)(result.Count - start) << 24;
            }

            // if (flag), which is false when our constant buffer isn't bound
            Add(OpIf | TestNonZero, Constant(ShadowConstants.SizeRow, Z));

            // a.xyz = world position
            Add(OpMov, TempDestination(b, MaskXY), Input(input, Swizzle.XYZW));
            Add(OpMov, TempDestination(b, MaskZ), Input(input, W));
            Add(OpMov, TempDestination(b, MaskW), Immediate(One));
            Add(OpIshl, TempDestination(c, MaskX), Temp(eye, X), Immediate(2));
            for (uint row = 0; row < 3; row++) Add(OpDp4, TempDestination(a, 1 << (int)row), Temp(b, Swizzle.XYZW), ConstantAt(ShadowConstants.EyesRow + row, c, X));
            Add(OpMov, TempDestination(a, MaskW), Immediate(One));

            // d = square of the distance to the center of each cascade
            for (uint i = 0; i < ShadowConstants.MaxCascades; i++)
            {
                Add(OpAdd, TempDestination(b, MaskXYZ), Temp(a, Swizzle.XYZW), Negate(Constant(ShadowConstants.CascadeSpheresRow + i, Swizzle.XYZW)));
                Add(OpDp3, TempDestination(d, 1 << (int)i), Temp(b, Swizzle.XYZW), Temp(b, Swizzle.XYZW));
            }

            // c.x = first cascade that has the position, or the one after the last
            Add(OpLt, TempDestination(d, MaskXYZW), Temp(d, Swizzle.XYZW), Constant(ShadowConstants.CascadeSqrRadiiRow, Swizzle.XYZW));
            Add(OpMov, TempDestination(c, MaskX), Immediate(ShadowConstants.MaxCascades));
            for (int i = ShadowConstants.MaxCascades - 1; i >= 0; i--) Add(OpMovc, TempDestination(c, MaskX), Temp(d, i), Immediate((uint)i), Temp(c, X));

            // b.xyz = position in the shadow map
            Add(OpIshl, TempDestination(c, MaskX), Temp(c, X), Immediate(2));
            for (uint row = 0; row < 3; row++) Add(OpDp4, TempDestination(b, 1 << (int)row), Temp(a, Swizzle.XYZW), ConstantAt(ShadowConstants.CascadesRow + row, c, X));
            Add(OpMax, TempDestination(b, MaskZ), Temp(b, Z), Immediate(0));

            // c.xy = first of the 4 closest texels, b.xy = how close the position is to the other ones
            Add(OpMad, TempDestination(b, MaskXY), Temp(b, Swizzle.XYZW), Constant(ShadowConstants.SizeRow, Swizzle.XYZW), Immediate(MinusHalf, MinusHalf, 0, 0));
            Add(OpRoundNi, TempDestination(c, MaskXY), Temp(b, Swizzle.XYZW));
            Add(OpAdd, TempDestination(b, MaskXY), Temp(b, Swizzle.XYZW), Negate(Temp(c, Swizzle.XYZW)));
            Add(OpFtoI, TempDestination(c, MaskXY), Temp(c, Swizzle.XYZW));
            Add(OpMov, TempDestination(c, MaskZ | MaskW), Immediate(0, 0, 0, 0));

            // d = whether the position is as close to the light as what's in each texel, which are in the order of the offsets
            for (uint i = 0; i < 4; i++)
            {
                uint offset = SampleOffset | ((i & 1) << 9) | ((i >> 1) << 13);
                Add(OpLd | Extended, [offset], TempDestination(d, 1 << (int)i), Temp(c, Swizzle.XYZW), Resource(texture, Swizzle.XXXX));
            }

            Add(OpGe, TempDestination(d, MaskXYZW), Temp(b, Swizzle.ZZZZ), Temp(d, Swizzle.XYZW));
            Add(OpAnd, TempDestination(d, MaskXYZW), Temp(d, Swizzle.XYZW), Immediate(One, One, One, One));

            // c.x = how much light there is
            Add(OpAdd, TempDestination(c, MaskXY), Temp(d, Swizzle.YWYY), Negate(Temp(d, Swizzle.XZXX)));
            Add(OpMad, TempDestination(c, MaskXY), Temp(c, Swizzle.XYZW), Temp(b, Swizzle.XXXX), Temp(d, Swizzle.XZXX));
            Add(OpAdd, TempDestination(c, MaskY), Temp(c, Y), Negate(Temp(c, X)));
            Add(OpMad, TempDestination(c, MaskX), Temp(c, Y), Temp(b, Y), Temp(c, X));

            // b.x = strength of the shadow, which fades out with distance
            Add(OpAdd, TempDestination(b, MaskXYZ), Temp(a, Swizzle.XYZW), Negate(Constant(ShadowConstants.CameraPositionRow, Swizzle.XYZW)));
            Add(OpDp3, TempDestination(b, MaskX), Temp(b, Swizzle.XYZW), Temp(b, Swizzle.XYZW));
            Add(OpMad | Saturate, TempDestination(b, MaskX), Temp(b, X), Constant(ShadowConstants.ParametersRow, Y), Constant(ShadowConstants.ParametersRow, Z));
            Add(OpAdd, TempDestination(b, MaskX), Negate(Temp(b, X)), Immediate(One));
            Add(OpMul, TempDestination(b, MaskX), Temp(b, X), Constant(ShadowConstants.ParametersRow, X));

            // result = 1 - strength * (1 - light)
            Add(OpAdd, TempDestination(c, MaskX), Negate(Temp(c, X)), Immediate(One));
            Add(OpMad, sample.Skip(operands[0]).Take(operands[1] - operands[0]).ToArray(), Negate(Temp(c, Swizzle.XXXX)), Temp(b, Swizzle.XXXX), Immediate(One, One, One, One));

            Add(OpElse);
            result.AddRange(sample);
            Add(OpEndIf);
        }

        /// <summary>
        /// Finds the input that a texture coordinate comes from if it's calculated as xy / w.
        /// </summary>
        private static uint? FindScreenPosition(List<uint[]> instructions, int sampleIndex, uint register, uint coordinates)
        {
            int x = GetComponent(coordinates, 0);
            int y = GetComponent(coordinates, 1);

            for (int i = sampleIndex - 1; i >= 0; i--)
            {
                uint[] instruction = instructions[i];
                if (IsDeclaration(Opcode(instruction[0]))) return null;

                List<int> operands = new(Operands(instruction));
                if (operands.Count == 0 || !IsRegister(instruction, operands[0], OperandTemp, out uint destination) || destination != register) continue;

                int mask = GetMask(instruction[operands[0]]);
                if ((mask & ((1 << x) | (1 << y))) == 0) continue;
                if (Opcode(instruction[0]) != OpDiv || operands.Count != 3 || (mask & (1 << x)) == 0 || (mask & (1 << y)) == 0) return null;

                int dividend = operands[1];
                int divisor = operands[2];
                if (!IsRegister(instruction, dividend, OperandInput, out uint input) || !IsRegister(instruction, divisor, OperandInput, out uint divisorInput)) return null;

                bool isScreenPosition =
                    divisorInput == input &&
                    GetComponent(instruction[dividend], x) == X && GetComponent(instruction[dividend], y) == Y &&
                    GetComponent(instruction[divisor], x) == W && GetComponent(instruction[divisor], y) == W;

                return isScreenPosition ? input : null;
            }

            return null;
        }

        private static uint[] Constant(uint row, Swizzle swizzle) => DxbcOperands.Constant(ShadowConstants.Slot, row, swizzle);

        private static uint[] Constant(uint row, int component) => DxbcOperands.Constant(ShadowConstants.Slot, row, component);

        private static uint[] ConstantAt(uint row, uint offsetRegister, int offsetComponent) => DxbcOperands.ConstantAt(ShadowConstants.Slot, row, offsetRegister, offsetComponent);
    }
}
