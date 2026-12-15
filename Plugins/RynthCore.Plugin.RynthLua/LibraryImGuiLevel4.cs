using System;
using System.Collections.Generic;
using MoonSharp.Interpreter;

namespace RynthCore.Plugin.RynthLua;

/// <summary>
/// The op level 4 imgui functions (Docs/RYNTHLUA_WINDOWS_DESIGN.md §11, 2026-11-26). Each needs an engine
/// reporting OpLevel 4 (RequireOpLevel); views.OpLevel lets one script draw both ways.
///
/// - Rich tooltips: BeginItemTooltip() ... EndTooltip() holds any display items (text, icons, a table,
///   a plot, the canvas) and shows while the item before it is hovered; BeginTooltip() shows now (guard it
///   with IsItemHovered); SetTooltip(text) is BeginTooltip + Text + EndTooltip. Both Begin calls return
///   true: the content is recorded every pass, so it shows at once on hover.
/// - Item state, one pass late: IsItemHovered(), IsItemClicked([button]) and IsItemDoubleClicked() (a
///   RynthLua extra) for the item before them, when it is a widget with an ID (buttons, selectables,
///   checkboxes, sliders, inputs, headers, tree nodes, tabs). Asking marks the item, so the engine reports
///   it from the next frame on.
/// - Popups: BeginPopupContextItem / BeginPopupContextWindow (right-click), BeginPopup (OpenPopup from
///   code) and BeginPopupModal (a confirm box) ... EndPopup. Each Begin returns true: the content is
///   recorded every pass, so a popup never opens empty; the engine shows it while ImGui has it open.
///   IsPopupOpen(id) (one pass late) lets a script skip a heavy one. OpenPopup and CloseCurrentPopup
///   are requests the popup's op carries until the engine reports them done, so neither is lost when
///   a list is replaced before it is drawn.
/// - BeginCombo / EndCombo with any content, BeginMenu / EndMenu (submenus, only in a popup, combo or
///   menu), MenuItem (clicked one pass late; picking one closes its popup, as in ImGui).
/// - The clickable canvas: BeginCanvas(w, h, id) (LibraryImGuiLevel3.cs) reports its clicks;
///   GetCanvasClick(id) -> x, y, button (canvas units, one click per call) or nil; GetCanvasHover(id)
///   -> x, y while the mouse is over it (asking turns the report on), one pass late.
/// </summary>
public sealed partial class RynthLuaPlugin
{
    private void AddLevelFourFunctions(Script s, Action<string, Func<DynValue[], DynValue>> Fn)
    {
        HudRecorder Rec4(string fn)
        {
            HudRecorder rec = Recording(fn);
            RequireOpLevel(fn, 4);
            return rec;
        }

        // ── Rich tooltips ───────────────────────────────────────────────
        Fn("BeginItemTooltip", args => { Rec4("BeginItemTooltip").BeginTooltip(now: false); return DynValue.True; });
        Fn("BeginTooltip", args => { Rec4("BeginTooltip").BeginTooltip(now: true); return DynValue.True; });
        Fn("EndTooltip", args => { Recording("EndTooltip").EndTooltip(); return DynValue.Nil; });
        Fn("SetTooltip", args =>
        {
            HudRecorder rec = Rec4("SetTooltip");
            rec.BeginTooltip(now: true);
            rec.Text(HudFormat.OpText, TextOf(args));
            rec.EndTooltip();
            return DynValue.Nil;
        });

        // ── Item state (the item before the call) ───────────────────────
        Fn("IsItemHovered", args =>
        {
            HudRecorder rec = Rec4("IsItemHovered");   // args[0] (ImGuiHoveredFlags) is ignored
            if (!ItemKey(rec, "IsItemHovered", out uint key)) return DynValue.False;
            bool hovered = rec.Hud!.ItemHover.Contains(key);
            rec.WantLastItem(hovered);
            return DynValue.NewBoolean(hovered);
        });
        Fn("IsItemClicked", args =>
        {
            HudRecorder rec = Rec4("IsItemClicked");
            int button = IntArg(LuaArgs.At(args, 0), 0);
            byte bit = button switch
            {
                0 => HudFormat.ItemLeft,
                1 => HudFormat.ItemRight,
                2 => HudFormat.ItemMiddle,
                _ => throw new ScriptRuntimeException($"ImGui.IsItemClicked: button {button} (0 left, 1 right, 2 middle)"),
            };
            if (!ItemKey(rec, "IsItemClicked", out uint key)) return DynValue.False;
            rec.WantLastItem(rec.Hud!.ItemHover.Contains(key));
            return DynValue.NewBoolean(TakeItemClick(rec.Hud!, key, bit));
        });
        Fn("IsItemDoubleClicked", args =>
        {
            HudRecorder rec = Rec4("IsItemDoubleClicked");
            if (!ItemKey(rec, "IsItemDoubleClicked", out uint key)) return DynValue.False;
            rec.WantLastItem(rec.Hud!.ItemHover.Contains(key));
            return DynValue.NewBoolean(TakeItemClick(rec.Hud!, key, HudFormat.ItemDouble));
        });

        // ── The clickable canvas (BeginCanvas(w, h, id)) ────────────────
        Fn("GetCanvasClick", args =>
        {
            HudRecorder rec = Rec4("GetCanvasClick");
            ScriptHud hud = rec.Hud!;
            uint key = rec.KeyOf(LuaArgs.At(args, 0).ToPrintString());
            if (!hud.CanvasClicks.TryGetValue(key, out var q) || q.Count == 0) return DynValue.Nil;
            (float x, float y, int button) = q.Dequeue();
            hud.ConsumedInput = true;
            return DynValue.NewTuple(DynValue.NewNumber(x), DynValue.NewNumber(y), DynValue.NewNumber(button));
        });
        Fn("GetCanvasHover", args =>
        {
            HudRecorder rec = Rec4("GetCanvasHover");
            ScriptHud hud = rec.Hud!;
            uint key = rec.KeyOf(LuaArgs.At(args, 0).ToPrintString());
            hud.CanvasHoverWanted.Add(key);   // the canvas asks the engine for its hover from now on
            if (!hud.CanvasHover.TryGetValue(key, out var at)) return DynValue.Nil;
            return DynValue.NewTuple(DynValue.NewNumber(at.X), DynValue.NewNumber(at.Y));
        });

        // ── Popups ──────────────────────────────────────────────────────
        Fn("BeginPopupContextItem", args =>
        {
            HudRecorder rec = Rec4("BeginPopupContextItem");
            DynValue a0 = LuaArgs.At(args, 0);
            string id;
            if (a0.IsNil())
            {
                // ImGui uses the item's own ID; an item without one (text, an image) needs an id given.
                uint last = rec.LastItemKey;
                if (last == 0)
                    throw new ScriptRuntimeException("ImGui.BeginPopupContextItem() needs an id here: the item before it has none (text, an image); use BeginPopupContextItem(\"menu\")");
                id = "##ctx" + last.ToString("X8", System.Globalization.CultureInfo.InvariantCulture);
            }
            else id = PopupId(a0, "BeginPopupContextItem");
            DynValue a1 = LuaArgs.At(args, 1);
            RecordPopup(rec, HudFormat.PopupContextItem, id, a1.IsNil() ? PopupMouseRight : FlagsArg(a1));
            return DynValue.True;
        });
        Fn("BeginPopupContextWindow", args =>
        {
            HudRecorder rec = Rec4("BeginPopupContextWindow");
            DynValue a0 = LuaArgs.At(args, 0);
            string id = a0.IsNil() ? "window_context" : PopupId(a0, "BeginPopupContextWindow");
            DynValue a1 = LuaArgs.At(args, 1);
            RecordPopup(rec, HudFormat.PopupContextWindow, id, a1.IsNil() ? PopupMouseRight : FlagsArg(a1));
            return DynValue.True;
        });
        Fn("BeginPopup", args =>
        {
            HudRecorder rec = Rec4("BeginPopup");
            RecordPopup(rec, HudFormat.PopupPlain, PopupId(LuaArgs.At(args, 0), "BeginPopup"), FlagsArg(LuaArgs.At(args, 1)));
            return DynValue.True;
        });
        Fn("BeginPopupModal", args =>
        {
            HudRecorder rec = Rec4("BeginPopupModal");
            string name = PopupId(LuaArgs.At(args, 0), "BeginPopupModal");
            DynValue a1 = LuaArgs.At(args, 1);
            if (a1.Type == DataType.Boolean)
                throw new ScriptRuntimeException("ImGui.BeginPopupModal(name, p_open) isn't supported yet (a modal has no close button); use BeginPopupModal(name [, nil, flags]) and a button that calls CloseCurrentPopup()");
            // ImGui.NET's (name, ref p_open, flags) with a nil p_open: the flags are the third argument.
            uint flags = FlagsArg(a1.IsNil() ? LuaArgs.At(args, 2) : a1);
            RecordPopup(rec, HudFormat.PopupModal, name, flags);
            return DynValue.True;
        });
        Fn("EndPopup", args => { Recording("EndPopup").EndPopup(); return DynValue.Nil; });
        Fn("OpenPopup", args =>
        {
            HudRecorder rec = Rec4("OpenPopup");   // args[1] (ImGuiPopupFlags) is ignored
            uint key = rec.KeyOf(PopupId(LuaArgs.At(args, 0), "OpenPopup"));
            PopupRequests pr = PopupState(rec.Hud!, key);
            pr.Open = NextPopupRequest();
            pr.PendingOpen = true;
            pr.PendingClose = false;
            return DynValue.Nil;
        });
        Fn("CloseCurrentPopup", args =>
        {
            HudRecorder rec = Rec4("CloseCurrentPopup");
            if (!rec.CurrentPopup(out uint key, out int closeAt)) return DynValue.Nil;   // as ImGui: nothing to close
            PopupRequests pr = PopupState(rec.Hud!, key);
            pr.Close = NextPopupRequest();
            pr.PendingClose = true;
            pr.PendingOpen = false;
            rec.PatchCloseRequest(closeAt, pr.Close);
            return DynValue.Nil;
        });
        Fn("IsPopupOpen", args =>
        {
            HudRecorder rec = Rec4("IsPopupOpen");   // args[1] (ImGuiPopupFlags) is ignored
            ScriptHud hud = rec.Hud!;
            uint key = rec.KeyOf(PopupId(LuaArgs.At(args, 0), "IsPopupOpen"));
            hud.Popups.TryGetValue(key, out PopupRequests? pr);
            bool open = (GetOpenState(hud, key, false) || pr?.PendingOpen == true) && pr?.PendingClose != true;
            return DynValue.NewBoolean(open);
        });

        // ── Combos and menus ────────────────────────────────────────────
        Fn("BeginCombo", args =>
        {
            HudRecorder rec = Rec4("BeginCombo");
            string label = LuaArgs.Str(LuaArgs.At(args, 0));
            DynValue preview = LuaArgs.At(args, 1);
            rec.BeginCombo(rec.KeyOf(label), label, preview.IsNil() ? string.Empty : preview.ToPrintString(), FlagsArg(LuaArgs.At(args, 2)));
            return DynValue.True;   // EndCombo is always required here: the list is recorded every pass
        });
        Fn("EndCombo", args => { Recording("EndCombo").EndCombo(); return DynValue.Nil; });
        Fn("BeginMenu", args =>
        {
            HudRecorder rec = Rec4("BeginMenu");
            string label = LuaArgs.Str(LuaArgs.At(args, 0));
            DynValue en = LuaArgs.At(args, 1);
            rec.BeginMenu(rec.KeyOf(label), label, en.IsNil() || en.CastToBool());
            return DynValue.True;   // EndMenu is always required here
        });
        Fn("EndMenu", args => { Recording("EndMenu").EndMenu(); return DynValue.Nil; });
        Fn("MenuItem", args =>
        {
            HudRecorder rec = Rec4("MenuItem");
            string label = LuaArgs.Str(LuaArgs.At(args, 0));
            DynValue sc = LuaArgs.At(args, 1);
            bool selected = LuaArgs.At(args, 2).CastToBool();
            DynValue en = LuaArgs.At(args, 3);
            uint key = rec.KeyOf(label);
            bool clicked = TakeClick(rec.Hud!, key);
            rec.MenuItem(key, label, sc.IsNil() ? string.Empty : sc.ToPrintString(), selected, en.IsNil() || en.CastToBool());
            // As Selectable: clicked, and the ref form's selected (toggled by the click).
            return DynValue.NewTuple(DynValue.NewBoolean(clicked), DynValue.NewBoolean(clicked ? !selected : selected));
        });
    }

    /// <summary>ImGuiPopupFlags.MouseButtonRight: ImGui.NET's default for the context popups.</summary>
    private const uint PopupMouseRight = 1;

    private ushort _popupRequestSeq;

    /// <summary>A request number the engine hasn't seen: plugin-wide, never 0.</summary>
    private ushort NextPopupRequest()
    {
        if (++_popupRequestSeq == 0) _popupRequestSeq = 1;
        return _popupRequestSeq;
    }

    /// <summary>A popup's request state, made on first use (bounded: past 256 popups the settled ones are forgotten).</summary>
    private static PopupRequests PopupState(ScriptHud hud, uint key)
    {
        if (hud.Popups.TryGetValue(key, out PopupRequests? pr)) return pr;
        if (hud.Popups.Count >= 256)
            foreach (uint k in new List<uint>(hud.Popups.Keys))
                if (!hud.Popups[k].PendingOpen && !hud.Popups[k].PendingClose) hud.Popups.Remove(k);
        pr = new PopupRequests();
        hud.Popups[key] = pr;
        return pr;
    }

    /// <summary>A popup's id or a modal's title: a string or a number; empty is an error (ImGui needs a name).</summary>
    private static string PopupId(DynValue v, string fn)
    {
        string id = v.Type is DataType.String or DataType.Number ? v.ToPrintString() : string.Empty;
        if (id.Length == 0)
            throw new ScriptRuntimeException($"ImGui.{fn} needs an id (a non-empty string), not {DescribeValue(v)}");
        return id;
    }

    /// <summary>A popup op with the open state the engine last reported and any request from code still in flight.</summary>
    private static void RecordPopup(HudRecorder rec, byte kind, string id, uint flags)
    {
        ScriptHud hud = rec.Hud!;
        uint key = rec.KeyOf(id);
        hud.Popups.TryGetValue(key, out PopupRequests? pr);
        ushort open = pr is { PendingOpen: true } ? pr.Open : (ushort)0;
        ushort close = pr is { PendingClose: true } ? pr.Close : (ushort)0;
        rec.BeginPopup(kind, key, id, flags, GetOpenState(hud, key, false), open, close);
    }

    /// <summary>
    /// The key of the item before the call; false (with one console note per hud) when it has none: an
    /// item without an ID (text, an image, a separator) or nothing yet.
    /// </summary>
    private static bool ItemKey(HudRecorder rec, string fn, out uint key)
    {
        key = rec.LastItemKey;
        if (key != 0) return true;
        ScriptHud hud = rec.Hud!;
        if (!hud.ItemStateWarned)
        {
            hud.ItemStateWarned = true;
            hud.Ctx.Host.Print($"hud {hud.Name}: ImGui.{fn} works on the widget before it when it has an ID (a button, selectable, checkbox, slider, input, header, tree node or tab); text and images have none, so it is false there");
        }
        return false;
    }
}
