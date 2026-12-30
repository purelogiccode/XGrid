namespace XGrid.Core.Xemu;

/// <summary>
/// One selected Xbox console trainer file for a launch, with its option
/// states (a string of <c>0</c> and <c>1</c> characters in option order).
/// </summary>
public sealed record XemuTrainerSelection
{
    /// <summary>Gets the absolute path to the <c>.etm</c> or <c>.xbtf</c> file.</summary>
    public string Path { get; init; } = string.Empty;

    /// <summary>Gets the option states, one character per trainer option.</summary>
    public string States { get; init; } = string.Empty;
}
