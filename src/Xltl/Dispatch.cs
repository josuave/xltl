using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace Xltl;

/// <summary>
/// Late-bound calls through a specific dual interface of a COM object. <c>dynamic</c> only sees the object's default
/// IDispatch, which for Visual Studio's automation objects hides members added in later interface versions (Debugger2, Process2).
/// </summary>
[SupportedOSPlatform("windows")]
internal static unsafe class Dispatch
{
    // EnvDTE80 interface ids and dispatch ids (from Microsoft.VisualStudio.Interop).
    public static readonly Guid Debugger2 = new("8B5E2BFD-4642-4EFE-8AF4-0B2DA9AAA23C");
    public const int Debugger2Transports = 1101;
    public const int Debugger2GetProcesses = 1003;
    public static readonly Guid Process2 = new("95AC1923-6EAA-427C-B43E-6274A8CA6C95");
    public const int Process2Attach2 = 1001;

    private const ushort Method = 1;
    private const ushort PropertyGet = 2;
    private const int DispEException = unchecked((int)0x80020009);

    public static object? Get(object target, Guid iid, int dispId) => Invoke(target, iid, dispId, PropertyGet | Method, []);

    public static object? Call(object target, Guid iid, int dispId, params object?[] args) => Invoke(target, iid, dispId, Method, args);

    private static object? Invoke(object target, Guid iid, int dispId, ushort flags, object?[] args)
    {
        var unknown = Marshal.GetIUnknownForObject(target);
        try
        {
            var hr = Marshal.QueryInterface(unknown, in iid, out var dispatch);
            if (hr != 0) Marshal.ThrowExceptionForHR(hr);
            try
            {
                return InvokeOn(dispatch, dispId, flags, args);
            }
            finally
            {
                Marshal.Release(dispatch);
            }
        }
        finally
        {
            Marshal.Release(unknown);
        }
    }

    private static object? InvokeOn(IntPtr dispatch, int dispId, ushort flags, object?[] args)
    {
        var size = sizeof(Variant);
        var argv = (Variant*)NativeMemory.AllocZeroed((nuint)Math.Max(1, args.Length), (nuint)size);
        Variant result = default;
        ExcepInfo error = default;
        try
        {
            // DISPPARAMS takes arguments in reverse order.
            for (var i = 0; i < args.Length; i++) Marshal.GetNativeVariantForObject(args[args.Length - 1 - i], (IntPtr)(argv + i));
            var parameters = new DispParams { Args = argv, ArgCount = args.Length };
            var riid = Guid.Empty;
            uint argError;
            var invoke = (delegate* unmanaged[Stdcall]<IntPtr, int, Guid*, int, ushort, DispParams*, Variant*, ExcepInfo*, uint*, int>)
                (*(IntPtr**)dispatch)[6];
            var hr = invoke(dispatch, dispId, &riid, 0, flags, &parameters, &result, &error, &argError);
            if (hr == DispEException)
            {
                var message = error.Description != IntPtr.Zero ? Marshal.PtrToStringBSTR(error.Description) : null;
                throw new COMException(message ?? $"Automation call {dispId} failed.", error.SCode != 0 ? error.SCode : hr);
            }
            if (hr != 0) Marshal.ThrowExceptionForHR(hr);
            return Marshal.GetObjectForNativeVariant((IntPtr)(&result));
        }
        finally
        {
            for (var i = 0; i < args.Length; i++) VariantClear(argv + i);
            VariantClear(&result);
            if (error.Source != IntPtr.Zero) Marshal.FreeBSTR(error.Source);
            if (error.Description != IntPtr.Zero) Marshal.FreeBSTR(error.Description);
            if (error.HelpFile != IntPtr.Zero) Marshal.FreeBSTR(error.HelpFile);
            NativeMemory.Free(argv);
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Variant
    {
        public ushort Type;
        public ushort Reserved1, Reserved2, Reserved3;
        public IntPtr Data1;
        public IntPtr Data2;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct DispParams
    {
        public Variant* Args;
        public int* NamedArgs;
        public int ArgCount;
        public int NamedArgCount;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ExcepInfo
    {
        public ushort Code;
        public ushort Reserved;
        public IntPtr Source;
        public IntPtr Description;
        public IntPtr HelpFile;
        public uint HelpContext;
        public IntPtr Reserved2;
        public IntPtr DeferredFillIn;
        public int SCode;
    }

    [DllImport("oleaut32.dll")]
    private static extern int VariantClear(Variant* variant);
}
