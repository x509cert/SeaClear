using System.Runtime.InteropServices;
using System.IO;
using DiveClear.Core;

namespace DiveClear.App;

internal sealed class DirectXColorProcessor : IExportGpuProcessor
{
    [StructLayout(LayoutKind.Sequential)]
    private struct BufferDescription
    {
        public uint Size, Usage, BindFlags, CpuAccess, MiscFlags, Stride;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MappedData
    {
        public nint Data;
        public uint RowPitch, DepthPitch;
    }

    [DllImport("d3d11.dll")]
    private static extern int D3D11CreateDevice(nint adapter, uint type, nint software, uint flags,
        uint[] levels, uint count, uint sdkVersion, out nint device, out uint level, out nint context);
    [DllImport("d3dcompiler_47.dll")]
    private static extern int D3DCompile(byte[] source, nuint length, string? name, nint defines, nint include,
        [MarshalAs(UnmanagedType.LPStr)] string entry, [MarshalAs(UnmanagedType.LPStr)] string target,
        uint flags, uint flags2, out nint code, out nint errors);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int CreateBuffer(nint self, ref BufferDescription description, nint data, out nint buffer);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int CreateView(nint self, nint resource, nint description, out nint view);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int CreateShader(nint self, nint code, nuint length, nint linkage, out nint shader);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int CheckFeature(nint self, uint feature, nint data, uint length);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate nint BlobPointer(nint self);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate nuint BlobSize(nint self);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate void SetResources(nint self, uint start, uint count, [In] nint[] resources);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate void SetUnordered(nint self, uint start, uint count, [In] nint[] resources, nint initialCounts);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate void SetShader(nint self, nint shader, nint instances, uint count);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate void Dispatch(nint self, uint x, uint y, uint z);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate void Update(nint self, nint resource, uint subresource, nint box, nint source, uint rowPitch, uint depthPitch);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate void Copy(nint self, nint destination, nint source);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int Map(nint self, nint resource, uint subresource, uint type, uint flags, out MappedData mapped);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate void Unmap(nint self, nint resource, uint subresource);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate void Clear(nint self);

    private static readonly Lazy<byte[]> ShaderCode = new(CompileShader);
    private readonly List<nint> owned = new(16);
    private readonly int width, height, bytes;
    private readonly CorrectionSettings settings;
    private CorrectionSettings uploadedSettings;
    private double[] uploadedConstants = [];
    private nint device, context, input, parameters, output, staging;
    private bool disposed;

    // Slots follow the ID3D11Device and ID3D11DeviceContext COM vtables.
    private static T Method<T>(nint value, int slot) where T : Delegate
        => Marshal.GetDelegateForFunctionPointer<T>(Marshal.ReadIntPtr(Marshal.ReadIntPtr(value), slot * nint.Size));

    private nint Own(nint value)
    {
        if (value != 0)
            owned.Add(value);
        return value;
    }

    internal DirectXColorProcessor(int width, int height, CorrectionSettings settings)
    {
        settings.Validate();
        if (width <= 0 || height <= 0 || (long)width * height * 4 > int.MaxValue)
            throw new ArgumentOutOfRangeException(nameof(width));
        this.width = width;
        this.height = height;
        this.settings = uploadedSettings = settings;
        bytes = checked(width * height * 4);
        try
        {
            int hr = D3D11CreateDevice(0, 1, 0, 0, [0xb100, 0xb000], 2, 7, out device, out _, out context);
            Own(device);
            Own(context);
            Marshal.ThrowExceptionForHR(hr);
            RequireDoublePrecision();
            var code = GCHandle.Alloc(ShaderCode.Value, GCHandleType.Pinned);
            nint shader;
            try
            {
                hr = Method<CreateShader>(device, 18)(device,
                    code.AddrOfPinnedObject(), (nuint)ShaderCode.Value.Length, 0, out shader);
                Own(shader);
                Marshal.ThrowExceptionForHR(hr);
            }
            finally { code.Free(); }
            input = MakeBuffer(bytes, 4, 8);
            uploadedConstants = ColorProcessor.CreateExportConstants(settings);
            parameters = MakeBuffer(uploadedConstants.Length * sizeof(double), 8, 8);
            Upload(parameters, uploadedConstants);
            uint[] table = new uint[SrgbEncoding.LookupTable.Length];
            for (int i = 0; i < table.Length; i++)
                table[i] = SrgbEncoding.LookupTable[i];
            nint encoding = MakeBuffer(table.Length * sizeof(uint), 4, 8);
            Upload(encoding, table);
            nint[] views = [MakeView(input, 7), MakeView(parameters, 7), MakeView(encoding, 7)];
            output = MakeBuffer(bytes, 4, 128);
            nint outputView = MakeView(output, 8);
            staging = MakeBuffer(bytes, 0, 0, staging: true);
            Method<SetResources>(context, 67)(context, 0, (uint)views.Length, views);
            Method<SetUnordered>(context, 68)(context, 0, 1, [outputView], 0);
            Method<SetShader>(context, 69)(context, shader, 0, 0);
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    private void RequireDoublePrecision()
    {
        if (!TryCheckDoublePrecision(device, out string? reason))
            throw new NotSupportedException(reason);
    }

    internal static bool TryCheckDoublePrecision(nint device, out string? unsupportedReason)
    {
        nint data = Marshal.AllocHGlobal(56);
        try
        {
            for (int i = 0; i < 14; i++)
                Marshal.WriteInt32(data, i * 4, 0);
            var check = Method<CheckFeature>(device, 33);
            Marshal.ThrowExceptionForHR(check(device, 1, data, 4));
            if (Marshal.ReadInt32(data) == 0)
            {
                unsupportedReason = "The GPU does not support FP64 shader arithmetic.";
                return false;
            }
            Marshal.ThrowExceptionForHR(check(device, 5, data, 56));
            if (Marshal.ReadInt32(data, 48) == 0)
            {
                unsupportedReason = "The GPU does not support strict FP64 division.";
                return false;
            }
            unsupportedReason = null;
            return true;
        }
        finally { Marshal.FreeHGlobal(data); }
    }

    private static byte[] CompileShader()
    {
        using var source = typeof(DirectXColorProcessor).Assembly.GetManifestResourceStream("SeaClear.ColorCorrection.hlsl")
            ?? throw new InvalidOperationException("The FP64 correction shader is missing.");
        using var memory = new MemoryStream();
        source.CopyTo(memory);
        byte[] text = memory.ToArray();
        const uint strictSyntax = 1u << 11, ieeeStrict = 1u << 13, optimize = 1u << 15, warningsAsErrors = 1u << 18;
        int hr = D3DCompile(text, (nuint)text.Length, null, 0, 0, "main", "cs_5_0",
            strictSyntax | ieeeStrict | optimize | warningsAsErrors, 0, out nint code, out nint errors);
        try
        {
            if (hr < 0)
                throw new InvalidOperationException(errors == 0 ? $"Shader compilation failed: 0x{hr:X8}"
                    : Marshal.PtrToStringAnsi(Method<BlobPointer>(errors, 3)(errors),
                        checked((int)Method<BlobSize>(errors, 4)(errors))));
            byte[] result = new byte[checked((int)Method<BlobSize>(code, 4)(code))];
            Marshal.Copy(Method<BlobPointer>(code, 3)(code), result, 0, result.Length);
            return result;
        }
        finally
        {
            if (code != 0) Marshal.Release(code);
            if (errors != 0) Marshal.Release(errors);
        }
    }

    private nint MakeBuffer(int length, uint stride, uint bindings, bool staging = false)
    {
        var description = new BufferDescription
        {
            Size = checked((uint)length),
            Usage = staging ? 3u : 0u,
            BindFlags = bindings,
            CpuAccess = staging ? 0x20000u : 0u,
            MiscFlags = staging ? 0u : 64u,
            Stride = stride
        };
        int hr = Method<CreateBuffer>(device, 3)(device, ref description, 0, out nint buffer);
        Own(buffer);
        Marshal.ThrowExceptionForHR(hr);
        return buffer;
    }

    private nint MakeView(nint buffer, int slot)
    {
        int hr = Method<CreateView>(device, slot)(device, buffer, 0, out nint view);
        Own(view);
        Marshal.ThrowExceptionForHR(hr);
        return view;
    }

    private void Upload(nint resource, Array data)
    {
        var pinned = GCHandle.Alloc(data, GCHandleType.Pinned);
        try { Method<Update>(context, 48)(context, resource, 0, 0, pinned.AddrOfPinnedObject(), 0, 0); }
        finally { pinned.Free(); }
    }

    public void ProcessInto(byte[] source, byte[] destination, CancellationToken token)
        => ProcessInto(source, destination, settings, token);

    public void ProcessInto(byte[] source, byte[] destination, CorrectionSettings frameSettings, CancellationToken token)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        ColorProcessor.Validate(source, width, height, frameSettings, token);
        ArgumentNullException.ThrowIfNull(destination);
        if (destination.Length != bytes || ReferenceEquals(source, destination))
            throw new ArgumentException("Use a separate destination buffer with the same length as the source.", nameof(destination));
        if (!ReferenceEquals(frameSettings, uploadedSettings))
        {
            // Bit patterns, not double equality, so a change in the sign of zero still reaches the shader.
            double[] constants = ColorProcessor.CreateExportConstants(frameSettings);
            if (!MemoryMarshal.AsBytes(constants.AsSpan()).SequenceEqual(MemoryMarshal.AsBytes(uploadedConstants.AsSpan())))
            {
                Upload(parameters, constants);
                uploadedConstants = constants;
            }
            uploadedSettings = frameSettings;
        }
        Upload(input, source);
        uint groups = checked((uint)(((long)width * height + 511) / 512));
        Method<Dispatch>(context, 41)(context, Math.Min(groups, 65535u), (groups + 65534u) / 65535u, 1);
        Method<Copy>(context, 47)(context, staging, output);
        token.ThrowIfCancellationRequested();
        Marshal.ThrowExceptionForHR(Method<Map>(context, 14)(context, staging, 0, 1, 0, out var mapped));
        try
        {
            token.ThrowIfCancellationRequested();
            Marshal.Copy(mapped.Data, destination, 0, bytes);
        }
        finally { Method<Unmap>(context, 15)(context, staging, 0); }
        token.ThrowIfCancellationRequested();
        ColorProcessor.ApplyShadowLift(source, destination, width, height, frameSettings, token);
    }

    public void Dispose()
    {
        if (disposed)
            return;
        disposed = true;
        if (context != 0)
            Method<Clear>(context, 110)(context);
        for (int i = owned.Count - 1; i >= 0; i--)
            Marshal.Release(owned[i]);
        owned.Clear();
        context = device = 0;
    }
}
