using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using static AssetBundleLoadingTools.Rendering.Dxbc.DxbcInstructions;
using static AssetBundleLoadingTools.Rendering.Dxbc.DxbcOperands;

namespace AssetBundleLoadingTools.Rendering
{
    /// <summary>
    /// Makes shaders read their own eye from the copy that replaces GrabPass, which is an array with one eye in each slice, like the screen in single
    /// pass instanced rendering. The texture is declared as an array, and its lookups get the eye as their third coordinate. See <see cref="LegacyGrabCopy"/>.
    /// </summary>
    /// <remarks>
    /// Only the programs of shaders whose GrabPasses are used are changed, since other shaders can have textures with the same names. Unity creates programs
    /// later, from a queue, so they're found by their checksum.
    /// </remarks>
    internal static class LegacyGrabLookup
    {
        /// <summary>How many temporary registers <see cref="WriteSetup"/> and <see cref="Write"/> need.</summary>
        public const uint Temps = 3;

        private const uint OpMad = 50;
        private const uint OpMov = 54;
        private const uint OpMovc = 55;

        private const uint One = 0x3F800000;

        private const uint OpDclResource = 88;
        private const int DimensionShift = 11;
        private const uint DimensionMask = 0x1F;
        private const uint Texture2D = 3;
        private const uint Texture2DArray = 8;

        // An extended opcode token that has the kind of texture
        private const uint ExtendedBit = 1u << 31;
        private const uint ExtendedTypeMask = 0x3F;
        private const uint ExtendedResourceDimension = 2;
        private const int ExtendedDimensionShift = 6;

        // The ones with the position as the first source and the texture as the second
        private static readonly HashSet<uint> lookups =
        [
            69, // sample
            70, // sample_c
            71, // sample_c_lz
            72, // sample_l
            73, // sample_d
            74, // sample_b
            109, // gather4
            126, // gather4_c
        ];

        private static readonly ConcurrentDictionary<Guid, int[]> programs = new();

        /// <summary>
        /// Remembers a program that reads GrabPass textures.
        /// </summary>
        /// <param name="checksum">The checksum of its DXBC container.</param>
        /// <param name="textures">The names of the textures.</param>
        public static void AddProgram(Guid checksum, int[] textures) => programs[checksum] = textures;

        /// <summary>
        /// Gets the GrabPass textures that a program reads.
        /// </summary>
        /// <param name="code">The DXBC container.</param>
        public static int[]? GetTextures(byte[] code) => programs.TryGetValue(ShaderScan.GetChecksum(code), out int[] textures) ? textures : null;

        /// <summary>
        /// Finds instructions that read one of the textures.
        /// </summary>
        public static HashSet<uint[]> Find(List<uint[]> instructions, HashSet<uint> textures)
        {
            HashSet<uint[]> found = [];

            foreach (uint[] instruction in instructions)
            {
                if (!lookups.Contains(Opcode(instruction[0]))) continue;

                List<int> operands = [.. Operands(instruction)];
                if (operands.Count >= 3 && IsRegister(instruction, operands[2], OperandResource, out uint texture) && textures.Contains(texture)) found.Add(instruction);
            }

            return found;
        }

        /// <summary>
        /// Gets the declaration of a texture as an array if it's one of the GrabPass textures.
        /// </summary>
        /// <returns>The new declaration, or null if it stays the same.</returns>
        public static uint[]? ConvertDeclaration(uint[] instruction, HashSet<uint> textures)
        {
            if (Opcode(instruction[0]) != OpDclResource || ((instruction[0] >> DimensionShift) & DimensionMask) != Texture2D) return null;

            List<int> operands = [.. Operands(instruction)];
            if (operands.Count < 1 || !IsRegister(instruction, operands[0], OperandResource, out uint texture) || !textures.Contains(texture)) return null;

            uint[] result = [.. instruction];
            result[0] = (result[0] & ~(DimensionMask << DimensionShift)) | (Texture2DArray << DimensionShift);
            return result;
        }

        /// <summary>
        /// Whether a GrabPass texture is used by something other than lookups, which would read the wrong coordinates from an array.
        /// </summary>
        public static bool HasOtherUses(List<uint[]> instructions, HashSet<uint> textures, HashSet<uint[]> lookups)
        {
            foreach (uint[] instruction in instructions)
            {
                if (lookups.Contains(instruction) || IsDeclaration(Opcode(instruction[0]))) continue;

                foreach (int operand in Operands(instruction))
                {
                    if (IsRegister(instruction, operand, OperandResource, out uint texture) && textures.Contains(texture)) return true;
                }
            }

            return false;
        }

        /// <summary>
        /// Writes the code that gets the eye's scale and offset. When stereo is off, they keep positions as they are and read the first slice.
        /// </summary>
        /// <param name="result">Where to add the code.</param>
        /// <param name="eyeOffset">The temporary register with the first row of the eye in <see cref="StereoConstants"/>.</param>
        /// <param name="firstTemp">The first of <see cref="Temps"/> temporary registers that can be used.</param>
        public static void WriteSetup(List<uint> result, uint eyeOffset, uint firstTemp)
        {
            uint[] scale =
            [
                .. TempDestination(firstTemp, MaskXYZW),
                .. Constant(StereoConstants.Slot, StereoConstants.FlagRow, Swizzle.XXXX),
                .. ConstantAt(StereoConstants.Slot, StereoConstants.EyesRow + StereoConstants.GrabScaleRow, eyeOffset, X),
                .. Immediate(One, One, 0, 0),
            ];
            result.Add(Instruction(OpMovc, scale.Length + 1));
            result.AddRange(scale);

            // All of it is 0 when stereo is off
            uint[] offset = [.. TempDestination(firstTemp + 1, MaskXYZW), .. ConstantAt(StereoConstants.Slot, StereoConstants.EyesRow + StereoConstants.GrabOffsetRow, eyeOffset, X)];
            result.Add(Instruction(OpMov, offset.Length + 1));
            result.AddRange(offset);
        }

        /// <summary>
        /// Gets the instructions that replace a lookup: two that move the position to the eye, then the lookup itself.
        /// </summary>
        /// <param name="lookup">The original instruction.</param>
        /// <param name="firstTemp">The same as for <see cref="WriteSetup"/>.</param>
        public static IEnumerable<uint[]> Write(uint[] lookup, uint firstTemp)
        {
            uint position = firstTemp + 2;
            int source = Operands(lookup).ElementAt(1);
            int end = OperandEnd(lookup, source);

            yield return
            [
                Instruction(OpMad, 0),
                .. TempDestination(position, MaskXY),
                .. lookup.Skip(source).Take(end - source),
                .. Temp(firstTemp, Swizzle.XYZW),
                .. Temp(firstTemp + 1, Swizzle.XYZW),
            ];

            // The slice is set on its own, so it's right even when the position isn't a number
            yield return [Instruction(OpMov, 0), .. TempDestination(position, MaskZ), .. Temp(firstTemp + 1, Swizzle.ZZZZ)];

            uint[] result = [.. lookup.Take(source), .. Temp(position, Swizzle.XYZW), .. lookup.Skip(end)];
            SetArrayDimension(result);
            yield return result;
        }

        // Shader model 5 lookups say what kind of texture they read
        private static void SetArrayDimension(uint[] instruction)
        {
            if ((instruction[0] & ExtendedBit) == 0) return;

            for (int i = 1; i < instruction.Length; i++)
            {
                if ((instruction[i] & ExtendedTypeMask) == ExtendedResourceDimension) instruction[i] = (instruction[i] & ~(DimensionMask << ExtendedDimensionShift)) | (Texture2DArray << ExtendedDimensionShift);
                if ((instruction[i] & ExtendedBit) == 0) break;
            }
        }
    }
}
