using System;
using System.Collections.Generic;
using System.Text;
using MoonSharp.Interpreter;

namespace RynthCore.Plugin.RynthLua;

/// <summary>
/// The op level 5 imgui functions (Docs/RYNTHLUA_WINDOWS_DESIGN.md §12, 2026-11-26): drawing close to what a
/// C# plugin draws with raw ImGui. Each needs an engine reporting OpLevel 5 (RequireOpLevel); views.OpLevel
/// lets one script draw both ways.
///
/// - Richer canvas drawing: CanvasRectFilledMultiColor, CanvasPolyline, CanvasConvexPolyFilled, CanvasArc,
///   CanvasImage (an icon, or a live object's icon with its underlay and overlay), CanvasTextAligned,
///   CanvasFrame / CanvasFrameFilled / CanvasFrameMultiColor (the canvas's or the item's own rectangle,
///   grown), ImDrawFlags corners on CanvasRect / CanvasRectFilled, BeginCanvasGroup / CanvasPushClipRect.
/// - Drawing on the window: BeginItemOverlay([anchor [, layer [, pad]]]) ... EndItemOverlay() draws canvas
///   shapes on the item before it, from an anchor of its rectangle, so no screen coordinates are needed.
///   InvisibleButton gives a drawn tile its own input.
/// - Drag and drop, ImGui's shape: BeginDragDropSource / SetDragDropPayload / the preview / EndDragDropSource,
///   BeginDragDropTarget (or BeginDragDropTargetRect in a canvas) / AcceptDragDropPayload / EndDragDropTarget,
///   GetDragDropPayload. Both Begin calls return true (recorded every pass); a drop comes back one pass late.
/// - Animate(id, kind, opts): pulse, lift, fadein, spin, progress, blend, run by the engine every frame on
///   the next item or shape.
/// </summary>
public sealed partial class RynthLuaPlugin
{
    /// <summary>BeginItemOverlay's anchors: the engine's 0..8, row-major from the item's top-left.</summary>
    private static readonly string[] AnchorNames =
    {
        "TopLeft", "Top", "TopRight", "Left", "Center", "Right", "BottomLeft", "Bottom", "BottomRight",
    };

    /// <summary>Animate's kinds (the engine's AnimKind).</summary>
    private static readonly string[] AnimKindNames = { "pulse", "lift", "fadein", "spin", "progress", "blend" };

    /// <summary>Most drops waiting for one target (more in one pass are dropped).</summary>
    private const int MaxDropsPerTarget = 16;

    private readonly List<float> _polyPoints = new();

    private void AddLevelFiveFunctions(Script s, Action<string, Func<DynValue[], DynValue>> Fn)
    {
        HudRecorder Rec5(string fn)
        {
            HudRecorder rec = Recording(fn);
            RequireOpLevel(fn, 5);
            return rec;
        }

        // ── Input for drawn tiles ───────────────────────────────────────
        Fn("InvisibleButton", args =>
        {
            HudRecorder rec = Rec5("InvisibleButton");
            string id = LuaArgs.Str(LuaArgs.At(args, 0));
            SizeArg(args, 1, "InvisibleButton", "size", out float w, out float h);
            if (w == 0 || h == 0)
                throw new ScriptRuntimeException("ImGui.InvisibleButton needs a size that isn't 0 (a Vector2 or {w, h}; less than 0 fills)");
            uint key = rec.KeyOf(id);
            bool clicked = TakeClick(rec.Hud!, key);
            rec.InvisibleButton(key, id, w, h, FlagsArg(LuaArgs.At(args, 2)));
            return DynValue.NewBoolean(clicked);
        });

        // ── Drawing on the item before ──────────────────────────────────
        Fn("BeginItemOverlay", args =>
        {
            HudRecorder rec = Rec5("BeginItemOverlay");
            byte anchor = AnchorArg(LuaArgs.At(args, 0));
            byte layer = LayerArg(LuaArgs.At(args, 1));
            DynValue pad = LuaArgs.At(args, 2);
            rec.BeginItemOverlay(anchor, layer, pad.IsNil() ? 8f : Math.Clamp(N(args, 2), 0f, HudFormat.MaxOverlayPad));
            return DynValue.True;   // EndItemOverlay is always required
        });
        Fn("EndItemOverlay", args => { Recording("EndItemOverlay").EndItemOverlay(); return DynValue.Nil; });

        // ── Richer canvas shapes ────────────────────────────────────────
        Fn("CanvasRectFilledMultiColor", args =>
        {
            HudRecorder rec = Rec5("CanvasRectFilledMultiColor");
            rec.CanvasRect5(HudFormat.ShapeRectGradient, Col(args, 4), N(args, 0), N(args, 1), N(args, 2), N(args, 3), 0, 0, 0, false,
                Col(args, 5), Col(args, 6), Col(args, 7));
            return DynValue.Nil;
        });
        Fn("CanvasFrame", args =>
        {
            HudRecorder rec = Rec5("CanvasFrame");
            float g = N(args, 0);
            rec.CanvasRect5(HudFormat.ShapeRect, Col(args, 1), -g, -g, g, g, N(args, 2), N(args, 3, 1), FlagsArg(LuaArgs.At(args, 4)), true);
            return DynValue.Nil;
        });
        Fn("CanvasFrameFilled", args =>
        {
            HudRecorder rec = Rec5("CanvasFrameFilled");
            float g = N(args, 0);
            rec.CanvasRect5(HudFormat.ShapeRectFilled, Col(args, 1), -g, -g, g, g, N(args, 2), 0, FlagsArg(LuaArgs.At(args, 3)), true);
            return DynValue.Nil;
        });
        Fn("CanvasFrameMultiColor", args =>
        {
            HudRecorder rec = Rec5("CanvasFrameMultiColor");
            float g = N(args, 0);
            rec.CanvasRect5(HudFormat.ShapeRectGradient, Col(args, 1), -g, -g, g, g, 0, 0, 0, true, Col(args, 2), Col(args, 3), Col(args, 4));
            return DynValue.Nil;
        });
        Fn("CanvasPolyline", args =>
        {
            HudRecorder rec = Rec5("CanvasPolyline");
            PointsArg(LuaArgs.At(args, 0), "CanvasPolyline");
            rec.CanvasPoly(HudFormat.ShapePolyline, Col(args, 1), _polyPoints, N(args, 2, 1), LuaArgs.At(args, 3).CastToBool());
            return DynValue.Nil;
        });
        Fn("CanvasConvexPolyFilled", args =>
        {
            HudRecorder rec = Rec5("CanvasConvexPolyFilled");
            PointsArg(LuaArgs.At(args, 0), "CanvasConvexPolyFilled");
            rec.CanvasPoly(HudFormat.ShapeConvexFilled, Col(args, 1), _polyPoints, 0, false);
            return DynValue.Nil;
        });
        Fn("CanvasArc", args =>
        {
            HudRecorder rec = Rec5("CanvasArc");
            rec.CanvasArc(N(args, 0), N(args, 1), Math.Max(0f, N(args, 2)), N(args, 3), N(args, 4), Col(args, 5), N(args, 6, 1));
            return DynValue.Nil;
        });
        Fn("CanvasImage", args =>
        {
            HudRecorder rec = Rec5("CanvasImage");
            IconArg(s, LuaArgs.At(args, 0), "CanvasImage", out byte kind, out uint id);
            rec.CanvasImage(kind, id, N(args, 1), N(args, 2), N(args, 3), N(args, 4), OptColor(args, 5, 0xFFFFFFFF), Math.Max(0f, N(args, 6)));
            return DynValue.Nil;
        });
        Fn("CanvasTextAligned", args =>
        {
            HudRecorder rec = Rec5("CanvasTextAligned");
            rec.CanvasTextAligned(N(args, 0), N(args, 1), Col(args, 3), TextOf(args, 4), AlignArg(LuaArgs.At(args, 2)));
            return DynValue.Nil;
        });
        Fn("BeginCanvasGroup", args =>
        {
            HudRecorder rec = Rec5("BeginCanvasGroup");
            rec.BeginCanvasGroup(N(args, 0), N(args, 1), N(args, 2), N(args, 3), LuaArgs.At(args, 4).CastToBool());
            return DynValue.True;   // EndCanvasGroup is always required
        });
        Fn("EndCanvasGroup", args => { Recording("EndCanvasGroup").EndCanvasGroup("EndCanvasGroup"); return DynValue.Nil; });
        Fn("CanvasPushClipRect", args =>
        {
            HudRecorder rec = Rec5("CanvasPushClipRect");
            rec.BeginCanvasGroup(N(args, 0), N(args, 1), N(args, 2), N(args, 3), clip: true);
            return DynValue.Nil;
        });
        Fn("CanvasPopClipRect", args => { Recording("CanvasPopClipRect").EndCanvasGroup("CanvasPopClipRect"); return DynValue.Nil; });

        // ── Drag and drop ───────────────────────────────────────────────
        Fn("BeginDragDropSource", args =>
        {
            HudRecorder rec = Rec5("BeginDragDropSource");
            uint flags = FlagsArg(LuaArgs.At(args, 0));
            uint key = DragKey(rec, LuaArgs.At(args, 1), "BeginDragDropSource", "BeginDragDropSource(0, \"tile\")");
            rec.BeginDragSource(key, flags, rec.Hud!.Dragging.Contains(key));
            return DynValue.True;   // EndDragDropSource is always required: the payload and preview are recorded every pass
        });
        Fn("SetDragDropPayload", args =>
        {
            HudRecorder rec = Rec5("SetDragDropPayload");
            if (!rec.CurrentDragSource(out uint key, out bool has))
                throw new ScriptRuntimeException("SetDragDropPayload() works only directly between BeginDragDropSource() and EndDragDropSource()");
            if (has) throw new ScriptRuntimeException("ImGui.SetDragDropPayload: one payload per drag source");
            string type = DragType(LuaArgs.At(args, 0), "SetDragDropPayload");
            DynValue d = LuaArgs.At(args, 1);
            string data = d.IsNil() ? string.Empty : d.ToPrintString();   // args[2] (ImGuiCond) is ignored: the engine sets it once a drag
            if (Encoding.UTF8.GetByteCount(data) > HudFormat.MaxDragData)
                throw new ScriptRuntimeException($"ImGui.SetDragDropPayload: the data is at most {HudFormat.MaxDragData} bytes (put an id in it, not the thing itself)");
            ScriptHud hud = rec.Hud!;
            if (hud.DragPayloads.Count >= 512 && !hud.DragPayloads.ContainsKey(key)) hud.DragPayloads.Clear();
            hud.DragPayloads[key] = (type, data);
            rec.DragPayload(type, data);
            return DynValue.True;
        });
        Fn("EndDragDropSource", args => { Recording("EndDragDropSource").EndDragSource(); return DynValue.Nil; });
        Fn("GetDragDropPayload", args =>
        {
            ScriptHud hud = Rec5("GetDragDropPayload").Hud!;
            foreach (uint key in hud.Dragging)
            {
                if (!hud.DragPayloads.TryGetValue(key, out var pl)) continue;
                var t = new Table(s);
                t["DataType"] = DynValue.NewString(pl.Type);
                t["Data"] = DynValue.NewString(pl.Data);
                t["SourceId"] = DynValue.NewNumber(key);
                t["IsPreview"] = DynValue.True;
                t["IsDelivery"] = DynValue.False;
                return DynValue.NewTable(t);
            }
            return DynValue.Nil;
        });
        Fn("BeginDragDropTarget", args =>
        {
            HudRecorder rec = Rec5("BeginDragDropTarget");
            uint key = DragKey(rec, LuaArgs.At(args, 0), "BeginDragDropTarget", "BeginDragDropTarget(\"slot\")");
            HighlightArg(LuaArgs.At(args, 1), out uint hl, out uint fill, out float rounding);
            rec.BeginDropTarget(key, 0, 0, 0, 0, 0, hl, fill, rounding);
            return DynValue.True;   // EndDragDropTarget is always required
        });
        Fn("BeginDragDropTargetRect", args =>
        {
            HudRecorder rec = Rec5("BeginDragDropTargetRect");
            if (!rec.InCanvas)
                throw new ScriptRuntimeException("ImGui.BeginDragDropTargetRect works inside a BeginCanvas(), a BeginItemOverlay() or a BeginCanvasGroup() (its rectangle is in canvas units); elsewhere use BeginDragDropTarget()");
            DynValue idArg = LuaArgs.At(args, 4);
            if (idArg.Type is not (DataType.String or DataType.Number) || idArg.ToPrintString().Length == 0)
                throw new ScriptRuntimeException("ImGui.BeginDragDropTargetRect(x0, y0, x1, y1, id) needs an id");
            uint key = rec.KeyOf(idArg.ToPrintString());
            rec.Hud!.SeenKeys.Add(key);
            HighlightArg(LuaArgs.At(args, 5), out uint hl, out uint fill, out float rounding);
            rec.BeginDropTarget(key, 1, N(args, 0), N(args, 1), N(args, 2), N(args, 3), hl, fill, rounding);
            return DynValue.True;
        });
        Fn("AcceptDragDropPayload", args =>
        {
            HudRecorder rec = Rec5("AcceptDragDropPayload");
            if (!rec.CurrentDropTarget(out uint key, out int accepts))
                throw new ScriptRuntimeException("AcceptDragDropPayload() works only directly between BeginDragDropTarget() and EndDragDropTarget()");
            if (accepts >= HudFormat.MaxAcceptTypes)
                throw new ScriptRuntimeException($"ImGui.AcceptDragDropPayload: a target takes at most {HudFormat.MaxAcceptTypes} types");
            string type = DragType(LuaArgs.At(args, 0), "AcceptDragDropPayload");
            rec.DropAccept(type, FlagsArg(LuaArgs.At(args, 1)));
            ScriptHud hud = rec.Hud!;
            if (!hud.Drops.TryGetValue(key, out List<HudDrop>? drops)) return DynValue.Nil;
            for (int i = 0; i < drops.Count; i++)
            {
                HudDrop d = drops[i];
                if (d.Type != type) continue;
                drops.RemoveAt(i);
                hud.ConsumedInput = true;
                var t = new Table(s);
                t["DataType"] = DynValue.NewString(d.Type);
                t["Data"] = DynValue.NewString(d.Data);
                t["X"] = DynValue.NewNumber(d.X);
                t["Y"] = DynValue.NewNumber(d.Y);
                t["SourceId"] = DynValue.NewNumber(d.SourceKey);
                t["SourceWindow"] = DynValue.NewNumber(d.SourceWindow);
                t["SameWindow"] = DynValue.NewBoolean(d.SourceWindow == hud.Hash);
                t["IsDelivery"] = DynValue.True;
                t["IsPreview"] = DynValue.False;
                return DynValue.NewTable(t);
            }
            return DynValue.Nil;
        });
        Fn("EndDragDropTarget", args => { Recording("EndDragDropTarget").EndDropTarget(); return DynValue.Nil; });

        // ── Animation ───────────────────────────────────────────────────
        Fn("Animate", args =>
        {
            HudRecorder rec = Rec5("Animate");
            DynValue idArg = LuaArgs.At(args, 0);
            if (idArg.Type is not (DataType.String or DataType.Number) || idArg.ToPrintString().Length == 0)
                throw new ScriptRuntimeException("ImGui.Animate(id, kind [, opts]) needs an id (a string or a number)");
            DynValue kindArg = LuaArgs.At(args, 1);
            int kind = kindArg.Type == DataType.String ? Array.FindIndex(AnimKindNames, k => string.Equals(k, kindArg.String, StringComparison.OrdinalIgnoreCase)) : -1;
            if (kindArg.Type == DataType.String && string.Equals(kindArg.String, "fade", StringComparison.OrdinalIgnoreCase)) kind = HudFormat.AnimFadeIn;
            if (kind < 0)
                throw new ScriptRuntimeException($"ImGui.Animate: kind {kindArg.ToPrintString()} isn't one of \"{string.Join("\", \"", AnimKindNames)}\"");
            DynValue optsArg = LuaArgs.At(args, 2);
            if (!optsArg.IsNil() && optsArg.Type != DataType.Table)
                throw new ScriptRuntimeException($"ImGui.Animate: opts must be a table, not {optsArg.Type.ToLuaTypeString()}");
            Table? opts = optsArg.Type == DataType.Table ? optsArg.Table : null;
            float Opt(string name, float fallback)
            {
                DynValue v = opts?.Get(name) ?? DynValue.Nil;
                if (v.IsNil()) return fallback;
                if (v.Type != DataType.Number)
                    throw new ScriptRuntimeException($"ImGui.Animate: opts.{name} must be a number, not {v.Type.ToLuaTypeString()}");
                return Fin(v.Number);
            }
            DynValue startArg = opts?.Get("start") ?? DynValue.Nil;
            uint start = startArg.IsNil() ? 0u : HudFormat.Fnv1a(Encoding.UTF8.GetBytes(startArg.ToPrintString()));
            byte flags = 0;
            ushort style = HudFormat.AnimNoStyleColor;
            uint color = 0;
            float time, p1 = 0, p2 = 0;
            switch (kind)
            {
                case HudFormat.AnimPulse:
                    time = Opt("period", 1.2f);
                    p1 = Opt("alpha", opts?.Get("scale").IsNil() == false ? 1f : 0.45f);
                    p2 = Opt("scale", 0f);
                    break;
                case HudFormat.AnimLift:
                    time = Opt("period", 1.4f);
                    p1 = Opt("height", 4f);
                    break;
                case HudFormat.AnimFadeIn:
                    time = Opt("duration", 0.5f);
                    p1 = Opt("alpha", 0f);
                    p2 = Opt("scale", 1f);
                    break;
                case HudFormat.AnimSpin:
                    time = Opt("period", 1f);
                    p1 = (opts?.Get("reverse").CastToBool() ?? false) ? -1f : 1f;
                    break;
                case HudFormat.AnimProgress:
                {
                    DynValue to = opts?.Get("to") ?? DynValue.Nil;
                    if (to.Type != DataType.Number)
                        throw new ScriptRuntimeException("ImGui.Animate(id, \"progress\", { to = 0..1 [, from, duration] }) needs opts.to");
                    time = Opt("duration", 0.4f);
                    p1 = Fin(to.Number);
                    p2 = Opt("from", -1f);
                    break;
                }
                default:   // blend
                {
                    DynValue col = opts?.Get("color") ?? DynValue.Nil;
                    if (col.IsNil())
                        throw new ScriptRuntimeException("ImGui.Animate(id, \"blend\", { color = ... [, style, period, once, amount] }) needs opts.color");
                    color = LibraryImGuiValues.ColorU32(col);
                    bool once = opts?.Get("once").CastToBool() ?? false;
                    if (once) flags |= HudFormat.AnimBlendOnce;
                    time = once ? Opt("duration", Opt("period", 1f)) : Opt("period", 1f);
                    p1 = Opt("amount", 1f);
                    DynValue st = opts?.Get("style") ?? DynValue.Nil;
                    if (!st.IsNil()) style = (ushort)StyleColorId(st);
                    break;
                }
            }
            rec.Animate(rec.KeyOf(idArg.ToPrintString()), start, (byte)kind, flags, style, time, p1, p2, color);
            return DynValue.Nil;
        });
    }

    /// <summary>A colour argument (Vector4 0..1 or 0xAABBGGRR; nil = 0, transparent).</summary>
    private static uint Col(DynValue[] args, int i) => LibraryImGuiValues.ColorU32(LuaArgs.At(args, i));

    /// <summary>
    /// A drag source's or drop target's key: the id given (a string or a number, under the ID stack), else the
    /// item before it when it has a key; otherwise an error naming <paramref name="example"/>.
    /// </summary>
    private static uint DragKey(HudRecorder rec, DynValue id, string fn, string example)
    {
        if (id.Type is DataType.String or DataType.Number && id.ToPrintString().Length > 0)
        {
            uint key = rec.KeyOf(id.ToPrintString());
            rec.Hud!.SeenKeys.Add(key);
            return key;
        }
        if (!id.IsNil())
            throw new ScriptRuntimeException($"ImGui.{fn}: the id must be a string or a number, not {id.Type.ToLuaTypeString()}");
        uint last = rec.LastItemKey;
        if (last == 0)
            throw new ScriptRuntimeException($"ImGui.{fn}() needs an id here: the item before it has none (text, an image, a canvas); use {example}");
        return last;
    }

    /// <summary>A payload type: 1..32 bytes of UTF-8, not starting with '_' (ImGui's own types do), no NUL.</summary>
    private static string DragType(DynValue v, string fn)
    {
        string t = v.Type is DataType.String or DataType.Number ? v.ToPrintString() : string.Empty;
        int n = Encoding.UTF8.GetByteCount(t);
        if (n == 0 || n > HudFormat.MaxDragType || t[0] == '_' || t.IndexOf('\0') >= 0)
            throw new ScriptRuntimeException($"ImGui.{fn}: a payload type is 1 to {HudFormat.MaxDragType} characters and doesn't start with '_' (ImGui's own types do), not {DescribeValue(v)}");
        return t;
    }

    /// <summary>
    /// A drop target's highlight: nil (ImGui's own rectangle in ImGuiCol.DragDropTarget), a colour (the border),
    /// or { color =, fill =, rounding = }.
    /// </summary>
    private static void HighlightArg(DynValue v, out uint color, out uint fill, out float rounding)
    {
        color = fill = 0;
        rounding = 0;
        if (v.IsNil()) return;
        if (v.Type == DataType.Table && (!v.Table.Get("color").IsNil() || !v.Table.Get("fill").IsNil() || !v.Table.Get("rounding").IsNil()))
        {
            DynValue c = v.Table.Get("color"), f = v.Table.Get("fill"), r = v.Table.Get("rounding");
            if (!c.IsNil()) color = LibraryImGuiValues.ColorU32(c);
            if (!f.IsNil()) fill = LibraryImGuiValues.ColorU32(f);
            if (r.Type == DataType.Number) rounding = Math.Max(0f, Fin(r.Number));
            if (color == 0 && fill == 0) color = 0xFFB4D035;   // only a rounding: the teal border
            return;
        }
        color = LibraryImGuiValues.ColorU32(v);
    }

    /// <summary>BeginItemOverlay's anchor: a name (AnchorNames, any case) or 0..8; nil = "TopLeft".</summary>
    private static byte AnchorArg(DynValue v)
    {
        if (v.IsNil()) return 0;
        if (v.Type == DataType.Number && v.Number >= 0 && v.Number <= 8 && Math.Floor(v.Number) == v.Number) return (byte)v.Number;
        if (v.Type == DataType.String)
        {
            for (int i = 0; i < AnchorNames.Length; i++)
                if (string.Equals(AnchorNames[i], v.String, StringComparison.OrdinalIgnoreCase)) return (byte)i;
            if (string.Equals(v.String, "centre", StringComparison.OrdinalIgnoreCase)) return 4;
        }
        throw new ScriptRuntimeException($"ImGui.BeginItemOverlay: anchor {v.ToPrintString()} isn't one of \"{string.Join("\", \"", AnchorNames)}\" (or 0..8)");
    }

    /// <summary>BeginItemOverlay's layer: "item" (0, the default) or "front" (1).</summary>
    private static byte LayerArg(DynValue v)
    {
        if (v.IsNil()) return 0;
        if (v.Type == DataType.Number && v.Number is 0 or 1) return (byte)v.Number;
        if (v.Type == DataType.String)
        {
            if (string.Equals(v.String, "item", StringComparison.OrdinalIgnoreCase)) return 0;
            if (string.Equals(v.String, "front", StringComparison.OrdinalIgnoreCase)) return 1;
        }
        throw new ScriptRuntimeException($"ImGui.BeginItemOverlay: layer {v.ToPrintString()} isn't \"item\" or \"front\"");
    }

    /// <summary>
    /// CanvasTextAligned's alignment: the bits (1 centre x, 2 right, 4 centre y, 8 bottom) or a name: "left",
    /// "center", "right", "top", "middle", "bottom", or two of them ("right bottom", "center middle").
    /// </summary>
    private static byte AlignArg(DynValue v)
    {
        if (v.IsNil()) return 0;
        if (v.Type == DataType.Number && v.Number >= 0 && v.Number <= 15 && Math.Floor(v.Number) == v.Number) return (byte)v.Number;
        if (v.Type == DataType.String)
        {
            byte a = 0;
            foreach (string part in v.String.Split(new[] { ' ', ',', '-' }, StringSplitOptions.RemoveEmptyEntries))
            {
                switch (part.ToLowerInvariant())
                {
                    case "left": case "top": break;
                    case "center": case "centre": a |= (byte)(1 | (v.String.Trim().Contains(' ') ? 0 : 4)); break;
                    case "right": a |= 2; break;
                    case "middle": a |= 4; break;
                    case "bottom": a |= 8; break;
                    default:
                        throw new ScriptRuntimeException($"ImGui.CanvasTextAligned: alignment \"{v.String}\" (use left, center, right, top, middle, bottom, or two of them)");
                }
            }
            return a;
        }
        throw new ScriptRuntimeException($"ImGui.CanvasTextAligned: alignment must be a name or a number, not {v.Type.ToLuaTypeString()}");
    }

    /// <summary>
    /// A polygon's points into _polyPoints: a flat array { x1, y1, x2, y2, ... } or pairs { {x, y}, ... } (Vector2s
    /// too). At most 64 points are taken; non-numbers count as 0.
    /// </summary>
    private void PointsArg(DynValue v, string fn)
    {
        _polyPoints.Clear();
        if (v.Type != DataType.Table)
            throw new ScriptRuntimeException($"ImGui.{fn}: points must be a table ({{x1, y1, x2, y2, ...}} or {{{{x, y}}, ...}}), not {v.Type.ToLuaTypeString()}");
        int n = v.Table.Length;
        DynValue first = v.Table.Get(1);
        if (first.Type == DataType.Table)
        {
            for (int i = 1; i <= n && _polyPoints.Count < HudFormat.MaxShapePoints * 2 + 2; i++)
            {
                LibraryImGuiValues.TryVec2(v.Table.Get(i), out float x, out float y);
                _polyPoints.Add(Fin(x));
                _polyPoints.Add(Fin(y));
            }
        }
        else
        {
            for (int i = 1; i <= n && _polyPoints.Count < HudFormat.MaxShapePoints * 2 + 2; i++)
            {
                DynValue it = v.Table.Get(i);
                _polyPoints.Add(it.Type == DataType.Number ? Fin(it.Number) : 0f);
            }
            if (_polyPoints.Count % 2 != 0) _polyPoints.RemoveAt(_polyPoints.Count - 1);
        }
    }
}
