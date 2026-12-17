using System;
using System.Collections.Generic;
using System.IO;

namespace AssetBundleLoadingTools.Rendering.Dxbc
{
    /// <summary>
    /// Helpers to walk through the instructions of a compiled Direct3D 11 shader. See d3d11TokenizedProgramFormat.hpp in the Windows SDK for the format.
    /// </summary>
    internal static class DxbcInstructions
    {
        public const uint OperandTemp = 0;
        public const uint OperandInput = 1;
        public const uint OperandImmediate32 = 4;
        public const uint OperandImmediate64 = 5;
        public const uint OperandResource = 7;
        public const uint OperandConstantBuffer = 8;

        public const uint CustomData = 53;

        private const uint ExtendedBit = 1u << 31;

        /// <summary>
        /// Splits a program into instructions, including declarations.
        /// </summary>
        public static List<uint[]> Split(uint[] tokens)
        {
            List<uint[]> instructions = [];
            int length;

            // The first two tokens are the version and length
            for (int i = 2; i < tokens.Length; i += length)
            {
                length = (int)(Opcode(tokens[i]) == CustomData ? tokens[i + 1] : (tokens[i] >> 24) & 0x7F);
                if (length <= 0 || i + length > tokens.Length) throw new InvalidDataException("Invalid instruction in shader");

                uint[] instruction = new uint[length];
                Array.Copy(tokens, i, instruction, 0, length);
                instructions.Add(instruction);
            }

            return instructions;
        }

        public static uint Opcode(uint token) => token & 0x7FF;

        /// <summary>
        /// The first token of an instruction.
        /// </summary>
        public static uint Instruction(uint opcode, int length) => opcode | ((uint)length << 24);

        public static void SetLength(List<uint> instruction) => instruction[0] = (instruction[0] & ~(0x7Fu << 24)) | ((uint)instruction.Count << 24);

        public static bool IsDeclaration(uint opcode) => opcode is (>= 88 and <= 106) or (>= 143 and <= 162) or 206 or CustomData;

        public static uint OperandType(uint token) => (token >> 12) & 0xFF;

        /// <summary>
        /// The number of components and which ones are used.
        /// </summary>
        public static uint Components(uint token) => token & 0xFFF;

        public static int Dimensions(uint token) => (int)((token >> 20) & 3);

        public static uint Representation(uint token, int dimension) => (token >> (22 + (3 * dimension))) & 7;

        public static bool IsRelative(uint representation) => representation >= 2;

        public static int ImmediateTokens(uint representation) => representation switch
        {
            0 or 3 => 1,
            1 or 4 => 2,
            2 => 0,
            _ => throw new NotSupportedException("Unknown operand index in shader"),
        };

        /// <summary>
        /// Gets the position after the instruction or operand token and its extended tokens.
        /// </summary>
        public static int SkipExtended(uint[] tokens, int position)
        {
            while ((tokens[position] & ExtendedBit) != 0) position++;
            return position + 1;
        }

        public static int OperandEnd(uint[] tokens, int position)
        {
            uint token = tokens[position];
            int index = SkipExtended(tokens, position);
            int components = (token & 3) switch { 0 => 0, 1 => 1, 2 => 4, _ => throw new NotSupportedException("Unknown operand size in shader") };

            switch (OperandType(token))
            {
                case OperandImmediate32: return index + components;
                case OperandImmediate64: return index + (components * 2);
            }

            for (int dimension = 0; dimension < Dimensions(token); dimension++)
            {
                uint representation = Representation(token, dimension);
                index += ImmediateTokens(representation);
                if (IsRelative(representation)) index = OperandEnd(tokens, index);
            }

            return index;
        }

        /// <summary>
        /// Gets the positions of the operands of an instruction. Operands used as an index of another one aren't included.
        /// </summary>
        public static IEnumerable<int> Operands(uint[] instruction)
        {
            if (instruction.Length < 2) yield break;

            for (int i = SkipExtended(instruction, 0); i < instruction.Length; i = OperandEnd(instruction, i))
            {
                yield return i;
            }
        }

        /// <summary>
        /// Whether an operand is a row of a constant buffer that's known at compile time.
        /// </summary>
        public static bool IsConstant(uint[] instruction, int position, out uint slot, out uint row)
        {
            uint token = instruction[position];
            slot = row = 0;

            if (OperandType(token) != OperandConstantBuffer || Dimensions(token) != 2 || Representation(token, 0) != 0 || Representation(token, 1) != 0) return false;

            int index = SkipExtended(instruction, position);
            slot = instruction[index];
            row = instruction[index + 1];

            return true;
        }

        /// <summary>
        /// The same operand, but reading a temporary register instead.
        /// </summary>
        public static uint ToTemp(uint token) => (token & (ExtendedBit | 0xFFF)) | (1u << 20);
    }
}
