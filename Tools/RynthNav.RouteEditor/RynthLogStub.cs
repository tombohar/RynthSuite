// The linked geometry sources trace through the plugin's RynthLog (Diagnostics/RynthLog.cs),
// which needs the whole plugin. This stands in for the one call they make.

namespace RynthCore.Plugin.RynthAi;

internal enum LogCat { Raycast }

internal static class RynthLog
{
    public static void Trace(LogCat cat, string message) { }
}
