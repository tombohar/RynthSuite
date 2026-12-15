// ============================================================================
//  RynthAi - RynthAiPlugin.LootWhy.cs
//  The "Why this loot rule?" window (Loot/LootWhyWindow.cs): /ra loot why's
//  answer on the screen. Asked for by the remote command "lootwhy" (the engine's
//  Loot Editor and Classic Loot tab buttons; RynthDefective's Selection menu,
//  through SendPluginCommand) and by /ra loot why window. The tick builds the
//  report (BuildLootWhyReport, RynthAiCommands.cs); the render thread draws it.
//
//  The same answer also draws inside the engine's Loot & Items window
//  ("section:lootwhy"): its button sends "lootwhy" with "section", which builds
//  the report without opening the small window.
// ============================================================================
using RynthCore.Plugin.RynthAi.Loot;

namespace RynthCore.Plugin.RynthAi;

public sealed partial class RynthAiPlugin
{
    /// <summary>The remote command (action) that opens the window on the selected item's answer.</summary>
    internal const string LootWhyAction = "lootwhy";

    /// <summary>The surface the Loot &amp; Items window draws, and the command value its button sends.</summary>
    internal const string LootWhySurface = "section:lootwhy", LootWhyHere = "section";

    private LootWhyWindow? _lootWhyWindow;                 // render thread
    private LootWhyWindow? _lootWhyHere;                   // render thread
    private volatile LootWhy.Report? _lootWhyReport;       // the tick writes, the render thread reads
    private volatile bool _lootWhyShown;

    /// <summary>Pump thread: the window shows <paramref name="report"/> (opening it if it was closed).</summary>
    private void ShowLootWhyWindow(LootWhy.Report report)
    {
        _lootWhyReport = report;
        _lootWhyShown = true;
    }

    /// <summary>The "lootwhy" command: <paramref name="value"/> "section" answers inside Loot &amp; Items only.</summary>
    private void HandleLootWhyAction(string value)
    {
        if (value == LootWhyHere) _lootWhyReport = BuildLootWhyReport(window: true);
        else HandleLootWhyCommand(window: true);
    }

    /// <summary>Render thread, inside RenderEmbeddedSection (the context and colours are set).</summary>
    private void RenderLootWhyHere()
    {
        _lootWhyHere ??= new LootWhyWindow(() => EnqueueRemoteCommand(LootWhyAction, LootWhyHere));
        _lootWhyHere.RenderHere(_lootWhyReport);
    }

    /// <summary>Render thread, inside OnRender / OnRenderOverlay (the context is set).</summary>
    private void RenderLootWhyWindow()
    {
        if (!_lootWhyShown || _lootWhyReport is not { } report) return;
        _lootWhyWindow ??= new LootWhyWindow(() => EnqueueRemoteCommand(LootWhyAction, "show"));
        bool open = true;
        _lootWhyWindow.Render(report, ref open);
        if (!open) _lootWhyShown = false;
    }
}
