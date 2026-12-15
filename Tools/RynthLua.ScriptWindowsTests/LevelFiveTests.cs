using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using MoonSharp.Interpreter;
using RynthCore.Engine.UI.ScriptWindows;
using RynthCore.Plugin.RynthLua;

namespace RynthLua.ScriptWindowsTests
{
    /// <summary>
    /// Op level 5 (2026-11-26, Docs/RYNTHLUA_WINDOWS_DESIGN.md §12): richer canvas shapes, canvas images and
    /// groups, overlays on an item, InvisibleButton, drag and drop and engine-side animation, from the recorder
    /// and the Lua API through the engine's parser, the hostile cases, a fuzz, and the Drop / DragState events.
    /// </summary>
    internal static partial class Program
    {
        /// <summary>Op level 5 block ops (their children follow them).</summary>
        private static bool IsLevelFiveBlock(ScriptOp c) => c is ScriptOp.ItemOverlay or ScriptOp.DragSource or ScriptOp.DropTarget or ScriptOp.CanvasGroup;

        /// <summary>
        /// What the replay relies on for the level-5 ops: canvas ops only in a canvas, an overlay or a group
        /// (groups at most 8 deep), overlays never in one; polygon points inside the pool and within the
        /// budgets; a drag source with exactly one valid payload directly in it and only display ops besides;
        /// a drop target holding only its (at most 8, valid) accepts, a rectangle target only in a canvas;
        /// neither in a tooltip; animations in range, attached only to ops that can take them, never an
        /// Animate op in the list. Empty when safe.
        /// </summary>
        private static string ReplaySafeLevelFive(DisplayList l)
        {
            if (l.Anims.Length > DisplayListParser.MaxAnimations) return $"{l.Anims.Length} animations";
            for (int k = 0; k < l.Anims.Length; k++)
            {
                AnimSpec a = l.Anims[k];
                if ((byte)a.Kind > (byte)AnimKind.Blend) return $"animation {k} kind {a.Kind}";
                if (!(a.Time >= DisplayListParser.MinAnimTime && a.Time <= DisplayListParser.MaxAnimTime)) return $"animation {k} time {a.Time}";
                if (!float.IsFinite(a.P1) || !float.IsFinite(a.P2)) return $"animation {k} values";
                if (a.Flags > 1) return $"animation {k} flags {a.Flags}";
                if (a.StyleColor != AnimSpec.NoStyleColor && !DisplayListParser.IsAllowedColor(a.StyleColor)) return $"animation {k} style colour {a.StyleColor}";
                if (a.Kind is AnimKind.Pulse && (a.P1 is < 0 or > 1 || a.P2 is < 0 or > 1)) return $"animation {k} pulse values";
                if (a.Kind is AnimKind.Progress && (a.P1 is < 0 or > 1 || (a.P2 != -1 && a.P2 is < 0 or > 1))) return $"animation {k} progress values";
            }
            bool ValidType(int off, int len) => off >= 0 && len is > 0 and <= DisplayListParser.MaxDragType && l.Pool[off] != (byte)'_';
            var scopes = new Stack<(ScriptOp Kind, int End, bool Tip, int Groups, int Payloads, int Accepts)>();
            scopes.Push((ScriptOp.End, l.OpCount, false, 0, 0, 0));
            int points = 0;
            for (int i = 0; i < l.OpCount; i++)
            {
                while (scopes.Count > 1 && i >= scopes.Peek().End) scopes.Pop();
                var top = scopes.Pop();
                ReplayOp o = l.Ops[i];
                bool canvasScope = top.Kind is ScriptOp.Canvas or ScriptOp.ItemOverlay or ScriptOp.CanvasGroup;
                if (o.Code == ScriptOp.Animate) return $"op {i} an Animate op in the list";
                if (o.AnimCount > 0)
                {
                    if (o.AnimCount > DisplayListParser.MaxAnimsPerOp || o.AnimFirst < 0 || o.AnimFirst + o.AnimCount > l.Anims.Length)
                        return $"op {i} animations {o.AnimFirst}+{o.AnimCount} of {l.Anims.Length}";
                    if (!DisplayListParser.IsAnimTarget(o.Code)) return $"op {i} ({o.Code}) animated";
                }
                if (top.Tip && o.Code is ScriptOp.DragSource or ScriptOp.DropTarget or ScriptOp.InvisibleButton) return $"op {i} ({o.Code}) in a tooltip or drag preview";
                if (top.Kind == ScriptOp.DropTarget && o.Code != ScriptOp.DropAccept) return $"op {i} ({o.Code}) in a drop target";
                switch (o.Code)
                {
                    case ScriptOp.CanvasShape:
                        if (o.Flag is (byte)CanvasShapeKind.Polyline or (byte)CanvasShapeKind.ConvexFilled)
                        {
                            int min = o.Flag == (byte)CanvasShapeKind.Polyline ? 2 : 3;
                            if (o.Aux < min || o.Aux > DisplayListParser.MaxShapePoints) return $"op {i} {o.Aux} points";
                            if ((o.I2 & 3) != 0 || o.I2 < 0 || o.I2 + o.Aux * 8 > l.Pool.Length) return $"op {i} points outside the pool";
                            for (int k = 0; k < o.Aux * 2; k++)
                                if (!float.IsFinite(BitConverter.ToSingle(l.Pool, o.I2 + k * 4))) return $"op {i} point {k}";
                            points += o.Aux;
                            if ((o.Flags & ~1u) != 0) return $"op {i} polyline flags 0x{o.Flags:X}";
                        }
                        else if ((o.Flags & ~DisplayListParser.CornerMask) != 0) return $"op {i} corner flags 0x{o.Flags:X}";
                        if (o.Flag == (byte)CanvasShapeKind.Arc && (o.C < 0 || MathF.Abs(o.E - o.D) > 4 * MathF.PI + 0.001f)) return $"op {i} arc";
                        if (o.Aux > 1 && o.Flag is not ((byte)CanvasShapeKind.Polyline or (byte)CanvasShapeKind.ConvexFilled)) return $"op {i} frame byte {o.Aux}";
                        break;
                    case ScriptOp.CanvasText:
                        if (DisplayListParser.SaneAlign((byte)o.Aux) != o.Aux) return $"op {i} text align {o.Aux}";
                        break;
                    case ScriptOp.CanvasImage:
                        if (o.E < 0) return $"op {i} image rounding";
                        break;
                    case ScriptOp.CanvasGroup:
                        if (top.Groups + 1 > DisplayListParser.MaxGroupDepth) return $"op {i} groups {top.Groups + 1} deep";
                        break;
                    case ScriptOp.ItemOverlay:
                        if (canvasScope) return $"op {i} an overlay in a canvas";
                        if (o.Flag > 8 || o.Aux > 1 || o.A < 0 || o.A > DisplayListParser.MaxOverlayPad) return $"op {i} overlay fields";
                        break;
                    case ScriptOp.InvisibleButton:
                        if (o.A == 0 || o.B == 0 || (o.Flags & ~7u) != 0) return $"op {i} invisible button";
                        break;
                    case ScriptOp.DragSource:
                    {
                        if ((o.Flags & ~DisplayListParser.DragSourceMask) != 0) return $"op {i} source flags 0x{o.Flags:X}";
                        int payloadOps = 0;
                        bool preview = false;
                        for (int k = i + 1; k < o.EndIndex; k++)
                            if (l.Ops[k].Code == ScriptOp.DragPayload) payloadOps++;
                            else preview = true;
                        if (payloadOps != 1) return $"op {i} drag source with {payloadOps} payloads";
                        if ((o.Aux == 1) != preview) return $"op {i} preview bit";
                        break;
                    }
                    case ScriptOp.DragPayload:
                        if (top.Kind != ScriptOp.DragSource) return $"op {i} payload outside a source";
                        if (++top.Payloads > 1) return $"op {i} a second payload";
                        if (!ValidType(o.Str, o.StrLen) || o.Str2Len > DisplayListParser.MaxDragData) return $"op {i} payload type / data";
                        break;
                    case ScriptOp.DropTarget:
                        if (o.Flag > 1 || (o.Flag == 1 && !canvasScope)) return $"op {i} target kind {o.Flag}";
                        break;
                    case ScriptOp.DropAccept:
                        if (top.Kind != ScriptOp.DropTarget) return $"op {i} accept outside a target";
                        if (++top.Accepts > DisplayListParser.MaxAcceptTypes) return $"op {i} too many accepts";
                        if (!ValidType(o.Str, o.StrLen) || (o.Flags & ~DisplayListParser.DropAcceptMask) != 0) return $"op {i} accept type / flags";
                        break;
                }
                scopes.Push(top);
                if (o.EndIndex > i + 1 || o.Code is ScriptOp.Child or ScriptOp.TreeNode || IsLevelThreeBlock(o.Code) || IsLevelFourBlock(o.Code) || IsLevelFiveBlock(o.Code))
                    scopes.Push((o.Code, o.EndIndex, top.Tip || o.Code is ScriptOp.ItemTooltip or ScriptOp.DragSource,
                        top.Groups + (o.Code == ScriptOp.CanvasGroup ? 1 : 0), 0, 0));
            }
            if (points > DisplayListParser.MaxCanvasPoints) return $"{points} polygon points";
            return string.Empty;
        }

        private static float PointAt(DisplayList l, ReplayOp o, int k) => BitConverter.ToSingle(l.Pool, o.I2 + k * 4);

        // ── Canvas shapes, groups, images, overlays ─────────────────────

        /// <summary>The recorder's level-5 drawing through the engine's parser, with the fields the replay reads.</summary>
        private static void LevelFiveCanvasOps()
        {
            ScriptHud h = NewHud("C5");
            var r = new HudRecorder();
            r.Begin(h, 1500, 65536);
            uint kb = r.KeyOf("b");
            r.Button(kb, "b", 0, 0, false);
            r.BeginItemOverlay(2, 0, 6);                                                  // top-right, the item layer
            r.CanvasShape(4, 0xFF867AEF, -2, 2, 7, 0, 0, 0, 0, 0);                         // a badge
            r.CanvasTextAligned(-2, 2, 0xFFFFFFFF, "3", 5);
            r.EndItemOverlay();
            Check(r.LastItemKey == kb, "after an overlay the last item is the button again");
            r.BeginItemOverlay(0, 1, 4);                                                  // front
            r.CanvasRect5(HudFormat.ShapeRect, 0xFFB4D035, -2, -2, 2, 2, 6, 2, 0, frame: true);
            r.EndItemOverlay();
            r.BeginCanvas(200, 100);
            r.CanvasRect5(HudFormat.ShapeRectGradient, 0xFF111111, 0, 0, 0, 0, 0, 0, 0, true, 0xFF222222, 0xFF333333, 0xFF444444);
            r.CanvasRect5(HudFormat.ShapeRectFilled, 0xFF0000FF, 10, 10, 50, 30, 4, 0, 48, false);
            r.CanvasPoly(HudFormat.ShapePolyline, 0xFFFFFFFF, new float[] { 0, 0, 10, 10, 20, 0 }, 2, closed: true);
            r.CanvasPoly(HudFormat.ShapeConvexFilled, 0xFFFFFFFF, new float[] { 0, 0, 10, 10, 20, 0 }, 0, false);
            r.CanvasArc(50, 50, 20, 0, 3.25f, 0xFF5CBDF0, 3);
            r.CanvasImage(HudFormat.IconKindObject, 0x80001234, 4, 4, 36, 36, 0xFFFFFFFF, 6);
            r.BeginCanvasGroup(0, 0, 40, 40, true);
            r.BeginCanvasGroup(5, 5, 35, 35, false);
            r.CanvasShape(2, 0xFFFFFFFF, 6, 6, 30, 30, 0, 0, 2, 0);
            r.EndCanvasGroup("EndCanvasGroup");
            r.EndCanvasGroup("CanvasPopClipRect");
            r.EndCanvas();
            r.End();
            Commit(h);
            DisplayList l = ParseOne(h);
            CheckCodes(l, new[]
            {
                ScriptOp.Button, ScriptOp.ItemOverlay, ScriptOp.CanvasShape, ScriptOp.CanvasText, ScriptOp.ItemOverlay, ScriptOp.CanvasShape,
                ScriptOp.Canvas, ScriptOp.CanvasShape, ScriptOp.CanvasShape, ScriptOp.CanvasShape, ScriptOp.CanvasShape, ScriptOp.CanvasShape,
                ScriptOp.CanvasImage, ScriptOp.CanvasGroup, ScriptOp.CanvasGroup, ScriptOp.CanvasShape,
            }, "level-5 drawing");
            if (l.OpCount != 16) return;
            ReplayOp[] o = l.Ops;
            Check(o[1].Flag == 2 && o[1].Aux == 0 && o[1].A == 6 && o[1].EndIndex == 4, "the overlay: anchor top-right, the item layer, pad 6, two shapes");
            Check(o[3].Aux == 5 && S(l, o[3].Str, o[3].StrLen) == "3", "aligned text: centred both ways");
            Check(o[4].Aux == 1 && o[5].Aux == 1 && o[5].A == -2 && o[5].C == 2 && o[5].Flags == 0, "a front overlay with a frame rectangle grown by 2");
            Check(o[7].Flag == 6 && o[7].Color == 0xFF111111 && o[7].Color2 == 0xFF222222 && unchecked((uint)o[7].I2) == 0xFF333333 && o[7].Key == 0xFF444444 && o[7].Aux == 1,
                "a gradient frame: its four colours");
            Check(o[8].Flags == 48 && o[8].Aux == 0 && BitConverter.Int32BitsToSingle(o[8].I0) == 4, $"rounded top corners only (0x{o[8].Flags:X})");
            Check(o[9].Flag == 7 && o[9].Aux == 3 && o[9].Flags == 1 && PointAt(l, o[9], 2) == 10 && PointAt(l, o[9], 4) == 20, "a closed polyline and its points");
            Check(o[10].Flag == 8 && o[10].Aux == 3 && o[10].Flags == 0, "a convex fill");
            Check(o[11].Flag == 9 && o[11].A == 50 && o[11].C == 20 && o[11].D == 0 && o[11].E == 3.25f && BitConverter.Int32BitsToSingle(o[11].I1) == 3, "an arc: centre, radius, angles, thickness");
            Check(o[12].Flag == 1 && unchecked((uint)o[12].I0) == 0x80001234 && o[12].C == 36 && o[12].E == 6 && o[12].Color == 0xFFFFFFFF, "a canvas image of an object");
            Check(o[13].Flag == 1 && o[13].EndIndex == 16 && o[14].Flag == 0 && o[14].EndIndex == 16 && o[14].A == 5, "a clipped group holding an unclipped one");
            Check(ReplaySafe(l).Length == 0, "safe to replay: " + ReplaySafe(l));

            // Record-time errors.
            r.Begin(h, 1500, 65536);
            Throws(() => r.CanvasImage(0, 1, 0, 0, 1, 1, 0, 0), "the Canvas* calls draw only inside a BeginCanvas()");
            Throws(() => r.BeginCanvasGroup(0, 0, 1, 1, false), "the Canvas* calls draw only inside");
            r.BeginCanvas(10, 10);
            Throws(() => r.BeginItemOverlay(0, 0, 0), "only the Canvas* calls draw inside a BeginCanvas()");
            Throws(() => r.CanvasPoly(HudFormat.ShapePolyline, 0, new float[] { 1, 1 }, 1, false), "1 points (2 to 64)");
            Throws(() => r.CanvasPoly(HudFormat.ShapeConvexFilled, 0, new float[] { 1, 1, 2, 2 }, 1, false), "2 points (3 to 64)");
            Throws(() => r.CanvasPoly(HudFormat.ShapePolyline, 0, new float[130], 1, false), "65 points");
            for (int g = 0; g < 8; g++) r.BeginCanvasGroup(0, 0, 1, 1, g % 2 == 0);
            Throws(() => r.BeginCanvasGroup(0, 0, 1, 1, false), "nested deeper than 8");
            Throws(() => r.EndCanvas(), "inside an open");
            for (int g = 0; g < 8; g++) r.EndCanvasGroup("EndCanvasGroup");
            Throws(() => r.EndCanvasGroup("CanvasPopClipRect"), "inside an open BeginCanvas()");
            r.EndCanvas();
            r.BeginItemOverlay(4, 0, 0);
            Throws(() => r.Text(OpTextCode, "x"), "only the Canvas* calls draw inside a BeginItemOverlay()");
            r.EndItemOverlay();
            Throws(() => r.EndItemOverlay(), "EndItemOverlay() without a matching BeginItemOverlay()");
            for (int k = 0; k < 32; k++)
            {
                r.BeginCanvas(1, 1);
                r.CanvasPoly(HudFormat.ShapePolyline, 0, new float[128], 1, false);
                r.EndCanvas();
            }
            r.BeginCanvas(1, 1);
            Throws(() => r.CanvasPoly(HudFormat.ShapePolyline, 0, new float[4], 1, false), "more than 2048 polygon points");
            r.EndCanvas();
            r.End();
            Check(!h.ScopeWarned, "the errors left nothing open");
        }

        // ── Drag and drop ───────────────────────────────────────────────

        /// <summary>Sources, payloads, previews, targets and accepts from the recorder, and InvisibleButton.</summary>
        private static void LevelFiveDragDropOps()
        {
            ScriptHud h = NewHud("D5");
            var r = new HudRecorder();
            r.Begin(h, 1500, 65536);
            uint kt = r.KeyOf("tile");
            r.InvisibleButton(kt, "tile", 40, 40, 1 | 2 | 64);
            r.BeginDragSource(kt, 1 | 2 | 4 | 8, dragging: true);
            r.DragPayload("rynth.item", "0x80001234");
            r.Image(HudFormat.IconKindObject, 0x80001234, 32, 32, System.Numerics.Vector2.Zero, System.Numerics.Vector2.One, 0xFFFFFFFF, 0);
            r.Text(OpTextCode, "Moving Iron");
            r.EndDragSource();
            Check(r.LastItemKey == kt, "after a drag source the last item is the tile again");
            r.BeginDropTarget(kt, 0, 0, 0, 0, 0, 0xFFB4D035, 0x2435D0B4, 7);
            r.DropAccept("rynth.item", 1024 | 2048 | 4096);
            r.DropAccept("RYNTH_INV_ITEM", 0);
            r.EndDropTarget();
            Check(r.LastItemKey == kt, "after a drop target the last item is the tile again");
            uint kbare = r.KeyOf("bare");
            r.BeginDragSource(kbare, 0, false);
            r.DragPayload("t", "");
            r.EndDragSource();
            r.BeginCanvas(100, 50);
            r.BeginDropTarget(r.KeyOf("slot1"), 1, 0, 0, 40, 40, 0, 0, 0);
            r.DropAccept("rynth.item", 0);
            r.EndDropTarget();
            r.EndCanvas();
            r.End();
            Commit(h);
            DisplayList l = ParseOne(h);
            CheckCodes(l, new[]
            {
                ScriptOp.InvisibleButton, ScriptOp.DragSource, ScriptOp.DragPayload, ScriptOp.Image, ScriptOp.Text,
                ScriptOp.DropTarget, ScriptOp.DropAccept, ScriptOp.DropAccept, ScriptOp.DragSource, ScriptOp.DragPayload,
                ScriptOp.Canvas, ScriptOp.DropTarget, ScriptOp.DropAccept,
            }, "drag and drop");
            if (l.OpCount != 13) return;
            ReplayOp[] o = l.Ops;
            Check(o[0].Key == kt && o[0].A == 40 && o[0].Flags == 3, $"InvisibleButton: key, size, mouse buttons masked (0x{o[0].Flags:X})");
            Check(o[1].Key == kt && o[1].Flags == 6 && o[1].Flag == 1 && o[1].LastOpen == 1 && o[1].Aux == 1 && o[1].EndIndex == 5,
                $"the source: flags masked (0x{o[1].Flags:X}), known dragging, a preview");
            Check(S(l, o[2].Str, o[2].StrLen) == "rynth.item" && S(l, o[2].Str2, o[2].Str2Len) == "0x80001234", "the payload's type and data");
            Check(o[5].Flag == 0 && o[5].Key == kt && o[5].Color == 0xFFB4D035 && o[5].Color2 == 0x2435D0B4 && o[5].E == 7 && o[5].EndIndex == 8, "the item target and its highlight");
            Check(o[6].Flags == (2048 | 4096) && S(l, o[7].Str, o[7].StrLen) == "RYNTH_INV_ITEM", $"accept flags masked (0x{o[6].Flags:X})");
            Check(o[8].Aux == 0 && o[9].Str2 < 0, "a source with nothing but its payload: no preview, empty data");
            Check(o[11].Flag == 1 && o[11].C == 40 && o[11].EndIndex == 13, "a rectangle target in the canvas");
            Check(ReplaySafe(l).Length == 0, "safe to replay: " + ReplaySafe(l));

            // Record-time errors.
            r.Begin(h, 1500, 65536);
            Throws(() => r.DragPayload("t", "d"), "SetDragDropPayload() works only directly between");
            Throws(() => r.DropAccept("t", 0), "AcceptDragDropPayload() works only directly");
            r.Button(kt, "tile", 0, 0, false);
            r.BeginDropTarget(kt, 0, 0, 0, 0, 0, 0, 0, 0);
            Throws(() => r.Text(OpTextCode, "x"), "only AcceptDragDropPayload() goes between");
            r.EndDropTarget();
            r.BeginDragSource(kt, 0, false);
            Throws(() => r.Button(r.KeyOf("in"), "in", 0, 0, false), "a drag preview only shows things");
            Throws(() => r.BeginDropTarget(kt, 0, 0, 0, 0, 0, 0, 0, 0), "a drag preview only shows things");
            Throws(() => r.InvisibleButton(r.KeyOf("ib"), "ib", 1, 1, 0), "a drag preview only shows things");
            r.EndDragSource();
            r.BeginTooltip(now: false);
            Throws(() => r.BeginDragSource(kt, 0, false), "a tooltip only shows things");
            Throws(() => r.BeginDropTarget(kt, 0, 0, 0, 0, 0, 0, 0, 0), "a tooltip only shows things");
            r.EndTooltip();
            Throws(() => r.EndDragSource(), "EndDragDropSource() without a matching BeginDragDropSource()");
            Throws(() => r.EndDropTarget(), "EndDragDropTarget() without a matching BeginDragDropTarget()");
            r.End();
            Check(!h.ScopeWarned, "the errors left nothing open");
        }

        // ── Animation ───────────────────────────────────────────────────

        /// <summary>Animations wait for the next op that can take them, are written just before it and folded by the parser.</summary>
        private static void LevelFiveAnimOps()
        {
            ScriptHud h = NewHud("A5");
            var r = new HudRecorder();
            ushort none = HudFormat.AnimNoStyleColor;
            r.Begin(h, 1500, 65536);
            r.Animate(11, 0, HudFormat.AnimLift, 0, none, 1.4f, 4, 0, 0);
            r.Animate(12, 7, HudFormat.AnimPulse, 0, none, 1f, 0.5f, 0.1f, 0);
            r.PushID("row");
            r.SameLine(0, -1);
            Check(r.PendingAnimations == 2, "PushID and SameLine don't take animations");
            uint kb = r.KeyOf("b");
            r.Button(kb, "b", 0, 0, false);
            r.PopID();
            Check(r.PendingAnimations == 0, "the button took both");
            r.Animate(13, 0, HudFormat.AnimProgress, 0, none, 0.4f, 0.7f, -1, 0);
            r.ProgressBar(0.2f, -1, 0, "");
            r.BeginCanvas(50, 50);
            r.Animate(14, 0, HudFormat.AnimSpin, 0, none, 1, 1, 0, 0);
            r.CanvasArc(25, 25, 10, 0, 4, 0xFFFFFFFF, 2);
            r.Animate(15, 0, HudFormat.AnimPulse, 0, none, 1, 0.5f, 0, 0);   // nothing after it in the canvas
            r.EndCanvas();
            Check(h.AnimWarned && r.PendingAnimations == 0, "an animation left at a block's end is dropped, with one note");
            r.Animate(16, 0, HudFormat.AnimBlend, HudFormat.AnimBlendOnce, 21, 1, 1, 0, 0xFF00FF00);
            r.Button(r.KeyOf("c"), "c", 0, 0, false);
            for (int k = 0; k < 4; k++) r.Animate((uint)(20 + k), 0, HudFormat.AnimFadeIn, 0, none, 0.5f, 0, 1, 0);
            Throws(() => r.Animate(30, 0, HudFormat.AnimFadeIn, 0, none, 0.5f, 0, 1, 0), "at most 4 animations on one item");
            r.Text(OpTextCode, "faded");
            r.End();
            Commit(h);
            DisplayList l = ParseOne(h);
            CheckCodes(l, new[]
            {
                ScriptOp.PushID, ScriptOp.SameLine, ScriptOp.Button, ScriptOp.PopID, ScriptOp.ProgressBar, ScriptOp.Canvas, ScriptOp.CanvasShape,
                ScriptOp.Button, ScriptOp.Text,
            }, "animated ops (no Animate op in the list)");
            if (l.OpCount != 9) return;
            ReplayOp[] o = l.Ops;
            Check(l.Anims.Length == 9, $"nine animations kept ({l.Anims.Length})");
            Check(o[2].AnimFirst == 0 && o[2].AnimCount == 2 && o[0].AnimCount == 0 && o[1].AnimCount == 0, "the button has the first two");
            Check(o[4].AnimFirst == 2 && o[4].AnimCount == 1 && o[6].AnimFirst == 3 && o[6].AnimCount == 1, "the progress bar and the arc one each");
            Check(o[7].AnimFirst == 4 && o[7].AnimCount == 1 && o[8].AnimFirst == 5 && o[8].AnimCount == 4, "the blend on the second button; four fades on the text");
            if (l.Anims.Length == 9)
            {
                AnimSpec[] a = l.Anims;
                Check(a[0].Key == 11 && a[0].Kind == AnimKind.Lift && a[0].Time == 1.4f && a[0].P1 == 4, "lift: key, period, height");
                Check(a[1].Start == 7 && a[1].Kind == AnimKind.Pulse && a[1].P1 == 0.5f && a[1].P2 == 0.1f, "pulse: start, alpha, scale");
                Check(a[2].Kind == AnimKind.Progress && a[2].P1 == 0.7f && a[2].P2 == -1, "progress: to, from where it is");
                Check(a[3].Kind == AnimKind.Spin && a[3].P1 == 1, "spin");
                Check(a[4].Kind == AnimKind.Blend && a[4].StyleColor == 21 && a[4].Flags == 1 && a[4].Color == 0xFF00FF00, "blend once on ImGuiCol.Button");
            }
            Check(ReplaySafe(l).Length == 0, "safe to replay: " + ReplaySafe(l));
        }

        // ── Hostile lists ───────────────────────────────────────────────

        private static byte[] Canvas5(byte[] block) => Op4(0x44, 0, new Pay().F32(100).F32(100), block);
        private static byte[] Shape5(byte kind, Pay extra) =>
            Op4(0x58, 0, new Pay().U8(kind).U32(0xFFFFFFFF).F32(1).F32(2).F32(3).F32(4).F32(5).F32(6).F32(0).F32(1).Raw(extra.Bytes));
        private static byte[] Points5(byte kind, int n, float v = 1, uint flags = 0xFFFFFFFF) =>
            Shape5(kind, new Pay().Raw(BitConverter.GetBytes((ushort)n)).Raw(Enumerable.Repeat(BitConverter.GetBytes(v), n * 2).SelectMany(x => x).ToArray()).U32(flags));
        private static byte[] Group5(byte flags, byte[] block) => Op4(0x5B, 0, new Pay().F32(0).F32(0).F32(10).F32(10).U8(flags), block);
        private static byte[] Overlay5(byte anchor, byte layer, float pad, byte[] block) => Op4(0x47, 0, new Pay().U8(anchor).U8(layer).F32(pad), block);
        private static byte[] Anim5(byte kind, float time = 1, float p1 = 0.5f, float p2 = 0, ushort style = 0xFFFF, byte flags = 0xFF) =>
            Op4(0x4F, 0, new Pay().U32(1).U32(2).U8(kind).U8(flags).Raw(BitConverter.GetBytes(style)).F32(time).F32(p1).F32(p2).U32(0xFF00FF00));
        private static byte[] Source5(byte[] block, uint flags = 0xFFFFFFFF) => Op4(0x48, 0, new Pay().U32(5).U32(flags).U8(3), block);
        private static byte[] Payload5(string type, string data) => Op4(0x4C, 0, new Pay().Str(type).Str(data));
        private static byte[] Target5(byte kind, byte[] block) => Op4(0x4D, 0, new Pay().U32(6).U8(kind).F32(0).F32(0).F32(10).F32(10).U32(0).U32(0).F32(-1), block);
        private static byte[] Accept5(string type) => Op4(0x4E, 0, new Pay().Str(type).U32(0xFFFFFFFF));

        /// <summary>Hand-made level-5 ops: what the replay would trip on is dropped, fixed or refused.</summary>
        private static void LevelFiveHostile()
        {
            // Canvas shapes: unknown kinds, too few or many points, wild flags, a huge sweep, overlays and deep groups.
            byte[] deep = Shape5(2, new Pay());
            for (int g = 0; g < 9; g++) deep = Group5(1, deep);
            DisplayList? l = Parsed4(Body4(Canvas5(Cat4(
                Shape5(10, new Pay()),                                   // a newer kind: dropped
                Points5(7, 1), Points5(7, 65), Points5(8, 2),            // too few / too many points: dropped
                Points5(7, 3),                                           // kept, flags masked to Closed
                Shape5(9, new Pay()),                                    // an arc: 3..5 clamped to one sweep of 4π at most (here 5-4)
                Shape5(1, new Pay().U32(0xFFFFFFFF).U8(7)),              // corners masked, frame normalised
                Op4(0x59, 0, new Pay().F32(0).F32(0).U32(0xFFFFFFFF).Str("t").U8(0xFF)),   // text align made sane
                Op4(0x5A, 0, new Pay().U8(7).U32(5).F32(0).F32(0).F32(10).F32(10).U32(0xFFFFFFFF).F32(-4)),   // an unknown icon kind
                Overlay5(0, 0, 0, Shape5(2, new Pay())),                 // an overlay in a canvas: dropped
                deep))), "canvas: wild shapes, an overlay, groups nine deep");
            if (l != null)
            {
                ScriptOp[] codes = new[] { ScriptOp.Canvas, ScriptOp.CanvasShape, ScriptOp.CanvasShape, ScriptOp.CanvasShape, ScriptOp.CanvasText, ScriptOp.CanvasImage }
                    .Concat(Enumerable.Repeat(ScriptOp.CanvasGroup, 8)).ToArray();
                CheckCodes(l, codes, "hostile canvas");
                if (l.OpCount == codes.Length)
                {
                    Check(l.Ops[1].Flag == 7 && l.Ops[1].Aux == 3 && l.Ops[1].Flags == 1, $"the polyline kept, flags masked (0x{l.Ops[1].Flags:X})");
                    Check(l.Ops[2].Flag == 9 && l.Ops[2].D == 4 && l.Ops[2].E == 5, "the arc: start and end angle");
                    Check(l.Ops[3].Flags == 496 && l.Ops[3].Aux == 1, $"corners masked, frame 1 (0x{l.Ops[3].Flags:X})");
                    Check(l.Ops[4].Aux == 5, $"text align 0xFF made centre/centre ({l.Ops[4].Aux})");
                    Check(l.Ops[5].Flag == 0xFF && l.Ops[5].E == 0, "an unknown icon kind is the placeholder; rounding clamped");
                    Check(l.Ops[13].EndIndex == 14, "the ninth group (with its shape) dropped");
                }
            }
            Refused4(Body4(Canvas5(Shape5(6, new Pay().U32(1)))), "a gradient without its colours");
            Refused4(Body4(Canvas5(Shape5(7, new Pay().Raw(BitConverter.GetBytes((ushort)4)).F32(1).F32(1)))), "a polyline whose points run short");
            Refused4(Body4(Canvas5(Points5(8, 3, float.NaN))), "a non-finite point");
            Refused4(Body4(Overlay5(0, 0, 0, null!)), "an overlay without its block");
            Refused4(Body4(Canvas5(Op4(0x5B, 0, new Pay().F32(0).F32(0).F32(1).F32(1).U8(0)))), "a group without its block");

            // The points budget: 33 polylines of 64 points; the 33rd is over 2048.
            l = Parsed4(Body4(Canvas5(Cat4(Enumerable.Range(0, 33).Select(_ => Points5(7, 64)).ToArray()))), "33 polylines of 64 points");
            if (l != null) Check(l.OpCount == 33, $"the 33rd is dropped ({l.OpCount - 1} kept)");

            // Overlays: wild fields clamped, a widget inside dropped; in a tooltip kept.
            l = Parsed4(Body4(Text4("x"), Overlay5(20, 7, 1000, Cat4(Button4(1, "no"), Shape5(4, new Pay()))),
                Op4(0x45, 0, new Pay().U8(0), Overlay5(4, 1, 2, Shape5(2, new Pay())))), "overlays");
            if (l != null)
            {
                CheckCodes(l, new[] { ScriptOp.Text, ScriptOp.ItemOverlay, ScriptOp.CanvasShape, ScriptOp.ItemTooltip, ScriptOp.ItemOverlay, ScriptOp.CanvasShape }, "hostile overlays");
                if (l.OpCount == 6) Check(l.Ops[1].Flag == 0 && l.Ops[1].Aux == 0 && l.Ops[1].A == 64 && l.Ops[4].Aux == 1, "anchor, layer and pad made sane");
            }

            // Drag sources: payloads outside one, none, ImGui's own types, a second one, long ones; flags masked;
            // widgets in the preview; a source in a tooltip.
            l = Parsed4(Body4(Button4(1, "a"),
                Payload5("loose", "x"),
                Source5(Text4("no payload: the source goes")),
                Source5(Payload5("_COL3F", "x")),
                Source5(Payload5(new string('t', 33), "x")),
                Source5(Cat4(Payload5("ok", new string('d', 300)), Payload5("second", "y"), Button4(2, "in the preview"), Text4("shown"))),
                Op4(0x45, 0, new Pay().U8(0), Source5(Payload5("tip", "x")))), "drag sources");
            if (l != null)
            {
                CheckCodes(l, new[] { ScriptOp.Button, ScriptOp.DragSource, ScriptOp.DragPayload, ScriptOp.Text, ScriptOp.ItemTooltip }, "hostile drag sources");
                if (l.OpCount == 5)
                {
                    Check(l.Ops[1].Flags == 6 && l.Ops[1].Flag == 1 && l.Ops[1].Aux == 1, $"flags masked (0x{l.Ops[1].Flags:X}); a preview");
                    Check(l.Ops[2].Str2Len == 256 && S(l, l.Ops[2].Str, l.Ops[2].StrLen) == "ok", "data cut to 256 bytes; the second payload dropped");
                }
            }
            Refused4(Body4(Button4(1, "a"), Op4(0x48, 0, new Pay().U32(5).U32(0).U8(0))), "a source without its block");

            // Drop targets: a rectangle outside a canvas, an unknown kind, non-accepts inside, too many, ImGui's types.
            l = Parsed4(Body4(Button4(1, "a"),
                Target5(1, Accept5("x")), Target5(2, Accept5("x")),
                Target5(0, Cat4(Text4("no"), Accept5("_x"), Cat4(Enumerable.Range(0, 9).Select(k => Accept5("t" + k)).ToArray()))),
                Accept5("loose"),
                Canvas5(Target5(1, Accept5("slot"))),
                Op4(0x45, 0, new Pay().U8(0), Target5(0, Accept5("tip")))), "drop targets");
            if (l != null)
            {
                ScriptOp[] codes = new[] { ScriptOp.Button, ScriptOp.DropTarget }.Concat(Enumerable.Repeat(ScriptOp.DropAccept, 8))
                    .Concat(new[] { ScriptOp.Canvas, ScriptOp.DropTarget, ScriptOp.DropAccept, ScriptOp.ItemTooltip }).ToArray();
                CheckCodes(l, codes, "hostile drop targets");
                if (l.OpCount == codes.Length)
                {
                    Check(l.Ops[2].Flags == (2048 | 4096) && S(l, l.Ops[9].Str, l.Ops[9].StrLen) == "t7", "accept flags masked; eight types kept");
                    Check(l.Ops[11].Flag == 1 && l.Ops[11].E == 0, "the rectangle target in the canvas, rounding clamped");
                }
            }
            Refused4(Body4(Button4(1, "a"), Target5(0, Op4(0x4E, 0, new Pay().Str("x").U32(0), new byte[0]))), "an accept with a block");

            // Animations: newer kinds, a target that can't take one, one before an unknown op, the end of a scope,
            // five on one op, bad fields made sane.
            l = Parsed4(Body4(
                Anim5(9), Button4(1, "newer kind: not animated"),
                Anim5(0), Op4(0x10, 0, new Pay()),                       // a separator can't take one
                Anim5(0), Op4(0x7E, 0, new Pay()), Button4(2, "after an unknown op: not animated"),
                Anim5(0, 0, 5, 5, 2), Anim5(1, 1e9f, 1000), Anim5(4, 1, 7, 9), Anim5(5, 1, 3, 0, 21, 0xFF), Anim5(2), Button4(3, "four of five"),
                Canvas5(Cat4(Shape5(2, new Pay()), Anim5(3)))), "animations");
            if (l != null)
            {
                CheckCodes(l, new[] { ScriptOp.Button, ScriptOp.Separator, ScriptOp.Button, ScriptOp.Button, ScriptOp.Canvas, ScriptOp.CanvasShape }, "hostile animations");
                if (l.OpCount == 6)
                {
                    Check(l.Ops[0].AnimCount == 0 && l.Ops[1].AnimCount == 0 && l.Ops[2].AnimCount == 0 && l.Ops[5].AnimCount == 0, "none attached where they can't go");
                    Check(l.Ops[3].AnimCount == 4 && l.Anims.Length == 4, $"four on the third button, none left over ({l.Ops[3].AnimCount}, {l.Anims.Length})");
                    if (l.Anims.Length == 4)
                    {
                        AnimSpec[] a = l.Anims;
                        Check(a[0].Time == DisplayListParser.MinAnimTime && a[0].P1 == 1 && a[0].P2 == 1 && a[0].StyleColor == AnimSpec.NoStyleColor && a[0].Flags == 1,
                            "pulse: time, alpha, scale clamped; WindowBg isn't a style colour it may blend");
                        Check(a[1].Time == DisplayListParser.MaxAnimTime && a[1].P1 == 64, "lift: time and height clamped");
                        Check(a[2].P1 == 1 && a[2].P2 == 1, "progress: to and from clamped");
                        Check(a[3].P1 == 1 && a[3].StyleColor == 21, "blend: strength clamped, Button kept");
                    }
                }
            }
            Refused4(Body4(Op4(0x4F, 0, new Pay().U32(1)), Button4(1, "x")), "an animation with a short payload");
            Refused4(Body4(Op4(0x4F, 0, new Pay().U32(1).U32(2).U8(0).U8(0).Raw(0, 0).F32(1).F32(0).F32(0).U32(0), new byte[0]), Button4(1, "x")), "an animation with a block");

            // 65 animated buttons: the window keeps 64 animations.
            l = Parsed4(Body4(Enumerable.Range(0, 65).SelectMany(k => Cat4(Anim5(0), Button4((uint)k + 1, "b" + k))).ToArray()), "65 animated buttons");
            if (l != null) Check(l.Anims.Length == 64 && l.Ops[64].AnimCount == 0 && l.Ops[63].AnimCount == 1, $"64 animations kept ({l.Anims.Length})");

            // InvisibleButton: a zero size becomes 1 (ImGui asserts on 0), flags masked.
            l = Parsed4(Body4(Op4(0x3A, 0, new Pay().U32(1).Str("ib").F32(0).F32(-1).U32(0xFF))), "an invisible button");
            if (l != null) Check(l.Ops[0].A == 1 && l.Ops[0].B == -1 && l.Ops[0].Flags == 7, "size 0 becomes 1, fill kept, buttons masked");
        }

        /// <summary>Truncations, bit flips and random bodies of a level-5 submit through the engine's parser: no throw, nothing unsafe accepted.</summary>
        private static unsafe void LevelFiveFuzz()
        {
            ScriptHud h = NewHud("F5");
            var r = new HudRecorder();
            r.Begin(h, 1500, 65536);
            uint kt = r.KeyOf("tile");
            r.Animate(1, 0, HudFormat.AnimLift, 0, HudFormat.AnimNoStyleColor, 1, 4, 0, 0);
            r.InvisibleButton(kt, "tile", 40, 40, 1);
            r.BeginDragSource(kt, 2, false);
            r.DragPayload("rynth.item", "42");
            r.Text(OpTextCode, "x");
            r.EndDragSource();
            r.BeginDropTarget(kt, 0, 0, 0, 0, 0, 0xFFFFFFFF, 0, 4);
            r.DropAccept("rynth.item", 0);
            r.EndDropTarget();
            r.Animate(2, 0, HudFormat.AnimPulse, 0, HudFormat.AnimNoStyleColor, 1, 0.5f, 0.1f, 0);
            r.BeginItemOverlay(2, 1, 6);
            r.CanvasShape(4, 0xFF0000FF, -2, 2, 6, 0, 0, 0, 0, 0);
            r.CanvasTextAligned(-2, 2, 0xFFFFFFFF, "3", 5);
            r.EndItemOverlay();
            r.BeginCanvas(100, 60);
            r.CanvasRect5(HudFormat.ShapeRectGradient, 1, 0, 0, 0, 0, 0, 0, 0, true, 2, 3, 4);
            r.CanvasPoly(HudFormat.ShapePolyline, 5, new float[] { 0, 0, 5, 5, 9, 1 }, 1, true);
            r.BeginCanvasGroup(0, 0, 50, 50, true);
            r.Animate(3, 0, HudFormat.AnimSpin, 0, HudFormat.AnimNoStyleColor, 1, 1, 0, 0);
            r.CanvasArc(20, 20, 8, 0, 4, 7, 2);
            r.CanvasImage(0, 0x1234, 0, 0, 10, 10, 0xFFFFFFFF, 2);
            r.EndCanvasGroup("EndCanvasGroup");
            r.BeginDropTarget(r.KeyOf("slot"), 1, 60, 0, 100, 40, 0, 0, 0);
            r.DropAccept("rynth.item", 0);
            r.EndDropTarget();
            r.EndCanvas();
            r.End();
            Commit(h);
            byte[] good = new byte[16];
            int len = HudFormat.WriteSubmit(ref good, new[] { h }, 1, 1);
            good = good[..len];

            int accepted = 0, refused = 0, bad = 0;
            void Try(byte[] data)
            {
                int rc;
                List<ParsedWindow> ws;
                try
                {
                    fixed (byte* p = data) rc = DisplayListParser.Parse(data.Length == 0 ? null : p, data.Length, 4000f, out _, out ws, out _);
                }
                catch (Exception ex) { bad++; if (bad <= 3) Check(false, $"Parse threw {ex.GetType().Name}: {ex.Message}"); return; }
                if (rc != 0) { refused++; return; }
                accepted++;
                foreach (ParsedWindow w in ws)
                {
                    if (w.List == null) continue;
                    string why = ReplaySafe(w.List);
                    if (why.Length > 0) { bad++; if (bad <= 3) Check(false, $"accepted list unsafe: {why}"); }
                }
            }
            Try(good);
            Check(accepted == 1, "the level-5 submit parses");
            for (int n = 0; n < good.Length; n++) Try(good[..n]);
            var rng = new Random(5555);
            for (int i = 0; i < 20000; i++)
            {
                byte[] m = (byte[])good.Clone();
                int flips = 1 + rng.Next(3);
                for (int f = 0; f < flips; f++) m[rng.Next(16, m.Length)] = (byte)rng.Next(256);
                Try(m);
            }
            Console.WriteLine($"   {accepted + refused} level-5 submits: {accepted} accepted, {refused} refused");
            Check(bad == 0, $"no throw and nothing unsafe accepted ({accepted} accepted, {refused} refused, {bad} bad)");
            Check(accepted > 1 && refused > 1000, $"the fuzz reached both outcomes ({accepted} / {refused})");
        }

        // ── Lua ─────────────────────────────────────────────────────────

        private static byte[] DropEv(uint seq, uint window, uint key, uint srcWindow, uint srcKey, float x, float y, string type, string data)
        {
            byte[] t = Encoding.UTF8.GetBytes(type), d = Encoding.UTF8.GetBytes(data);
            var p = new byte[16 + 1 + t.Length + 2 + d.Length];
            BinaryPrimitives.WriteUInt32LittleEndian(p, srcWindow);
            BinaryPrimitives.WriteUInt32LittleEndian(p.AsSpan(4), srcKey);
            BinaryPrimitives.WriteSingleLittleEndian(p.AsSpan(8), x);
            BinaryPrimitives.WriteSingleLittleEndian(p.AsSpan(12), y);
            p[16] = (byte)t.Length;
            t.CopyTo(p, 17);
            BinaryPrimitives.WriteUInt16LittleEndian(p.AsSpan(17 + t.Length), (ushort)d.Length);
            d.CopyTo(p, 19 + t.Length);
            return Ev(HudFormat.EvDrop, seq, window, key, p);
        }

        [System.Runtime.CompilerServices.UnsafeAccessor(System.Runtime.CompilerServices.UnsafeAccessorKind.Field, Name = "_uiMotion")]
        private static extern ref bool UiMotionField(RynthLuaPlugin p);

        /// <summary>The level-5 functions from Lua: the ops they record, then drops and drag states one pass late.</summary>
        private static void LuaLevelFive()
        {
            LuaHud t = LuaHudWith("""
                local ImGui = require("imgui")
                local hud = require("views").Huds.CreateHud("H")
                st = { drops = {} }
                hud.OnRender.Add(function()
                  ImGui.Animate("tile", "lift", { period = 1.4, height = 4 })
                  if ImGui.InvisibleButton("tile", { 40, 40 }) then st.clicked = true end
                  if ImGui.BeginDragDropSource() then
                    ImGui.SetDragDropPayload("rynth.item", "A")
                    ImGui.Text("dragging A")
                    ImGui.EndDragDropSource()
                  end
                  if ImGui.BeginDragDropTarget(nil, { color = 0xFFB4D035, fill = 0x2435D0B4, rounding = 7 }) then
                    local p = ImGui.AcceptDragDropPayload("rynth.item")
                    if p then st.drops[#st.drops + 1] = p.Data .. "@" .. p.X .. "," .. p.Y .. (p.SameWindow and "+" or "-") end
                    ImGui.EndDragDropTarget()
                  end
                  if ImGui.BeginItemOverlay("TopRight", "front", 6) then
                    ImGui.CanvasCircleFilled(-2, 2, 7, 0xFF867AEF)
                    ImGui.CanvasTextAligned(-2, 2, "center", 0xFFFFFFFF, "3")
                    ImGui.EndItemOverlay()
                  end
                  local pl = ImGui.GetDragDropPayload()
                  st.dragging = pl and pl.Data or false
                  ImGui.Animate("bar", "progress", { to = 0.6 })
                  ImGui.Animate("bar glow", "blend", { color = 0xFF5CBDF0, style = ImGuiCol.PlotHistogram, once = true, duration = 0.3 })
                  ImGui.ProgressBar(0.6)
                  ImGui.BeginCanvas(120, 60, "board")
                  ImGui.CanvasRectFilledMultiColor(0, 0, 120, 60, 0xFF111111, 0xFF222222, 0xFF333333, 0xFF444444)
                  ImGui.CanvasFrame(-1, 0xFF3B2B1F, 8, 1)
                  ImGui.CanvasFrameFilled(-2, 0x2435D0B4, 6, ImDrawFlags.RoundCornersTop)
                  ImGui.CanvasFrameMultiColor(0, 1, 2, 3, 4)
                  ImGui.CanvasPolyline({ { 0, 0 }, { 10, 10 }, { 20, 0 } }, 0xFFFFFFFF, 2, true)
                  ImGui.CanvasConvexPolyFilled({ 0, 0, 10, 10, 20, 0 }, 0xFFFFFFFF)
                  ImGui.Animate("spin", "spin", { period = 1, reverse = true })
                  ImGui.CanvasArc(30, 30, 10, 0, 4.5, 0xFF5CBDF0, 2)
                  ImGui.CanvasImage(0x1234, 40, 4, 72, 36, nil, 6)
                  ImGui.CanvasPushClipRect(0, 0, 60, 60)
                  ImGui.CanvasRect(1, 1, 20, 20, 0xFFFFFFFF, 4, 1, ImDrawFlags.RoundCornersTop)
                  ImGui.CanvasRectFilled(1, 1, 20, 20, 0xFFFFFFFF, 4, ImDrawFlags.RoundCornersBottom)
                  ImGui.CanvasPopClipRect()
                  if ImGui.BeginCanvasGroup(0, 0, 40, 40) then
                    ImGui.CanvasText(2, 2, 0xFFFFFFFF, "plain")
                    ImGui.EndCanvasGroup()
                  end
                  if ImGui.BeginDragDropTargetRect(80, 0, 120, 40, "slot") then
                    local p = ImGui.AcceptDragDropPayload("rynth.item")
                    if p then st.slot = p.Data .. "@" .. p.X end
                    ImGui.EndDragDropTarget()
                  end
                  ImGui.EndCanvas()
                end)
                """);
            ScriptHud h = t.Hud;
            uint kTile = Fnv("tile", h.Hash);
            uint kSlot = Fnv("slot", h.Hash);
            DisplayList l = Pass(t, "level 5 first pass");
            CheckCodes(l, new[]
            {
                ScriptOp.InvisibleButton, ScriptOp.DragSource, ScriptOp.DragPayload, ScriptOp.Text, ScriptOp.DropTarget, ScriptOp.DropAccept,
                ScriptOp.ItemOverlay, ScriptOp.CanvasShape, ScriptOp.CanvasText, ScriptOp.ProgressBar,
                ScriptOp.Canvas, ScriptOp.CanvasShape, ScriptOp.CanvasShape, ScriptOp.CanvasShape, ScriptOp.CanvasShape, ScriptOp.CanvasShape, ScriptOp.CanvasShape,
                ScriptOp.CanvasShape, ScriptOp.CanvasImage, ScriptOp.CanvasGroup, ScriptOp.CanvasShape, ScriptOp.CanvasShape,
                ScriptOp.CanvasGroup, ScriptOp.CanvasText, ScriptOp.DropTarget, ScriptOp.DropAccept,
            }, "Lua level 5");
            if (l.OpCount == 26)
            {
                ReplayOp[] o = l.Ops;
                Check(o[0].Key == kTile && o[0].AnimCount == 1 && l.Anims[o[0].AnimFirst].Kind == AnimKind.Lift, "the tile: its key and its lift");
                Check(o[1].Key == kTile && o[1].Flag == 0 && o[4].Key == kTile && o[4].Color == 0xFFB4D035 && o[4].Color2 == 0x2435D0B4 && o[4].E == 7,
                    "the source and the target on the tile; the target's highlight");
                Check(o[6].Flag == 2 && o[6].Aux == 1 && o[6].A == 6 && o[8].Aux == 5, "the overlay: top-right, front, pad 6; text centred");
                Check(o[9].AnimCount == 2 && l.Anims[o[9].AnimFirst].Kind == AnimKind.Progress && l.Anims[o[9].AnimFirst + 1].StyleColor == 44
                      && l.Anims[o[9].AnimFirst + 1].Flags == 1, "the bar: a progress and a one-time blend on PlotHistogram");
                Check(o[11].Flag == 6 && o[12].Aux == 1 && o[12].A == 1 && o[13].Flags == 48 && o[13].A == 2 && o[14].Flag == 6 && o[14].Aux == 1,
                    "a gradient, frames (grow -1, -2) and a gradient frame");
                Check(o[15].Flag == 7 && o[15].Aux == 3 && o[15].Flags == 1 && o[16].Flag == 8, "a closed polyline from pairs, a convex fill from a flat list");
                Check(o[17].Flag == 9 && o[17].AnimCount == 1 && l.Anims[o[17].AnimFirst].P1 == -1, "the arc spins backwards");
                Check(o[18].Flag == 0 && o[18].I0 == 0x1234 && o[18].E == 6, "a canvas image by icon id");
                Check(o[19].Flag == 1 && o[20].Flags == 48 && o[21].Flags == 192 && o[22].Flag == 0, "a clip rect with rounded rects; an unclipped group");
                Check(o[24].Flag == 1 && o[24].Key == kSlot && o[24].C == 120, "the rectangle target");
            }
            Check(t.Eval("st.dragging").Type == DataType.Boolean && !t.Eval("st.dragging").Boolean, "nothing dragged yet");

            // The engine reports the tile dragged, then a drop on it from this window and one on the slot.
            ApplyHudEvents(t.Plugin, Ev(HudFormat.EvDragState, 40, h.Hash, kTile, 1));
            l = Pass(t, "dragging");
            Check(t.Eval("st.dragging").ToPrintString() == "A", "GetDragDropPayload: the tile's payload while it is dragged");
            Check(l.Ops[1].Flag == 1, "the source is recorded dragging");
            ApplyHudEvents(t.Plugin, Ev(HudFormat.EvDragState, 41, h.Hash, kTile, 0)
                .Concat(DropEv(42, h.Hash, kTile, h.Hash, kTile, 12.5f, 3, "rynth.item", "A"))
                .Concat(DropEv(43, h.Hash, kSlot, 0x1234, 7, 30, 4, "rynth.item", "B"))
                .Concat(DropEv(44, h.Hash, kTile, h.Hash, kTile, 1, 1, "other.type", "C")).ToArray());
            Pass(t, "dropped");
            Check(t.Eval("#st.drops").Number == 1 && t.Eval("st.drops[1]").ToPrintString() == "A@12.5,3+", "the drop on the tile, one pass late: " + t.Eval("st.drops[1]").ToPrintString());
            Check(t.Eval("st.slot").ToPrintString() == "B@30", "the drop on the slot (canvas units): " + t.Eval("st.slot").ToPrintString());
            Check(t.Eval("st.dragging").Type == DataType.Boolean, "the drag ended");
            Pass(t, "after");
            Check(t.Eval("#st.drops").Number == 1 && h.Drops.Count == 0, "drops are taken once; one of a type nobody accepted is gone");
            ApplyHudEvents(t.Plugin, DropEv(45, h.Hash, kTile, h.Hash, kTile, 0, 0, "rynth.item", "D"));
            h.DropPendingInput();
            Check(h.Drops.Count == 0, "DropPendingInput drops waiting drops");

            // views.Motion follows UiGetInfo's bit3.
            RynthLuaPlugin vp = NewViewsPlugin(TempFile(), "Srv|Alice");
            UiAvailableField(vp) = true;
            UiInfoAtField(vp) = long.MaxValue;
            var vs = new Script(CoreModules.Preset_SoftSandbox);
            var vctx = new ScriptContext("m", null, string.Empty, new ScriptManifest(), new LuaScriptHost(_ => { }, (_, _) => { }));
            vs.Globals["views"] = CreateViewsModule(vp, vs, vctx);
            DynValue motion = vs.DoString("return views.Motion");
            Check(motion.Type == DataType.Boolean && motion.Boolean, "views.Motion is true by default");
            UiMotionField(vp) = false;
            Check(vs.DoString("return views.Motion").Type == DataType.Boolean && !vs.DoString("return views.Motion").Boolean, "views.Motion false when the engine's motion is off");

            // Errors.
            h.OnRender.Clear();
            t.Host.Lua!.DoString("""
                local ImGui = require("imgui")
                local hud = require("views").Huds.CreateHud("H")
                hud.OnRender.Add(function()
                  local function e(f, ...) local ok, m = pcall(f, ...); errs[#errs + 1] = ok and "ok" or tostring(m) end
                  errs = {}
                  ImGui.Text("plain")
                  e(ImGui.BeginDragDropSource)
                  e(ImGui.SetDragDropPayload, "t", "d")
                  e(function() ImGui.BeginDragDropSource(0, "s"); local ok, m = pcall(ImGui.SetDragDropPayload, "_x", "d"); ImGui.EndDragDropSource(); error(m, 0) end)
                  e(ImGui.AcceptDragDropPayload, "t")
                  e(ImGui.BeginDragDropTargetRect, 0, 0, 1, 1, "r")
                  e(ImGui.Animate, "a", "wobble")
                  e(ImGui.Animate, "a", "progress", {})
                  e(ImGui.InvisibleButton, "ib", { 0, 10 })
                  e(function() ImGui.BeginCanvas(10, 10); local ok, m = pcall(ImGui.CanvasPolyline, { 1, 1 }, 0xFFFFFFFF); ImGui.EndCanvas(); error(m, 0) end)
                  e(ImGui.BeginItemOverlay, "Middle")
                  e(function() for i = 1, 5 do ImGui.Animate("x" .. i, "pulse") end end)
                  ImGui.Text("takes the four")
                  e(ImGui.SetDragDropPayload, string.rep("t", 33), "d")
                end)
                """);
            RunPass(t.Plugin, h);
            Check(h.LastError == null, "the error pass ran: " + h.LastError);
            string[] want =
            {
                "BeginDragDropSource() needs an id here: the item before it has none",
                "SetDragDropPayload() works only directly between BeginDragDropSource()",
                "a payload type is 1 to 32 characters and doesn't start with '_'",
                "AcceptDragDropPayload() works only directly between BeginDragDropTarget()",
                "BeginDragDropTargetRect works inside a BeginCanvas()",
                "kind wobble isn't one of",
                "needs opts.to",
                "InvisibleButton needs a size that isn't 0",
                "1 points (2 to 64)",
                "anchor Middle isn't one of",
                "at most 4 animations on one item",
                "SetDragDropPayload() works only directly between",
            };
            for (int i = 0; i < want.Length; i++)
            {
                string got = t.Eval($"errs[{i + 1}]").CastToString() ?? "nil";
                Check(got.Contains(want[i]), $"error {i + 1}: '{got}' should contain '{want[i]}'");
            }

            // An engine at op level 4: a clear error.
            UiOpLevelField(t.Plugin) = 4;
            h.OnRender.Clear();
            t.Host.Lua!.DoString("""
                local ImGui = require("imgui")
                require("views").Huds.CreateHud("H").OnRender.Add(function() ImGui.Animate("a", "pulse"); ImGui.Text("x") end)
                """);
            RunPass(t.Plugin, h);
            Check(h.LastError != null && h.LastError.Contains("ImGui.Animate needs a newer RynthCore engine (script windows op level 5; this engine has 4)"),
                "level-4 engine: a clear error: " + h.LastError);
            UiOpLevelField(t.Plugin) = HudFormat.OpLevel;
        }

        // ── The example ─────────────────────────────────────────────────

        /// <summary>
        /// pack-board.lua at op level 5: its list carries overlays, drag sources, drop targets, gradients, icons and
        /// animations; a drop on a pack makes the moved tile lift and the settle spinner turn; at op level 4 it
        /// draws its plain board without an error.
        /// </summary>
        private static void PackBoardChecks(RynthLuaPlugin p, LuaScriptHost host, ScriptHud h)
        {
            int rc = Parse(new[] { h }, out var w, out string err, out _);
            if (rc != 0 || w[0].List == null) { Check(false, "pack-board: parsed: " + err); return; }
            DisplayList l = w[0].List!;
            Check(ReplaySafe(l).Length == 0, "pack-board: safe to replay: " + ReplaySafe(l));
            bool Has(ScriptOp c, Func<ReplayOp, bool>? f = null) => Enumerable.Range(0, l.OpCount).Any(i => l.Ops[i].Code == c && (f == null || f(l.Ops[i])));
            Check(Has(ScriptOp.ItemOverlay) && Has(ScriptOp.DragSource) && Has(ScriptOp.DropTarget) && Has(ScriptOp.InvisibleButton)
                  && Has(ScriptOp.CanvasImage) && Has(ScriptOp.CanvasShape, o => o.Flag == 6) && l.Anims.Length > 0,
                "pack-board: overlays, drag sources, drop targets, tiles, icons, gradients and animations");
            Check(!l.Anims.Any(a => a.Kind == AnimKind.Lift), "pack-board: nothing lifts before anything moves");

            // Drop the first main-pack tile on the first side pack's card: it moves (lifts) and the spinner turns.
            int src = Enumerable.Range(0, l.OpCount).First(i => l.Ops[i].Code == ScriptOp.DragSource);
            int dataOp = src + 1;
            string data = S(l, l.Ops[dataOp].Str2, l.Ops[dataOp].Str2Len);
            int target = Enumerable.Range(0, l.OpCount).Last(i => l.Ops[i].Code == ScriptOp.DropTarget
                && Enumerable.Range(i + 1, l.Ops[i].EndIndex - i - 1).Any(k => S(l, l.Ops[k].Str, l.Ops[k].StrLen) == "rynth.pack"));
            ApplyHudEvents(p, DropEv(950, h.Hash, l.Ops[target].Key, h.Hash, l.Ops[src].Key, 4, 4, "rynth.pack", data));
            RunHudPasses(p);
            Check(h.LastError == null, "pack-board: the drop pass: " + h.LastError);
            h.PassNow = true;   // the pass that took the drop had drawn that pack already; the next one shows the move
            RunHudPasses(p);
            rc = Parse(new[] { h }, out w, out err, out _);
            if (rc != 0 || w[0].List == null) { Check(false, "pack-board: parsed after the drop: " + err); return; }
            l = w[0].List!;
            Check(l.Anims.Any(a => a.Kind == AnimKind.Lift) && l.Anims.Any(a => a.Kind == AnimKind.Spin), "pack-board: the moved tile lifts and the settle spinner turns");
            Check(ReplaySafe(l).Length == 0, "pack-board after the drop: safe to replay: " + ReplaySafe(l));

            // Op level 4: the plain board.
            UiOpLevelField(p) = 4;
            h.PassNow = true;
            RunHudPasses(p);
            Check(h.LastError == null && h.OpCount > 0, "pack-board at op level 4: draws without an error: " + h.LastError);
            rc = Parse(new[] { h }, out w, out err, out _);
            if (rc == 0 && w[0].List != null)
            {
                DisplayList l4 = w[0].List!;
                Check(!Enumerable.Range(0, l4.OpCount).Any(i => l4.Ops[i].Code is ScriptOp.ItemOverlay or ScriptOp.DragSource or ScriptOp.DropTarget
                    or ScriptOp.InvisibleButton or ScriptOp.CanvasImage or ScriptOp.CanvasGroup) && l4.Anims.Length == 0, "pack-board at op level 4: no level-5 ops");
            }
            UiOpLevelField(p) = HudFormat.OpLevel;
            Check(!host.ConsoleText().Contains("error", StringComparison.OrdinalIgnoreCase), "pack-board: no error in the console: " + host.ConsoleText());
        }
    }
}
