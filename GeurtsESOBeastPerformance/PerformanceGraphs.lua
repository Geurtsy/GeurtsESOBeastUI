local performance = GeurtsESOBeast.performance
local HISTORY_SECONDS = 60
local CHART_HEIGHT = 40

local colors = {
    green = {0.44, 0.87, 0.64, 1},
    cyan = {0.42, 0.77, 1, 1},
    amber = {1, 0.78, 0.46, 1},
    violet = {0.82, 0.64, 1, 1},
}

local function Series(key, name, color, unit, decimals)
    local rgb = colors[color]
    return {key = key, color = rgb, hex = ZO_ColorDef.FloatsToHex(unpack(rgb)),
        format = name .. " %." .. decimals .. "f" .. unit}
end

local function Label(root, font, x, y, width)
    local label = WINDOW_MANAGER:CreateControl(nil, root, CT_LABEL)
    label:SetAnchor(TOPLEFT, root, TOPLEFT, x, y)
    label:SetWidth(width)
    label:SetFont(font)
    label:SetMaxLineCount(1)
    label:SetWrapMode(TEXT_WRAP_MODE_ELLIPSIS)
    return label
end

local function NewChart(root, title, x, y, width, bottomAtZero, series)
    local caption = Label(root, "ZoFontGameSmall", x, y, width - 58)
    caption:SetText(title)
    local scale = Label(root, "ZoFontGameSmall", x + width - 58, y, 58)
    scale:SetHorizontalAlignment(TEXT_ALIGN_RIGHT)
    scale:SetColor(0.68, 0.76, 0.72, 1)

    local canvas = WINDOW_MANAGER:CreateControl(nil, root, CT_CANVAS)
    canvas:SetAnchor(TOPLEFT, root, TOPLEFT, x, y + 18)
    canvas:SetDimensions(width, CHART_HEIGHT)
    canvas:SetCanvasSize(width, CHART_HEIGHT)
    canvas:SetObjectFit(OBJECT_FIT_FILL)

    local legend = Label(root, "ZoFontGameSmall", x, y + CHART_HEIGHT + 19, width)
    return {canvas = canvas, width = width, scale = scale, legend = legend, bottomAtZero = bottomAtZero, series = series}
end

local function NiceStep(span)
    local magnitude = 10 ^ math.floor(math.log10(span))
    local normalized = span / magnitude
    return magnitude * (normalized <= 2 and 2 or normalized <= 5 and 5 or 10)
end

local function Plot(chart, samples, now, current, memoryShare)
    local low, high = math.huge, -math.huge
    local oldest = now - HISTORY_SECONDS + 1
    for _, slot in pairs(samples) do
        if slot.time >= oldest then
            for _, series in ipairs(chart.series) do
                local value = slot[series.key]
                if value then low, high = math.min(low, value), math.max(high, value) end
            end
        end
    end
    local canvas, width = chart.canvas, chart.width
    canvas:Clear()
    canvas:SetFillColor(0.025, 0.07, 0.065, 1)
    canvas:FillRect(0, 0, width, CHART_HEIGHT)
    if low == math.huge then
        chart.scale:SetText("")
        chart.legend:SetText("Counter unavailable")
        return
    end

    if chart.bottomAtZero then low = 0 end
    local step = NiceStep(math.max((high - low) / 3, chart.bottomAtZero and 0.1 or 0.5))
    low, high = math.floor(low / step) * step, math.ceil(high / step) * step
    if low == high then high = low + step end
    chart.scale:SetText(string.format("%g–%g", low, high))
    canvas:SetStrokeWidth(1)
    canvas:SetStrokeColor(0.22, 0.36, 0.31, 0.75)
    canvas:BeginPath()
    for i = 1, 3 do
        local y = i * (CHART_HEIGHT - 1) / 4
        canvas:MoveTo(0, y)
        canvas:LineTo(width, y)
    end
    canvas:Stroke()

    local legend = {}
    for _, series in ipairs(chart.series) do
        local key = series.key
        local value = current[key]
        if value then
            local text = string.format(series.format, value)
            if key == "lua" and memoryShare then text = text .. string.format(" (%.2f%% of RAM)", memoryShare) end
            legend[#legend + 1] = "|c" .. series.hex .. text .. "|r"
        end

        local previousX, previousY
        canvas:SetStrokeWidth(1.7)
        canvas:SetStrokeColor(unpack(series.color))
        canvas:BeginPath()
        for time = oldest, now do
            local slot = samples[time % HISTORY_SECONDS + 1]
            local point = slot and slot.time == time and slot[key]
            if point then
                local x = (time - oldest) * (width - 2) / (HISTORY_SECONDS - 1) + 1
                local y = 1 + (1 - (point - low) / (high - low)) * (CHART_HEIGHT - 2)
                if previousX then
                    canvas:MoveTo(previousX, previousY)
                    canvas:LineTo(x, y)
                end
                previousX, previousY = x, y
            else
                previousX, previousY = nil, nil
            end
        end
        if previousX then
            canvas:MoveTo(previousX - 1, previousY)
            canvas:LineTo(previousX + 1, previousY)
        end
        canvas:Stroke()
    end
    chart.legend:SetText(#legend > 0 and table.concat(legend, "   ") or "No current reading")
end

local function CreateGraphs(panel, width)
    local root = WINDOW_MANAGER:CreateControl(nil, panel, CT_CONTROL)
    root:SetDimensions(width, 270)
    local caption = Label(root, "ZoFontGameBold", 0, 0, width)
    caption:SetText("Last 60 seconds")

    local performanceWidth = 223
    local frame = NewChart(root, "Frame time (15s, ms)", 0, 20, performanceWidth, true, {
        Series("frame", "Avg", "green", "", 1),
        Series("p95", "P95", "cyan", "", 1),
        Series("p99", "P99", "amber", "", 1),
    })
    local latency = NewChart(root, "Latency (ms)", performanceWidth + 10, 20, width - performanceWidth - 10, true, {
        Series("ping", "Ping", "violet", " ms", 0),
    })
    local memory = NewChart(root, "RAM · shared Lua heap (MiB)", 0, 101, width, false, {
        Series("lua", "Lua VM", "green", " MiB", 1),
    })
    local secondary = WINDOW_MANAGER:CreateControl(nil, root, CT_CONTROL)
    secondary:SetAnchor(TOPLEFT, root, TOPLEFT, 0, 182)
    secondary:SetDimensions(width, 78)
    local pool = NewChart(secondary, "Add-on memory pool (MB)", 0, 0, 213, false, {
        Series("pool", "Pool", "cyan", " MB", 1),
    })
    local cpu = NewChart(secondary, "Add-on script CPU (ms/frame)", 223, 0, width - 223, true, {
        Series("cpu", "Script CPU", "amber", " ms", 2),
    })

    local samples, lastSecond = {}, nil
    local pcRam = performance.computerProfile and tonumber(performance.computerProfile.totalRamMiB)
    local cpuMeterSeen = GetTotalUserAddOnCPUTimeAvailableEachFrameMS() > 0
    local function Sample(now, avg, p95, p99, latencyMs)
        local time = math.floor(now / 1000)
        if time == lastSecond then return end
        lastSecond = time
        local index = time % HISTORY_SECONDS + 1
        local current = samples[index] or {}
        current.time, current.ping = time, latencyMs
        current.frame, current.p95, current.p99 = avg and 1000 / avg, p95, p99
        current.lua = collectgarbage("count") / 1024
        local addonPool = GetTotalUserAddOnMemoryPoolUsageMB()
        current.pool = addonPool > 0 and addonPool or nil
        local addonCpu = GetTotalUserAddOnCPUTimeUsedLastFrameMS()
        cpuMeterSeen = cpuMeterSeen or addonCpu > 0
        current.cpu = cpuMeterSeen and addonCpu or nil
        samples[index] = current

        local share = pcRam and pcRam > 0 and 100 * current.lua / pcRam or nil
        Plot(frame, samples, time, current)
        Plot(latency, samples, time, current)
        Plot(memory, samples, time, current, share)
        Plot(pool, samples, time, current)
        Plot(cpu, samples, time, current)
    end

    local function Reset()
        samples, lastSecond = {}, nil
        for _, chart in ipairs({frame, latency, memory, pool, cpu}) do
            chart.canvas:Clear()
            chart.scale:SetText("")
            chart.legend:SetText("")
        end
    end

    return {control = root, height = 263, Sample = Sample, Reset = Reset}
end

performance.CreateGraphs = CreateGraphs
