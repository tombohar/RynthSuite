using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using MoonSharp.Interpreter;
using RynthCore.Engine.UI.ScriptWindows;
using RynthCore.Plugin.RynthLua;

namespace RynthLua.ScriptWindowsTests
{
    /// <summary>
    /// Op level 3 (2026-11-25, Docs/RYNTHLUA_WINDOWS_DESIGN.md §10): tables, tab bars, style vars,
    /// fonts, SetNextItemWidth, BeginDisabled, RadioButton, plots and the canvas, from the recorder and
    /// the Lua API through the engine's parser, the hostile cases, and the events (tab selection,
    /// table sort, radio clicks) one pass late.
    /// </summary>
    internal static partial class Program
    {
        private const byte OpTextCode = 0x01;

        /// <summary>Op level 3 block ops (their children follow them).</summary>
        private static bool IsLevelThreeBlock(ScriptOp c) =>
            c is ScriptOp.Table or ScriptOp.TabBar or ScriptOp.TabItem or ScriptOp.Disabled or ScriptOp.Canvas;

        /// <summary>
        /// What the replay relies on for the level-3 ops: what belongs where (a tab bar holds only tabs,
        /// a canvas only shapes, table calls only directly in a table, nothing in a table before its first
        /// row or cell, column setup only before rows and within the column count), and the values in range.
        /// Empty when safe.
        /// </summary>
        private static string ReplaySafeLevelThree(DisplayList l)
        {
            var scopes = new Stack<(ScriptOp Kind, int End, int Columns, int Setups, bool Cell)>();
            scopes.Push((ScriptOp.End, l.OpCount, 0, 0, false));
            for (int i = 0; i < l.OpCount; i++)
            {
                while (scopes.Count > 1 && i >= scopes.Peek().End) scopes.Pop();
                ReplayOp o = l.Ops[i];
                var top = scopes.Pop();
                bool tableOp = o.Code is ScriptOp.TableSetupColumn or ScriptOp.TableHeadersRow or ScriptOp.TableNextRow
                    or ScriptOp.TableNextColumn or ScriptOp.TableSetColumnIndex;
                // Op level 5: an overlay and a group hold canvas ops too, and a canvas holds images, groups and region targets.
                bool canvasOp = DisplayListParser.IsCanvasOp(o.Code);
                bool canvasScope = top.Kind is ScriptOp.Canvas or ScriptOp.ItemOverlay or ScriptOp.CanvasGroup;
                if (top.Kind == ScriptOp.TabBar && o.Code != ScriptOp.TabItem) return $"op {i} ({o.Code}) directly in a tab bar";
                if (o.Code == ScriptOp.TabItem && top.Kind != ScriptOp.TabBar) return $"op {i} TabItem outside a tab bar";
                if (canvasScope && !canvasOp && o.Code != ScriptOp.DropTarget) return $"op {i} ({o.Code}) in a canvas";
                if (canvasOp && !canvasScope) return $"op {i} ({o.Code}) outside a canvas";
                if (tableOp && top.Kind != ScriptOp.Table) return $"op {i} ({o.Code}) not directly in a table";
                if (top.Kind == ScriptOp.Table)
                {
                    if (!tableOp && !top.Cell) return $"op {i} ({o.Code}) before the table's first cell";
                    if (o.Code == ScriptOp.TableSetColumnIndex && !top.Cell) return $"op {i} TableSetColumnIndex before a row";
                    if (o.Code == ScriptOp.TableSetupColumn)
                    {
                        if (top.Cell) return $"op {i} TableSetupColumn after the first row";
                        if (++top.Setups > top.Columns) return $"op {i} TableSetupColumn past the column count";
                        if ((o.Flags & 24) == 24) return $"op {i} both WidthFixed and WidthStretch";
                    }
                    else if (tableOp) top.Cell = true;
                    if (o.Code == ScriptOp.TableSetColumnIndex && (o.I0 < 0 || o.I0 >= top.Columns)) return $"op {i} column index {o.I0}";
                }
                scopes.Push(top);

                switch (o.Code)
                {
                    case ScriptOp.Table:
                        if (o.I0 < 1 || o.I0 > DisplayListParser.MaxTableColumns) return $"op {i} table columns {o.I0}";
                        if ((o.Flags & 57344) > 32768) return $"op {i} table sizing field 0x{o.Flags & 57344:X}";
                        if ((o.Flags & (16 | 32 | 262144 | 1048576 | 67108864)) != 0) return $"op {i} table flags 0x{o.Flags:X}";
                        if (o.Str < 0) return $"op {i} table without its id";
                        break;
                    case ScriptOp.Plot:
                        if (o.I1 < 0 || o.I1 > DisplayListParser.MaxPlotValues) return $"op {i} plot count {o.I1}";
                        if ((o.I0 & 3) != 0 || o.I0 < 0 || o.I0 + o.I1 * 4 > l.Pool.Length) return $"op {i} plot values outside the pool";
                        for (int k = 0; k < o.I1; k++)
                            if (!float.IsFinite(BitConverter.ToSingle(l.Pool, o.I0 + k * 4))) return $"op {i} plot value {k}";
                        if (o.D < 0) return $"op {i} plot height";
                        break;
                    case ScriptOp.PushStyleVar:
                        if (!DisplayListParser.IsAllowedStyleVar(o.Aux, out bool vec2) || vec2 != (o.Flag == 1)) return $"op {i} style var {o.Aux}";
                        break;
                    case ScriptOp.PushFont:
                        if (o.Aux >= (int)ScriptFont.Count) return $"op {i} font {o.Aux}";
                        break;
                    case ScriptOp.CanvasShape:
                        if (o.Flag > (byte)CanvasShapeKind.Arc) return $"op {i} shape {o.Flag}";
                        float rounding = BitConverter.Int32BitsToSingle(o.I0), thickness = BitConverter.Int32BitsToSingle(o.I1);
                        if (!(rounding >= 0) || !(thickness >= 0 && thickness <= 64)) return $"op {i} rounding / thickness";
                        if (o.Flag is (byte)CanvasShapeKind.Circle or (byte)CanvasShapeKind.CircleFilled && o.C < 0) return $"op {i} negative radius";
                        break;
                    case ScriptOp.Canvas:
                        if (o.A < 0 || o.B < 0) return $"op {i} canvas size";
                        break;
                }
                if (o.Code is ScriptOp.Table or ScriptOp.TabBar or ScriptOp.TabItem or ScriptOp.Canvas or ScriptOp.Disabled or ScriptOp.Child or ScriptOp.TreeNode
                    || IsLevelFourBlock(o.Code) || IsLevelFiveBlock(o.Code))
                    scopes.Push((o.Code, o.EndIndex, o.Code == ScriptOp.Table ? o.I0 : 0, 0, false));
            }
            return string.Empty;
        }

        private static float PoolFloat(DisplayList l, ReplayOp o, int k) => BitConverter.ToSingle(l.Pool, o.I0 + k * 4);

        /// <summary>Every level-3 op from the recorder through the engine's parser, with its clamps and masks.</summary>
        private static void LevelThreeOps()
        {
            ScriptHud h = NewHud("L3");
            var r = new HudRecorder();
            r.Begin(h, 1500, 65536);
            uint krb = r.KeyOf("rb");
            r.RadioButton(krb, "rb", true);
            r.Plot(false, "pl", new float[] { 1, 2, 3 }, 1, "ov", float.NaN, 10, 100, 40);   // offset 1: 2, 3, 1
            r.Plot(true, "ph", Enumerable.Range(0, 600).Select(i => (float)i).ToList(), 0, "", 0, float.NaN, 0, 0);
            r.PushStyleVar(12, 4, 0);      // FrameRounding
            r.PushStyleVar(14, 1e6f, 2);   // ItemSpacing, x clamped to 40
            r.PushStyleVar(2, 9, 9);       // WindowPadding: not on the whitelist, dropped (and its pop)
            r.PushStyleVar(0, 5, 0);       // Alpha, clamped to 1
            r.PopStyleVar(4);
            r.PushFont(3);
            r.PushFont(200);               // not a face: dropped, and its pop
            r.PopFont();
            r.PopFont();
            r.SetNextItemWidth(120);
            r.BeginDisabled(true);
            r.Text(OpTextCode, "d");
            r.EndDisabled();
            r.BeginCanvas(100, 20);
            r.CanvasShape(2, 0xFF00FF00, 0, 0, 50, 20, 0, 0, 4, 0);
            r.CanvasShape(3, 0xFFFFFFFF, 10, 10, 5, 0, 0, 0, 0, 1000);   // thickness clamped to 64
            r.CanvasText(2, 3, 0xFFFFFFFF, "pill");
            r.EndCanvas();
            uint kt = r.KeyOf("tbl");
            r.BeginTable(kt, "tbl", 3, 8 | 64 | 1920 | 16, 0, 0, 0, -2);   // Sortable RowBg Borders + NoSavedSettings (dropped)
            r.TableSetupColumn("A", 8 | 16, 1);    // stretch beats fixed
            r.TableSetupColumn("B", 16, 60);
            r.TableHeadersRow();
            r.TableNextRow(0);
            r.TableNextColumn();
            r.Text(OpTextCode, "a1");
            r.TableSetColumnIndex(2);
            r.Text(OpTextCode, "c1");
            r.EndTable();
            uint kbar = r.KeyOf("bar");
            r.BeginTabBar(kbar, "bar", 1);
            uint kt1 = r.KeyOf("One");
            Check(r.NextTabIsFirst(), "the bar's first tab is first");
            r.TabItem(kt1, "One", 0, true);
            r.Text(OpTextCode, "one");
            r.EndTabItem();
            uint kt2 = r.KeyOf("Two");
            Check(!r.NextTabIsFirst(), "the second isn't");
            r.TabItem(kt2, "Two", 64 | 128 | 1, false);   // Leading beats Trailing; UnsavedDocument dropped
            r.EndTabBar();
            r.End();
            Check(!h.ScopeWarned, "balanced");
            Commit(h);
            DisplayList l = ParseOne(h);
            CheckCodes(l, new[]
            {
                ScriptOp.RadioButton, ScriptOp.Plot, ScriptOp.Plot, ScriptOp.PushStyleVar, ScriptOp.PushStyleVar, ScriptOp.PushStyleVar,
                ScriptOp.PopStyleVar, ScriptOp.PushFont, ScriptOp.PopFont, ScriptOp.SetNextItemWidth, ScriptOp.Disabled, ScriptOp.Text,
                ScriptOp.Canvas, ScriptOp.CanvasShape, ScriptOp.CanvasShape, ScriptOp.CanvasText,
                ScriptOp.Table, ScriptOp.TableSetupColumn, ScriptOp.TableSetupColumn, ScriptOp.TableHeadersRow, ScriptOp.TableNextRow,
                ScriptOp.TableNextColumn, ScriptOp.Text, ScriptOp.TableSetColumnIndex, ScriptOp.Text,
                ScriptOp.TabBar, ScriptOp.TabItem, ScriptOp.Text, ScriptOp.TabItem,
            }, "level 3");
            ReplayOp[] o = l.Ops;
            Check(o[0].Key == krb && S(l, o[0].Str, o[0].StrLen) == "rb" && o[0].Flag == 1, "RadioButton: key, label, active");
            Check(o[1].Flag == 0 && S(l, o[1].Str, o[1].StrLen) == "pl" && S(l, o[1].Str2, o[1].Str2Len) == "ov"
                  && o[1].A == float.MaxValue && o[1].B == 10 && o[1].C == 100 && o[1].D == 40 && o[1].I1 == 3, "PlotLines: label, overlay, auto min, max, size, count");
            Check(PoolFloat(l, o[1], 0) == 2 && PoolFloat(l, o[1], 1) == 3 && PoolFloat(l, o[1], 2) == 1, "the values offset is applied (ImGui's ring buffer)");
            Check(o[2].Flag == 1 && o[2].I1 == 512 && PoolFloat(l, o[2], 0) == 88 && PoolFloat(l, o[2], 511) == 599
                  && o[2].A == 0 && o[2].B == float.MaxValue && o[2].Str2 < 0, "PlotHistogram: the last 512 values, auto max, no overlay");
            Check(o[3].Aux == 12 && o[3].Flag == 0 && o[3].A == 4, "PushStyleVar FrameRounding (a float)");
            Check(o[4].Aux == 14 && o[4].Flag == 1 && o[4].A == 40 && o[4].B == 2, "PushStyleVar ItemSpacing (a Vector2, clamped)");
            Check(o[5].Aux == 0 && o[5].A == 1, "PushStyleVar Alpha clamped to 1");
            Check(o[6].Aux == 3, $"PopStyleVar pops the 3 real pushes ({o[6].Aux})");
            Check(o[7].Aux == 3 && o[8].Aux == 1, "PushFont Large; the unknown face and its pop are dropped");
            Check(o[9].A == 120, "SetNextItemWidth");
            Check(o[10].Flag == 1 && o[10].EndIndex == 12, "Disabled holds its text");
            Check(o[12].A == 100 && o[12].B == 20 && o[12].EndIndex == 16, "Canvas: size, its three shapes");
            Check(o[13].Flag == 2 && o[13].Color == 0xFF00FF00 && o[13].C == 50 && o[13].D == 20 && BitConverter.Int32BitsToSingle(o[13].I0) == 4, "RectFilled with rounding");
            Check(o[14].Flag == 3 && o[14].C == 5 && BitConverter.Int32BitsToSingle(o[14].I1) == 64, "Circle: radius, thickness clamped");
            Check(S(l, o[15].Str, o[15].StrLen) == "pill" && o[15].A == 2 && o[15].B == 3, "CanvasText");
            Check(o[16].Key == kt && o[16].I0 == 3 && o[16].Flags == (8 | 64 | 1920) && o[16].I1 == -2 && o[16].EndIndex == 25, $"Table: key, columns, flags masked, sort unknown (0x{o[16].Flags:X})");
            Check(o[17].Flags == 8 && o[17].A == 1 && S(l, o[17].Str, o[17].StrLen) == "A", "TableSetupColumn: WidthStretch beats WidthFixed");
            Check(o[18].Flags == 16 && o[18].A == 60, "TableSetupColumn: fixed width");
            Check(o[23].I0 == 2, "TableSetColumnIndex");
            Check(o[25].Flags == 1 && o[25].EndIndex == 29, "TabBar: flags, its two tabs");
            Check(o[26].Key == kt1 && o[26].Flag == 1 && o[26].LastOpen == 1 && o[26].EndIndex == 28, "TabItem recorded selected, with its content");
            Check(o[28].Key == kt2 && o[28].Flag == 0 && o[28].Flags == 64 && o[28].EndIndex == 29, "TabItem recorded unselected: empty; Leading beats Trailing");
            Check(ReplaySafe(l).Length == 0, "the list is safe to replay: " + ReplaySafe(l));
            Check(DisplayListParser.OpLevel == HudFormat.OpLevel && HudFormat.OpLevel >= 4, "recorder and engine at the same op level (4 or later)");
        }

        /// <summary>Record-time errors for the new blocks: what belongs where, and the End calls.</summary>
        private static void LevelThreeMismatches()
        {
            ScriptHud h = NewHud("M3");
            var r = new HudRecorder();
            r.Begin(h, 1500, 65536);
            Throws(() => r.EndTable(), "EndTable() without a matching BeginTable()");
            Throws(() => r.EndTabItem(), "EndTabItem() without a selected BeginTabItem()");
            Throws(() => r.TableNextRow(0), "go between BeginTable() and EndTable()");
            Throws(() => r.TabItem(1, "x", 0, true), "BeginTabItem() outside a BeginTabBar()");
            Throws(() => r.CanvasText(0, 0, 0, "x"), "only inside a BeginCanvas()");
            Throws(() => r.PopFont(), "PopFont() without a PushFont()");
            r.PushStyleVar(12, 1, 0);
            Throws(() => r.PopStyleVar(2), "pops more than were pushed");
            r.PopStyleVar(1);
            Throws(() => r.BeginTable(1, "t", 0, 0, 0, 0, 0, -2), "0 columns");
            Throws(() => r.BeginTable(1, "t", 33, 0, 0, 0, 0, -2), "33 columns");

            r.BeginTable(r.KeyOf("t"), "t", 2, 0, 0, 0, 0, -2);
            Throws(() => r.Text(OpTextCode, "x"), "call TableNextRow() or TableNextColumn() before");
            Throws(() => r.TableSetColumnIndex(0), "before the table's first row: call TableNextRow() first");
            r.TableSetupColumn("a", 0, 0);
            r.TableSetupColumn("b", 0, 0);
            Throws(() => r.TableSetupColumn("c", 0, 0), "more times than the table has columns (2)");
            r.TableNextRow(0);
            Throws(() => r.TableSetupColumn("late", 0, 0), "after the table's first row");
            Throws(() => r.TableSetColumnIndex(2), "the table has columns 0 to 1");
            r.TableNextColumn();
            r.BeginChild(r.KeyOf("c"), "c", 0, 0, false, 0);
            Throws(() => r.TableNextColumn(), "not inside a block in one of its cells");
            Check(r.CurrentTable(out uint tk) && tk == Fnv("t", h.Hash), "TableGetSortSpecs finds the table from inside a cell's block");
            Throws(() => r.EndTable(), "EndTable() inside an open BeginChild(); call EndChild() first");
            r.EndChild();
            r.EndTable();

            r.BeginTabBar(r.KeyOf("bar"), "bar", 0);
            Throws(() => r.Text(OpTextCode, "x"), "only BeginTabItem() goes directly inside a BeginTabBar()");
            Throws(() => r.EndTabItem(), "EndTabItem() inside an open BeginTabBar(); call EndTabBar() first");
            r.TabItem(r.KeyOf("one"), "one", 0, true);
            Throws(() => r.EndTabBar(), "EndTabBar() inside an open BeginTabItem(); call EndTabItem() first");
            r.EndTabItem();
            r.EndTabBar();

            r.BeginCanvas(10, 10);
            Throws(() => r.Text(OpTextCode, "x"), "only the Canvas* calls draw inside a BeginCanvas()");
            Throws(() => r.BeginCanvas(1, 1), "only the Canvas* calls");
            r.EndCanvas();
            r.BeginDisabled(true);
            Throws(() => r.EndCanvas(), "EndCanvas() inside an open BeginDisabled(); call EndDisabled() first");
            r.EndDisabled();
            r.End();
            Check(!h.ScopeWarned, "balanced after the errors");
            Commit(h);
            DisplayList l = ParseOne(h);
            Check(ReplaySafe(l).Length == 0, "safe to replay: " + ReplaySafe(l));

            // Left open: the recorder closes the blocks (and the style and font pushes) with one warning.
            ScriptHud h2 = NewHud("Open3");
            r.Begin(h2, 1500, 65536);
            r.PushFont(1);
            r.BeginTabBar(r.KeyOf("b"), "b", 0);
            r.TabItem(r.KeyOf("x"), "x", 0, true);
            r.PushStyleVar(12, 2, 0);
            r.BeginTable(r.KeyOf("t"), "t", 1, 0, 0, 0, 0, -2);
            r.End();
            Check(h2.ScopeWarned, "an unclosed table, tab and bar are closed with a warning");
            Commit(h2);
            DisplayList l2 = ParseOne(h2);
            Check(ReplaySafe(l2).Length == 0, "safe to replay: " + ReplaySafe(l2));
        }

        /// <summary>Hand-made hostile level-3 ops: refused, dropped, or accepted only in a safe shape.</summary>
        private static void LevelThreeHostile()
        {
            DisplayList? Parsed(byte[] body, string what)
            {
                int rc = ParseBody(body, out var w, out string err);
                Check(rc == 0 && w[0].List != null, $"{what}: parsed ({rc}: {err})");
                if (rc != 0 || w[0].List == null) return null;
                Check(ReplaySafe(w[0].List!).Length == 0, $"{what}: safe to replay: {ReplaySafe(w[0].List!)}");
                return w[0].List;
            }
            void Refused(byte[] body, string what)
            {
                int rc = ParseBody(body, out _, out string err);
                Check(rc != 0, $"{what}: refused ({rc}: {err})");
            }
            static byte[] Op(byte code, Pay payload, byte[]? block = null)
            {
                var b = new List<byte> { code, (byte)(block != null ? 1 : 0) };
                byte[] p = payload.Bytes;
                b.AddRange(BitConverter.GetBytes((ushort)p.Length));
                b.AddRange(p);
                if (block != null)
                {
                    b.AddRange(BitConverter.GetBytes((uint)block.Length));
                    b.AddRange(block);
                }
                return b.ToArray();
            }
            static byte[] Body(params byte[][] ops) => ops.SelectMany(x => x).Concat(new byte[] { 0, 0, 0, 0 }).ToArray();
            static byte[] Cat(params byte[][] ops) => ops.SelectMany(x => x).ToArray();
            byte[] Text(string s) => Op(0x01, new Pay().Str(s));
            byte[] Table(int cols, uint flags, byte[] block, int sort = -2) =>
                Op(0x50, new Pay().U32(7).Str("t").U8((byte)cols).U32(flags).F32(0).F32(0).F32(0).I32(sort), block);
            byte[] NextRow() => Op(0x53, new Pay().F32(0));
            byte[] NextCol() => Op(0x54, new Pay());
            byte[] Setup(string label, uint flags) => Op(0x51, new Pay().Str(label).U32(flags).F32(0));
            byte[] SetCol(int i) => Op(0x55, new Pay().U8((byte)i));
            byte[] TabBar(byte[] block) => Op(0x56, new Pay().Str("b").U32(uint.MaxValue), block);
            byte[] TabItem(string label, byte sel, byte[] block) => Op(0x57, new Pay().U32(9).Str(label).U32(uint.MaxValue).U8(sel), block);
            byte[] Canvas(byte[] block) => Op(0x44, new Pay().F32(50).F32(-5), block);
            byte[] Shape(byte kind, float c, float thickness) => Op(0x58, new Pay().U8(kind).U32(0xFFFFFFFF).F32(0).F32(0).F32(c).F32(1).F32(0).F32(0).F32(-3).F32(thickness));
            byte[] Plot(ushort count, float v) => Op(0x2F, new Pay().U8(7).Str("p").Str("").U8(0).F32(0).F32(1).F32(-1).F32(1e30f).Raw(BitConverter.GetBytes(count)).Raw(Enumerable.Repeat(BitConverter.GetBytes(v), count).SelectMany(x => x).ToArray()));

            // A tab bar keeps only its tabs; a tab outside a bar is dropped.
            DisplayList? l = Parsed(Body(TabBar(Cat(Text("loose"), TabItem("a", 1, Text("in a")))), TabItem("b", 1, Text("stray")), Text("after")), "tab bar with a loose text, a stray tab");
            if (l != null)
            {
                CheckCodes(l, new[] { ScriptOp.TabBar, ScriptOp.TabItem, ScriptOp.Text, ScriptOp.Text }, "tab bar");
                Check(l.Ops[0].Flags == (1 | 4 | 8 | 16 | 32 | 64 | 128), $"TabBar flags masked, ResizeDown kept over Scroll (0x{l.Ops[0].Flags:X})");
                Check(l.Ops[1].Flags == (2 | 16 | 32 | 64) && l.Ops[1].Flag == 1, $"TabItem flags masked, Leading kept over Trailing (0x{l.Ops[1].Flags:X})");
                Check(S(l, l.Ops[3].Str, l.Ops[3].StrLen) == "after", "...the stray tab and its content dropped");
            }

            // A canvas keeps only its shapes; shapes outside one are dropped; values clamped.
            l = Parsed(Body(Canvas(Cat(Text("no"), Shape(3, -5, 1000), Shape(99, 1, 1), Shape(0, 1e30f, 1))), Shape(1, 1, 1)), "canvas with a text, wild shapes, a shape outside");
            if (l != null)
            {
                CheckCodes(l, new[] { ScriptOp.Canvas, ScriptOp.CanvasShape, ScriptOp.CanvasShape }, "canvas");
                Check(l.Ops[0].A == 50 && l.Ops[0].B == 0, "canvas size clamped to 0..max");
                Check(l.Ops[1].C == 0 && BitConverter.Int32BitsToSingle(l.Ops[1].I1) == 64 && BitConverter.Int32BitsToSingle(l.Ops[1].I0) == 0, "circle: radius 0, thickness 64, rounding 0");
                Check(l.Ops[2].C == 4000, "a line's far point clamped to the display max");
            }

            // A table: nothing before its first cell, setups only first and within the count, row calls
            // only directly in it, a column index within the count.
            l = Parsed(Body(Table(2, uint.MaxValue, Cat(
                    Text("early"), Setup("a", 8 | 16), Setup("b", 0), Setup("c", 0), SetCol(0), NextRow(), Setup("late", 0),
                    NextCol(), Text("cell"), SetCol(5), SetCol(1),
                    Op(0x40, new Pay().U32(3).Str("child").F32(0).F32(0).U8(0).U32(0), Cat(NextRow(), Text("in child"))))),
                NextRow(), SetCol(0)), "a table with early content, extra setups, wild columns and nested row calls");
            if (l != null)
            {
                CheckCodes(l, new[]
                {
                    ScriptOp.Table, ScriptOp.TableSetupColumn, ScriptOp.TableSetupColumn, ScriptOp.TableNextRow, ScriptOp.TableNextColumn,
                    ScriptOp.Text, ScriptOp.TableSetColumnIndex, ScriptOp.Child, ScriptOp.Text,
                }, "table");
                Check((l.Ops[0].Flags & 57344) == 0 && (l.Ops[0].Flags & 16) == 0, $"Table: a bad sizing field cleared, NoSavedSettings dropped (0x{l.Ops[0].Flags:X})");
                Check(l.Ops[1].Flags == 8, "WidthStretch beats WidthFixed");
                Check(l.Ops[6].I0 == 1, "only the in-range column index is kept");
            }
            foreach (int cols in new[] { 0, 33 })
            {
                l = Parsed(Body(Table(cols, 0, Cat(NextRow(), NextCol(), Text("x"))), Text("after")), $"a {cols}-column table");
                if (l != null) CheckCodes(l, new[] { ScriptOp.Text }, $"{cols} columns: dropped with its rows");
            }
            l = Parsed(Body(Table(1, 8, NextRow(), sort: 6)), "a table with a known sort");
            if (l != null) Check(l.Ops[0].I1 == 6, "the known sort is kept for the replay");
            Refused(Body(Op(0x50, new Pay().U32(7).Str("t").U8(1).U32(0).F32(0).F32(0).F32(0), NextRow())), "a table without its sort field");

            // Plots: the count and the values checked.
            Refused(Body(Plot(513, 1)), "a plot of 513 values");
            Refused(Body(Plot(3, float.NaN)), "a plot with a NaN value");
            Refused(Body(Op(0x2F, new Pay().U8(0).Str("p").Str("").U8(0).F32(0).F32(1).F32(0).F32(0).Raw(BitConverter.GetBytes((ushort)4)).F32(1))), "a plot cut short");
            l = Parsed(Body(Plot(512, 2)), "a plot of 512 values with a wild kind and size");
            if (l != null) Check(l.Ops[0].Flag == 1 && l.Ops[0].I1 == 512 && l.Ops[0].C == -1 && l.Ops[0].D == 4000, "kind as a bool; width -1 kept (fill), height clamped");

            // Style vars and fonts: off-list pushes dropped with their pops, values clamped.
            l = Parsed(Body(
                Op(0x34, new Pay().Raw(2, 0).F32(1).F32(1)), Op(0x34, new Pay().Raw(14, 0).F32(-5).F32(1e9f)), Op(0x35, new Pay().U8(9)),
                Op(0x36, new Pay().U8(10)), Op(0x36, new Pay().U8(9)), Op(0x37, new Pay().U8(2)), Op(0x37, new Pay().U8(1))),
                "style vars and fonts, some off the list");
            if (l != null)
            {
                CheckCodes(l, new[] { ScriptOp.PushStyleVar, ScriptOp.PopStyleVar, ScriptOp.PushFont, ScriptOp.PopFont }, "style and fonts");
                Check(l.Ops[0].Aux == 14 && l.Ops[0].A == 0 && l.Ops[0].B == 40, "ItemSpacing clamped to 0..40");
                Check(l.Ops[1].Aux == 1 && l.Ops[3].Aux == 1, "pops count only the real pushes");
            }
            Refused(Body(Op(0x34, new Pay().Raw(0, 0).F32(float.PositiveInfinity).F32(0))), "a style var that isn't finite");
        }

        /// <summary>The Lua side: views.OpLevel and views.Icons, every level-3 function, the events and errors.</summary>
        private static void LuaLevelThree()
        {
            RynthLuaPlugin p = NewViewsPlugin(TempFile(), "Srv|Alice");
            UiAvailableField(p) = true;
            UiInfoAtField(p) = long.MaxValue;
            ViewsRig r = ViewsWith(p, """
                views = require("views"); ImGui = require("imgui")
                hud = views.Huds.CreateHud("Rich"); hud.Visible = true
                st = { radio = 0 }
                r = {}
                errs = nil
                local function e(f, ...)
                  local ok, m = pcall(f, ...)
                  errs[#errs + 1] = ok and "ok" or tostring(m)
                end
                hud.OnRender.Add(function()
                  r.lvl = views.OpLevel
                  ImGui.Text(views.Icons.Coins .. " 12")
                  r.rb = ImGui.RadioButton("Plain", true)
                  r.rbc, st.radio = ImGui.RadioButton("Two", st.radio, 2)
                  ImGui.PlotLines("Lines", {1, 2, 3}, 0, "xp/h")
                  ImGui.PlotHistogram("Hist", {3, 1}, 0, nil, 0, 5, Vector2.new(80, 30))
                  ImGui.PushStyleVar(ImGuiStyleVar.FrameRounding, 4)
                  ImGui.PushStyleVar("ItemSpacing", Vector2.new(6, 2))
                  ImGui.PushFont("Large"); ImGui.Text("big"); ImGui.PopFont()
                  ImGui.PushFont("NoSuchFont"); ImGui.PopFont()
                  ImGui.PopStyleVar(2)
                  ImGui.SetNextItemWidth(120)
                  ImGui.BeginDisabled(); ImGui.Button("off"); ImGui.EndDisabled()
                  local ok, w, h = ImGui.BeginCanvas(100, 20)
                  r.cw, r.ch = w, h
                  ImGui.CanvasRectFilled(0, 0, w, h, 0xFF203040, 4)
                  ImGui.CanvasRect(0, 0, w, h, Vector4.new(1, 1, 1, 1), 4, 2)
                  ImGui.CanvasLine(0, 10, 100, 10, 0xFFFFFFFF)
                  ImGui.CanvasCircle(10, 10, 5, 0xFFFFFFFF, 2)
                  ImGui.CanvasCircleFilled(20, 10, 3, 0xFF00FF00)
                  ImGui.CanvasTriangleFilled(30, 0, 40, 20, 20, 20, 0xFF0000FF)
                  ImGui.CanvasText(2, 3, 0xFFFFFFFF, "run ", 3)
                  ImGui.EndCanvas()
                  if ImGui.BeginTable("Stats", 2, ImGuiTableFlags.Sortable + ImGuiTableFlags.RowBg) then
                    ImGui.TableSetupColumn("Name", ImGuiTableColumnFlags.WidthStretch)
                    ImGui.TableSetupColumn("Kills", ImGuiTableColumnFlags.WidthFixed, 50)
                    ImGui.TableHeadersRow()
                    st.specs = ImGui.TableGetSortSpecs()
                    for i = 1, 2 do
                      ImGui.TableNextRow()
                      ImGui.TableNextColumn(); ImGui.Text("row" .. i)
                      ImGui.TableNextColumn(); ImGui.Text(tostring(i * 10))
                    end
                    ImGui.EndTable()
                  end
                  if ImGui.BeginTabBar("Tabs") then
                    r.t1 = ImGui.BeginTabItem("Run", st.selRun and ImGuiTabItemFlags.SetSelected or nil)
                    if r.t1 then ImGui.Text("run tab"); ImGui.EndTabItem() end
                    r.t2 = ImGui.BeginTabItem("Stats")
                    if r.t2 then ImGui.Text("stats tab"); ImGui.EndTabItem() end
                    ImGui.EndTabBar()
                  end
                  if errs then
                    e(ImGui.EndTabItem)
                    e(ImGui.TableNextRow)
                    e(function() ImGui.BeginTabBar("b"); local ok, m = pcall(ImGui.Text, "x"); ImGui.EndTabBar(); error(m, 0) end)
                    e(ImGui.PushStyleVar, "WindowPadding", Vector2.new(1, 1))
                    e(ImGui.PushStyleVar, "Alpha", Vector2.new(1, 1))
                    e(ImGui.PushStyleVar, "FramePadding", 3)
                    e(ImGui.PopFont)
                    e(ImGui.CanvasLine, 0, 0, 1, 1, 0xFFFFFFFF)
                    e(function() ImGui.BeginCanvas(10, 10); local ok, m = pcall(ImGui.Text, "x"); ImGui.EndCanvas(); error(m, 0) end)
                    e(function() ImGui.BeginTable("t2", 2); local ok, m = pcall(ImGui.Text, "x"); ImGui.EndTable(); error(m, 0) end)
                    e(ImGui.BeginTable, "t3", 0)
                    e(function() ImGui.BeginTable("t4", 1); ImGui.TableNextRow(); local ok, m = pcall(ImGui.TableSetupColumn, "late"); ImGui.EndTable(); error(m, 0) end)
                    e(ImGui.BeginTabItem, "x", true)
                    e(ImGui.BeginTabItem, "x")
                    e(ImGui.TableGetSortSpecs)
                    e(ImGui.PlotLines, "p", "notatable")
                    e(function() ImGui.BeginTable("t5", 1); ImGui.TableNextRow(); ImGui.TableNextColumn(); local ok, m = pcall(ImGui.EndTabBar); ImGui.EndTable(); error(m, 0) end)
                    e(function() ImGui.PushStyleColor(ImGuiCol.TableRowBg, 0xFF000000); ImGui.PopStyleColor() end)
                  end
                end)
                """);
            ScriptHud h = r.Hud("Rich");
            string coins = IconGlyphs.All.First(g => g.Name == "Coins").Glyph;
            Check(r.Eval("views.Icons.Coins").String == coins && r.Eval("views.Icons.NoSuchIcon").IsNil(), "views.Icons: a baked glyph by name; an unknown name is nil");
            Check(IconGlyphs.All.Length > 100 && IconGlyphs.All.All(g => g.Glyph.Length == 1 && g.Glyph[0] >= '' && g.Glyph[0] <= ''),
                $"views.Icons: {IconGlyphs.All.Length} glyphs, all in the private use area");
            Check(r.Eval("views.OpLevel").Number == HudFormat.OpLevel, "views.OpLevel: the recorder's level");

            RunPass(p, h);
            Check(h.LastError == null, "pass ok: " + h.LastError);
            h.BodyDirty = true;
            DisplayList l = ParseOne(h);
            CheckCodes(l, new[]
            {
                ScriptOp.Text, ScriptOp.RadioButton, ScriptOp.RadioButton, ScriptOp.Plot, ScriptOp.Plot,
                ScriptOp.PushStyleVar, ScriptOp.PushStyleVar, ScriptOp.PushFont, ScriptOp.Text, ScriptOp.PopFont, ScriptOp.PopStyleVar,
                ScriptOp.SetNextItemWidth, ScriptOp.Disabled, ScriptOp.Button,
                ScriptOp.Canvas, ScriptOp.CanvasShape, ScriptOp.CanvasShape, ScriptOp.CanvasShape, ScriptOp.CanvasShape,
                ScriptOp.CanvasShape, ScriptOp.CanvasShape, ScriptOp.CanvasText,
                ScriptOp.Table, ScriptOp.TableSetupColumn, ScriptOp.TableSetupColumn, ScriptOp.TableHeadersRow,
                ScriptOp.TableNextRow, ScriptOp.TableNextColumn, ScriptOp.Text, ScriptOp.TableNextColumn, ScriptOp.Text,
                ScriptOp.TableNextRow, ScriptOp.TableNextColumn, ScriptOp.Text, ScriptOp.TableNextColumn, ScriptOp.Text,
                ScriptOp.TabBar, ScriptOp.TabItem, ScriptOp.Text, ScriptOp.TabItem,
            }, "Lua level 3");
            ReplayOp[] o = l.Ops;
            Check(S(l, o[0].Str, o[0].StrLen) == coins + " 12", "an icon in a text op");
            Check(o[1].Flag == 1 && o[2].Flag == 0, "RadioButton(label, active) and (label, v, v_button) with v ~= v_button");
            Check(o[3].I1 == 3 && S(l, o[3].Str2, o[3].Str2Len) == "xp/h" && o[3].A == float.MaxValue && o[3].B == float.MaxValue, "PlotLines: values, overlay, automatic scale");
            Check(o[4].Flag == 1 && o[4].I1 == 2 && o[4].A == 0 && o[4].B == 5 && o[4].C == 80 && o[4].D == 30 && o[4].Str2 < 0, "PlotHistogram: nil overlay, min, max, size");
            Check(o[5].Aux == 12 && o[6].Aux == 14 && o[6].A == 6 && o[6].B == 2 && o[10].Aux == 2, "PushStyleVar by enum and by name; PopStyleVar(2)");
            Check(o[7].Aux == 3, "PushFont(\"Large\"); the unknown face is dropped with its pop");
            Check(o[12].Flag == 1, "BeginDisabled() disables");
            Check(r.Eval("r.cw").Number == 100 && r.Eval("r.ch").Number == 20, "BeginCanvas returns its size");
            Check(o[15].Flag == 2 && o[16].Flag == 1 && o[17].Flag == 0 && o[18].Flag == 3 && o[19].Flag == 4 && o[20].Flag == 5, "the six shapes");
            Check(o[16].Color == 0xFFFFFFFF && BitConverter.Int32BitsToSingle(o[16].I1) == 2 && o[20].E == 20 && o[20].F == 20, "Rect: Vector4 colour, thickness; triangle's third point");
            Check(S(l, o[21].Str, o[21].StrLen) == "run 3", "CanvasText joins its text arguments");
            uint ktab = Fnv("Stats", h.Hash);
            Check(o[22].Key == ktab && o[22].I0 == 2 && o[22].Flags == (8 | 64) && o[22].I1 == -2, "BeginTable: key, columns, flags, sort unknown");
            Check(o[23].Flags == 8 && o[24].Flags == 16 && o[24].A == 50, "TableSetupColumn flags and width");
            Check(r.Eval("st.specs").IsNil(), "no sort reported yet: TableGetSortSpecs is nil");
            uint kbar = Fnv("Tabs", h.Hash);
            uint kRun = Fnv("Run", kbar), kStats = Fnv("Stats", kbar);
            Check(o[37].Key == kRun && o[37].Flag == 1 && o[39].Key == kStats && o[39].Flag == 0, "the bar's first tab is selected by default");
            Check(r.Eval("r.t1").CastToBool() && !r.Eval("r.t2").CastToBool(), "BeginTabItem: true for the first tab only");
            Check(r.Eval("r.lvl").Number == HudFormat.OpLevel, "views.OpLevel inside a pass");
            Check(ReplaySafe(l).Length == 0, "safe to replay: " + ReplaySafe(l));

            // The player: picks "Two", the Stats tab, and sorts the table by Kills, descending.
            byte[] events = Ev(HudFormat.EvClicked, 1, h.Hash, Fnv("Two", h.Hash), 1, 0, 0)
                .Concat(Ev(HudFormat.EvOpen, 2, h.Hash, kStats, 1))
                .Concat(Ev(HudFormat.EvOpen, 3, h.Hash, kRun, 0))
                .Concat(Ev(HudFormat.EvInt, 4, h.Hash, ktab, Le(1 * 4 + 2))).ToArray();
            ApplyHudEvents(p, events);
            RunPass(p, h);
            Check(h.LastError == null, "pass 2 ok: " + h.LastError);
            Check(r.Eval("r.rbc").CastToBool() && r.Eval("st.radio").Number == 2, "RadioButton(label, v, 2) after the click: changed, 2");
            Check(!r.Eval("r.t1").CastToBool() && r.Eval("r.t2").CastToBool(), "the Stats tab is selected now");
            Check(r.Eval("st.specs.SpecsDirty").CastToBool() && r.Eval("st.specs.ColumnIndex").Number == 1 && r.Eval("st.specs.SortDirection").Number == 2
                  && !r.Eval("st.specs.Ascending").CastToBool() && r.Eval("st.specs.SpecsCount").Number == 1 && r.Eval("st.specs.Specs[1].ColumnIndex").Number == 1,
                "TableGetSortSpecs: dirty, column 1, descending");
            h.BodyDirty = true;
            l = ParseOne(h);
            Check(l.Ops[2].Flag == 1, "the radio list carries the new choice");
            Check(l.Ops[22].I1 == 6, "the table records the sort it knows");
            int tabBar = Array.FindIndex(l.Ops, 0, l.OpCount, x => x.Code == ScriptOp.TabBar);
            Check(tabBar > 0 && l.Ops[tabBar + 1].Flag == 0 && l.Ops[tabBar + 2].Key == kStats && l.Ops[tabBar + 2].Flag == 1 && l.Ops[tabBar + 3].Code == ScriptOp.Text,
                "the Stats tab's content is recorded, Run's isn't");
            RunPass(p, h);
            Check(!r.Eval("r.rbc").CastToBool() && r.Eval("st.radio").Number == 2, "one pass later: no change, still 2");
            Check(!r.Eval("st.specs.SpecsDirty").CastToBool() && r.Eval("st.specs.ColumnIndex").Number == 1, "the sort is kept, no longer dirty");

            // SetSelected from code: Run is selected at once and stays so.
            r.Do("st.selRun = true");
            RunPass(p, h);
            Check(r.Eval("r.t1").CastToBool(), "SetSelected: the Run tab is selected this pass");
            r.Do("st.selRun = nil");
            ApplyHudEvents(p, Ev(HudFormat.EvOpen, 5, h.Hash, kStats, 0));
            RunPass(p, h);
            Check(r.Eval("r.t1").CastToBool() && !r.Eval("r.t2").CastToBool(), "...and after it: Run selected, Stats not");

            // Argument and nesting errors inside a pass.
            r.Do("errs = {}");
            RunPass(p, h);
            Check(h.LastError == null, "the error pass ran: " + h.LastError);
            string[] errs = Enumerable.Range(1, 18).Select(i => r.Eval($"errs[{i}]").CastToString() ?? "nil").ToArray();
            string[] want =
            {
                "EndTabItem() without a selected BeginTabItem()",
                "go between BeginTable() and EndTable()",
                "only BeginTabItem() goes directly inside a BeginTabBar()",
                "style var WindowPadding isn't supported",
                "takes a number",
                "takes a Vector2",
                "PopFont() without a PushFont()",
                "only inside a BeginCanvas()",
                "only the Canvas* calls draw inside a BeginCanvas()",
                "call TableNextRow() or TableNextColumn() before",
                "0 columns",
                "after the table's first row",
                "BeginTabItem(label, p_open) isn't supported yet",
                "BeginTabItem() outside a BeginTabBar()",
                "works only between BeginTable() and EndTable()",
                "values must be a table of numbers",
                "EndTabBar() inside an open BeginTable(); call EndTable() first",
                "ok",
            };
            for (int i = 0; i < want.Length; i++)
                Check(errs[i].Contains(want[i]), $"error {i + 1}: '{errs[i]}' should contain '{want[i]}'");
            r.Do("errs = nil");
            Check(!h.ScopeWarned, "the errors left nothing open");

            // An engine at op level 2: views.OpLevel says so, and the level-3 functions refuse.
            UiOpLevelField(p) = 2;
            Check(r.Eval("views.OpLevel").Number == 2, "views.OpLevel on a level-2 engine: 2");
            RunPass(p, h);
            Check(h.LastError != null && h.LastError.Contains("ImGui.RadioButton needs a newer RynthCore engine (script windows op level 3; this engine has 2)"),
                "level-2 engine: a clear error: " + h.LastError);
            UiOpLevelField(p) = HudFormat.OpLevel;
            RunPass(p, h);
            Check(h.LastError == null, "back on a level-3 engine the pass works: " + h.LastError);
            UiAvailableField(p) = false;
            Check(r.Eval("views.OpLevel").Number == 0, "views.OpLevel without windows: 0");
            UiAvailableField(p) = true;
        }
    }
}
