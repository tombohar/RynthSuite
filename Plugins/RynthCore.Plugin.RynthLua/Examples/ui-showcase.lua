-- ui-showcase.lua: every "op level 3" window piece in one window: tabs, a sortable table,
-- line and bar graphs, a drawn status pill and gauge (the canvas), style vars, fonts, icons,
-- radio buttons and a disabled section. On an "op level 4" engine also: a rich tooltip (a graph
-- in it), a canvas you click, a right-click menu with a submenu, a combo with icons, a confirm
-- box, and a ring around you in the 3D world. Nothing acts on the game.
-- Needs a RynthCore engine from 2026-11-25 or later (views.OpLevel 3; 2026-11-26 for level 4);
-- on an older one it says so and draws what it can. Start it with /lua start ui-showcase.
-- The full list of ImGui functions is in docs/RYNTHLUA.md ("Script windows").

local views = require("views")
local ImGui = require("imgui")
local I = views.Icons

local hud = views.Huds.CreateHud("UI Showcase")
hud.Title = "UI showcase"
hud.Visible = true
hud.DefaultSize = Vector2.new(420, 360)

-- Made-up numbers that move, so the graphs and the table have something to show.
local rows = {
  { name = "Olthoi Soldier", kills = 41, xp = 2.4e6 },
  { name = "Drudge Slinker", kills = 17, xp = 0.3e6 },
  { name = "Banderling Guard", kills = 29, xp = 1.1e6 },
  { name = "Mattekar", kills = 8, xp = 0.1e6 },
}
local xpRate, killRate = {}, {}
local mode = 0
local radius = 30
local compact = false
local t = 0
local dots = {}            -- level 4: where the map canvas was clicked
local ringOn = false       -- level 4: a ring around you in the world
local MODES = { { "Hunt", "Sword" }, { "Camp", "MapPin" }, { "Idle", "Pause" } }

spawn(function()
  while true do
    t = t + 1
    xpRate[#xpRate + 1] = 50 + 30 * math.sin(t / 5) + (t % 7)
    killRate[#killRate + 1] = 2 + (t * 3 % 5)
    if #xpRate > 60 then table.remove(xpRate, 1) end
    if #killRate > 30 then table.remove(killRate, 1) end
    sleep(1000)
  end
end)

local GREEN, AMBER, DIM = 0xFF5AC86E, 0xFF3CB4F0, 0xFF3C3C3C

-- A rounded pill with a coloured dot and a word: drawn shapes, clipped to the canvas.
local function statusPill(word, colour)
  local _, w, h = ImGui.BeginCanvas(0, 22)   -- 0 wide: the window's free width
  ImGui.CanvasRectFilled(0, 2, 96, h - 2, 0xFF2A2A2A, 9)
  ImGui.CanvasCircleFilled(11, h / 2, 5, colour)
  ImGui.CanvasText(22, 4, 0xFFFFFFFF, word)
  -- A gauge to its right: how far through a made-up 60 s cycle.
  local x0, x1 = 108, math.max(110, w - 4)
  ImGui.CanvasRectFilled(x0, 7, x1, h - 7, DIM, 4)
  ImGui.CanvasRectFilled(x0, 7, x0 + (x1 - x0) * ((t % 60) / 60), h - 7, colour, 4)
  ImGui.EndCanvas()
  -- Level 4: a rich tooltip on the pill, with a graph in it.
  if views.OpLevel >= 4 and ImGui.BeginItemTooltip() then
    ImGui.Text(I.Lightning .. " XP an hour, the last minute")
    ImGui.PlotLines("##tipxp", xpRate, 0, nil, nil, nil, Vector2.new(200, 40))
    ImGui.EndTooltip()
  end
end

-- Level 4: a canvas you click. Each click leaves a dot (left green, right amber); hovering shows where.
local function clickMap()
  local hx, hy = ImGui.GetCanvasHover("map")
  local _, w, h = ImGui.BeginCanvas(0, 80, "map")
  ImGui.CanvasRectFilled(0, 0, w, h, 0xFF202020, 4)
  for _, d in ipairs(dots) do ImGui.CanvasCircleFilled(d.x, d.y, 4, d.right and AMBER or GREEN) end
  if hx then ImGui.CanvasCircle(hx, hy, 7, 0xFFFFFFFF, 1) end
  ImGui.CanvasText(6, 4, 0xFF909090, hx and ("%.0f, %.0f"):format(hx, hy) or "click me")
  ImGui.EndCanvas()
  while true do
    local x, y, button = ImGui.GetCanvasClick("map")
    if not x then break end
    dots[#dots + 1] = { x = x, y = y, right = button == 1 }
    if #dots > 12 then table.remove(dots, 1) end
  end
end

local function sortRows()
  local specs = ImGui.TableGetSortSpecs()
  if not (specs and specs.SpecsDirty and specs.SpecsCount > 0) then return end
  local key = ({ "name", "kills", "xp" })[specs.ColumnIndex + 1]
  table.sort(rows, function(a, b)
    if specs.Ascending then return a[key] < b[key] end
    return a[key] > b[key]
  end)
end

local function runTab()
  statusPill("Hunting", GREEN)
  ImGui.PushFont("Large")
  ImGui.Text(I.Lightning .. " " .. string.format("%.0f", xpRate[#xpRate] or 0) .. "k XP/h")
  ImGui.PopFont()
  ImGui.PlotLines("##xp", xpRate, 0, "XP/h, last minute", nil, nil, Vector2.new(-1, 50))
  ImGui.PlotHistogram("##kills", killRate, 0, "kills per tick", 0, 8, Vector2.new(-1, 40))
  if views.OpLevel >= 4 then clickMap() end
end

-- Level 4: right-click a monster's name for a menu (a submenu too).
local function rowMenu(r)
  if not ImGui.BeginPopupContextItem() then return end
  ImGui.TextDisabled(r.name)
  if ImGui.MenuItem(I.Eraser .. " Reset kills") then r.kills = 0 end
  if ImGui.BeginMenu(I.Plus .. " Add kills") then
    for _, n in ipairs({ 1, 5, 10 }) do
      if ImGui.MenuItem("+" .. n) then r.kills = r.kills + n end
    end
    ImGui.EndMenu()
  end
  ImGui.EndPopup()
end

local function statsTab()
  local flags = ImGuiTableFlags.Sortable + ImGuiTableFlags.RowBg + ImGuiTableFlags.BordersInnerV
  if ImGui.BeginTable("monsters", 3, flags) then
    ImGui.TableSetupColumn("Monster", ImGuiTableColumnFlags.WidthStretch)
    ImGui.TableSetupColumn(I.Sword .. " Kills", ImGuiTableColumnFlags.WidthFixed + ImGuiTableColumnFlags.DefaultSort, 60)
    ImGui.TableSetupColumn(I.Star .. " XP", ImGuiTableColumnFlags.WidthFixed, 70)
    ImGui.TableHeadersRow()
    sortRows()
    for _, r in ipairs(rows) do
      ImGui.TableNextRow()
      ImGui.TableNextColumn(); ImGui.Selectable(r.name)
      if views.OpLevel >= 4 then rowMenu(r) end
      ImGui.TableNextColumn(); ImGui.Text(tostring(r.kills))
      ImGui.TableNextColumn(); ImGui.Text(string.format("%.1fM", r.xp / 1e6))
    end
    ImGui.EndTable()
  end
  if views.OpLevel >= 4 then ImGui.TextDisabled("Right-click a monster for a menu.") end
end

-- Level 4: the mode as a combo whose list has icons, a confirm box, a ring around you.
local function levelFourSettings()
  ImGui.SeparatorText("Level 4")
  ImGui.SetNextItemWidth(140)
  if ImGui.BeginCombo("Mode##combo", I[MODES[mode + 1][2]] .. " " .. MODES[mode + 1][1]) then
    for i, m in ipairs(MODES) do
      if ImGui.Selectable(I[m[2]] .. " " .. m[1], mode == i - 1) then mode = i - 1 end
    end
    ImGui.EndCombo()
  end
  if ImGui.Button(I.Trash .. " Reset the numbers...") then ImGui.OpenPopup("Reset?") end
  if ImGui.BeginPopupModal("Reset?", nil, ImGuiWindowFlags.AlwaysAutoResize) then
    ImGui.Text("Set every kill count to 0?")
    if ImGui.Button("Reset") then
      for _, r in ipairs(rows) do r.kills = 0 end
      ImGui.CloseCurrentPopup()
    end
    ImGui.SameLine()
    if ImGui.Button("Cancel") then ImGui.CloseCurrentPopup() end
    ImGui.EndPopup()
  end
  local changed
  changed, ringOn = ImGui.Checkbox("A ring around me in the world", ringOn)
  if changed and views.World then
    if ringOn then
      views.World.Ring("me", game.Character.Weenie, 2, GREEN, { height = 1 })
      if views.World.LabelsAvailable then views.World.Label("me label", game.Character.Weenie, I.Star .. " me", GREEN) end
    else
      views.World.Clear()
    end
  end
end

local function settingsTab()
  local changed
  changed, mode = ImGui.RadioButton("Hunt", mode, 0); ImGui.SameLine()
  changed, mode = ImGui.RadioButton("Camp", mode, 1); ImGui.SameLine()
  changed, mode = ImGui.RadioButton("Idle", mode, 2)
  changed, compact = ImGui.Checkbox("Compact rows", compact)
  ImGui.SeparatorText("Only while camping")
  ImGui.BeginDisabled(mode ~= 1)
  ImGui.SetNextItemWidth(120)
  changed, radius = ImGui.SliderInt("Radius", radius, 5, 60)
  ImGui.EndDisabled()
  if views.OpLevel >= 4 then levelFourSettings() end
end

hud.OnRender.Add(function()
  if views.OpLevel < 3 then
    ImGui.TextWrapped("This engine has script windows level " .. views.OpLevel
      .. "; tabs, tables, graphs and drawn shapes need level 3 (an engine from 2026-11-25 or later).")
    ImGui.Text((I.Coins or "") .. " icons work on any engine.")
    return
  end
  if compact then ImGui.PushStyleVar(ImGuiStyleVar.ItemSpacing, Vector2.new(6, 2)) end
  ImGui.PushStyleVar(ImGuiStyleVar.FrameRounding, 4)
  if ImGui.BeginTabBar("tabs") then
    if ImGui.BeginTabItem(I.Play .. " Run") then runTab(); ImGui.EndTabItem() end
    if ImGui.BeginTabItem(I.ChartBar .. " Stats") then statsTab(); ImGui.EndTabItem() end
    if ImGui.BeginTabItem(I.Gear .. " Settings") then settingsTab(); ImGui.EndTabItem() end
    ImGui.EndTabBar()
  end
  ImGui.PopStyleVar(compact and 2 or 1)
end)
