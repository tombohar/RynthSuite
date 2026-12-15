-- pack-board.lua: a mini RynthSort pack board (script windows op level 5). Your main pack and side
-- packs as slot grids of the real item icons, in the RynthSort Packs colours: drag an item from slot
-- to slot or onto a pack's card. A moved tile lifts until it lands (then fades in), the pack it goes
-- to shows a settle spinner, the Settle button wears a pulsing count badge, and the slot under the
-- mouse gets a brass ring. Start it with /lua start pack-board.
--
-- Nothing here acts on the game: the board is a plan. Moves happen on the board only (Reload reads
-- the packs again). The animations are the engine's (ImGui.Animate): this window records ten times
-- a second and still moves at the frame rate. With "ScriptWindowMotion": false in engine.json they
-- rest (views.Motion is false).
--
-- Needs a RynthCore engine with script windows op level 5; on an older one it draws a plain list.

local views, ImGui = require("views"), require("imgui")

local hud = views.Huds.CreateHud("Pack Board")
hud.Visible = true
hud.DefaultSize = Vector2.new(660, 560)
hud.RefreshRate = 10

-- The Packs design's colours (0xAABBGGRR).
local INK, INK2, INK3 = 0xFFF2EEE9, 0xFFCBC1B4, 0xFF9D907F
local CARD, CARD2, WELL, LINE, LINE2 = 0xFF211911, 0xFF2B2116, 0xFF16100A, 0xFF3B2E1F, 0xFF53402B
local TEAL, TEAL_SOFT, TEAL_DEEP = 0xFFB4D035, 0x24B4D035, 0xFF8FA52A
local BRASS, SKY, SKY_SOFT, AMBER, ROSE = 0xFF5AA8D2, 0xFFF0B878, 0x24F0B878, 0xFF5CBDF0, 0xFF867AEF
local BAG_TOP, BAG_BOTTOM, BAG_INK, MARK = 0xFF30557A, 0xFF1B324A, 0xFFC2E3F6, 0xFFC8E6F4

local PAYLOAD = "rynth.pack"        -- the drag type: an item on this board (its id as the data)
local TILE, GAP, PER_ROW = 40, 5, 6
local MAIN_SHOWN, PACK_SLOTS, MAX_PACKS = 24, 12, 4
local CARD_W = PER_ROW * (TILE + GAP) - GAP
local MOVE_SECONDS, LAND_SECONDS = 1.4, 1.0

-- The board: lists[0] is the main pack, lists[1..] the side packs. Each item { id, name, qty, moving, arrived }.
local lists, names = {}, {}

local function itemOf(wo, qty) return { id = wo.Id, name = wo.Name or "?", qty = qty or 1 } end

local function load()
  lists, names = {}, {}
  local ok = pcall(function()
    local me = game.Character.Weenie
    local main = {}
    for _, wo in ipairs(me.Items) do main[#main + 1] = itemOf(wo, wo.StackSize) end
    lists[0], names[0] = main, "Main pack"
    for i, c in ipairs(me.Containers) do
      if i > MAX_PACKS then break end
      local items = {}
      for _, wo in ipairs(c.Items) do items[#items + 1] = itemOf(wo, wo.StackSize) end
      lists[i], names[i] = items, c.Name or ("Pack " .. i)
    end
  end)
  if not ok or not lists[0] then
    -- No pack data here (an older RynthLua, or not logged in): the inventory list and three empty packs.
    local main = {}
    local got, inv = pcall(function() return game.Character.Inventory() end)
    for _, wo in ipairs(got and inv or {}) do main[#main + 1] = itemOf(wo) end
    lists, names = { [0] = main }, { [0] = "Main pack" }
    for i = 1, 3 do lists[i], names[i] = {}, "Pack " .. i end
  end
end

local function packCount() local n = 0 while lists[n + 1] do n = n + 1 end return n end

local function moveTo(id, to)
  if not id or not lists[to] then return end
  for from = 0, packCount() do
    for k, it in ipairs(lists[from]) do
      if it.id == id then
        if from == to then return end
        if to > 0 and #lists[to] >= PACK_SLOTS then return end   -- that pack's board is full
        table.remove(lists[from], k)
        it.moving, it.movedAt, it.arrived = true, os.clock(), nil
        table.insert(lists[to], it)
        return
      end
    end
  end
end

local function movingCount(list)
  local n = 0
  for i = (list and list or 0), (list and list or packCount()) do
    for _, it in ipairs(lists[i]) do if it.moving then n = n + 1 end end
  end
  return n
end

-- Moves land after MOVE_SECONDS (or at once with Settle); a landed tile fades in once.
local function settle(all)
  local now = os.clock()
  for i = 0, packCount() do
    for _, it in ipairs(lists[i]) do
      if it.moving and (all or now - it.movedAt >= MOVE_SECONDS) then it.moving, it.arrived = false, now end
      if it.arrived and now - it.arrived > LAND_SECONDS + 1 then it.arrived = nil end
    end
  end
end

local function dropTarget(to, id)
  if ImGui.BeginDragDropTarget(id, { color = TEAL, fill = TEAL_SOFT, rounding = 8 }) then
    local p = ImGui.AcceptDragDropPayload(PAYLOAD)
    if p then moveTo(tonumber(p.Data), to) end
    ImGui.EndDragDropTarget()
  end
end

-- One slot: an item tile (drag source and drop target) or an empty well (a drop target).
local function slot(item, list, k, dragged)
  ImGui.PushID(item and item.id or ("empty" .. list .. "_" .. k))
  ImGui.InvisibleButton("slot", Vector2.new(TILE, TILE))
  local hovered = ImGui.IsItemHovered()
  if item and ImGui.BeginDragDropSource() then
    ImGui.SetDragDropPayload(PAYLOAD, tostring(item.id))
    ImGui.Image(views.Huds.GetObjectIconTexture(item.id), Vector2.new(32, 32))
    ImGui.Text(item.name)
    ImGui.EndDragDropSource()
  end
  dropTarget(list)
  if item then
    if item.moving then ImGui.Animate("lift", "lift", { period = 1.4, height = 4 }) end
    if item.arrived then ImGui.Animate("land", "fadein", { duration = 0.6, alpha = 0.2, scale = 0.6, start = item.arrived }) end
  end
  -- A moving tile draws in front of its neighbours (it lifts over them).
  if ImGui.BeginItemOverlay("TopLeft", item and item.moving and "front" or "item", 10) then
    if not item then
      ImGui.CanvasFrameFilled(0, WELL, 7)
      ImGui.CanvasFrame(-0.5, 0x08FFFFFF, 7, 1)
    else
      local dim = dragged == item.id
      if item.moving then ImGui.CanvasFrameFilled(3, 0x55000000, 10) end   -- the lifted tile's shadow
      ImGui.CanvasFrameMultiColor(0, CARD2, CARD2, CARD, CARD)
      ImGui.CanvasImage(views.Huds.GetObjectIconTexture(item.id), 4, 4, TILE - 4, TILE - 4, dim and 0x48FFFFFF or 0xFFFFFFFF, 4)
      if (item.qty or 1) > 1 then ImGui.CanvasTextAligned(TILE - 3, TILE - 1, "right bottom", INK, tostring(item.qty)) end
      if item.moving then ImGui.CanvasFrame(1, SKY, 8, 2)
      elseif hovered then ImGui.CanvasFrame(1, BRASS, 8, 2)
      else ImGui.CanvasFrame(-0.5, 0x2EFFFFFF, 7, 1) end
    end
    ImGui.EndItemOverlay()
  end
  ImGui.PopID()
end

local function grid(list, shown, slots, dragged)
  local items = lists[list]
  local count = math.max(math.min(#items, shown), slots)
  for k = 1, count do
    if (k - 1) % PER_ROW ~= 0 then ImGui.SameLine(0, GAP) end
    slot(items[k], list, k, dragged)
  end
end

-- A pack's card: a gradient, the bag mark, the name, the count, a meter (eased to its value), and while
-- items move in, an "incoming" pill and the settle spinner. The card takes drops too.
local function card(list, capacity)
  local items, incoming = lists[list], movingCount(list)
  local _, w, h = ImGui.BeginCanvas(CARD_W, 48)
  ImGui.CanvasRectFilledMultiColor(0, 0, w, h, CARD2, CARD2, CARD, CARD)
  ImGui.CanvasFrame(-0.5, incoming > 0 and LINE2 or LINE, 10, 1)
  ImGui.CanvasRectFilled(8, 7, 40, 39, BAG_BOTTOM, 9)
  ImGui.CanvasRectFilled(8, 7, 40, 26, BAG_TOP, 9, ImDrawFlags.RoundCornersTop)
  ImGui.CanvasTextAligned(24, 23, "center", BAG_INK, list == 0 and "M" or tostring(list))
  ImGui.CanvasText(50, 6, INK, names[list])
  ImGui.CanvasText(50, 22, INK3, #items .. " / " .. capacity)
  if incoming > 0 then
    ImGui.CanvasRectFilled(w - 118, 13, w - 38, 33, SKY_SOFT, 10)
    ImGui.CanvasTextAligned(w - 78, 23, "center", SKY, "incoming " .. incoming)
    ImGui.Animate("settle", "spin", { period = 1 })
    ImGui.CanvasArc(w - 20, 23, 8, 0, 4.4, AMBER, 2)
  end
  ImGui.CanvasRectFilled(50, h - 8, w - 12, h - 4, WELL, 2)
  local full = math.min(1, #items / capacity)
  ImGui.Animate("meter", "progress", { to = full, duration = 0.5 })
  ImGui.CanvasRectFilledMultiColor(50, h - 8, w - 12, h - 4, full >= 0.9 and AMBER or TEAL, full >= 0.9 and AMBER or TEAL_DEEP,
    full >= 0.9 and AMBER or TEAL_DEEP, full >= 0.9 and AMBER or TEAL)
  ImGui.EndCanvas()
  dropTarget(list, "card")
end

local function header(moving)
  ImGui.PushFont("BoldLarge")
  ImGui.TextColored(MARK, "PACK BOARD")
  ImGui.PopFont()
  ImGui.SameLine(0, 14)
  -- The status pill (the web design's .pill: tidy / moving).
  local _, pw, ph = ImGui.BeginCanvas(96, 22)
  ImGui.CanvasFrameFilled(0, moving > 0 and SKY_SOFT or TEAL_SOFT, 11)
  ImGui.CanvasTextAligned(pw / 2, ph / 2, "center", moving > 0 and SKY or TEAL, moving > 0 and ("MOVING " .. moving) or "TIDY")
  ImGui.EndCanvas()
  ImGui.SameLine(0, 14)
  if ImGui.Button("Settle") then settle(true) end
  if moving > 0 then
    ImGui.Animate("badge", "pulse", { period = 1.2, alpha = 0.7, scale = 0.12 })
    if ImGui.BeginItemOverlay("TopRight", "front", 12) then
      ImGui.CanvasCircleFilled(-2, 2, 8, ROSE)
      ImGui.CanvasTextAligned(-2, 2, "center", 0xFFFFFFFF, tostring(moving))
      ImGui.EndItemOverlay()
    end
  end
  ImGui.SameLine()
  if ImGui.Button("Reload") then load() end
  if not views.Motion then
    ImGui.SameLine()
    ImGui.TextDisabled("(motion off)")
  end
end

-- Below op level 5: the same board as a plain list.
local function plain()
  ImGui.TextColored(AMBER, "The pack board needs a newer RynthCore engine (script windows op level 5).")
  for i = 0, packCount() do
    if ImGui.CollapsingHeader(names[i] .. " (" .. #lists[i] .. ")##p" .. i, ImGuiTreeNodeFlags.DefaultOpen) then
      for _, it in ipairs(lists[i]) do ImGui.BulletText(it.name) end
    end
  end
end

load()

hud.OnRender.Add(function()
  if views.OpLevel < 5 then plain() return end
  settle(false)
  local moving = movingCount()
  local payload = ImGui.GetDragDropPayload()
  local dragged = payload and tonumber(payload.Data) or nil

  header(moving)
  ImGui.Spacing()
  if ImGui.BeginTable("board", 2, ImGuiTableFlags.SizingFixedFit) then
    ImGui.TableSetupColumn("main", ImGuiTableColumnFlags.WidthFixed, CARD_W + 6)
    ImGui.TableSetupColumn("packs", ImGuiTableColumnFlags.WidthFixed, CARD_W + 6)
    ImGui.TableNextRow()
    ImGui.TableNextColumn()
    card(0, 102)
    grid(0, MAIN_SHOWN, PER_ROW * 2, dragged)
    if #lists[0] > MAIN_SHOWN then ImGui.TextDisabled("+" .. (#lists[0] - MAIN_SHOWN) .. " more in the main pack") end
    ImGui.TableNextColumn()
    for i = 1, packCount() do
      ImGui.PushID("pack" .. i)
      card(i, PACK_SLOTS)
      grid(i, PACK_SLOTS, PACK_SLOTS, dragged)
      ImGui.PopID()
      ImGui.Spacing()
    end
    ImGui.EndTable()
  end
  ImGui.TextDisabled("Drag an item onto a slot or a pack's card. A plan only: nothing moves in the game.")
end)

print("Pack board open. /lua stop pack-board closes it.")
