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
    // EnvDTE / EnvDTE80 interface ids and dispatch ids (from Microsoft.VisualStudio.Interop).
    public static readonly Guid Dte = new("04A72314-32E9-48E2-9B87-A63603454F3E");
    public const int DteFullName = 226;
    public const int DteDebugger = 244;
    public static readonly Guid Debugger = new("338FB9A0-BAE5-11D2-8AD1-00C04F79E479");
    public const int DebuggerDebuggedProcesses = 112;
    public static readonly Guid Debugger2 = new("8B5E2BFD-4642-4EFE-8AF4-0B2DA9AAA23C");
    public const int Debugger2Transports = 1101;
    public const int Debugger2GetProcesses = 1003;
    public static readonly Guid Processes = new("9F379969-5EAC-4A54-B2BC-6946CFFB56EF");
    public static readonly Guid Process = new("5C5A0070-F396-4E37-A82A-1B767E272DF9");
    public const int ProcessAttach = 1;
    public const int ProcessId = 100;
    public static readonly Guid Process2 = new("95AC1923-6EAA-427C-B43E-6274A8CA6C95");
    public const int Process2Attach2 = 1001;
    public static readonly Guid Transports = new("EA47C3D9-FD41-4402-BDC6-7F07D0C8E3FC");
    public static readonly Guid Transport = new("C977EAED-9E6C-4122-9D28-9D5EAE2BDC33");
    public const int TransportName = 100;
    // Every EnvDTE collection: Item(index) is DISPID 0, Count is 3.
    public const int CollectionItem = 0;
    public const int CollectionCount = 3;

    /// <summary>Items of an EnvDTE collection (1-based Item/Count) through the collection interface <paramref name="iid"/>.</summary>
    public static IEnumerable<object> Items(object collection, Guid iid)
    {
        var count = (int)Get(collection, iid, CollectionCount)!;
        for (var i = 1; i <= count; i++) yield return Call(collection, iid, CollectionItem, i)!;
    }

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
