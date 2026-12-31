using System;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

[assembly: DisableRuntimeMarshalling]

namespace Leana.DiffFuzz.Interop;

/// <summary>The register pair rax:rdx an entry returns: its status and the region it was given.</summary>
[StructLayout(LayoutKind.Sequential)]
public readonly struct EntryResult
{
    public readonly ulong Status;
    public readonly nint Region;
}

public static partial class EntryPoint
{
    /// <summary>
    /// Not a file. A DllImportResolver maps it to the program under test, and the runtime binds the
    /// declaration once, so one process can run one program.
    /// </summary>
    public const string Library = "leana_program_under_test";

    public const string Symbol = "leana_entry";

    [LibraryImport(Library, EntryPoint = Symbol)]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    public static partial EntryResult Invoke(Span<byte> input);
}
