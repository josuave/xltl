using System.Runtime.InteropServices;

namespace Xltl.VsInterop;

// Minimal early-bound declarations of Visual Studio's EnvDTE / EnvDTE80 automation interfaces (from the public
// Microsoft.VisualStudio.Interop metadata). Late binding through IDispatch does not work for all of them: some
// collections have no dispatch type info (TYPE_E_ELEMENTNOTFOUND). Vtable order must match exactly, so every slot
// before the last one used is declared; the _N methods are placeholders that are never called.
#pragma warning disable IDE1006, CA1707 // placeholder names

[ComImport, Guid("04A72314-32E9-48E2-9B87-A63603454F3E"), InterfaceType(ComInterfaceType.InterfaceIsDual)]
internal interface DTE
{
    void _0(); void _1(); void _2(); void _3(); void _4(); void _5(); void _6(); void _7(); void _8(); void _9();
    void _10(); void _11(); void _12(); void _13(); void _14(); void _15(); void _16(); void _17(); void _18(); void _19();
    void _20(); void _21(); void _22(); void _23(); void _24(); void _25(); void _26(); void _27();
    [return: MarshalAs(UnmanagedType.BStr)] string get_FullName();
    void _29(); void _30(); void _31(); void _32(); void _33(); void _34(); void _35(); void _36(); void _37(); void _38(); void _39();
    void _40(); void _41(); void _42(); void _43(); void _44(); void _45();
    [return: MarshalAs(UnmanagedType.Interface)] object get_Debugger();
}

[ComImport, Guid("8B5E2BFD-4642-4EFE-8AF4-0B2DA9AAA23C"), InterfaceType(ComInterfaceType.InterfaceIsDual)]
internal interface Debugger2
{
    void _0(); void _1(); void _2(); void _3(); void _4(); void _5(); void _6(); void _7(); void _8(); void _9();
    void _10(); void _11(); void _12(); void _13(); void _14(); void _15(); void _16(); void _17(); void _18(); void _19();
    void _20(); void _21(); void _22(); void _23(); void _24(); void _25(); void _26(); void _27(); void _28();
    Processes get_DebuggedProcesses();
    void _30(); void _31(); void _32(); void _33(); void _34();
    Processes GetProcesses(Transport pTransport, [MarshalAs(UnmanagedType.BStr)] string transportQualifier);
    void _36();
    Transports get_Transports();
}

[ComImport, Guid("EA47C3D9-FD41-4402-BDC6-7F07D0C8E3FC"), InterfaceType(ComInterfaceType.InterfaceIsDual)]
internal interface Transports
{
    Transport Item([MarshalAs(UnmanagedType.Struct)] object index);
    void _1(); void _2(); void _3();
    int get_Count();
}

[ComImport, Guid("C977EAED-9E6C-4122-9D28-9D5EAE2BDC33"), InterfaceType(ComInterfaceType.InterfaceIsDual)]
internal interface Transport
{
    [return: MarshalAs(UnmanagedType.BStr)] string get_Name();
}

[ComImport, Guid("9F379969-5EAC-4A54-B2BC-6946CFFB56EF"), InterfaceType(ComInterfaceType.InterfaceIsDual)]
internal interface Processes
{
    [return: MarshalAs(UnmanagedType.Interface)] object Item([MarshalAs(UnmanagedType.Struct)] object index);
    void _1(); void _2(); void _3();
    int get_Count();
}

/// <summary>Process2 starts with Process's slots, so it also serves for Attach and ProcessID.</summary>
[ComImport, Guid("95AC1923-6EAA-427C-B43E-6274A8CA6C95"), InterfaceType(ComInterfaceType.InterfaceIsDual)]
internal interface Process2
{
    void Attach();
    void _1(); void _2(); void _3(); void _4();
    int get_ProcessID();
    void _6(); void _7(); void _8(); void _9();
    void Attach2([MarshalAs(UnmanagedType.Struct)] object engines);
}
#pragma warning restore IDE1006, CA1707
