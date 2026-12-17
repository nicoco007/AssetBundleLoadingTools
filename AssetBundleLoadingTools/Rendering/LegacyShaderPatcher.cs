using System;
using System.Collections.Generic;
using System.Linq;
using AssetBundleLoadingTools.Rendering.Dxbc;
using UnityEngine;
using static AssetBundleLoadingTools.Rendering.Dxbc.DxbcInstructions;

namespace AssetBundleLoadingTools.Rendering
{
    /// <summary>
    /// Edits compiled shaders made for the built-in render pipeline without single pass instanced stereo so they draw both eyes.
    /// The eye comes from the instance number, and the last shader before the pixel shader sends it to the matching slice of the render texture.
    /// Unity's per-eye constants are then read from our own constant buffer, see <see cref="StereoConstants"/>.
    /// </summary>
    /// <remarks>
    /// When our constant buffer isn't bound, all of it reads as 0 and patched shaders behave like the original ones.
    /// </remarks>
    internal static class LegacyShaderPatcher
    {
        // The highest register, shaders that already use it are left alone
        private const uint SliceRegister = 31;

        private const uint OpAnd = 1;
        private const uint OpEmit = 19;
        private const uint OpEmitThenCut = 20;
        private const uint OpIshl = 41;
        private const uint OpMov = 54;
        private const uint OpMovc = 55;
        private const uint OpRet = 62;
        private const uint OpUshr = 85;
        private const uint OpDclConstantBuffer = 89;
        private const uint OpDclOutputTopology = 92;
        private const uint OpDclMaxOutputVertexCount = 94;
        private const uint OpDclInput = 95;
        private const uint OpDclInputSgv = 96;
        private const uint OpDclInputSiv = 97;
        private const uint OpDclInputPsSiv = 100;
        private const uint OpDclOutput = 101;
        private const uint OpDclOutputSiv = 103;
        private const uint OpDclTemps = 104;
        private const uint OpHullControlPointPhase = 114;
        private const uint OpHullForkPhase = 115;
        private const uint OpHullJoinPhase = 116;
        private const uint OpEmitStream = 117;
        private const uint OpEmitThenCutStream = 119;
        private const uint OpDclInputControlPointCount = 147;

        private const uint DynamicallyIndexed = 1u << 11;
        private const uint ConstantInterpolation = 1u << 11;

        // Operands, which are followed by their indices
        private const uint TempWriteX = 0x00100012;
        private const uint TempWriteXYZW = 0x001000F2;
        private const uint TempX = 0x0010000A;
        private const uint InputDeclarationX = 0x00101012;
        private const uint InputX = 0x0010100A;
        private const uint VertexInputDeclarationX = 0x00201012;
        private const uint VertexInputX = 0x0020100A;
        private const uint ControlPointInputDeclarationX = 0x00219012;
        private const uint ControlPointInputX = 0x0021900A;
        private const uint OutputWriteX = 0x00102012;
        private const uint ConstantX = 0x0020800A;
        private const uint ConstantXXXX = 0x00208006;
        private const uint ConstantXYZW = 0x00208E46;
        private const uint ConstantXYZWRelativeRow = 0x06208E46;
        private const uint Immediate = 0x00004001;

        private const uint SystemValueArrayIndex = 4;
        private const uint SystemValueInstanceId = 8;
        private const uint ComponentTypeUInt = 1;
        private const string InstanceIdSemantic = "SV_InstanceID";
        private const string ArrayIndexSemantic = "SV_RenderTargetArrayIndex";

        // Lets a vertex shader choose the slice, which otherwise needs a geometry shader
        private const ulong FeatureArrayIndexFromAnyShader = 0x2000;

        private static readonly int eyeBufferName = Shader.PropertyToID("UnityStereoEyeIndex");
        private static readonly int stereoBufferName = Shader.PropertyToID("UnityStereoGlobals");
        private static readonly int shadowTextureName = Shader.PropertyToID("_ShadowMapTexture");

        // What's different for each eye: constant buffer, name, number of rows, and where it is in ours
        private static readonly (int Buffer, int Name, uint Rows, uint EyeRow)[] eyeConstants =
        [
            (Shader.PropertyToID("UnityPerFrame"), Shader.PropertyToID("glstate_matrix_projection"), 4, StereoConstants.ProjectionRow),
            (Shader.PropertyToID("UnityPerFrame"), Shader.PropertyToID("unity_MatrixV"), 4, StereoConstants.ViewRow),
            (Shader.PropertyToID("UnityPerFrame"), Shader.PropertyToID("unity_MatrixInvV"), 4, StereoConstants.InverseViewRow),
            (Shader.PropertyToID("UnityPerFrame"), Shader.PropertyToID("unity_MatrixVP"), 4, StereoConstants.ViewProjectionRow),
            (Shader.PropertyToID("UnityPerCamera"), Shader.PropertyToID("_WorldSpaceCameraPos"), 1, StereoConstants.PositionRow),
        ];

        // The same in shaders that support single pass instanced stereo but always use the left eye, because they don't have all of Unity's macros for it
        private static readonly (int Buffer, int Name, uint Rows, uint EyeRow)[] leftEyeConstants =
        [
            (Shader.PropertyToID("UnityStereoGlobals"), Shader.PropertyToID("unity_StereoMatrixP"), 4, StereoConstants.ProjectionRow),
            (Shader.PropertyToID("UnityStereoGlobals"), Shader.PropertyToID("unity_StereoMatrixV"), 4, StereoConstants.ViewRow),
            (Shader.PropertyToID("UnityStereoGlobals"), Shader.PropertyToID("unity_StereoMatrixInvV"), 4, StereoConstants.InverseViewRow),
            (Shader.PropertyToID("UnityStereoGlobals"), Shader.PropertyToID("unity_StereoMatrixVP"), 4, StereoConstants.ViewProjectionRow),
            (Shader.PropertyToID("UnityStereoGlobals"), Shader.PropertyToID("unity_StereoWorldSpaceCameraPos"), 1, StereoConstants.PositionRow),
        ];

        private enum ProgramType : uint
        {
            Pixel = 0,
            Vertex = 1,
            Geometry = 2,
            Hull = 3,
            Domain = 4,
        }

        /// <summary>
        /// Whether shaders should read the main light's shadows from the shadow map, see <see cref="LegacyShadowLookup"/>. Shaders that are already loaded don't change.
        /// </summary>
        public static bool PatchShadows { get; set; }

        /// <summary>
        /// Patches a shader if it needs to be.
        /// </summary>
        /// <param name="code">The whole compiled shader.</param>
        /// <param name="parameters">The names of what the shader uses.</param>
        /// <returns>The new code, or null if the original should be used.</returns>
        public static byte[]? Patch(byte[] code, GpuProgramParameters parameters)
        {
            // The new code gets a valid checksum, so a damaged shader would no longer be rejected by Direct3D
            if (!DxbcContainer.IsValid(code)) return null;

            DxbcContainer container = new(code);
            uint[] program = container.GetProgram();
            uint type = program[0] >> 16;
            if (type > (uint)ProgramType.Domain) return null;

            List<uint[]> instructions = Split(program);
            Analysis? analysis = Analyze(container, (ProgramType)type, instructions, parameters, LegacyGrabLookup.GetTextures(code));

            return analysis != null ? new Writer(container, program[0], instructions, analysis).Write() : null;
        }

        private static Analysis? Analyze(DxbcContainer container, ProgramType type, List<uint[]> instructions, GpuProgramParameters parameters, int[]? grabTextureNames)
        {
            // What goes between the shader that picks the slice and the pixel shader
            List<SignatureElement>? signature = container.GetSignature(type == ProgramType.Pixel ? "ISGN" : "OSGN");
            if (signature == null || signature.Any(e => e.Register == SliceRegister || e.Name.Equals(ArrayIndexSemantic, StringComparison.OrdinalIgnoreCase))) return null;

            Analysis result = new(type);
            bool alwaysPatch = false;

            if (type == ProgramType.Geometry)
            {
                // This has to pass on the eye even if it doesn't use it
                uint[]? input = instructions.Find(i => Opcode(i[0]) is OpDclInput or OpDclInputSiv);
                if (input == null) return null;
                result.VerticesPerPrimitive = input[2];
                alwaysPatch = true;
            }
            else if (type is ProgramType.Hull or ProgramType.Domain)
            {
                // Tessellation, these also have to pass it on. The number is part of the first token
                if (instructions.Find(i => Opcode(i[0]) == OpDclInputControlPointCount) is not { } count) return null;
                result.VerticesPerPrimitive = (count[0] >> 11) & 0x3F;
                alwaysPatch = true;
            }
            else if (type == ProgramType.Vertex)
            {
                // Even without anything that's different for each eye, each instance has to go to its slice, like when drawing over the whole screen or before a geometry shader
                // Some shaders find the eye on their own but don't choose the slice, so both eyes would be drawn in the first one
                result.FindsEye = instructions.Any(IsInstanceIdDeclaration) && parameters.GetConstantBufferSlot(stereoBufferName) != null && parameters.GetConstantBufferSlot(eyeBufferName) == null;
                alwaysPatch = result.FindsEye || !instructions.Any(IsInstanceIdDeclaration);
            }

            result.InstanceIdRegister = instructions.Find(IsInstanceIdDeclaration)?[2];

            // Old single pass stereo: a constant has the eye, which is used as an index in arrays that have both eyes
            result.EyeBuffer = parameters.GetConstantBufferSlot(eyeBufferName);
            if (result.EyeBuffer == null) FindEyeConstants(result, instructions, parameters);

            if (PatchShadows && type == ProgramType.Pixel && parameters.GetTextureSlot(shadowTextureName) is { } shadowTexture && !instructions.Any(i => Opcode(i[0]) == OpDclConstantBuffer && i[2] == ShadowConstants.Slot))
            {
                result.ShadowLookups = LegacyShadowLookup.Find(instructions, shadowTexture);
            }

            if (type == ProgramType.Pixel)
            {
                HashSet<uint> grabTextures = [.. (grabTextureNames ?? []).Select(parameters.GetTextureSlot).OfType<uint>()];
                HashSet<uint[]> grabLookups = grabTextures.Count > 0 ? LegacyGrabLookup.Find(instructions, grabTextures) : [];

                if (grabLookups.Count > 0 && LegacyGrabLookup.HasOtherUses(instructions, grabTextures, grabLookups))
                {
                    UnityPlayer.Errors.Enqueue("A shader reads a GrabPass texture in a way that isn't supported, so it was left unchanged");
                }
                else if (grabLookups.Count > 0)
                {
                    result.GrabLookups = grabLookups;
                    result.GrabTextures = grabTextures;
                }
            }

            return alwaysPatch || result.ShadowLookups.Count > 0 || result.GrabLookups.Count > 0 || result.EyeBuffer != null || result.EyeConstants.Count > 0 ? result : null;
        }

        /// <summary>
        /// Finds the constants to replace in shaders that don't support stereo at all.
        /// </summary>
        private static void FindEyeConstants(Analysis result, List<uint[]> instructions, GpuProgramParameters parameters)
        {
            Dictionary<(uint Slot, uint Row), uint> eyeRows = [];

            // A pixel shader can't tell if the vertex shader it's used with is one that gets patched
            foreach ((int buffer, int name, uint rows, uint eyeRow) in result.Type == ProgramType.Pixel || result.InstanceIdRegister != null ? eyeConstants : eyeConstants.Concat(leftEyeConstants))
            {
                if (parameters.GetConstantBufferSlot(buffer) is not { } slot || parameters.GetRow(buffer, name) is not { } firstRow) continue;
                for (uint i = 0; i < rows; i++) eyeRows[(slot, firstRow + i)] = eyeRow + i;
            }

            foreach (uint[] instruction in instructions)
            {
                if (IsDeclaration(Opcode(instruction[0]))) continue;

                foreach (int operand in Operands(instruction))
                {
                    if (IsConstant(instruction, operand, out uint slot, out uint row) && eyeRows.TryGetValue((slot, row), out uint eyeRow)) result.EyeConstants[(slot, row)] = eyeRow;
                }
            }
        }

        private static bool IsInstanceIdDeclaration(uint[] instruction) => Opcode(instruction[0]) == OpDclInputSgv && instruction[3] == SystemValueInstanceId;

        private class Analysis(ProgramType type)
        {
            public ProgramType Type { get; } = type;

            public uint VerticesPerPrimitive { get; set; }

            /// <summary>The register that already has the instance number, for shaders that support GPU instancing.</summary>
            public uint? InstanceIdRegister { get; set; }

            /// <summary>Whether the shader already gets the eye from the instance number.</summary>
            public bool FindsEye { get; set; }

            /// <summary>The slot of UnityStereoEyeIndex.</summary>
            public uint? EyeBuffer { get; set; }

            /// <summary>Constants that have to be replaced, and their row for an eye in <see cref="StereoConstants"/>.</summary>
            public Dictionary<(uint Slot, uint Row), uint> EyeConstants { get; } = [];

            /// <summary>The instructions that read the main light's shadow, and the input register they get the position from.</summary>
            public Dictionary<uint[], uint> ShadowLookups { get; set; } = [];

            /// <summary>The instructions that read the copy that replaces GrabPass.</summary>
            public HashSet<uint[]> GrabLookups { get; set; } = [];

            /// <summary>The slots of the GrabPass textures, which become arrays.</summary>
            public HashSet<uint> GrabTextures { get; set; } = [];
        }

        private class Writer
        {
            private readonly DxbcContainer container;
            private readonly Analysis analysis;
            private readonly List<uint[]> instructions;
            private readonly List<SignatureElement> inputs;
            private readonly List<SignatureElement> outputs;
            private readonly List<uint> result;
            private readonly uint instanceIdRegister;

            // Temporary registers
            private readonly uint eye;
            private readonly uint eyeOffset;
            private readonly uint instanceId;
            private readonly uint scratch;
            private readonly uint shadowTemps;
            private readonly uint grabTemps;
            private readonly uint temps;
            private readonly Dictionary<(uint Slot, uint Row), uint> eyeConstants = [];

            public Writer(DxbcContainer container, uint version, List<uint[]> instructions, Analysis analysis)
            {
                this.container = container;
                this.analysis = analysis;
                this.instructions = instructions;

                inputs = container.GetSignature("ISGN") ?? throw new NotSupportedException("No inputs in shader");
                outputs = container.GetSignature("OSGN") ?? throw new NotSupportedException("No outputs in shader");
                instanceIdRegister = analysis.InstanceIdRegister ?? inputs.Where(e => e.Register != uint.MaxValue).Select(e => e.Register + 1).DefaultIfEmpty(0u).Max();

                // Each phase of a hull shader has its own
                temps = instructions.Where(i => Opcode(i[0]) == OpDclTemps).Select(i => i[1]).DefaultIfEmpty(0u).Max();
                eye = temps++;
                eyeOffset = temps++;
                instanceId = temps++;
                scratch = temps++;
                foreach ((uint, uint) constant in analysis.EyeConstants.Keys) eyeConstants[constant] = temps++;

                if (analysis.ShadowLookups.Count > 0)
                {
                    shadowTemps = temps;
                    temps += LegacyShadowLookup.Temps;
                }

                if (analysis.GrabLookups.Count > 0)
                {
                    grabTemps = temps;
                    temps += LegacyGrabLookup.Temps;
                }

                // Vertex and pixel shaders become shader model 5. The second token is the length
                result = [analysis.Type is ProgramType.Vertex or ProgramType.Pixel ? (version & ~0xFFu) | 0x50 : version, 0];
            }

            public byte[] Write()
            {
                WriteSignatures();

                bool inDeclarations = true;
                uint? phase = null;

                foreach (uint[] instruction in instructions)
                {
                    uint opcode = Opcode(instruction[0]);
                    if (opcode == OpDclTemps) continue;

                    if (analysis.Type == ProgramType.Geometry)
                    {
                        if (opcode == OpDclOutputTopology) Add(Instruction(OpDclInput, 4), VertexInputDeclarationX, analysis.VerticesPerPrimitive, SliceRegister);
                        if (opcode == OpDclMaxOutputVertexCount) Add(Instruction(OpDclOutputSiv, 4), OutputWriteX, SliceRegister, SystemValueArrayIndex);
                    }

                    if (opcode is OpHullControlPointPhase or OpHullForkPhase or OpHullJoinPhase)
                    {
                        // Each phase is like a separate shader, but they share their constant buffers
                        if (phase == null) WriteConstantBufferDeclarations();
                        phase = opcode;
                        inDeclarations = true;
                        result.AddRange(instruction);
                        continue;
                    }

                    if (inDeclarations && !IsDeclaration(opcode) && (analysis.Type != ProgramType.Hull || phase != null))
                    {
                        inDeclarations = false;
                        if (phase == null) WriteConstantBufferDeclarations();
                        WriteDeclarations(phase);
                        WriteEye(phase);
                        WriteConstants();
                        if (analysis.GrabLookups.Count > 0) LegacyGrabLookup.WriteSetup(result, eyeOffset, grabTemps);
                    }

                    if (inDeclarations || opcode == CustomData)
                    {
                        result.AddRange(LegacyGrabLookup.ConvertDeclaration(instruction, analysis.GrabTextures) ?? instruction);
                        continue;
                    }

                    bool finishesVertex = analysis.Type switch
                    {
                        ProgramType.Vertex or ProgramType.Domain => opcode == OpRet,
                        ProgramType.Hull => opcode == OpRet && phase == OpHullControlPointPhase,
                        ProgramType.Geometry => opcode is OpEmit or OpEmitThenCut or OpEmitStream or OpEmitThenCutStream,
                        _ => false,
                    };

                    if (analysis.ShadowLookups.TryGetValue(instruction, out uint input))
                    {
                        LegacyShadowLookup.Write(result, instruction, input, eye, shadowTemps);
                        continue;
                    }

                    if (analysis.GrabLookups.Contains(instruction))
                    {
                        foreach (uint[] replacement in LegacyGrabLookup.Write(instruction, grabTemps)) WriteInstruction(replacement);
                        continue;
                    }

                    if (finishesVertex) Add(Instruction(OpMov, 5), OutputWriteX, SliceRegister, TempX, eye);

                    WriteInstruction(instruction);
                }

                result[1] = (uint)result.Count;
                container.SetProgram(result.ToArray());
                container.SetFeatures(analysis.Type is ProgramType.Vertex or ProgramType.Domain ? FeatureArrayIndexFromAnyShader : 0);

                return container.ToArray();
            }

            private void Add(params uint[] tokens) => result.AddRange(tokens);

            private void WriteSignatures()
            {
                if (analysis.Type != ProgramType.Vertex)
                {
                    // Direct3D needs elements that don't have a register, like SV_PrimitiveID in geometry shaders, to be last
                    int index = inputs.FindIndex(e => e.Register == uint.MaxValue);
                    inputs.Insert(index < 0 ? inputs.Count : index, new SignatureElement(ArrayIndexSemantic, 0, SystemValueArrayIndex, ComponentTypeUInt, SliceRegister, 0x0101));
                }
                else if (analysis.InstanceIdRegister == null)
                {
                    inputs.Add(new SignatureElement(InstanceIdSemantic, 0, SystemValueInstanceId, ComponentTypeUInt, instanceIdRegister, 0x0101));
                }

                if (analysis.Type != ProgramType.Pixel)
                {
                    outputs.Add(new SignatureElement(ArrayIndexSemantic, 0, SystemValueArrayIndex, ComponentTypeUInt, SliceRegister, 0x0E01));
                }

                container.SetSignature("ISGN", inputs);
                container.SetSignature("OSGN", outputs);
            }

            private void WriteConstantBufferDeclarations()
            {
                Add(Instruction(OpDclConstantBuffer, 4) | DynamicallyIndexed, ConstantXYZW, StereoConstants.Slot, StereoConstants.Rows);
                if (analysis.ShadowLookups.Count > 0) Add(Instruction(OpDclConstantBuffer, 4) | DynamicallyIndexed, ConstantXYZW, ShadowConstants.Slot, ShadowConstants.Rows);
            }

            private void WriteDeclarations(uint? phase)
            {
                if (analysis.Type == ProgramType.Vertex)
                {
                    if (analysis.InstanceIdRegister == null) Add(Instruction(OpDclInputSgv, 4), InputDeclarationX, instanceIdRegister, SystemValueInstanceId);
                    Add(Instruction(OpDclOutputSiv, 4), OutputWriteX, SliceRegister, SystemValueArrayIndex);
                }
                else if (analysis.Type == ProgramType.Pixel)
                {
                    Add(Instruction(OpDclInputPsSiv, 4) | ConstantInterpolation, InputDeclarationX, SliceRegister, SystemValueArrayIndex);
                }
                else if (analysis.Type is ProgramType.Hull or ProgramType.Domain)
                {
                    Add(Instruction(OpDclInput, 4), phase == OpHullControlPointPhase ? VertexInputDeclarationX : ControlPointInputDeclarationX, analysis.VerticesPerPrimitive, SliceRegister);
                    if (analysis.Type == ProgramType.Domain) Add(Instruction(OpDclOutputSiv, 4), OutputWriteX, SliceRegister, SystemValueArrayIndex);

                    // Hull shaders without this phase copy all their inputs
                    if (phase == OpHullControlPointPhase) Add(Instruction(OpDclOutput, 3), OutputWriteX, SliceRegister);
                }

                Add(Instruction(OpDclTemps, 2), temps);
            }

            private void WriteEye(uint? phase)
            {
                // The flag has all bits set when stereo is on, so this always gives 0 when it's off
                switch (analysis.Type)
                {
                    case ProgramType.Vertex:
                        // eye = SV_InstanceID & flag & 1
                        Add(Instruction(OpAnd, 8), TempWriteX, scratch, InputX, instanceIdRegister, ConstantX, StereoConstants.Slot, StereoConstants.FlagRow);
                        Add(Instruction(OpAnd, 7), TempWriteX, eye, TempX, scratch, Immediate, 1);

                        // Each instance is drawn twice: instanceId = flag ? SV_InstanceID >> 1 : SV_InstanceID
                        Add(Instruction(OpUshr, 7), TempWriteX, scratch, InputX, instanceIdRegister, Immediate, 1);
                        Add(Instruction(OpMovc, 10), TempWriteX, instanceId, ConstantX, StereoConstants.Slot, StereoConstants.FlagRow, TempX, scratch, InputX, instanceIdRegister);
                        break;

                    case ProgramType.Geometry:
                        Add(Instruction(OpAnd, 9), TempWriteX, eye, VertexInputX, 0, SliceRegister, ConstantX, StereoConstants.Slot, StereoConstants.FlagRow);
                        break;

                    case ProgramType.Hull:
                    case ProgramType.Domain:
                        Add(Instruction(OpAnd, 9), TempWriteX, eye, phase == OpHullControlPointPhase ? VertexInputX : ControlPointInputX, 0, SliceRegister, ConstantX, StereoConstants.Slot, StereoConstants.FlagRow);
                        break;

                    case ProgramType.Pixel:
                        Add(Instruction(OpAnd, 8), TempWriteX, eye, InputX, SliceRegister, ConstantX, StereoConstants.Slot, StereoConstants.FlagRow);
                        break;
                }

                // eyeOffset = eye * rows per eye
                Add(Instruction(OpIshl, 7), TempWriteX, eyeOffset, TempX, eye, Immediate, StereoConstants.RowsPerEyeShift);
            }

            private void WriteConstants()
            {
                foreach (KeyValuePair<(uint Slot, uint Row), uint> constant in eyeConstants)
                {
                    // temp = flag ? ours[eyeOffset + row] : original[row]
                    Add(
                        Instruction(OpMovc, 14), TempWriteXYZW, constant.Value,
                        ConstantXXXX, StereoConstants.Slot, StereoConstants.FlagRow,
                        ConstantXYZWRelativeRow, StereoConstants.Slot, StereoConstants.EyesRow + analysis.EyeConstants[constant.Key], TempX, eyeOffset,
                        ConstantXYZW, constant.Key.Slot, constant.Key.Row);
                }
            }

            private void WriteInstruction(uint[] instruction)
            {
                int operands = instruction.Length < 2 ? instruction.Length : SkipExtended(instruction, 0);
                List<uint> patched = new(instruction.Length);
                patched.AddRange(instruction.Take(operands));
                for (int i = operands; i < instruction.Length;) i = CopyOperand(instruction, i, patched);
                SetLength(patched);
                result.AddRange(patched);
            }

            private int CopyOperand(uint[] instruction, int position, List<uint> destination)
            {
                uint token = instruction[position];
                int end = OperandEnd(instruction, position);
                int index = SkipExtended(instruction, position);

                if (GetReplacement(instruction, position) is { } register)
                {
                    // The same components and modifiers, but from a temporary register
                    destination.Add(ToTemp(token));
                    destination.AddRange(instruction.Skip(position + 1).Take(index - position - 1));
                    destination.Add(register);
                    return end;
                }

                if (OperandType(token) is OperandImmediate32 or OperandImmediate64)
                {
                    destination.AddRange(instruction.Skip(position).Take(end - position));
                    return end;
                }

                destination.AddRange(instruction.Skip(position).Take(index - position));

                for (int dimension = 0; dimension < Dimensions(token); dimension++)
                {
                    uint representation = Representation(token, dimension);
                    for (int i = ImmediateTokens(representation); i > 0; i--) destination.Add(instruction[index++]);

                    // The index is an operand itself
                    if (IsRelative(representation)) index = CopyOperand(instruction, index, destination);
                }

                return end;
            }

            private uint? GetReplacement(uint[] instruction, int position)
            {
                uint token = instruction[position];

                if (IsConstant(instruction, position, out uint slot, out uint row))
                {
                    if (slot == analysis.EyeBuffer && row == 0) return eye;
                    if (eyeConstants.TryGetValue((slot, row), out uint eyeConstant)) return eyeConstant;
                }
                else if (analysis.Type == ProgramType.Vertex && !analysis.FindsEye && OperandType(token) == OperandInput && Dimensions(token) == 1 && Representation(token, 0) == 0 && instruction[SkipExtended(instruction, position)] == instanceIdRegister)
                {
                    return instanceId;
                }

                return null;
            }
        }
    }
}
