using System.Runtime.CompilerServices;
using Xunit;

namespace ScrcpySeamless.Infrastructure.Tests;

internal sealed class WindowsProcessFactAttribute : FactAttribute
{
    internal const string FixtureRequirement = "The process fixture uses Windows PowerShell or named Win32 events.";

    public WindowsProcessFactAttribute([CallerFilePath] string? sourceFilePath = null,
        [CallerLineNumber] int sourceLineNumber = -1) : base(sourceFilePath, sourceLineNumber)
    {
        if (!OperatingSystem.IsWindows())
        {
            Skip = FixtureRequirement;
        }
    }
}

internal sealed class WindowsProcessTheoryAttribute : TheoryAttribute
{
    public WindowsProcessTheoryAttribute([CallerFilePath] string? sourceFilePath = null,
        [CallerLineNumber] int sourceLineNumber = -1) : base(sourceFilePath, sourceLineNumber)
    {
        if (!OperatingSystem.IsWindows())
        {
            Skip = WindowsProcessFactAttribute.FixtureRequirement;
        }
    }
}
