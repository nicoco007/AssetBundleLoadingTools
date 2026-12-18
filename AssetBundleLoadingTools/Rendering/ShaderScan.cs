using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;

namespace AssetBundleLoadingTools.Rendering
{
    /// <summary>
    /// What a shader's compiled programs use, found before Unity creates the shader from them since it can free them after.
    /// </summary>
    internal sealed unsafe class ShaderScan
    {
        private const string DefaultGrabTextureName = "_GrabTexture";

        // What the shader reads, see LegacyLight, LegacyMainLightPass, and LegacyShadowPass
        private static readonly byte[][] lightNames = [.. new[] { "_LightColor0", "_WorldSpaceLightPos0", "unity_WorldToLight", "_LightTexture0", "_LightTextureB0", "glstate_lightmodel_ambient" }.Select(Encoding.ASCII.GetBytes)];
        private static readonly byte[] shadowMapName = Encoding.ASCII.GetBytes("_ShadowMapTexture");

        // In the signatures of programs made for single pass instanced rendering
        private static readonly byte[] sliceSemantic = Encoding.ASCII.GetBytes("SV_RenderTargetArrayIndex\0");

        private static readonly byte[] dxbcMagic = Encoding.ASCII.GetBytes("DXBC");
        private const int DxbcChecksumOffset = 4;
        private const int DxbcChecksumSize = 16;

        private ShaderScan()
        {
        }

        /// <summary>Whether all the compiled programs could be read. The rest is a guess for those that couldn't.</summary>
        public bool IsComplete { get; private set; }

        /// <summary>Whether a program supports single pass instanced rendering. Unity picks those when rendering in stereo.</summary>
        public bool SupportsStereoInstancing { get; private set; }

        /// <summary>Whether a program uses the lights of the built-in render pipeline.</summary>
        public bool ReadsLights { get; private set; }

        /// <summary>Whether a program receives the main light's shadows like in the built-in render pipeline.</summary>
        public bool ReadsShadowMap { get; private set; }

        /// <summary>Whether each subshader has a program that reads the texture of one of its GrabPasses. Those of the fallback shader aren't included.</summary>
        public bool[] ReadsGrabPass { get; private set; } = [];

        /// <summary>The programs that read GrabPass textures, by their checksum, and the names of those textures.</summary>
        public List<(Guid Checksum, string[] Textures)> GrabPrograms { get; } = [];

        /// <summary>
        /// Scans the shader's programs. This has to be done before Shader::AwakeFromLoad.
        /// </summary>
        /// <param name="shader">The native Shader.</param>
        /// <returns>What was found, or null if the shader was already created.</returns>
        public static ShaderScan? Scan(byte* shader)
        {
            if (new SerializedShader(shader).GetGrabPassTextures() is not { } grabPasses) return null;

            ShaderScan result = new();
            string[] grabTextures = [.. grabPasses.SelectMany(t => t).Select(t => t.Length > 0 ? t : DefaultGrabTextureName).Distinct()];
            byte[][] grabNames = [.. grabTextures.Select(Encoding.ASCII.GetBytes)];
            byte[][] grabSizeNames = [.. grabTextures.Select(t => Encoding.ASCII.GetBytes(t + "_TexelSize"))];
            HashSet<string> readTextures = [];

            result.IsComplete = new ShaderBinaryData(shader).ForEach(program =>
            {
                if (!result.SupportsStereoInstancing && program.IndexOf(sliceSemantic) >= 0) result.SupportsStereoInstancing = true;
                if (!result.ReadsLights && ContainsAnyName(program, lightNames)) result.ReadsLights = true;
                if (!result.ReadsShadowMap && ContainsName(program, shadowMapName)) result.ReadsShadowMap = true;

                List<string>? read = null;
                for (int i = 0; i < grabTextures.Length; i++)
                {
                    if (!ContainsName(program, grabNames[i]) && !ContainsName(program, grabSizeNames[i])) continue;
                    (read ??= []).Add(grabTextures[i]);
                    readTextures.Add(grabTextures[i]);
                }

                int dxbc = program.IndexOf(dxbcMagic);
                if (read != null && dxbc >= 0 && dxbc + DxbcChecksumOffset + DxbcChecksumSize <= program.Length)
                {
                    result.GrabPrograms.Add((GetChecksum(program.Slice(dxbc)), [.. read]));
                }
            });

            // Assume the worst for what couldn't be read
            result.ReadsGrabPass = [.. grabPasses.Select(p => p.Count > 0 && (!result.IsComplete || p.Any(t => readTextures.Contains(t.Length > 0 ? t : DefaultGrabTextureName))))];
            return result;
        }

        /// <summary>
        /// Gets the checksum of a DXBC container, which tells programs apart.
        /// </summary>
        public static Guid GetChecksum(ReadOnlySpan<byte> dxbc) => MemoryMarshal.Read<Guid>(dxbc.Slice(DxbcChecksumOffset, DxbcChecksumSize));

        private static bool ContainsAnyName(ReadOnlySpan<byte> program, byte[][] names)
        {
            foreach (byte[] name in names)
            {
                if (ContainsName(program, name)) return true;
            }

            return false;
        }

        /// <summary>
        /// Whether a program uses something with that name. Names are stored after their length, like Unity stores all strings.
        /// </summary>
        private static bool ContainsName(ReadOnlySpan<byte> program, byte[] name)
        {
            for (int start = 0; ;)
            {
                int index = program.Slice(start).IndexOf(name);
                if (index < 0) return false;

                index += start;
                if (index >= sizeof(int) && MemoryMarshal.Read<int>(program.Slice(index - sizeof(int))) == name.Length) return true;
                start = index + 1;
            }
        }
    }
}
