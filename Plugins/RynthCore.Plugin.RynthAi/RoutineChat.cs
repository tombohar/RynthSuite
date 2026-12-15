using RynthCore.PluginSdk;

namespace RynthCore.Plugin.RynthAi;

/// <summary>
/// The routine chat lines a player can turn off (Settings > General > Chat Messages).
/// A line that is turned off goes to the log instead, so a problem report still has it.
/// Warnings, errors and command replies never come through here.
/// </summary>
internal static class RoutineChat
{
    /// <param name="show">The line's setting (LegacyUiSettings.Chat*).</param>
    public static void Write(RynthCoreHost host, bool show, string line, int color = CommandReply.OkColor)
    {
        if (show) host.WriteToChat(line, color);
        else host.Log(line);
    }
}
