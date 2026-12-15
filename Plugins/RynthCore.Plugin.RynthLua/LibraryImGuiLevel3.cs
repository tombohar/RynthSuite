using System;
using System.Collections.Generic;
using MoonSharp.Interpreter;

namespace RynthCore.Plugin.RynthLua;

/// <summary>
/// The op level 3 imgui functions (Docs/RYNTHLUA_WINDOWS_DESIGN.md §10, 2026-11-25): tables, tab bars,
/// style vars, fonts, SetNextItemWidth, BeginDisabled, RadioButton, plots and the canvas. Each needs an
/// engine reporting OpLevel 3 (RequireOpLevel), so a script on an older engine gets a clear error
/// instead of a window the engine half-skips; views.OpLevel lets one script draw both ways.
///
/// - Tables: BeginTable always returns true and EndTable is always required (as BeginChild). A
///   Sortable table's sort comes back from the engine one pass late (an Int event on the table's key);
///   TableGetSortSpecs returns it with SpecsDirty set once after each change. The table records the
///   sort it knows, so the engine also reports a sort the script hasn't heard of (a restart).
/// - Tab bars: the selected tab is the engine's, sent back as an Open event on the tab's key, as a
///   header's open state; with nothing known the bar's first tab is selected. BeginTabItem returns
///   true for the selected tab only; call EndTabItem only then. A tab the player just picked draws
///   empty for one pass. SetSelected selects from code.
/// - Fonts by name (FontNames); an unknown name draws in the window's font, without an error.
/// - The canvas: BeginCanvas(w, h) reserves w x h at the cursor; inside it only the Canvas* calls,
///   in canvas units from its top-left (logical units, scaled with the UI). w or h 0 or less = the
///   content region's width or height as of last frame. Returns true, w, h.
/// </summary>
public sealed partial class RynthLuaPlugin
{
    /// <summary>Most tables whose sort a hud keeps (more: the old ones are forgotten and the engine re-reports).</summary>
    private const int MaxTableSorts = 256;

    private readonly List<float> _plotValues = new();

    private void AddLevelThreeFunctions(Script s, Action<string, Func<DynValue[], DynValue>> Fn)
    {
        HudRecorder Rec3(string fn)
        {
            HudRecorder rec = Recording(fn);
            RequireOpLevel(fn, 3);
            return rec;
        }

        // ── Tables ──────────────────────────────────────────────────────
        Fn("BeginTable", args =>
        {
            HudRecorder rec = Rec3("BeginTable");
            string id = LuaArgs.Str(LuaArgs.At(args, 0));
            int columns = IntArg(LuaArgs.At(args, 1), 0);
            uint flags = FlagsArg(LuaArgs.At(args, 2));
            SizeArg(args, 3, "BeginTable", "outer size", out float w, out float h);
            float inner = Fin(LuaArgs.Num(LuaArgs.At(args, 4), 0));
            uint key = rec.KeyOf(id);
            ScriptHud hud = rec.Hud!;
            if (TakeInt(hud, key, out int reported))
            {
                if (hud.TableSorts.Count >= MaxTableSorts && !hud.TableSorts.ContainsKey(key))
                {
                    hud.TableSorts.Clear();
                    hud.SortsDirty.Clear();
                }
                hud.TableSorts[key] = reported;
                hud.SortsDirty.Add(key);
            }
            int known = (flags & TableSortable) != 0 && hud.TableSorts.TryGetValue(key, out int v) ? v : -2;
            rec.BeginTable(key, id, columns, flags, w, h, inner, known);
            return DynValue.True;   // EndTable is always required
        });
        Fn("EndTable", args => { Recording("EndTable").EndTable(); return DynValue.Nil; });
        Fn("TableSetupColumn", args =>
        {
            HudRecorder rec = Rec3("TableSetupColumn");
            string label = LuaArgs.Str(LuaArgs.At(args, 0));
            uint flags = FlagsArg(LuaArgs.At(args, 1));
            float width = Fin(LuaArgs.Num(LuaArgs.At(args, 2), 0));   // args[3] (user id) is ignored
            rec.TableSetupColumn(label, flags, width);
            return DynValue.Nil;
        });
        Fn("TableHeadersRow", args => { Rec3("TableHeadersRow").TableHeadersRow(); return DynValue.Nil; });
        Fn("TableNextRow", args =>
        {
            HudRecorder rec = Rec3("TableNextRow");
            // args[0] is ImGuiTableRowFlags (ignored: a header row comes from TableHeadersRow).
            rec.TableNextRow(Fin(LuaArgs.Num(LuaArgs.At(args, 1), 0)));
            return DynValue.Nil;
        });
        Fn("TableNextColumn", args => { Rec3("TableNextColumn").TableNextColumn(); return DynValue.True; });
        Fn("TableSetColumnIndex", args =>
        {
            Rec3("TableSetColumnIndex").TableSetColumnIndex(IntArg(LuaArgs.At(args, 0), 0));
            return DynValue.True;
        });
        Fn("TableGetSortSpecs", args =>
        {
            HudRecorder rec = Rec3("TableGetSortSpecs");
            if (!rec.CurrentTable(out uint key))
                throw new ScriptRuntimeException("ImGui.TableGetSortSpecs() works only between BeginTable() and EndTable()");
            ScriptHud hud = rec.Hud!;
            if (!hud.TableSorts.TryGetValue(key, out int v)) return DynValue.Nil;   // not reported yet (or not Sortable)
            bool dirty = hud.SortsDirty.Remove(key);
            int column = v >= 0 ? v / 4 : -1;
            int direction = v >= 0 ? v % 4 : 0;
            var t = new Table(s);
            t["SpecsDirty"] = DynValue.NewBoolean(dirty);
            t["SpecsCount"] = DynValue.NewNumber(v >= 0 ? 1 : 0);
            t["ColumnIndex"] = DynValue.NewNumber(column);
            t["SortDirection"] = DynValue.NewNumber(direction);
            t["Ascending"] = DynValue.NewBoolean(direction == 1);
            var specs = new Table(s);
            if (v >= 0)
            {
                var one = new Table(s);
                one["ColumnIndex"] = DynValue.NewNumber(column);
                one["SortDirection"] = DynValue.NewNumber(direction);
                one["SortOrder"] = DynValue.NewNumber(0);
                one["ColumnUserID"] = DynValue.NewNumber(0);
                specs[1] = DynValue.NewTable(one);
            }
            t["Specs"] = DynValue.NewTable(specs);
            return DynValue.NewTable(t);
        });

        // ── Tab bars ────────────────────────────────────────────────────
        Fn("BeginTabBar", args =>
        {
            HudRecorder rec = Rec3("BeginTabBar");
            string id = LuaArgs.Str(LuaArgs.At(args, 0));
            uint flags = FlagsArg(LuaArgs.At(args, 1));
            rec.BeginTabBar(rec.KeyOf(id), id, flags);
            return DynValue.True;   // EndTabBar is always required
        });
        Fn("EndTabBar", args => { Recording("EndTabBar").EndTabBar(); return DynValue.Nil; });
        Fn("BeginTabItem", args =>
        {
            HudRecorder rec = Rec3("BeginTabItem");
            string label = LuaArgs.Str(LuaArgs.At(args, 0));
            DynValue a1 = LuaArgs.At(args, 1);
            if (a1.Type == DataType.Boolean)
                throw new ScriptRuntimeException("ImGui.BeginTabItem(label, p_open) isn't supported yet (tabs can't be closed); use BeginTabItem(label [, flags])");
            // ImGui.NET's (label, ref p_open, flags) with a nil p_open: the flags are the third argument.
            uint flags = FlagsArg(a1.IsNil() ? LuaArgs.At(args, 2) : a1);
            uint key = rec.KeyOf(label);
            ScriptHud hud = rec.Hud!;
            bool selected;
            if ((flags & TabItemSetSelected) != 0)
            {
                hud.OpenStates[key] = true;   // kept until the engine reports another tab picked
                selected = true;
            }
            else selected = GetOpenState(hud, key, rec.NextTabIsFirst());
            rec.TabItem(key, label, flags, selected);   // not selected: the recorder closes the block itself
            return DynValue.NewBoolean(selected);
        });
        Fn("EndTabItem", args => { Recording("EndTabItem").EndTabItem(); return DynValue.Nil; });

        // ── Style and fonts ─────────────────────────────────────────────
        Fn("PushStyleVar", args =>
        {
            HudRecorder rec = Rec3("PushStyleVar");
            (int id, bool vec2) = StyleVarId(LuaArgs.At(args, 0));
            DynValue value = LuaArgs.At(args, 1);
            float x, y = 0;
            if (vec2)
            {
                if (!LibraryImGuiValues.TryVec2(value, out x, out y))
                    throw new ScriptRuntimeException($"ImGui.PushStyleVar: style var {LuaArgs.At(args, 0).ToPrintString()} takes a Vector2 or {{x, y}}, not {value.Type.ToLuaTypeString()}");
            }
            else
            {
                if (value.Type != DataType.Number)
                    throw new ScriptRuntimeException($"ImGui.PushStyleVar: style var {LuaArgs.At(args, 0).ToPrintString()} takes a number, not {value.Type.ToLuaTypeString()}");
                x = (float)value.Number;
            }
            rec.PushStyleVar(id, Fin(x), Fin(y));
            return DynValue.Nil;
        });
        Fn("PopStyleVar", args => { Recording("PopStyleVar").PopStyleVar(IntArg(LuaArgs.At(args, 0), 1)); return DynValue.Nil; });
        Fn("PushFont", args =>
        {
            HudRecorder rec = Rec3("PushFont");
            rec.PushFont(FontId(LuaArgs.At(args, 0)));
            return DynValue.Nil;
        });
        Fn("PopFont", args => { Recording("PopFont").PopFont(); return DynValue.Nil; });
        Fn("SetNextItemWidth", args =>
        {
            Rec3("SetNextItemWidth").SetNextItemWidth(Fin(LuaArgs.Num(LuaArgs.At(args, 0), 0)));
            return DynValue.Nil;
        });
        Fn("BeginDisabled", args =>
        {
            HudRecorder rec = Rec3("BeginDisabled");
            DynValue d = LuaArgs.At(args, 0);
            rec.BeginDisabled(d.IsNil() || d.CastToBool());   // ImGui.NET's default: disabled
            return DynValue.Nil;
        });
        Fn("EndDisabled", args => { Recording("EndDisabled").EndDisabled(); return DynValue.Nil; });

        // ── RadioButton: clicked, or (label, v, v_button) -> changed, v ──
        Fn("RadioButton", args =>
        {
            HudRecorder rec = Rec3("RadioButton");
            string label = LuaArgs.Str(LuaArgs.At(args, 0));
            DynValue a1 = LuaArgs.At(args, 1);
            uint key = rec.KeyOf(label);
            bool clicked = TakeClick(rec.Hud!, key);
            if (a1.Type == DataType.Number && !LuaArgs.At(args, 2).IsNil())
            {
                int v = IntArg(a1, 0);
                int button = IntArg(LuaArgs.At(args, 2), 0);
                bool changed = clicked && v != button;
                if (clicked) v = button;
                rec.RadioButton(key, label, v == button);
                return DynValue.NewTuple(DynValue.NewBoolean(changed), DynValue.NewNumber(v));
            }
            rec.RadioButton(key, label, a1.CastToBool());
            return DynValue.NewBoolean(clicked);
        });

        // ── Plots ───────────────────────────────────────────────────────
        Fn("PlotLines", args => { Plot(Rec3("PlotLines"), args, "PlotLines", histogram: false); return DynValue.Nil; });
        Fn("PlotHistogram", args => { Plot(Rec3("PlotHistogram"), args, "PlotHistogram", histogram: true); return DynValue.Nil; });

        // ── Canvas ──────────────────────────────────────────────────────
        Fn("BeginCanvas", args =>
        {
            HudRecorder rec = Rec3("BeginCanvas");
            float w, h;
            int idAt;
            if (LuaArgs.At(args, 0).Type == DataType.Number)
            {
                w = Fin(LuaArgs.Num(LuaArgs.At(args, 0), 0));
                h = Fin(LuaArgs.Num(LuaArgs.At(args, 1), 0));
                idAt = 2;
            }
            else
            {
                SizeArg(args, 0, "BeginCanvas", "size", out w, out h);
                idAt = 1;
            }
            HudGeometry g = rec.Hud!.Geometry;
            if (w <= 0) w = Math.Max(0f, Fin(g.ContentAvail.X));
            if (h <= 0) h = Math.Max(0f, Fin(g.ContentAvail.Y));
            DynValue idArg = LuaArgs.At(args, idAt);
            if (idArg.IsNil()) rec.BeginCanvas(w, h);
            else
            {
                // Op level 4: a canvas with an id reports its clicks (GetCanvasClick) and, once asked, its hover.
                RequireOpLevel("BeginCanvas(w, h, id)", 4);
                string id = idArg.ToPrintString();
                uint key = rec.KeyOf(id);
                byte reports = (byte)(HudFormat.CanvasClicks | (rec.Hud!.CanvasHoverWanted.Contains(key) ? HudFormat.CanvasHover : 0));
                rec.BeginCanvas(w, h, key, reports, id);
            }
            return DynValue.NewTuple(DynValue.True, DynValue.NewNumber(w), DynValue.NewNumber(h));
        });
        Fn("EndCanvas", args => { Recording("EndCanvas").EndCanvas(); return DynValue.Nil; });
        Fn("CanvasLine", args =>
        {
            HudRecorder rec = Rec3("CanvasLine");
            rec.CanvasShape(ShapeLine, LibraryImGuiValues.ColorU32(LuaArgs.At(args, 4)),
                N(args, 0), N(args, 1), N(args, 2), N(args, 3), 0, 0, 0, N(args, 5, 1));
            return DynValue.Nil;
        });
        Fn("CanvasRect", args =>
        {
            HudRecorder rec = Rec3("CanvasRect");
            uint corners = FlagsArg(LuaArgs.At(args, 7));   // op level 5: ImDrawFlags corners
            if (corners != 0)
            {
                RequireOpLevel("CanvasRect(..., flags)", 5);
                rec.CanvasRect5(ShapeRect, LibraryImGuiValues.ColorU32(LuaArgs.At(args, 4)), N(args, 0), N(args, 1), N(args, 2), N(args, 3),
                    N(args, 5), N(args, 6, 1), corners, false);
            }
            else
                rec.CanvasShape(ShapeRect, LibraryImGuiValues.ColorU32(LuaArgs.At(args, 4)),
                    N(args, 0), N(args, 1), N(args, 2), N(args, 3), 0, 0, N(args, 5), N(args, 6, 1));
            return DynValue.Nil;
        });
        Fn("CanvasRectFilled", args =>
        {
            HudRecorder rec = Rec3("CanvasRectFilled");
            uint corners = FlagsArg(LuaArgs.At(args, 6));   // op level 5: ImDrawFlags corners
            if (corners != 0)
            {
                RequireOpLevel("CanvasRectFilled(..., flags)", 5);
                rec.CanvasRect5(ShapeRectFilled, LibraryImGuiValues.ColorU32(LuaArgs.At(args, 4)), N(args, 0), N(args, 1), N(args, 2), N(args, 3),
                    N(args, 5), 0, corners, false);
            }
            else
                rec.CanvasShape(ShapeRectFilled, LibraryImGuiValues.ColorU32(LuaArgs.At(args, 4)),
                    N(args, 0), N(args, 1), N(args, 2), N(args, 3), 0, 0, N(args, 5), 0);
            return DynValue.Nil;
        });
        Fn("CanvasCircle", args =>
        {
            HudRecorder rec = Rec3("CanvasCircle");
            rec.CanvasShape(ShapeCircle, LibraryImGuiValues.ColorU32(LuaArgs.At(args, 3)),
                N(args, 0), N(args, 1), Math.Max(0f, N(args, 2)), 0, 0, 0, 0, N(args, 4, 1));
            return DynValue.Nil;
        });
        Fn("CanvasCircleFilled", args =>
        {
            HudRecorder rec = Rec3("CanvasCircleFilled");
            rec.CanvasShape(ShapeCircleFilled, LibraryImGuiValues.ColorU32(LuaArgs.At(args, 3)),
                N(args, 0), N(args, 1), Math.Max(0f, N(args, 2)), 0, 0, 0, 0, 0);
            return DynValue.Nil;
        });
        Fn("CanvasTriangleFilled", args =>
        {
            HudRecorder rec = Rec3("CanvasTriangleFilled");
            rec.CanvasShape(ShapeTriangleFilled, LibraryImGuiValues.ColorU32(LuaArgs.At(args, 6)),
                N(args, 0), N(args, 1), N(args, 2), N(args, 3), N(args, 4), N(args, 5), 0, 0);
            return DynValue.Nil;
        });
        Fn("CanvasText", args =>
        {
            HudRecorder rec = Rec3("CanvasText");
            rec.CanvasText(N(args, 0), N(args, 1), LibraryImGuiValues.ColorU32(LuaArgs.At(args, 2)), TextOf(args, 3));
            return DynValue.Nil;
        });
    }

    /// <summary>
    /// PlotLines / PlotHistogram(label, values [, offset [, overlay [, min [, max [, size]]]]]):
    /// ImGui.NET's order without the count; values a Lua array of numbers (the last 512 kept, anything
    /// else counts as 0); min / max nil (or FLT_MAX) = automatic.
    /// </summary>
    private void Plot(HudRecorder rec, DynValue[] args, string fn, bool histogram)
    {
        string label = LuaArgs.Str(LuaArgs.At(args, 0));
        DynValue values = LuaArgs.At(args, 1);
        _plotValues.Clear();
        if (values.Type == DataType.Table)
        {
            int n = values.Table.Length;
            for (int i = Math.Max(1, n - HudFormat.MaxPlotValues + 1); i <= n; i++)
            {
                DynValue it = values.Table.Get(i);
                _plotValues.Add(it.Type == DataType.Number ? Fin(it.Number) : 0f);
            }
        }
        else if (!values.IsNil())
        {
            throw new ScriptRuntimeException($"ImGui.{fn}: values must be a table of numbers, not {values.Type.ToLuaTypeString()}");
        }
        int offset = IntArg(LuaArgs.At(args, 2), 0);
        DynValue overlay = LuaArgs.At(args, 3);
        float min = ScaleArg(LuaArgs.At(args, 4));
        float max = ScaleArg(LuaArgs.At(args, 5));
        SizeArg(args, 6, fn, "size", out float w, out float h);
        rec.Plot(histogram, label, _plotValues, offset, overlay.IsNil() ? string.Empty : overlay.ToPrintString(), min, max, w, h);
    }

    /// <summary>A plot's scale bound: nil, NaN or FLT_MAX (ImGui's "automatic") = NaN.</summary>
    private static float ScaleArg(DynValue v)
    {
        if (v.Type != DataType.Number) return float.NaN;
        double d = v.Number;
        if (!double.IsFinite(d) || Math.Abs(d) >= float.MaxValue) return float.NaN;
        return (float)d;
    }

    /// <summary>PushFont's argument: a face name (FontNames, any case) or its number; anything else draws in the window's font.</summary>
    private static byte FontId(DynValue v)
    {
        if (v.Type == DataType.String)
        {
            for (int i = 0; i < FontNames.Length; i++)
                if (string.Equals(FontNames[i], v.String, StringComparison.OrdinalIgnoreCase)) return (byte)i;
        }
        else if (v.Type == DataType.Number && v.Number >= 0 && v.Number < FontNames.Length && Math.Floor(v.Number) == v.Number)
        {
            return (byte)v.Number;
        }
        return FontUnknown;
    }

    /// <summary>A number argument as a finite float; nil = <paramref name="fallback"/>, non-finite = 0.</summary>
    private static float N(DynValue[] args, int i, float fallback = 0) => Fin(LuaArgs.Num(LuaArgs.At(args, i), fallback));

    private static float Fin(double d) => double.IsFinite(d) ? (float)Math.Clamp(d, -1e9, 1e9) : 0f;
}
