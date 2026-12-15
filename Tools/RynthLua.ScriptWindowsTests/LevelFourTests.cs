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
    /// Op level 4 (2026-11-26, Docs/RYNTHLUA_WINDOWS_DESIGN.md §11): views.World markers (kept, placed in
    /// the player's landblock frame every tick, within budgets), labels in the world list, rich tooltips,
    /// item state, popups / menus / combos / modals and the clickable canvas.
    /// </summary>
    internal static partial class Program
    {
        /// <summary>Op level 4 block ops (their children follow them).</summary>
        private static bool IsLevelFourBlock(ScriptOp c) => c is ScriptOp.ItemTooltip or ScriptOp.Popup or ScriptOp.Combo2 or ScriptOp.Menu;

        /// <summary>
        /// What the replay relies on for the level-4 ops: a tooltip holds display ops only (at any depth),
        /// item state only on ops that can report it, a menu only in a popup, combo or menu (no child window
        /// between), popups with a kind ImGui has and a name, combo flags ImGui accepts. Empty when safe.
        /// </summary>
        private static string ReplaySafeLevelFour(DisplayList l)
        {
            var scopes = new Stack<(int End, bool Tooltip, bool MenuHost)>();
            scopes.Push((l.OpCount, false, false));
            for (int i = 0; i < l.OpCount; i++)
            {
                while (scopes.Count > 1 && i >= scopes.Peek().End) scopes.Pop();
                ReplayOp o = l.Ops[i];
                (_, bool inTip, bool host) = scopes.Peek();
                if (inTip && !DisplayListParser.AllowedInTooltip(o.Code)) return $"op {i} ({o.Code}) in a tooltip";
                if (o.Item != 0 && !DisplayListParser.CanReportItem(o.Code)) return $"op {i} ({o.Code}) reports item state";
                if (o.Item > 3) return $"op {i} item bits 0x{o.Item:X}";
                if (o.Code == ScriptOp.Menu && !host) return $"op {i} Menu outside a popup, combo or menu";
                if (o.Code == ScriptOp.Popup && (o.Aux > 3 || o.StrLen == 0)) return $"op {i} popup kind {o.Aux} / empty id";
                if (o.Code == ScriptOp.Combo2 && DisplayListParser.SaneComboFlags(o.Flags) != o.Flags) return $"op {i} combo flags 0x{o.Flags:X}";
                if (o.EndIndex > i + 1)
                {
                    bool childHost = o.Code is ScriptOp.Popup or ScriptOp.Combo2 or ScriptOp.Menu || (host && o.Code != ScriptOp.Child);
                    scopes.Push((o.EndIndex, inTip || o.Code == ScriptOp.ItemTooltip, childHost));
                }
            }
            return string.Empty;
        }

        /// <summary>A raw op with its header flags (bit0 block, bit1 wants item state, bit2 known hovered).</summary>
        private static byte[] Op4(byte code, byte flags, Pay payload, byte[]? block = null)
        {
            var b = new List<byte> { code, (byte)(flags | (block != null ? 1 : 0)) };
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

        private static byte[] Body4(params byte[][] ops) => ops.SelectMany(x => x).Concat(new byte[] { 0, 0, 0, 0 }).ToArray();
        private static byte[] Cat4(params byte[][] ops) => ops.SelectMany(x => x).ToArray();
        private static byte[] Text4(string s, byte flags = 0) => Op4(0x01, flags, new Pay().Str(s));
        private static byte[] Button4(uint key, string label, byte flags = 0) => Op4(0x20, flags, new Pay().U32(key).Str(label).F32(0).F32(0).U8(0));

        private static DisplayList? Parsed4(byte[] body, string what)
        {
            int rc = ParseBody(body, out var w, out string err);
            Check(rc == 0 && w[0].List != null, $"{what}: parsed ({rc}: {err})");
            if (rc != 0 || w[0].List == null) return null;
            Check(ReplaySafe(w[0].List!).Length == 0, $"{what}: safe to replay: {ReplaySafe(w[0].List!)}");
            return w[0].List;
        }

        private static void Refused4(byte[] body, string what)
        {
            int rc = ParseBody(body, out _, out string err);
            Check(rc != 0, $"{what}: refused ({rc}: {err})");
        }

        // ── Tooltips and item state ─────────────────────────────────────

        /// <summary>The recorder: tooltip blocks, ImGui's last item (given back after a tooltip) and the item-state marks.</summary>
        private static void LevelFourTooltipOps()
        {
            ScriptHud h = NewHud("L4");
            var r = new HudRecorder();
            r.Begin(h, 1500, 65536);
            uint kb = r.KeyOf("b");
            r.Button(kb, "b", 0, 0, false);
            r.BeginTooltip(now: false);
            r.Text(OpTextCode, "tip");
            uint kt = r.KeyOf("tt");
            r.BeginTable(kt, "tt", 2, 0, 0, 0, 0, -2);
            r.TableNextRow(0);
            r.TableNextColumn();
            r.Text(OpTextCode, "a");
            r.EndTable();
            r.EndTooltip();
            Check(r.LastItemKey == kb, "after a tooltip the last item is the button again");
            r.WantLastItem(true);
            r.Text(OpTextCode, "x");
            Check(r.LastItemKey == 0, "text has no key");
            r.WantLastItem(true);   // nothing to mark
            r.BeginTooltip(now: true);
            r.Text(OpTextCode, "now");
            r.EndTooltip();
            uint ks = r.KeyOf("s");
            r.Selectable(ks, "s", false, 0, 0, 0);
            r.WantLastItem(false);
            uint kc = r.KeyOf("c");
            r.BeginChild(kc, "c", 0, 0, false, 0);
            r.Button(r.KeyOf("in"), "in", 0, 0, false);
            r.EndChild();
            Check(r.LastItemKey == 0, "after a child window the last item has no key");
            uint kn = r.KeyOf("n");
            r.TreeNode(kn, "n", 0, recordedOpen: false);
            Check(r.LastItemKey == kn, "a closed tree node is the last item");
            r.End();
            Commit(h);
            DisplayList l = ParseOne(h);
            CheckCodes(l, new[]
            {
                ScriptOp.Button, ScriptOp.ItemTooltip, ScriptOp.Text, ScriptOp.Table, ScriptOp.TableNextRow, ScriptOp.TableNextColumn,
                ScriptOp.Text, ScriptOp.Text, ScriptOp.ItemTooltip, ScriptOp.Text, ScriptOp.Selectable, ScriptOp.Child, ScriptOp.Button,
                ScriptOp.TreeNode,
            }, "tooltips");
            ReplayOp[] o = l.Ops;
            Check(o[0].Item == 3, $"the button: report its state, known hovered ({o[0].Item})");
            Check(o[1].Flag == 0 && o[1].EndIndex == 7 && o[8].Flag == 1, "BeginItemTooltip (0) holds the table; BeginTooltip (1)");
            Check(o[7].Item == 0, "text never reports state");
            Check(o[10].Item == 1, $"the selectable: report, not hovered ({o[10].Item})");
            Check(ReplaySafe(l).Length == 0, "safe to replay: " + ReplaySafe(l));

            // Record-time errors: no input in a tooltip, at any depth; EndTooltip pairs.
            r.Begin(h, 1500, 65536);
            r.BeginTooltip(now: false);
            Throws(() => r.Button(r.KeyOf("no"), "no", 0, 0, false), "a tooltip only shows things");
            Throws(() => r.BeginTooltip(now: true), "a tooltip only shows things");
            Throws(() => r.BeginChild(r.KeyOf("ch"), "ch", 0, 0, false, 0), "a tooltip only shows things");
            r.BeginTable(r.KeyOf("t"), "t", 1, 0, 0, 0, 0, -2);
            r.TableNextRow(0);
            r.TableNextColumn();
            Throws(() => r.Checkbox(r.KeyOf("cb"), "cb", true), "a tooltip only shows things");
            Throws(() => r.SetItemTooltip("x"), "a tooltip only shows things");
            r.EndTable();
            Throws(() => r.EndChild(), "inside an open BeginItemTooltip() / BeginTooltip(); call EndTooltip() first");
            r.EndTooltip();
            Throws(() => r.EndTooltip(), "EndTooltip() without a matching BeginItemTooltip() or BeginTooltip()");
            r.End();
            Check(!h.ScopeWarned, "the errors left nothing open");
        }

        /// <summary>Hand-made level-4 tooltip and item-state ops: input in a tooltip dropped, item bits only where they mean something.</summary>
        private static void LevelFourTooltipHostile()
        {
            DisplayList? l = Parsed4(Body4(
                Op4(0x45, 0, new Pay().U8(7), Cat4(Text4("ok"), Button4(5, "no"), Op4(0x45, 0, new Pay().U8(0), Text4("nested")),
                    Op4(0x40, 0, new Pay().U32(6).Str("c").F32(0).F32(0).U8(0).U32(0), Text4("in child")),
                    Op4(0x50, 0, new Pay().U32(7).Str("t").U8(1).U32(0).F32(0).F32(0).F32(0).I32(-2),
                        Cat4(Op4(0x53, 0, new Pay().F32(0)), Op4(0x54, 0, new Pay()), Text4("cell"), Button4(8, "cell button"))))),
                Text4("after")), "a tooltip with a button, a nested tooltip, a child window and a table");
            if (l != null)
            {
                CheckCodes(l, new[] { ScriptOp.ItemTooltip, ScriptOp.Text, ScriptOp.Table, ScriptOp.TableNextRow, ScriptOp.TableNextColumn, ScriptOp.Text, ScriptOp.Text }, "tooltip");
                Check(l.Ops[0].Flag == 1 && l.Ops[0].EndIndex == 6, "a wild tooltip kind becomes 1; the input is dropped, the table kept");
                Check(S(l, l.Ops[6].Str, l.Ops[6].StrLen) == "after", "...and what follows the tooltip is outside it");
            }
            Refused4(Body4(Op4(0x45, 0, new Pay().U8(0))), "a tooltip without its block");
            Refused4(Body4(Op4(0x45, 0, new Pay(), Text4("x"))), "a tooltip with a short payload");

            l = Parsed4(Body4(Text4("plain", 2 | 4), Button4(1, "a", 2), Button4(2, "b", 2 | 4), Button4(3, "c", 4)), "item-state bits");
            if (l != null)
                Check(l.Ops[0].Item == 0 && l.Ops[1].Item == 1 && l.Ops[2].Item == 3 && l.Ops[3].Item == 0,
                    $"only a widget with a key reports; hovered only with the report bit ({l.Ops[0].Item} {l.Ops[1].Item} {l.Ops[2].Item} {l.Ops[3].Item})");
        }

        /// <summary>The tooltip and item-state functions from Lua, with Item events one pass late.</summary>
        private static void LuaTooltipsAndItems()
        {
            LuaHud t = LuaHudWith("""
                local ImGui = require("imgui")
                local hud = require("views").Huds.CreateHud("H")
                st = {}
                hud.OnRender.Add(function()
                  ImGui.Button("Go")
                  st.hov = ImGui.IsItemHovered()
                  st.clk = ImGui.IsItemClicked()
                  st.rclk = ImGui.IsItemClicked(1)
                  st.dbl = ImGui.IsItemDoubleClicked()
                  if ImGui.BeginItemTooltip() then
                    ImGui.Text("tip")
                    ImGui.EndTooltip()
                  end
                  st.after = ImGui.IsItemHovered()
                  ImGui.Text("plain")
                  st.text = ImGui.IsItemHovered()
                  ImGui.SetTooltip("now ", 2)
                end)
                """);
            ScriptHud h = t.Hud;
            uint kgo = Fnv("Go", h.Hash);
            DisplayList l = Pass(t, "first pass");
            CheckCodes(l, new[] { ScriptOp.Button, ScriptOp.ItemTooltip, ScriptOp.Text, ScriptOp.Text, ScriptOp.ItemTooltip, ScriptOp.Text }, "Lua tooltips");
            Check(l.Ops[0].Key == kgo && l.Ops[0].Item == 1, $"IsItemHovered asks for the button's state ({l.Ops[0].Item})");
            Check(l.Ops[4].Flag == 1 && S(l, l.Ops[5].Str, l.Ops[5].StrLen) == "now 2", "SetTooltip: a tooltip shown now with the joined text");
            Check(!t.Eval("st.hov").CastToBool() && !t.Eval("st.clk").CastToBool() && !t.Eval("st.text").CastToBool(), "nothing hovered or clicked yet");
            Check(Count(t.Host.ConsoleText(), "works on the widget before it when it has an ID") == 1, "one note for IsItemHovered on text: " + t.Host.ConsoleText());

            // Hovered and right-clicked.
            ApplyHudEvents(t.Plugin, Ev(HudFormat.EvItem, 10, h.Hash, kgo, HudFormat.ItemHovered | HudFormat.ItemRight));
            l = Pass(t, "hovered");
            Check(t.Eval("st.hov").CastToBool() && t.Eval("st.after").CastToBool(), "IsItemHovered: true (after the tooltip too: it gives the button back)");
            Check(t.Eval("st.rclk").CastToBool() && !t.Eval("st.clk").CastToBool() && !t.Eval("st.dbl").CastToBool(), "IsItemClicked(1): the right click; no left, no double");
            Check(l.Ops[0].Item == 3, "the list says the script knows it hovered");
            Pass(t, "a pass later");
            Check(t.Eval("st.hov").CastToBool() && !t.Eval("st.rclk").CastToBool(), "still hovered; the click was taken once");

            // A double click (its first click too), then the mouse leaves.
            ApplyHudEvents(t.Plugin, Ev(HudFormat.EvItem, 11, h.Hash, kgo, HudFormat.ItemHovered | HudFormat.ItemLeft | HudFormat.ItemDouble));
            Pass(t, "double click");
            Check(t.Eval("st.clk").CastToBool() && t.Eval("st.dbl").CastToBool(), "IsItemClicked and IsItemDoubleClicked");
            ApplyHudEvents(t.Plugin, Ev(HudFormat.EvItem, 12, h.Hash, kgo, 0));
            l = Pass(t, "left");
            Check(!t.Eval("st.hov").CastToBool() && l.Ops[0].Item == 1, "not hovered any more");

            // A click for an item the pass doesn't ask about is gone after the pass.
            ApplyHudEvents(t.Plugin, Ev(HudFormat.EvItem, 13, h.Hash, 0x1234, HudFormat.ItemLeft));
            Pass(t, "stray");
            Check(h.ItemClicks.Count == 0, "a stray item click is dropped");

            // Hidden: pending clicks go.
            ApplyHudEvents(t.Plugin, Ev(HudFormat.EvItem, 14, h.Hash, kgo, HudFormat.ItemLeft));
            h.DropPendingInput();
            Check(h.ItemClicks.Count == 0, "DropPendingInput drops item clicks");

            // An engine at op level 3: a clear error.
            UiOpLevelField(t.Plugin) = 3;
            RunPass(t.Plugin, h);
            Check(h.LastError != null && h.LastError.Contains("ImGui.IsItemHovered needs a newer RynthCore engine (script windows op level 4; this engine has 3)"),
                "level-3 engine: a clear error: " + h.LastError);
            UiOpLevelField(t.Plugin) = HudFormat.OpLevel;
        }

        // ── Popups, combos, menus ───────────────────────────────────────

        /// <summary>The recorder: the four popup kinds, combos, menus and menu items through the engine's parser.</summary>
        private static void LevelFourPopupOps()
        {
            ScriptHud h = NewHud("P4");
            var r = new HudRecorder();
            r.Begin(h, 1500, 65536);
            uint kb = r.KeyOf("Row");
            r.Selectable(kb, "Row", false, 0, 0, 0);
            uint kc = r.KeyOf("ctx");
            r.BeginPopup(HudFormat.PopupContextItem, kc, "ctx", 1 | 128 | 1024, recordedOpen: true, 0, 0);
            uint km = r.KeyOf("Route");
            r.BeginMenu(km, "Route", true);
            r.MenuItem(r.KeyOf("Auto"), "Auto", "", true, true);
            r.MenuItem(r.KeyOf("Once"), "Once", "Ctrl+O", false, false);
            r.EndMenu();
            Check(r.LastItemKey == km, "after a menu the last item is the menu");
            Check(r.CurrentPopup(out uint cur, out int closeAt) && cur == kc, "the current popup");
            r.PatchCloseRequest(closeAt, 77);
            r.EndPopup();
            Check(r.LastItemKey == kb, "after a popup the last item is the row again");
            r.BeginPopup(HudFormat.PopupContextWindow, r.KeyOf("win"), "win", 256 | 31, false, 0, 0);
            r.EndPopup();
            uint kp = r.KeyOf("Pick");
            r.BeginPopup(HudFormat.PopupPlain, kp, "Pick", 64 | 1 << 20, false, 5, 0);
            r.Text(OpTextCode, "a plain popup");
            r.EndPopup();
            r.BeginPopup(HudFormat.PopupModal, r.KeyOf("Clear?"), "Clear?", 64, false, 6, 0);
            r.Button(r.KeyOf("Yes"), "Yes", 0, 0, false);
            r.EndPopup();
            uint kcombo = r.KeyOf("Route##c");
            r.BeginCombo(kcombo, "Route##c", "Auto", 2 | 8 | 32 | 64);
            r.Selectable(r.KeyOf("x"), "x", true, 0, 0, 0);
            r.EndCombo();
            r.End();
            Commit(h);
            DisplayList l = ParseOne(h);
            CheckCodes(l, new[]
            {
                ScriptOp.Selectable, ScriptOp.Popup, ScriptOp.Menu, ScriptOp.MenuItem, ScriptOp.MenuItem,
                ScriptOp.Popup, ScriptOp.Popup, ScriptOp.Text, ScriptOp.Popup, ScriptOp.Button, ScriptOp.Combo2, ScriptOp.Selectable,
            }, "popups");
            ReplayOp[] o = l.Ops;
            Check(o[1].Aux == 0 && o[1].Key == kc && o[1].Flag == 1 && o[1].LastOpen == 1 && o[1].Flags == (1 | 128) && o[1].I1 == 77,
                $"context item popup: key, recorded open, flags masked (0x{o[1].Flags:X}), the patched close request ({o[1].I1})");
            Check(o[1].EndIndex == 5 && o[2].EndIndex == 5, "the popup holds the menu and its items");
            Check(o[2].Key == km && o[2].Flag == 1, "BeginMenu: key, enabled");
            Check(o[3].Flag == 1 && o[3].Aux == 1 && o[3].Str2 < 0 && o[4].Flag == 0 && o[4].Aux == 0 && S(l, o[4].Str2, o[4].Str2Len) == "Ctrl+O",
                "MenuItem: selected, enabled, the shortcut (none = no string)");
            Check(o[5].Aux == 1 && o[5].Flags == (256 | 1), $"context window popup: NoOpenOverItems kept, a wild button becomes right (0x{o[5].Flags:X})");
            Check(o[6].Aux == 2 && o[6].Key == kp && o[6].I0 == 5 && o[6].Flags == 64, "plain popup: the open request, window flags masked");
            Check(o[8].Aux == 3 && o[8].I0 == 6 && S(l, o[8].Str, o[8].StrLen) == "Clear?", "the modal and its title");
            Check(o[10].Key == kcombo && S(l, o[10].Str2, o[10].Str2Len) == "Auto" && o[10].Flags == (2 | 32),
                $"BeginCombo: the preview; one height (the smallest), NoArrowButton wins over NoPreview (0x{o[10].Flags:X})");
            Check(ReplaySafe(l).Length == 0, "safe to replay: " + ReplaySafe(l));

            // Record-time errors.
            r.Begin(h, 1500, 65536);
            Throws(() => r.BeginMenu(r.KeyOf("m"), "m", true), "BeginMenu() goes inside a popup, a combo or another menu");
            r.BeginPopup(HudFormat.PopupPlain, r.KeyOf("p"), "p", 0, false, 0, 0);
            r.BeginChild(r.KeyOf("ch"), "ch", 0, 0, false, 0);
            Throws(() => r.BeginMenu(r.KeyOf("m2"), "m2", true), "BeginMenu() goes inside a popup");
            r.EndChild();
            Throws(() => r.EndCombo(), "inside an open BeginPopup*(); call EndPopup() first");
            r.EndPopup();
            Throws(() => r.EndPopup(), "EndPopup() without a matching BeginPopup()");
            Check(!r.CurrentPopup(out _, out _), "no current popup outside one");
            r.BeginTooltip(now: false);
            Throws(() => r.MenuItem(r.KeyOf("mi"), "mi", "", false, true), "a tooltip only shows things");
            Throws(() => r.BeginPopup(HudFormat.PopupPlain, r.KeyOf("p2"), "p2", 0, false, 0, 0), "a tooltip only shows things");
            r.EndTooltip();
            r.End();
            Check(!h.ScopeWarned, "the errors left nothing open");
        }

        /// <summary>Hand-made popup, combo and menu ops: what ImGui would assert on is dropped or fixed.</summary>
        private static void LevelFourPopupHostile()
        {
            byte[] Popup(byte kind, string id, uint flags, byte[] block) =>
                Op4(0x46, 0, new Pay().U8(kind).U32(3).Str(id).U32(flags).U8(9).Raw(BitConverter.GetBytes((ushort)1)).Raw(BitConverter.GetBytes((ushort)0)), block);
            byte[] Menu(string label, byte[] block) => Op4(0x4A, 0, new Pay().U32(4).Str(label).U8(5), block);
            byte[] MenuItem(string label) => Op4(0x4B, 0, new Pay().U32(5).Str(label).Str("").U8(1).U8(1));
            byte[] Combo(uint flags, byte[] block) => Op4(0x49, 0, new Pay().U32(6).Str("c").Str("p").U32(flags), block);

            DisplayList? l = Parsed4(Body4(
                Menu("stray", MenuItem("in a stray menu")),
                Popup(9, "newer kind", 0, Text4("a newer kind's content")),
                Popup(2, "", 0, Text4("no name")),
                Popup(0, "ok", 0xFFFFFFFF, Cat4(Menu("sub", MenuItem("deep")),
                    Op4(0x40, 0, new Pay().U32(6).Str("c").F32(0).F32(0).U8(0).U32(0), Menu("in a child", MenuItem("x"))))),
                Combo(0xFFFFFFFF, Menu("in a combo", MenuItem("y"))),
                Op4(0x45, 0, new Pay().U8(0), Cat4(Popup(2, "in a tooltip", 0, Text4("t")), MenuItem("tip item"), Combo(0, Text4("tc")), Text4("kept")))),
                "stray menu, unknown kind, no name, menu in a child, wild flags, popups in a tooltip");
            if (l != null)
            {
                CheckCodes(l, new[]
                {
                    ScriptOp.Popup, ScriptOp.Menu, ScriptOp.MenuItem, ScriptOp.Child,
                    ScriptOp.Combo2, ScriptOp.Menu, ScriptOp.MenuItem,
                    ScriptOp.ItemTooltip, ScriptOp.Text,
                }, "hostile popups");
                Check(l.Ops[0].Flag == 1 && l.Ops[0].Flags == (1 | 128 | 256), $"recorded open normalised; context flags masked, button right (0x{l.Ops[0].Flags:X})");
                Check(l.Ops[3].EndIndex == 4, "the menu inside a child window is dropped");
                Check(l.Ops[4].Flags == (1 | 2 | 32 | 128), $"wild combo flags made sane: one height, NoPreview dropped (0x{l.Ops[4].Flags:X})");
                Check(l.Ops[1].Flag == 1, "a menu's enabled normalised");
            }
            Refused4(Body4(Op4(0x46, 0, new Pay().U8(2).U32(1).Str("x").U32(0).U8(0).Raw(0, 0).Raw(0, 0))), "a popup without its block");
            Refused4(Body4(Op4(0x4B, 0, new Pay().U32(1).Str("x").Str(""), new byte[0])), "a menu item with a short payload and a block");
        }

        /// <summary>The popup, combo and menu functions from Lua: requests from code, open states and clicks one pass late.</summary>
        private static void LuaPopupsAndMenus()
        {
            LuaHud t = LuaHudWith("""
                local ImGui = require("imgui")
                local hud = require("views").Huds.CreateHud("H")
                st = { route = "Auto" }
                hud.OnRender.Add(function()
                  ImGui.Selectable("Row 1")
                  if ImGui.BeginPopupContextItem() then
                    if ImGui.BeginMenu("Route") then
                      for _, name in ipairs({ "Auto", "Once" }) do
                        if ImGui.MenuItem(name, nil, st.route == name) then st.route = name end
                      end
                      ImGui.EndMenu()
                    end
                    if ImGui.MenuItem("Forget this place") then st.ask = true end
                    ImGui.EndPopup()
                  end
                  if st.ask then ImGui.OpenPopup("Forget?"); st.ask = nil end
                  st.modalOpen = ImGui.IsPopupOpen("Forget?")
                  if ImGui.BeginPopupModal("Forget?", nil, ImGuiWindowFlags.AlwaysAutoResize) then
                    ImGui.Text("Forget Row 1?")
                    if ImGui.Button("Yes") then st.forgot = true; ImGui.CloseCurrentPopup() end
                    ImGui.EndPopup()
                  end
                  if ImGui.BeginCombo("Pick", st.route, ImGuiComboFlags.HeightSmall) then
                    if ImGui.Selectable("Circular") then st.route = "Circular" end
                    ImGui.EndCombo()
                  end
                  if ImGui.BeginPopupContextWindow() then ImGui.MenuItem("Refresh"); ImGui.EndPopup() end
                end)
                """);
            ScriptHud h = t.Hud;
            uint kRow = Fnv("Row 1", h.Hash);
            uint kCtx = Fnv("##ctx" + kRow.ToString("X8"), h.Hash);
            uint kRoute = Fnv("Route", kCtx);
            uint kOnce = Fnv("Once", kRoute);
            uint kForget = Fnv("Forget this place", kCtx);
            uint kModal = Fnv("Forget?", h.Hash);
            uint kYes = Fnv("Yes", kModal);
            uint kCircular = Fnv("Circular", Fnv("Pick", h.Hash));

            DisplayList l = Pass(t, "popups first pass");
            CheckCodes(l, new[]
            {
                ScriptOp.Selectable, ScriptOp.Popup, ScriptOp.Menu, ScriptOp.MenuItem, ScriptOp.MenuItem, ScriptOp.MenuItem,
                ScriptOp.Popup, ScriptOp.Text, ScriptOp.Button, ScriptOp.Combo2, ScriptOp.Selectable, ScriptOp.Popup, ScriptOp.MenuItem,
            }, "Lua popups");
            Check(l.Ops[1].Key == kCtx && l.Ops[1].Aux == 0 && l.Ops[1].Flags == 1 && l.Ops[1].Flag == 0, "BeginPopupContextItem() after the row: its own key, right button, closed");
            Check(l.Ops[3].Flag == 1 && l.Ops[4].Flag == 0, "the current route is ticked");
            Check(l.Ops[6].Key == kModal && l.Ops[6].Aux == 3 && l.Ops[6].I0 == 0 && l.Ops[6].Flags == 64, "the modal: no request yet");
            Check(l.Ops[9].Flags == 2 && S(l, l.Ops[9].Str2, l.Ops[9].Str2Len) == "Auto", "BeginCombo: flags, preview");
            Check(l.Ops[11].Aux == 1 && S(l, l.Ops[11].Str, l.Ops[11].StrLen) == "window_context", "BeginPopupContextWindow()'s default id");
            Check(!t.Eval("st.modalOpen").CastToBool(), "the modal isn't open");

            // The player right-clicks the row (open), picks Once in the submenu.
            ApplyHudEvents(t.Plugin, Ev(HudFormat.EvOpen, 20, h.Hash, kCtx, 1).Concat(Ev(HudFormat.EvClicked, 21, h.Hash, kOnce, 1, 0, 0)).ToArray());
            l = Pass(t, "picked Once");
            Check(t.Eval("st.route").String == "Once", "MenuItem clicked one pass late");
            Check(l.Ops[1].Flag == 1, "the popup is recorded open");

            // "Forget this place": OpenPopup from code; the request rides on the modal until it is open.
            ApplyHudEvents(t.Plugin, Ev(HudFormat.EvOpen, 22, h.Hash, kCtx, 0).Concat(Ev(HudFormat.EvClicked, 23, h.Hash, kForget, 1, 0, 0)).ToArray());
            l = Pass(t, "asked");
            ushort req = (ushort)l.Ops[6].I0;
            Check(req != 0 && t.Eval("st.modalOpen").CastToBool(), $"OpenPopup: the modal carries a request ({req}) and counts as open");
            l = Pass(t, "still asked");
            Check(l.Ops[6].I0 == req, "the same request until the engine reports the modal open");
            ApplyHudEvents(t.Plugin, Ev(HudFormat.EvOpen, 24, h.Hash, kModal, 1));
            l = Pass(t, "open");
            Check(l.Ops[6].I0 == 0 && l.Ops[6].Flag == 1 && t.Eval("st.modalOpen").CastToBool(), "open: the request is done, the modal recorded open");

            // Yes: CloseCurrentPopup patches the modal's close request in the same pass.
            ApplyHudEvents(t.Plugin, Ev(HudFormat.EvClicked, 25, h.Hash, kYes, 1, 0, 0));
            l = Pass(t, "yes");
            ushort close = (ushort)l.Ops[6].I1;
            Check(t.Eval("st.forgot").CastToBool() && close != 0 && close != req, $"Yes: the modal carries a close request ({close})");
            l = Pass(t, "closing");
            Check(l.Ops[6].I1 == close && !t.Eval("st.modalOpen").CastToBool(), "the close request stays until it is done; IsPopupOpen false meanwhile");
            ApplyHudEvents(t.Plugin, Ev(HudFormat.EvOpen, 26, h.Hash, kModal, 0));
            l = Pass(t, "closed");
            Check(l.Ops[6].I1 == 0 && l.Ops[6].Flag == 0, "closed: no request, recorded closed");

            // The combo's own list.
            ApplyHudEvents(t.Plugin, Ev(HudFormat.EvClicked, 27, h.Hash, kCircular, 1, 0, 0));
            Pass(t, "combo");
            Check(t.Eval("st.route").String == "Circular", "a Selectable in BeginCombo, one pass late");
            l = Pass(t, "combo preview");
            Check(S(l, l.Ops[9].Str2, l.Ops[9].Str2Len) == "Circular", "the preview follows on the next pass");

            // Errors.
            h.OnRender.Clear();
            t.Host.Lua!.DoString("""
                local ImGui = require("imgui")
                local hud = require("views").Huds.CreateHud("H")
                hud.OnRender.Add(function()
                  local function e(f, ...) local ok, m = pcall(f, ...); errs[#errs + 1] = ok and "ok" or tostring(m) end
                  errs = {}
                  ImGui.Text("plain")
                  e(ImGui.BeginPopupContextItem)
                  e(ImGui.BeginPopup, "")
                  e(ImGui.BeginPopupModal, "M", true)
                  e(ImGui.BeginMenu, "Loose")
                  e(ImGui.EndPopup)
                  e(ImGui.CloseCurrentPopup)
                end)
                """);
            RunPass(t.Plugin, h);
            Check(h.LastError == null, "the error pass ran: " + h.LastError);
            string[] want =
            {
                "needs an id here: the item before it has none",
                "ImGui.BeginPopup needs an id",
                "BeginPopupModal(name, p_open) isn't supported yet",
                "BeginMenu() goes inside a popup, a combo or another menu",
                "EndPopup() without a matching",
                "ok",
            };
            for (int i = 0; i < want.Length; i++)
            {
                string got = t.Eval($"errs[{i + 1}]").CastToString() ?? "nil";
                Check(got.Contains(want[i]), $"error {i + 1}: '{got}' should contain '{want[i]}'");
            }
        }

        // ── The clickable canvas ────────────────────────────────────────

        private static byte[] CanvasEv(uint seq, uint window, uint key, float x, float y, byte button, byte hovered)
        {
            var p = new byte[10];
            BinaryPrimitives.WriteSingleLittleEndian(p, x);
            BinaryPrimitives.WriteSingleLittleEndian(p.AsSpan(4), y);
            p[8] = button;
            p[9] = hovered;
            return Ev(HudFormat.EvCanvas, seq, window, key, p);
        }

        /// <summary>A canvas with an id: its key and reports through the parser; without one the level-3 bytes; none in a tooltip.</summary>
        private static void LevelFourCanvasOps()
        {
            ScriptHud h = NewHud("C4");
            var r = new HudRecorder();
            r.Begin(h, 1500, 65536);
            r.BeginCanvas(100, 50);
            r.EndCanvas();
            int plainLength = h.ScratchLength;
            uint km = r.KeyOf("map");
            r.BeginCanvas(100, 50, km, HudFormat.CanvasClicks | HudFormat.CanvasHover, "map");
            r.CanvasShape(2, 0xFFFFFFFF, 0, 0, 10, 10, 0, 0, 0, 0);
            r.EndCanvas();
            r.BeginTooltip(now: false);
            r.BeginCanvas(10, 10, r.KeyOf("tip"), HudFormat.CanvasClicks, "tip");
            r.EndCanvas();
            r.EndTooltip();
            r.End();
            Check(plainLength == 4 + 8 + 4, $"a canvas without an id is the level-3 op ({plainLength} bytes)");
            Commit(h);
            DisplayList l = ParseOne(h);
            CheckCodes(l, new[] { ScriptOp.Canvas, ScriptOp.Canvas, ScriptOp.CanvasShape, ScriptOp.ItemTooltip, ScriptOp.Canvas }, "canvases");
            Check(l.Ops[0].Key == 0 && l.Ops[0].Flag == 0, "no id: no key, no reports");
            Check(l.Ops[1].Key == km && l.Ops[1].Flag == 3 && l.Ops[1].A == 100, "an id: its key, clicks and hover");
            Check(l.Ops[4].Key == 0 && l.Ops[4].Flag == 0, "in a tooltip a canvas takes no input");

            DisplayList? hl = Parsed4(Body4(
                Op4(0x44, 0, new Pay().F32(5).F32(5).U32(0).U8(3), new byte[0]),
                Op4(0x44, 0, new Pay().F32(5).F32(5).U32(9).U8(0xFF), new byte[0])), "canvas reports");
            if (hl != null)
                Check(hl.Ops[0].Key == 0 && hl.Ops[0].Flag == 0 && hl.Ops[1].Key == 9 && hl.Ops[1].Flag == 3, "key 0 reports nothing; wild flags masked");
            Refused4(Body4(Op4(0x44, 0, new Pay().F32(5).F32(5).U32(9), new byte[0])), "a canvas key without its flags");
        }

        /// <summary>GetCanvasClick / GetCanvasHover from Lua, with Canvas events one pass late.</summary>
        private static void LuaCanvasClicks()
        {
            LuaHud t = LuaHudWith("""
                local ImGui = require("imgui")
                local hud = require("views").Huds.CreateHud("H")
                st = { clicks = {} }
                hud.OnRender.Add(function()
                  st.hx, st.hy = ImGui.GetCanvasHover("map")
                  local _, w, h = ImGui.BeginCanvas(200, 100, "map")
                  ImGui.CanvasRectFilled(0, 0, w, h, 0xFF202020)
                  ImGui.EndCanvas()
                  st.clicks = {}
                  while true do
                    local x, y, b = ImGui.GetCanvasClick("map")
                    if not x then break end
                    st.clicks[#st.clicks + 1] = x .. "," .. y .. "," .. b
                  end
                end)
                """);
            ScriptHud h = t.Hud;
            uint km = Fnv("map", h.Hash);
            DisplayList l = Pass(t, "canvas first pass");
            Check(l.Ops[0].Code == ScriptOp.Canvas && l.Ops[0].Key == km && l.Ops[0].Flag == 3, "GetCanvasHover before the canvas: clicks and hover from the first pass");
            l = Pass(t, "canvas second pass");
            Check(l.Ops[0].Flag == 3, "and on the next pass");
            Check(t.Eval("st.hx").IsNil(), "no hover yet");

            ApplyHudEvents(t.Plugin, CanvasEv(30, h.Hash, km, 12.5f, 40, 0, 1).Concat(CanvasEv(31, h.Hash, km, 150, 90, 1, 1))
                .Concat(CanvasEv(32, h.Hash, km, 60, 20, HudFormat.CanvasHoverOnly, 1)).ToArray());
            Pass(t, "clicked");
            Check(t.Eval("#st.clicks").Number == 2 && t.Eval("st.clicks[1]").String == "12.5,40,0" && t.Eval("st.clicks[2]").String == "150,90,1",
                "both clicks, in order, with their buttons: " + t.Eval("st.clicks[1]").ToPrintString());
            Check(t.Eval("st.hx").Number == 60 && t.Eval("st.hy").Number == 20, "GetCanvasHover: where the mouse is");
            Pass(t, "after");
            Check(t.Eval("#st.clicks").Number == 0 && t.Eval("st.hx").Number == 60, "clicks taken once; the hover stays");
            ApplyHudEvents(t.Plugin, CanvasEv(33, h.Hash, km, 0, 0, HudFormat.CanvasHoverOnly, 0));
            Pass(t, "left");
            Check(t.Eval("st.hx").IsNil(), "the mouse left: nil");

            UiOpLevelField(t.Plugin) = 3;
            RunPass(t.Plugin, h);
            Check(h.LastError != null && h.LastError.Contains("needs a newer RynthCore engine (script windows op level 4"), "an op level 3 engine: a clear error: " + h.LastError);
            UiOpLevelField(t.Plugin) = HudFormat.OpLevel;
        }

        // ── World labels ────────────────────────────────────────────────

        private static unsafe int ParseWithWorld(ScriptHud[] huds, WorldListBody? world, out List<ParsedWindow> windows, out string error)
        {
            byte[] buf = new byte[16];
            int n = HudFormat.WriteSubmit(ref buf, huds, huds.Length, 77, HudFormat.DefaultMaxSubmitBytes, 0, world);
            fixed (byte* p = buf) return DisplayListParser.Parse(p, n, 4000f, out _, out windows, out error);
        }

        private static WorldListBody RawWorld(byte[] body) => new() { Body = body, Length = body.Length, ListSeq = 1, Dirty = true };

        private static byte[] Label4(byte target, uint id, string text, float x = 10, float y = 20, float z = 5, float height = 2, float maxD = 60, byte flags = 1) =>
            Op4(0x60, 0, new Pay().U8(target).U32(id).F32(x).F32(y).F32(z).U32(0xFF00D7FF).Str(text).F32(height).F32(maxD).U8(flags));

        /// <summary>The world list: RynthLua's encoding through the engine's parser, and what the parser keeps out.</summary>
        private static void WorldLabelList()
        {
            var set = new WorldMarkerSet("t");
            set.Set(new WorldMarker { Id = "cache", Kind = WorldMarkerKind.Label, A = WorldAnchor.Object(0x5001), Text = "Cache " + IconGlyphs.All[0].Glyph,
                Color = 0xFF00D7FF, Height = 2.2f, MaxDistance = 60, Background = true });
            set.Set(new WorldMarker { Id = "spot", Kind = WorldMarkerKind.Label, A = WorldAnchor.Place(0xA9B4, 12, 34, 0, hasZ: false), Text = "Here",
                Color = 0xFFFFFFFF, Height = 1.5f, MaxDistance = 100, Background = false });
            set.Set(Ring("ring", WorldAnchor.Object(1)));   // not in the list
            byte[] buf = new byte[8];
            int n = WorldMarkers.EncodeWorldList(new[] { set }, ref buf, 65536);
            Check(n > 0, "the list has a body");
            var world = new WorldListBody { Body = buf, Length = n, ListSeq = 3, Dirty = true };
            ScriptHud h = NewHud("W");
            r_SimpleText(h);
            int rc = ParseWithWorld(new[] { h }, world, out var windows, out string err);
            Check(rc == 0 && windows.Count == 2, $"a window and the world list parse ({rc}: {err})");
            if (rc != 0 || windows.Count < 2) return;
            ParsedWindow pw = windows[1];
            Check(pw.IsWorld && !windows[0].IsWorld && pw.Key == "RynthLua/~world" && pw.ListSeq == 3 && (pw.Flags & 1) == 0, "the world list: its flag, key and seq; not Visible");
            DisplayList l = pw.List!;
            CheckCodes(l, new[] { ScriptOp.WorldLabel, ScriptOp.WorldLabel }, "labels");
            ReplayOp a = l.Ops[0], b = l.Ops[1];
            Check(a.Flag == 0 && (uint)a.I0 == 0x5001 && a.Color == 0xFF00D7FF && Near(a.D, 2.2f) && a.E == 60 && a.Aux == 1
                  && S(l, a.Str, a.StrLen) == "Cache " + IconGlyphs.All[0].Glyph, "an object's label: id, colour, height, distance, plate, text with an icon");
            Check(b.Flag == 1 && (uint)b.I0 == 0xA9B4 && b.A == 12 && b.B == 34 && b.Aux == 2 && b.E == 100, "a place's label: landblock, x, y, no plate, the player's height");
            world.Dirty = false;
            rc = ParseWithWorld(new[] { h }, world, out windows, out err);
            Check(rc == 0 && windows[1].IsWorld && windows[1].List == null, "unchanged: no body sent");

            // Hostile: other ops in a world list, labels in a window, bad targets, two world lists, the limits.
            DisplayList? Parsed(WorldListBody w, string what)
            {
                int prc = ParseWithWorld(Array.Empty<ScriptHud>(), w, out var ws, out string e2);
                Check(prc == 0 && ws.Count == 1 && ws[0].List != null, $"{what}: parsed ({prc}: {e2})");
                return prc == 0 && ws.Count == 1 ? ws[0].List : null;
            }
            DisplayList? hl = Parsed(RawWorld(Body4(Text4("not a label"), Button4(1, "b"), Label4(0, 0, "no id"), Label4(1, 0x1A9B4, "bad landblock"),
                Label4(2, 5, "newer target"), Label4(0, 9, ""), Label4(1, 0xA9B4, "ok", x: 1e9f, height: 1e9f, maxD: 0),
                Op4(0x45, 0, new Pay().U8(0), Text4("a tooltip")))), "a hostile world list");
            if (hl != null)
            {
                CheckCodes(hl, new[] { ScriptOp.WorldLabel }, "hostile labels");
                Check(hl.Ops[0].A == 600 && hl.Ops[0].D == 100 && hl.Ops[0].E == 1, "a label's numbers clamped");
            }
            var labelled = new List<byte[]>();
            for (int i = 0; i < 300; i++) labelled.Add(Label4(0, (uint)(i + 1), "l" + i));
            hl = Parsed(RawWorld(Body4(labelled.ToArray())), "300 labels");
            Check(hl != null && hl.OpCount == DisplayListParser.MaxWorldLabels, $"at most {DisplayListParser.MaxWorldLabels} labels kept ({hl?.OpCount})");

            ScriptHud h2 = NewHud("W2");
            r_SimpleText(h2, label: true);
            rc = ParseWithWorld(new[] { h2 }, null, out windows, out err);
            Check(rc == 0 && windows[0].List!.OpCount == 1 && windows[0].List!.Ops[0].Code == ScriptOp.Text, "a label in an ordinary window is dropped");

            // 32 windows and the world list are fine; two world lists are refused.
            var many = Enumerable.Range(0, 32).Select(i => { ScriptHud x = NewHud("M" + i); r_SimpleText(x); return x; }).ToArray();
            rc = ParseWithWorld(many, world, out windows, out err);
            Check(rc == 0 && windows.Count == 33, $"32 windows and the world list ({rc}: {err})");
            unsafe
            {
                byte[] sub = new byte[16];
                int len = HudFormat.WriteSubmit(ref sub, Array.Empty<ScriptHud>(), 0, 1, HudFormat.DefaultMaxSubmitBytes, 0, world);
                // A second copy of the world window, under another key (the first window's bytes after the header).
                byte[] win = sub.AsSpan(16, len - 16).ToArray();
                win[1 + 8] = (byte)'X';   // "RynthLua/~world" -> "RynthLuaX~world"
                byte[] two = sub.AsSpan(0, len).ToArray().Concat(win).ToArray();
                BinaryPrimitives.WriteUInt16LittleEndian(two.AsSpan(6), 2);
                BinaryPrimitives.WriteUInt32LittleEndian(two.AsSpan(12), (uint)two.Length);
                fixed (byte* p = two)
                    rc = DisplayListParser.Parse(p, two.Length, 4000f, out _, out _, out err);
                Check(rc != 0 && err.Contains("more than one world list"), $"two world lists are refused ({rc}: {err})");
            }
        }

        /// <summary>One Text op (and, with <paramref name="label"/>, a stray world label) as a hud's committed list.</summary>
        private static void r_SimpleText(ScriptHud h, bool label = false)
        {
            var r = new HudRecorder();
            r.Begin(h, 1500, 65536);
            r.Text(OpTextCode, "x");
            r.End();
            Commit(h);
            if (!label) return;
            // Splice a label op in before the End op.
            byte[] op = Label4(0, 7, "stray");
            byte[] body = h.Body.AsSpan(0, h.BodyLength - 4).ToArray().Concat(op).Concat(new byte[4]).ToArray();
            h.Body = body;
            h.BodyLength = body.Length;
        }

        /// <summary>views.World.Label from Lua: the world list is recorded when labels change, and goes when they do.</summary>
        private static void LuaWorldLabels()
        {
            RynthLuaPlugin p = NewViewsPlugin(TempFile(), "Srv|Alice");
            UiAvailableField(p) = true;
            UiInfoAtField(p) = long.MaxValue;
            ViewsRig r = ViewsWith(p, """
                views = require("views")
                W = views.World
                labels = W.LabelsAvailable
                W.Label("cache", 0x5001, "Cache", 0xFF00D7FF)
                W.Label("spot", { ns = 1.5, ew = -2.25 }, "Here", nil, { background = false, height = 3, maxDistance = 100 })
                """);
            Check(r.Eval("labels").CastToBool(), "LabelsAvailable on an op level 4 engine");
            RecordWorldList(p);
            WorldListBody? w = WorldListField(p);
            Check(w != null && w.Dirty && w.ListSeq == 1, "the world list is recorded");
            if (w == null) return;
            int rc = ParseWithWorld(Array.Empty<ScriptHud>(), w, out var windows, out string err);
            Check(rc == 0 && windows.Count == 1 && windows[0].List!.OpCount == 2, $"two labels ({rc}: {err})");
            if (rc == 0)
            {
                ReplayOp b = windows[0].List!.Ops[1];
                Check(b.Flag == 1 && b.Aux == 2 && b.D == 3 && b.E == 100, "the place label's options");
            }

            // Unchanged labels and a ring: no new list.
            w.Dirty = false;
            r.Do("W.Label('cache', 0x5001, 'Cache', 0xFF00D7FF); W.Ring('r', 1, 2)");
            RecordWorldList(p);
            Check(!w.Dirty && w.ListSeq == 1, "the same labels and a ring don't change the list");
            r.Do("W.Label('cache', 0x5001, 'Cache!', 0xFF00D7FF)");
            RecordWorldList(p);
            Check(w.Dirty && w.ListSeq == 2, "a changed label does");

            // The per-script cap.
            r.Do("for i = 1, 62 do W.Label('l' .. i, i, 'x') end");
            LuaFails(r, "W.Label('one more', 99, 'x')", "at most 64 labels");
            r.Do("W.Label('l1', 1, 'replaced')");   // replacing one is fine

            // Clearing them: the list leaves the submit.
            r.Do("W.Clear()");
            RecordWorldList(p);
            Check(WorldListField(p) == null, "no labels: no world list");

            // A stopped script's labels go too.
            r.Do("W.Label('again', 1, 'x')");
            RecordWorldList(p);
            Check(WorldListField(p) != null, "a label again");
            r.Host.Stop("test");
            RecordWorldList(p);
            Check(WorldListField(p) == null, "the script stopped: its labels go");
        }

        // ── World markers ───────────────────────────────────────────────

        /// <summary>Positions for the emitter: the player and some objects (cell, x, y, z).</summary>
        private sealed class FakeWorld : IWorldView
        {
            public uint PlayerCell = 0xA9B40031;
            public float Px = 100, Py = 50, Pz = 10;
            public bool InPortal;
            public readonly Dictionary<uint, (uint Cell, float X, float Y, float Z)> Objects = new();

            public bool TryPlayer(out uint cell, out float x, out float y, out float z)
            {
                cell = InPortal ? 0 : PlayerCell;
                x = Px; y = Py; z = Pz;
                return !InPortal;
            }

            public bool TryObject(uint id, out uint cell, out float x, out float y, out float z)
            {
                bool ok = Objects.TryGetValue(id, out var o);
                cell = o.Cell; x = o.X; y = o.Y; z = o.Z;
                return ok;
            }
        }

        private sealed class FakeSink : IWorldSink
        {
            public readonly List<(float X, float Y, float Z, float R, float T, float H, uint C)> Rings = new();
            public readonly List<(float X1, float Y1, float Z1, float X2, float Y2, float Z2, float T, uint C)> Lines = new();

            public void Ring(float x, float y, float z, float radius, float thickness, float height, uint argb) =>
                Rings.Add((x, y, z, radius, thickness, height, argb));

            public void Line(float x1, float y1, float z1, float x2, float y2, float z2, float thickness, uint argb) =>
                Lines.Add((x1, y1, z1, x2, y2, z2, thickness, argb));
        }

        private static bool Near(float a, float b, float eps = 0.01f) => Math.Abs(a - b) <= eps;

        private static WorldMarker Ring(string id, WorldAnchor a, float r = 2, uint color = 0xFF112233) =>
            new() { Id = id, Kind = WorldMarkerKind.Ring, A = a, Radius = r, Thickness = 0.1f, Height = 0.5f, MaxDistance = 250, Color = color };

        /// <summary>The emitter: frames, offsets, the player's height for a place without one, skips and budgets.</summary>
        private static void WorldMarkerEmit()
        {
            var world = new FakeWorld();
            world.Objects[0x5001] = (0xA9B40012, 110, 60, 12);    // same landblock
            world.Objects[0x5002] = (0xAAB40001, 5, 60, 0);       // one landblock east
            world.Objects[0x5003] = (0xADB40001, 5, 60, 0);       // four landblocks east: out of reach
            var set = new WorldMarkerSet("t");
            Check(set.Set(Ring("obj", WorldAnchor.Object(0x5001))), "a ring on an object");
            Check(set.Set(Ring("east", WorldAnchor.Object(0x5002))), "a ring on an object a landblock east");
            Check(set.Set(Ring("far", WorldAnchor.Object(0x5003))), "a ring too far away (kept, not drawn)");
            Check(set.Set(Ring("gone", WorldAnchor.Object(0x9999))), "a ring on an object that isn't there");
            Check(set.Set(Ring("place", WorldAnchor.Place(0xA9B4, 20, 30, 0, hasZ: false))), "a place without a height");
            Check(set.Set(Ring("cell", WorldAnchor.Place(0xA9B40031, 20, 30, 7, hasZ: true))), "a place by its cell id");
            set.Set(new WorldMarker { Id = "line", Kind = WorldMarkerKind.Line, A = WorldAnchor.Object(0x5001), B = WorldAnchor.Place(0xA9B4, 120, 60, 12, true),
                Thickness = 0.05f, Lift = 0.1f, MaxDistance = 250, Color = 0x80FF0000 });
            set.Set(new WorldMarker { Id = "label", Kind = WorldMarkerKind.Label, A = WorldAnchor.Object(0x5001), Text = "x", MaxDistance = 60 });

            var sink = new FakeSink();
            WorldMarkers.Counts c = WorldMarkers.Emit(new[] { set }, world, sink);
            Check(c.Rings == 4 && sink.Rings.Count == 4, $"four rings drawn ({c.Rings})");
            Check(c.Lines == 1 && sink.Lines.Count == 1, $"one line drawn ({c.Lines})");
            Check(c.Skipped == 2, $"the far and the gone ring skipped, the label left to the engine ({c.Skipped})");
            var r0 = sink.Rings[0];
            Check(Near(r0.X, 110) && Near(r0.Y, 12) && Near(r0.Z, 60), $"Nav3D frame: x east, y up, z north ({r0.X}, {r0.Y}, {r0.Z})");
            Check(r0.C == 0xFF332211, $"ImGui colour 0xAABBGGRR becomes 0xAARRGGBB (0x{r0.C:X8})");
            var r1 = sink.Rings[1];
            Check(Near(r1.X, 192 + 5) && Near(r1.Z, 60), $"a landblock east is 192 m east ({r1.X})");
            var r2 = sink.Rings[2];
            Check(Near(r2.Y, 10), $"a place without a height takes the player's ({r2.Y})");
            Check(Near(sink.Rings[3].Y, 7), "a place by its cell id keeps its height");
            var l = sink.Lines[0];
            Check(Near(l.X1, 110) && Near(l.Y1, 12.1f) && Near(l.X2, 120) && Near(l.Z2, 60) && l.C == 0x800000FF, "the line's ends, lifted, colour swapped");

            // An object that moved: the next tick follows it (no Lua ran in between).
            world.Objects[0x5001] = (0xA9B40012, 130, 70, 12);
            sink.Rings.Clear();
            WorldMarkers.Emit(new[] { set }, world, sink);
            Check(Near(sink.Rings[0].X, 130) && Near(sink.Rings[0].Z, 70), "a marker follows its object every tick");

            // Portal space: nothing.
            world.InPortal = true;
            sink.Rings.Clear();
            WorldMarkers.Emit(new[] { set }, world, sink);
            Check(sink.Rings.Count == 0, "nothing in portal space");
            world.InPortal = false;

            // Past its distance: skipped.
            set.Set(Ring("near only", WorldAnchor.Place(0xA9B4, 190, 50, 10, true)) );
            set.TryGet("near only", out WorldMarker near);
            near.MaxDistance = 50;
            sink.Rings.Clear();
            WorldMarkers.Emit(new[] { set }, world, sink);
            Check(sink.Rings.All(r => !Near(r.X, 190)), "a marker past its maxDistance isn't drawn");

            // Replacing an id keeps its place and its count; Remove and Clear.
            Check(set.Set(Ring("obj", WorldAnchor.Object(0x5001), r: 5)) && set.Count == 9, $"a replaced id keeps the count ({set.Count})");
            Check(set.Order[0].Radius == 5, "a replaced id keeps its place");
            Check(set.Remove("obj") && !set.Remove("obj") && set.Count == 8, "Remove once");
            set.LabelsDirty = false;
            Check(set.Remove("label") && set.LabelsDirty, "removing a label marks the world list dirty");

            // Budgets: 32 rings a script, 64 in all; 64 lines a script.
            var a = new WorldMarkerSet("a");
            var b = new WorldMarkerSet("b");
            var c3 = new WorldMarkerSet("c");
            for (int i = 0; i < 40; i++)
            {
                a.Set(Ring("r" + i, WorldAnchor.Place(0xA9B4, 100, 50, 10, true)));
                b.Set(Ring("r" + i, WorldAnchor.Place(0xA9B4, 100, 50, 10, true)));
                c3.Set(Ring("r" + i, WorldAnchor.Place(0xA9B4, 100, 50, 10, true)));
            }
            for (int i = 0; i < 70; i++)
                a.Set(new WorldMarker { Id = "l" + i, Kind = WorldMarkerKind.Line, A = WorldAnchor.Place(0xA9B4, 100, 50, 10, true),
                    B = WorldAnchor.Place(0xA9B4, 101, 50, 10, true), Thickness = 0.05f, MaxDistance = 250 });
            sink.Rings.Clear();
            sink.Lines.Clear();
            WorldMarkers.Counts bc = WorldMarkers.Emit(new[] { a, b, c3 }, world, sink);
            Check(bc.Rings == WorldMarkers.RingsInAll && sink.Rings.Count == 64, $"64 rings in all ({bc.Rings})");
            Check(bc.Lines == WorldMarkers.LinesPerScript, $"64 lines a script ({bc.Lines})");

            // The store's cap.
            var full = new WorldMarkerSet("f");
            for (int i = 0; i < WorldMarkers.MaxMarkersPerScript; i++) full.Set(Ring("m" + i, WorldAnchor.Object(1)));
            Check(!full.Set(Ring("one more", WorldAnchor.Object(1))) && full.Set(Ring("m3", WorldAnchor.Object(2))),
                "a full set refuses a new id but still replaces one");

            // Map coordinates: the same basis as wo.Position's NS / EW (NavCoordinateHelper).
            Check(WorldAnchor.FromCoords(-31.6, 42.3, 0, false, out WorldAnchor ac), "coordinates convert");
            NavCoordinateHelperCheck(ac, -31.6, 42.3);
            Check(!WorldAnchor.FromCoords(200, 0, 0, false, out _), "a coordinate off the map is refused");
        }

        private static void NavCoordinateHelperCheck(WorldAnchor a, double ns, double ew)
        {
            uint cell = a.Landblock << 16 | 1;
            Check(RynthCore.Plugin.RynthLua.NavCoordinateHelper.TryConvertPoseToCoords(cell, a.X, a.Y, out double ns2, out double ew2)
                  && Math.Abs(ns2 - ns) < 1e-4 && Math.Abs(ew2 - ew) < 1e-4, $"coordinates round-trip ({ns2}, {ew2})");
        }

        /// <summary>views.World from Lua: the anchors it takes, its options and errors, and a stopped script's markers going.</summary>
        private static void LuaWorldMarkers()
        {
            RynthLuaPlugin p = NewViewsPlugin(TempFile(), "Srv|Alice");
            ViewsRig r = ViewsWith(p, """
                views = require("views")
                W = views.World
                ok1 = W.Ring("cache", 0x5001, 2.5, 0xFF00D7FF, { height = 1, thickness = 0.2 })
                ok2 = W.Pillar("shrine", { ns = -31.6, ew = 42.3 }, 0xFF5AC86E, 6)
                ok3 = W.Line("path", { landblock = 0xA9B4, x = 10, y = 20, z = 5 }, { Id = 0x5002 }, nil, 0.3)
                ok4 = W.Ring(7, { Landcell = 0xA9B40031, X = 1, Y = 2, Z = 3 }, 1)
                has = W.Has("cache") and W.Has(7) and not W.Has("nope")
                count = W.Count
                avail = W.Available
                labels = W.LabelsAvailable
                """);
            Check(r.Eval("ok1 and ok2 and ok3 and ok4").CastToBool(), "Ring, Pillar, Line and a numeric id: " + r.Host.ConsoleText());
            Check(r.Eval("has").CastToBool() && r.Eval("count").Number == 4, "Has and Count");
            Check(!r.Eval("avail").CastToBool() && !r.Eval("labels").CastToBool(), "Available / LabelsAvailable false without the engine");
            WorldMarkerSet set = WorldSets(p)[r.Ctx];
            set.TryGet("cache", out WorldMarker cache);
            Check(cache.A.ObjectId == 0x5001 && cache.Radius == 2.5f && cache.Height == 1 && Near(cache.Thickness, 0.2f) && cache.Color == 0xFF00D7FF,
                "Ring's anchor, radius, colour and options");
            set.TryGet("shrine", out WorldMarker shrine);
            Check(shrine.Kind == WorldMarkerKind.Pillar && shrine.Height == 6 && !shrine.A.HasZ && shrine.A.Landblock != 0, "Pillar on map coordinates, height as a number");
            set.TryGet("path", out WorldMarker path);
            Check(path.A.Landblock == 0xA9B4 && path.A.HasZ && path.A.Z == 5 && path.B.ObjectId == 0x5002 && Near(path.Thickness, 0.3f) && path.Color == 0xFFFFFFFF,
                "Line from a landblock place to an object table, default colour");
            set.TryGet("7", out WorldMarker seven);
            Check(seven.A.Landblock == 0xA9B4 && seven.A.X == 1 && seven.A.Z == 3, "wo.Position's Landcell / X / Y / Z");

            LuaFails(r, "W.Ring(nil, 1, 2)", "needs an id first");
            LuaFails(r, "W.Ring('a', 'here', 2)", "where must be a world object");
            LuaFails(r, "W.Ring('a', 1, 0)", "radius must be a number of metres above 0");
            LuaFails(r, "W.Ring('a', 1, 2, nil, 5)", "the options must be a table");
            LuaFails(r, "W.Ring('a', 1, 2, nil, { height = 'tall' })", "option height must be a number");
            LuaFails(r, "W.Line('a', 1)", "to must be a world object");
            LuaFails(r, "W.Label('a', 1, 'hi')", "needs a newer RynthCore engine");
            r.Do("removed = W.Remove('cache'); again = W.Remove('cache'); W.Clear(); after = W.Count");
            Check(r.Eval("removed").CastToBool() && !r.Eval("again").CastToBool() && r.Eval("after").Number == 0, "Remove and Clear");

            // The cap, from Lua.
            r.Do("for i = 1, 256 do W.Ring('m' .. i, 1, 1) end");
            LuaFails(r, "W.Ring('one more', 1, 1)", "at most 256 world markers");

            // A stopped script's markers go.
            r.Host.Stop("test");
            Check(!WorldSets(p).ContainsKey(r.Ctx), "a stopped script's markers are dropped");
        }
    }
}
