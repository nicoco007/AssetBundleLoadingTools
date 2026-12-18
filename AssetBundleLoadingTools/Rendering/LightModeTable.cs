using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using AssetBundleLoadingTools.Models.Shaders;
using MonoMod.RuntimeDetour;
using UnityEngine;
using UnityEngine.Rendering;

namespace AssetBundleLoadingTools.Rendering
{
    /// <summary>
    /// Makes it possible to draw all the passes of a shader in scriptable render pipelines. By default, Unity only draws the first pass with each
    /// LightMode, even if it's a GrabPass, which can't be drawn and logs an error every time. This skips GrabPasses and gives the other passes their own
    /// LightModes, see <see cref="LightModeGroup"/>. Also finds the textures that GrabPasses write to. Many shaders have GrabPasses that nothing reads,
    /// those are drawn like shaders without one. Finally, it finds what each shader needs, see <see cref="LoadedShaders"/>.
    /// </summary>
    /// <remarks>
    /// Each subshader has a table with the pass to draw for each LightMode, which is only filled when the shader is loaded. There's no API for it so this
    /// changes it in memory right after. See Shader::AwakeFromLoad, ShaderLab::SubShader::UpdateLightModeToPassIndexTable, and GrabPasses::Add. Whether
    /// GrabPasses are used has to be found before, while the shader still has its compiled programs.
    /// </remarks>
    internal static unsafe class LightModeTable
    {
        // In UnityPlayer.dll
        private static readonly int AwakeFromLoadOffset = UnityPlayer.Select(0x137CDE0, 0x2261610);
        private static readonly int GrowOffset = UnityPlayer.Select(0x2019B0, 0x349A30); // core::vector<short>::grow
        private static readonly int GetNameOffset = UnityPlayer.Select(0x653F90, 0xD55620); // ShaderLab::FastPropertyName::GetName

        // Shader
        private static readonly int ShaderDataOffset = UnityPlayer.Select(0x28, 0x38);

        // ShaderLab::IntShader
        private const int SubshadersOffset = 0x0;
        private const int SubshaderCountOffset = 0x10;

        // ShaderLab::SubShader
        private const int PassesOffset = 0x80;
        private const int PassStride = 0x10 / 8;
        private const int TableLightModesOffset = 0xA0;
        private const int TableSizeOffset = 0xB0;
        private const int TablePassesOffset = 0xC0;
        private const int PassCountOffset = 0xE0;

        // ShaderLab::Pass
        private const int PassTypeOffset = 0x510;
        private const int GrabPassType = 2;
        private const int TagsOffset = 0x520;
        private const int TagCountOffset = 0x530;
        private const int TextureNameOffset = 0x548;
        private const int NoTextureName = -1;

        // core::vector
        private const int VectorSizeOffset = 0x10;
        private const int VectorCapacityOffset = 0x18; // Times 2, the lowest bit is a flag

        // Never matches since LightModes are positive
        private const short NoLightMode = -1;

        private static readonly int lightModeTag = new ShaderTagId("LightMode").m_Id;
        private static readonly int defaultLightMode = new ShaderTagId("SRPDefaultUnlit").m_Id; // Of passes that don't have one

        // Shaders can use any name, this is the one for those that don't
        private static readonly int defaultTextureName = Shader.PropertyToID("_GrabTexture");

        // Replaced rather than changed, since shaders can be loaded on other threads
        private static volatile Dictionary<int, int> textureNames = [];

        private static readonly HashSet<int> legacyLightModes = [.. new[] { "Always", "ForwardBase", "ForwardAdd", "Vertex" }.Select(l => new ShaderTagId(l).m_Id)];
        private static readonly int shadowCasterLightMode = new ShaderTagId("ShadowCaster").m_Id;

        private static NativeHook? hook;
        private static bool editShaders;
        private static delegate* unmanaged[Cdecl]<byte*, void> grow;
        private static delegate* unmanaged[Cdecl]<int*, IntPtr> getName;

        private delegate void AwakeFromLoadDelegate(byte* shader, int mode);

        private delegate void AwakeFromLoadHook(AwakeFromLoadDelegate original, byte* shader, int mode);

        /// <summary>The names of the textures that shaders expect from their GrabPasses, with the names of their sizes.</summary>
        public static IReadOnlyDictionary<int, int> TextureNames => textureNames;

        /// <summary>The LightModes of passes that URP has to draw. Those that don't have one are SRPDefaultUnlit.</summary>
        public static LightModeGroup Forward { get; } = new("Legacy Forward", 4, "SRPDefaultUnlit", "Always", "ForwardBase", "Vertex");

        /// <summary>The LightModes of passes that are drawn for each additional light.</summary>
        public static LightModeGroup ForwardAdd { get; } = new("Legacy ForwardAdd", 3, "ForwardAdd");

        /// <summary>
        /// Starts watching shaders being loaded.
        /// </summary>
        /// <param name="editShaders">Whether to change shaders, or only find what they need, see <see cref="LoadedShaders"/>.</param>
        public static void Install(bool editShaders)
        {
            grow = (delegate* unmanaged[Cdecl]<byte*, void>)UnityPlayer.GetAddress(GrowOffset);
            getName = (delegate* unmanaged[Cdecl]<int*, IntPtr>)UnityPlayer.GetAddress(GetNameOffset);

            ShaderBinaryData.Install();
            AddTextureName(defaultTextureName);

            LightModeTable.editShaders = editShaders;
            hook = UnityPlayer.Hook(AwakeFromLoadOffset, (AwakeFromLoadHook)AwakeFromLoad);
        }

        public static void Uninstall()
        {
            hook?.Dispose();
            hook = null;
        }

        private static void AwakeFromLoad(AwakeFromLoadDelegate original, byte* shader, int mode)
        {
            // This is called by native code, so nothing can be thrown from here
            ShaderScan? scan = null;
            try
            {
                scan = ShaderScan.Scan(shader);
            }
            catch (Exception ex)
            {
                UnityPlayer.Errors.Enqueue($"Failed to scan the programs of a shader: {ex}");
            }

            original(shader, mode);

            try
            {
                UpdateShader(shader, scan);
            }
            catch (Exception ex)
            {
                UnityPlayer.Errors.Enqueue($"Failed to update the LightModes of a shader: {ex}");
            }
        }

        /// <param name="shader">The native Shader.</param>
        /// <param name="scan">What its programs use. What's missing is assumed to be needed.</param>
        private static void UpdateShader(byte* shader, ShaderScan? scan)
        {
            byte* data = *(byte**)(shader + ShaderDataOffset);
            if (data == null) return;

            byte** subshaders = *(byte***)(data + SubshadersOffset);
            long subshaderCount = *(long*)(data + SubshaderCountOffset);
            Requirements requirements = default;

            // The subshaders of the fallback shader are after the shader's own. Those are only used to cast shadows, and were checked when it was loaded
            int ownCount = scan?.ReadsGrabPass.Length ?? (int)subshaderCount;
            for (int i = 0; i < subshaderCount; i++) UpdateSubshader(subshaders[i], i >= ownCount || scan == null || scan.ReadsGrabPass[i], i >= ownCount, ref requirements);

            // Programs that don't support single pass instanced rendering are only drawn in one eye
            bool isLegacy = requirements.HasLegacyPasses || scan == null || !scan.SupportsStereoInstancing;
            LegacyShaderFeatures required = LegacyShaderFeatures.None;

            if (isLegacy)
            {
                required |= LegacyShaderFeatures.LegacyShaderSupport;
                if (requirements.UsesGrabPass) required |= LegacyShaderFeatures.GrabPass;
                if (requirements.HasForwardAdd || scan == null || !scan.IsComplete || scan.ReadsLights) required |= LegacyShaderFeatures.Lighting;
                if (requirements.HasShadowCaster || scan == null || !scan.IsComplete || scan.ReadsShadowMap) required |= LegacyShaderFeatures.Shadows | LegacyShaderFeatures.Lighting;
            }

            LoadedShaders.Set((IntPtr)shader, required, editShaders && isLegacy);

            if (editShaders && scan != null)
            {
                foreach ((Guid checksum, string[] textures) in scan.GrabPrograms) LegacyGrabLookup.AddProgram(checksum, [.. textures.Select(Shader.PropertyToID)]);
            }
        }

        private static void UpdateSubshader(byte* subshader, bool readsGrabPass, bool isFallback, ref Requirements requirements)
        {
            byte** passes = *(byte***)(subshader + PassesOffset);
            int passCount = *(int*)(subshader + PassCountOffset);
            List<int> grabTextures = [];

            for (int i = 0; i < passCount; i++)
            {
                if (IsGrabPass(passes, i))
                {
                    int textureName = *(int*)(GetPass(passes, i) + TextureNameOffset);
                    grabTextures.Add(textureName != NoTextureName ? textureName : defaultTextureName);
                    continue;
                }

                // URP only draws the first pass with each LightMode, and doesn't know those of the built-in render pipeline
                int lightMode = GetLightMode(passes, i);
                if (lightMode == shadowCasterLightMode) requirements.HasShadowCaster = true;
                if (isFallback) continue;
                if (legacyLightModes.Contains(lightMode) || IsRepeated(passes, i, lightMode)) requirements.HasLegacyPasses = true;
                if (ForwardAdd.Contains(lightMode)) requirements.HasForwardAdd = true;
            }

            bool usesGrabPass = grabTextures.Count > 0 && readsGrabPass;
            if (!isFallback && grabTextures.Count > 0) requirements.HasLegacyPasses = true;
            if (!isFallback && usesGrabPass) requirements.UsesGrabPass = true;
            if (!editShaders) return;

            if (usesGrabPass)
            {
                grabTextures.ForEach(AddTextureName);
                AddGrabReaders(passes, passCount);
            }

            // The GrabPasses themselves are never drawn
            if (grabTextures.Count > 0) RemoveLightModes(subshader, passes, usesGrabPass);

            AddLightModes(subshader, passes, passCount, Forward, usesGrabPass);
            AddLightModes(subshader, passes, passCount, ForwardAdd, usesGrabPass);
        }

        /// <summary>
        /// Remembers the passes that can read GrabPass textures, with the GrabPasses right before each, whose copies <see cref="LegacyGrabCopy"/> makes before it.
        /// </summary>
        private static void AddGrabReaders(byte** passes, int passCount)
        {
            List<GrabPassCopy> copies = [];

            for (int i = 0; i < passCount; i++)
            {
                if (IsGrabPass(passes, i))
                {
                    int textureName = *(int*)(GetPass(passes, i) + TextureNameOffset);
                    copies.Add(textureName != NoTextureName ? new GrabPassCopy(textureName, true) : new GrabPassCopy(defaultTextureName, false));
                    continue;
                }

                LegacyGrabCopy.AddPass((IntPtr)GetPass(passes, i), [.. copies]);
                copies.Clear();
            }
        }

        private static void AddTextureName(int name)
        {
            if (textureNames.ContainsKey(name)) return;
            textureNames = new Dictionary<int, int>(textureNames) { [name] = Shader.PropertyToID(GetName(name) + "_TexelSize") };
        }

        private static string GetName(int name) => Marshal.PtrToStringAnsi(getName(&name));

        /// <summary>
        /// Removes any GrabPass, and the LightModes that <see cref="AddLightModes"/> replaces for shaders that use one.
        /// </summary>
        private static void RemoveLightModes(byte* subshader, byte** passes, bool usesGrabPass)
        {
            short* tableLightModes = *(short**)(subshader + TableLightModesOffset);
            short* tablePasses = *(short**)(subshader + TablePassesOffset);
            long tableSize = *(long*)(subshader + TableSizeOffset);

            for (long i = 0; i < tableSize; i++)
            {
                int lightMode = tableLightModes[i];
                if ((usesGrabPass && (Forward.Contains(lightMode) || ForwardAdd.Contains(lightMode))) || (tablePasses[i] >= 0 && IsGrabPass(passes, tablePasses[i]))) tableLightModes[i] = NoLightMode;
            }
        }

        private static void AddLightModes(byte* subshader, byte** passes, int passCount, LightModeGroup group, bool usesGrabPass)
        {
            IReadOnlyList<ShaderTagId> lightModes = usesGrabPass ? group.GrabPass : group.Repeated;
            int count = 0;

            for (int i = 0; i < passCount && count < lightModes.Count; i++)
            {
                if (IsGrabPass(passes, i)) continue;

                int lightMode = GetLightMode(passes, i);
                if (!group.Contains(lightMode) || (!usesGrabPass && !IsRepeated(passes, i, lightMode))) continue;

                Add(subshader + TableLightModesOffset, lightModes[count++].m_Id);
                Add(subshader + TablePassesOffset, i);
            }
        }

        private static bool IsRepeated(byte** passes, int pass, int lightMode)
        {
            for (int i = 0; i < pass; i++)
            {
                if (GetLightMode(passes, i) == lightMode) return true;
            }

            return false;
        }

        private static void Add(byte* vector, int value)
        {
            long size = *(long*)(vector + VectorSizeOffset);
            if (size + 1 > *(long*)(vector + VectorCapacityOffset) >> 1) grow(vector);

            (*(short**)vector)[size] = (short)value;
            *(long*)(vector + VectorSizeOffset) = size + 1;
        }

        private static int GetLightMode(byte** passes, int pass)
        {
            // Pairs of names and values
            int* tags = *(int**)(GetPass(passes, pass) + TagsOffset);
            long count = *(long*)(GetPass(passes, pass) + TagCountOffset);

            for (long i = 0; i < count; i++)
            {
                if (tags[i * 2] == lightModeTag) return tags[(i * 2) + 1];
            }

            return defaultLightMode;
        }

        private static bool IsGrabPass(byte** passes, int pass) => *(int*)(GetPass(passes, pass) + PassTypeOffset) == GrabPassType;

        private static byte* GetPass(byte** passes, int pass) => passes[pass * PassStride];

        /// <summary>
        /// What the subshaders of a shader have.
        /// </summary>
        private struct Requirements
        {
            public bool HasLegacyPasses;
            public bool UsesGrabPass;
            public bool HasForwardAdd;
            public bool HasShadowCaster;
        }
    }
}
