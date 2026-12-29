namespace XGrid.Core.Xemu;

/// <summary>
/// Scripted cheat control for a separate core process. Scripts are compiled
/// and run by the core once per guest frame; the shell only uploads lines and
/// toggles them.
/// </summary>
public interface ICoreCheats
{
    /// <summary>Removes every compiled scripted cheat from the core.</summary>
    /// <param name="problem">Receives the failure reason, or an empty string.</param>
    /// <returns>True when the core accepted the clear request.</returns>
    bool TryClear(out string problem);

    /// <summary>Adds one scripted cheat.</summary>
    /// <param name="name">Display name for logs.</param>
    /// <param name="once">True to run once per enable instead of every frame.</param>
    /// <param name="enabled">True to enable immediately after adding.</param>
    /// <param name="problem">Receives the failure reason, or an empty string.</param>
    /// <returns>The compiled script index, or -1 on failure.</returns>
    int Add(string name, bool once, bool enabled, out string problem);

    /// <summary>Compiles and appends one code line to a cheat.</summary>
    /// <param name="index">Cheat index returned by <see cref="Add"/>.</param>
    /// <param name="line">One script code line.</param>
    /// <param name="problem">Receives the compile error, or an empty string.</param>
    /// <returns>True when the line compiled.</returns>
    bool TryAddLine(int index, string line, out string problem);

    /// <summary>Enables or disables one compiled cheat.</summary>
    /// <param name="index">Cheat index returned by <see cref="Add"/>.</param>
    /// <param name="enabled">True to enable.</param>
    /// <param name="problem">Receives the failure reason, or an empty string.</param>
    /// <returns>True when the core accepted the toggle.</returns>
    bool TrySetEnabled(int index, bool enabled, out string problem);
}
