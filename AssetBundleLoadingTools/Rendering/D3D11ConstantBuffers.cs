using System;
using System.Runtime.InteropServices;

namespace AssetBundleLoadingTools.Rendering
{
    /// <summary>
    /// Owns the constant buffers that shaders changed by <see cref="LegacyShaderPatcher"/> use.
    /// </summary>
    internal static unsafe class D3D11ConstantBuffers
    {
        /// <summary>Stops using the constant buffer.</summary>
        public const int UnbindEvent = 0;

        /// <summary>Uses the constant buffer for everything drawn after this.</summary>
        public const int BindEvent = 1;

        /// <summary>Updates the constant buffer from the event's data.</summary>
        public const int UpdateEvent = 2;

        /// <summary>Updates the constant buffer for shadows from the event's data, and uses it for everything drawn after this.</summary>
        public const int SetShadowsEvent = 3;

        // Positions in the virtual function tables from d3d11.h
        private const int GetDeviceIndex = 3;
        private const int CreateBufferIndex = 3;
        private const int GetImmediateContextIndex = 40;
        private const int VSSetConstantBuffersIndex = 7;
        private const int PSSetConstantBuffersIndex = 16;
        private const int GSSetConstantBuffersIndex = 22;
        private const int UpdateSubresourceIndex = 48;
        private const int HSSetConstantBuffersIndex = 62;
        private const int DSSetConstantBuffersIndex = 66;

        private const uint BindConstantBuffer = 4;

        private static RenderEventDelegate? renderEvent; // Native code doesn't keep this alive

        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        private delegate int CreateBufferDelegate(IntPtr device, uint* description, IntPtr initialData, out IntPtr buffer);

        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        private delegate void GetObjectDelegate(IntPtr self, out IntPtr result);

        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        private delegate void SetConstantBuffersDelegate(IntPtr context, uint startSlot, uint count, IntPtr* buffers);

        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        private delegate void UpdateSubresourceDelegate(IntPtr context, IntPtr resource, uint subresource, IntPtr box, IntPtr data, uint rowPitch, uint depthPitch);

        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        private delegate void RenderEventDelegate(int eventId, IntPtr data);

        /// <summary>The callback for <see cref="UnityEngine.Rendering.CommandBuffer"/> plugin events.</summary>
        public static IntPtr RenderEvent { get; private set; }

        /// <param name="texture">Any ID3D11Resource, to get the device from.</param>
        public static void Create(IntPtr texture)
        {
            if (texture == IntPtr.Zero) throw new ArgumentException("Texture isn't loaded", nameof(texture));

            GetFunction<GetObjectDelegate>(GetFunctions(texture), GetDeviceIndex)(texture, out IntPtr device);
            GetFunction<GetObjectDelegate>(GetFunctions(device), GetImmediateContextIndex)(device, out IntPtr context);

            IntPtr constantBuffer = CreateConstantBuffer(device, StereoConstants.Size);
            IntPtr shadowConstantBuffer = CreateConstantBuffer(device, ShadowConstants.Size);

            IntPtr* contextFunctions = GetFunctions(context);
            UpdateSubresourceDelegate updateSubresource = GetFunction<UpdateSubresourceDelegate>(contextFunctions, UpdateSubresourceIndex);
            SetConstantBuffersDelegate setVertexBuffers = GetFunction<SetConstantBuffersDelegate>(contextFunctions, VSSetConstantBuffersIndex);
            SetConstantBuffersDelegate setGeometryBuffers = GetFunction<SetConstantBuffersDelegate>(contextFunctions, GSSetConstantBuffersIndex);
            SetConstantBuffersDelegate setHullBuffers = GetFunction<SetConstantBuffersDelegate>(contextFunctions, HSSetConstantBuffersIndex);
            SetConstantBuffersDelegate setDomainBuffers = GetFunction<SetConstantBuffersDelegate>(contextFunctions, DSSetConstantBuffersIndex);
            SetConstantBuffersDelegate setPixelBuffers = GetFunction<SetConstantBuffersDelegate>(contextFunctions, PSSetConstantBuffersIndex);

            renderEvent = (eventId, data) =>
            {
                if (eventId == UpdateEvent)
                {
                    updateSubresource(context, constantBuffer, 0, IntPtr.Zero, data, 0, 0);
                    return;
                }

                if (eventId == SetShadowsEvent)
                {
                    updateSubresource(context, shadowConstantBuffer, 0, IntPtr.Zero, data, 0, 0);
                    IntPtr shadowBuffer = shadowConstantBuffer;
                    setPixelBuffers(context, ShadowConstants.Slot, 1, &shadowBuffer);
                    return;
                }

                IntPtr buffer = eventId == BindEvent ? constantBuffer : IntPtr.Zero;
                setVertexBuffers(context, StereoConstants.Slot, 1, &buffer);
                setHullBuffers(context, StereoConstants.Slot, 1, &buffer);
                setDomainBuffers(context, StereoConstants.Slot, 1, &buffer);
                setGeometryBuffers(context, StereoConstants.Slot, 1, &buffer);
                setPixelBuffers(context, StereoConstants.Slot, 1, &buffer);
            };

            RenderEvent = Marshal.GetFunctionPointerForDelegate(renderEvent);
        }

        private static IntPtr CreateConstantBuffer(IntPtr device, uint size)
        {
            // D3D11_BUFFER_DESC
            uint* description = stackalloc uint[6] { size, 0, BindConstantBuffer, 0, 0, 0 };
            Marshal.ThrowExceptionForHR(GetFunction<CreateBufferDelegate>(GetFunctions(device), CreateBufferIndex)(device, description, IntPtr.Zero, out IntPtr buffer));

            return buffer;
        }

        private static IntPtr* GetFunctions(IntPtr comObject) => *(IntPtr**)comObject;

        private static T GetFunction<T>(IntPtr* functions, int index) where T : Delegate => Marshal.GetDelegateForFunctionPointer<T>(functions[index]);
    }
}
