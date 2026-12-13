using System.Runtime.InteropServices;
using Xunit;

namespace XGrid.Cpu.Tests;

/// <summary>
/// A <see cref="FactAttribute"/> for the x86 oracle corpus. The recorded FXSAVE
/// image includes the x87 last-opcode and exception state that the host .NET
/// runtime produces; ARM64 hosts produce a different FOP byte even though the
/// managed emulator state matches. The managed CPU is a validation oracle, not
/// the product core, so the corpus differential runs on x64 only.
/// </summary>
public sealed class X64FactAttribute : FactAttribute
{
    public X64FactAttribute()
    {
        if (RuntimeInformation.ProcessArchitecture != Architecture.X64)
        {
            Skip = "the x86 oracle corpus records x64 host FPU state";
        }
    }
}
