local performance = GeurtsESOBeast.performance
local benchmark = performance.dungeonBenchmark
local tuning = performance.tuning
local wm = WINDOW_MANAGER
local NAME = "GeurtsESOBeastPerformanceHud"
local WINDOW_SECONDS = 15
local BIN_WIDTH_MS = 0.5
local LAST_BIN = 501
local LEFT, TOP = 14, 24
local PANEL_GAP = 6
local PANEL_WIDTH = 450
local GRAPH_TOP = 113

local function CreateSampler()
    local samples, histogram = {}, {}
    for index = 1, WINDOW_SECONDS do samples[index] = { bins = {} } end
    local currentSecond, currentSample

    local function Clear(sample)
        for bin, count in pairs(sample.bins) do
            local remaining = histogram[bin] - count
            histogram[bin] = remaining > 0 and remaining or nil
            sample.bins[bin] = nil
        end
        sample.second, sample.count, sample.total, sample.worst, sample.slow, sample.hitches = nil, 0, 0, 0, 0, 0
    end

    local function Reset()
        for _, sample in ipairs(samples) do Clear(sample) end
        currentSecond, currentSample = nil, nil
    end

    local function Add(now, frameMs)
        local second = math.floor(now / 1000)
        if second ~= currentSecond then
            for _, sample in ipairs(samples) do
                if sample.second and second - sample.second >= WINDOW_SECONDS then Clear(sample) end
            end
            currentSecond = second
            currentSample = samples[second % WINDOW_SECONDS + 1]
            Clear(currentSample)
            currentSample.second = second
        end
        local bin = math.min(math.ceil(frameMs / BIN_WIDTH_MS), LAST_BIN)
        local sample = currentSample
        sample.bins[bin] = (sample.bins[bin] or 0) + 1
        histogram[bin] = (histogram[bin] or 0) + 1
        sample.count = sample.count + 1
        sample.total = sample.total + frameMs
        sample.worst = math.max(sample.worst, frameMs)
        if frameMs > 1000 / 30 then sample.slow = sample.slow + 1 end
        if frameMs > 50 then sample.hitches = sample.hitches + 1 end
    end

    local function Read()
        local count, total, worst, slow, hitches = 0, 0, 0, 0, 0
        for _, sample in ipairs(samples) do
            if sample.second then
                count, total = count + sample.count, total + sample.total
                worst = math.max(worst, sample.worst)
                slow, hitches = slow + sample.slow, hitches + sample.hitches
            end
        end
        if count == 0 then return nil end

        local rank95, rank99 = math.ceil(count * 0.95), math.ceil(count * 0.99)
        local seen, p95, p99 = 0
        for bin = 1, LAST_BIN do
            seen = seen + (histogram[bin] or 0)
            if not p95 and seen >= rank95 then p95 = bin end
            if seen >= rank99 then
                p99 = bin
                break
            end
        end
        return count * 1000 / total, p95, p99, worst, slow, hitches, count
    end

    return { Add = Add, Read = Read, Reset = Reset }
end

local function FormatPercentile(bin)
    return bin == LAST_BIN and ">250" or string.format("%.1f", bin * BIN_WIDTH_MS)
end

local function AddLabel(parent, font, y, color)
    local label = wm:CreateControl(nil, parent, CT_LABEL)
    label:SetFont(font)
    label:SetAnchor(TOPLEFT, parent, TOPLEFT, 12, y)
    label:SetAnchor(TOPRIGHT, parent, TOPRIGHT, -12, y)
    label:SetWrapMode(TEXT_WRAP_MODE_ELLIPSIS)
    label:SetColor(color[1], color[2], color[3], 1)
    return label
end

local function ComputerText()
    local profile = performance.computerProfile
    local rows = {}
    for _, field in ipairs({ { "cpu", "CPU" }, { "gpu", "GPU" }, { "ram", "RAM" }, { "os", "OS" },
            { "display", "Display" }, { "storage", "Storage" } }) do
        local value = profile[field[1]]
        if type(value) == "string" and value ~= "" then
            rows[#rows + 1] = "|ca3c6b6" .. field[2] .. "|r  " .. value:gsub("|", "")
        end
    end
    return #rows > 0 and table.concat(rows, "\n") or nil, #rows
end

local function StartOverlay(panelData)
    if IsConsoleUI() then return end

    local prefs = ZO_SavedVars:NewAccountWide("GeurtsESOBeastPerformanceHudSaved", 1, nil, { mode = "full" })
    local mode, dungeonMeters = prefs.mode, false
    local sampler = CreateSampler()
    local panel = wm:CreateTopLevelWindow(NAME)
    panel:SetAnchor(TOPLEFT, GuiRoot, TOPLEFT, LEFT, TOP)
    panel:SetDimensions(PANEL_WIDTH, 114)
    panel:SetClampedToScreen(true)
    panel:SetMouseEnabled(false)
    panel:SetHidden(true)

    local background = wm:CreateControl(nil, panel, CT_BACKDROP)
    background:SetAnchorFill(panel)
    background:SetEdgeTexture("", 8, 1, 1, 0)
    background:SetCenterColor(0.025, 0.047, 0.044, 0.91)
    background:SetEdgeColor(0.29, 0.53, 0.43, 0.95)

    local mint, white = { 0.62, 0.88, 0.74 }, { 0.91, 0.96, 0.94 }
    local title = AddLabel(panel, "ZoFontGameBold", 8, mint)
    local headline = AddLabel(panel, "ZoFontWinH3", 28, white)
    local stats = AddLabel(panel, "ZoFontGameSmall", 55, white)
    local graphs = performance.CreateGraphs(panel, PANEL_WIDTH - 24)
    graphs.control:SetAnchor(TOPLEFT, panel, TOPLEFT, 12, GRAPH_TOP)
    local clientTop = GRAPH_TOP + graphs.height + 8
    local client = AddLabel(panel, "ZoFontGameSmall", clientTop, white)
    local hardwareHeading = AddLabel(panel, "ZoFontGameBold", clientTop + 62, mint)
    local hardware = AddLabel(panel, "ZoFontGameSmall", clientTop + 83, white)
    title:SetText("ESO Beast Performance")

    local computerText, computerRows = ComputerText()
    hardwareHeading:SetText("Computer · hardware snapshot")
    if computerText then hardware:SetText(computerText) end

    local native = panelData and panelData[SETTING_TYPE_GRAPHICS] or {}
    local function NativeValue(id)
        local data = native[id]
        if not data or data.exists == false or (type(data.exists) == "function" and not data.exists()) then
            return nil
        end
        local value = GetSetting(SETTING_TYPE_GRAPHICS, id)
        local numeric = tonumber(value)
        if numeric and data.controlType == OPTIONS_CHECKBOX then
            return numeric == 1 and "on" or "off", numeric
        end
        if numeric and data.valueStringPrefix then return GetString(data.valueStringPrefix, numeric), numeric end
        return value ~= "" and value or nil, numeric
    end

    local function RefreshClient()
        local lines = {}
        local mode = NativeValue(GRAPHICS_SETTING_FULLSCREEN)
        local resolution = NativeValue(GRAPHICS_SETTING_RESOLUTION)
        local display = string.format("ESO %s · UI scale %.0f%%", GetESOVersionString(), GetUIGlobalScale() * 100)
        if resolution and mode then display = display .. " · " .. resolution .. " set" end
        lines[#lines + 1] = display

        local backgroundLimit = NativeValue(GRAPHICS_SETTING_USE_BACKGROUND_FPS_LIMIT)
        local backgroundFps = backgroundLimit == "on" and NativeValue(GRAPHICS_SETTING_BACKGROUND_FPS_LIMIT)
        lines[#lines + 1] = "Limit " .. tuning.GetForegroundLimit() .. " · VSync "
            .. (NativeValue(GRAPHICS_SETTING_VSYNC) or "—") .. " · Background "
            .. (backgroundFps and (backgroundFps .. " FPS") or (backgroundLimit or "—"))

        local rendering = {}
        if mode then rendering[#rendering + 1] = mode end
        local renderThread = NativeValue(GRAPHICS_SETTING_RENDERTHREAD)
        if renderThread then rendering[#rendering + 1] = "MT render " .. renderThread end
        local aa, aaId = NativeValue(GRAPHICS_SETTING_ANTIALIASING_TYPE)
        local fsr, fsrId = NativeValue(GRAPHICS_SETTING_FSR_MODE)
        if fsrId and fsrId ~= FSR_MODE_OFF then
            rendering[#rendering + 1] = "FSR " .. fsr
        elseif aaId and aaId == ANTIALIASING_TYPE_DLSS then
            rendering[#rendering + 1] = "DLSS " .. (NativeValue(GRAPHICS_SETTING_DLSS_MODE) or "")
        elseif aa then
            rendering[#rendering + 1] = "AA " .. aa
        end
        lines[#lines + 1] = table.concat(rendering, " · ")

        client:SetText(table.concat(lines, "\n"))
    end

    local shown, focused = false, true
    local nextRead, nextClientRead, skipFrame = 0, 0, true
    local topOffset = TOP

    local function RefreshAnchor()
        local y = TOP
        -- Read existing suite panel bounds to keep the top-left stack readable.
        local hud = GeurtsESOBeast.hud
        local targets = hud and hud.panelLayout and hud.panelLayout.targets
        if targets then
            local parentLeft, parentTop = GuiRoot:GetLeft(), GuiRoot:GetTop()
            local width, height = panel:GetWidth(), panel:GetHeight()
            local previous
            repeat
                previous = y
                for control in pairs(targets) do
                    if not control:IsControlHidden() and control:GetAlpha() > 0
                            and control:GetLeft() < parentLeft + LEFT + width
                            and control:GetRight() > parentLeft + LEFT
                            and control:GetTop() - parentTop < y + height + PANEL_GAP
                            and control:GetBottom() - parentTop + PANEL_GAP > y then
                        y = control:GetBottom() - parentTop + PANEL_GAP
                    end
                end
            until previous == y
            if y + height > GuiRoot:GetHeight() then y = TOP end
        end
        if y ~= topOffset then
            topOffset = y
            panel:ClearAnchors()
            panel:SetAnchor(TOPLEFT, GuiRoot, TOPLEFT, LEFT, y)
        end
    end

    local function RefreshReadout(now)
        local ping = GetLatency()
        benchmark:SampleLatency(ping)
        headline:SetText(string.format("%.0f FPS    %d ms ping%s", GetFramerate(), ping,
            focused and "" or "  ·  Background"))
        local avg, p95, p99, worst, slow, hitches, count = sampler.Read()
        if avg then
            stats:SetText(string.format("15s avg %.1f FPS  ·  p95 %s / p99 %s ms\nWorst %.1f ms  ·  %d slow (>33 ms)  ·  %d hitches (>50 ms)\n%s",
                avg, FormatPercentile(p95), FormatPercentile(p99), worst, slow, hitches,
                benchmark:Status() or string.format("%d frames sampled", count)))
        else
            stats:SetText(benchmark:Status() or "Sampling frame times…")
        end
        if mode == "full" then
            graphs.Sample(now, avg, p95 and math.min(p95, LAST_BIN - 1) * BIN_WIDTH_MS,
                p99 and math.min(p99, LAST_BIN - 1) * BIN_WIDTH_MS, ping)
        end
    end

    local function OnUpdate()
        local now = GetFrameTimeMilliseconds()
        local frameMs = GetFrameDeltaTimeSeconds() * 1000
        if skipFrame then
            skipFrame = false
        elseif frameMs > 0 then
            sampler.Add(now, frameMs)
            benchmark:Sample(now, frameMs)
        end
        if now >= nextRead then
            nextRead = now + 500
            RefreshReadout(now)
            RefreshAnchor()
        end
        if mode == "full" and now >= nextClientRead then
            nextClientRead = now + 3000
            RefreshClient()
        end
    end

    local function RefreshDisplay()
        mode = dungeonMeters and "full" or prefs.mode
        local full = mode == "full"
        graphs.control:SetHidden(not full)
        client:SetHidden(not full)
        hardwareHeading:SetHidden(not full or not computerText)
        hardware:SetHidden(not full or not computerText)
        panel:SetHeight(full and (computerText and (clientTop + 93 + computerRows * 20) or clientTop + 59) or 110)
        if shown and mode ~= "off" then RefreshAnchor() end
        panel:SetHidden(not shown or mode == "off")
        local active = shown and mode ~= "off"
        panel:SetHandler("OnUpdate", active and OnUpdate or nil)
    end

    local function ResetSample()
        sampler.Reset()
        nextRead, nextClientRead, skipFrame = 0, 0, true
    end

    function performance.SetDungeonMeters(enabled)
        dungeonMeters = enabled
        ResetSample()
        graphs.Reset()
        RefreshDisplay()
    end

    local fragment = ZO_HUDFadeSceneFragment:New(panel)
    fragment:RegisterCallback("StateChange", function(_, state)
        local visible = state == SCENE_FRAGMENT_SHOWING or state == SCENE_FRAGMENT_SHOWN
        if visible == shown then return end
        shown = visible
        ResetSample()
        RefreshDisplay()
    end)
    HUD_SCENE:AddFragment(fragment)
    HUD_UI_SCENE:AddFragment(fragment)
    performance.overlayFragment = fragment
    CALLBACK_MANAGER:FireCallbacks("GeurtsESOBeastPerformanceOverlayAvailable")

    EVENT_MANAGER:RegisterForEvent(NAME, EVENT_GAME_FOCUS_CHANGED, function(_, hasFocus)
        focused = hasFocus
    end)

    SLASH_COMMANDS["/esoperfhud"] = function(input)
        local command = input:match("^%s*(%S*)"):lower()
        if command == "reset" then
            ResetSample()
            graphs.Reset()
        elseif command == "full" or command == "compact" or command == "off" then
            prefs.mode = command
            ResetSample()
            RefreshDisplay()
        elseif command == "" then
            prefs.mode = prefs.mode == "off" and "full" or "off"
            ResetSample()
            RefreshDisplay()
        else
            d("Usage: /esoperfhud [full|compact|off|reset]")
        end
    end
end

performance.StartOverlay = StartOverlay
