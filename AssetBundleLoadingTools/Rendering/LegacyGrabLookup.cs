using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using static AssetBundleLoadingTools.Rendering.Dxbc.DxbcInstructions;
using static AssetBundleLoadingTools.Rendering.Dxbc.DxbcOperands;

namespace AssetBundleLoadingTools.Rendering
{
    /// <summary>
    /// Makes shaders read their own eye from the copy that replaces GrabPass, which has both eyes side by side in stereo. Shaders made for the old
    /// single pass stereo did that with unity_StereoScaleOffset, but it also applies to everything else they put on the screen, so it stays at a
    /// whole eye. See <see cref="LegacyGrabPass"/>.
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
        /// Writes the code that gets the eye's scale and offset, which keep positions as they are when stereo is off.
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
                .. Immediate(One, One, One, One),
            ];
            result.Add(Instruction(OpMovc, scale.Length + 1));
            result.AddRange(scale);

            // All of it is 0 when stereo is off
            uint[] offset = [.. TempDestination(firstTemp + 1, MaskXYZW), .. ConstantAt(StereoConstants.Slot, StereoConstants.EyesRow + StereoConstants.GrabOffsetRow, eyeOffset, X)];
            result.Add(Instruction(OpMov, offset.Length + 1));
            result.AddRange(offset);
        }

        /// <summary>
        /// Gets the instructions that replace a lookup: one that moves the position to the eye, then the lookup itself.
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
                .. TempDestination(position, MaskXYZW),
                .. lookup.Skip(source).Take(end - source),
                .. Temp(firstTemp, Swizzle.XYZW),
                .. Temp(firstTemp + 1, Swizzle.XYZW),
            ];

            yield return [.. lookup.Take(source), .. Temp(position, Swizzle.XYZW), .. lookup.Skip(end)];
        }
    }
}
