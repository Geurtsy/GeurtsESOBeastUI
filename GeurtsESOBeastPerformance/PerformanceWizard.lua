local ADDON_NAME = "GeurtsESOBeastPerformance"
local SCENE_NAME = "geurtsESOBeastPerformance"
local BENCHMARK_MS = 15000
local WARMUP_MS = 1000
local performance = GeurtsESOBeast.performance
local tuning = performance.tuning
local benchmark = performance.dungeonBenchmark
local recommendations = performance.dungeonRecommendations
local BENCHMARK_RESULTS_UPDATE = ADDON_NAME .. "DungeonResults"
local wm = WINDOW_MANAGER

local fallbackColors = {
    text = {0.89, 1, 0.93, 1}, accent = {0.49, 1, 0.65, 1}, muted = {0.58, 0.76, 0.66, 1},
    notice = {1, 0.89, 0.62, 1}, panel = {0.013, 0.042, 0.029, 0.97},
    border = {0.17, 0.46, 0.29, 1}, field = {0.01, 0.035, 0.021, 0.98},
}

local function HudStyle()
    local hud = GeurtsESOBeast.hud
    return hud and hud.windowStyle
end

local function Color(role)
    local skin = HudStyle()
    return skin and skin.GetColor(role) or fallbackColors[role]
end

local function Font(control, size, bold)
    local skin = HudStyle()
    if skin then
        skin.SetFont(control, size, bold)
    else
        control:SetFont(string.format("%s|%d|soft-shadow-thin", bold and "$(BOLD_FONT)" or "$(MEDIUM_FONT)", size))
    end
end

local function SetColor(control, role)
    local skin = HudStyle()
    if skin then skin.SetColor(control, role) else control:SetColor(unpack(Color(role))) end
end

local function Backdrop(parent, frame)
    local skin = HudStyle()
    if skin then
        skin.CreateBackdrop(parent, frame)
        return
    end
    local background = wm:CreateControl(nil, parent, CT_BACKDROP)
    background:SetAnchorFill(parent)
    background:SetEdgeTexture("", 8, 1, 1, 0)
    background:SetCenterColor(unpack(Color(frame and "panel" or "field")))
    background:SetEdgeColor(unpack(Color("border")))
    background:SetDrawLayer(DL_BACKGROUND)
end

local function At(control, point, parent, relativePoint, x, y)
    control:SetAnchor(point, parent, relativePoint, x, y)
    return control
end

local function Label(parent, size, bold, role)
    local label = wm:CreateControl(nil, parent, CT_LABEL)
    Font(label, size, bold)
    SetColor(label, role or "text")
    label:SetHorizontalAlignment(TEXT_ALIGN_LEFT)
    label:SetVerticalAlignment(TEXT_ALIGN_TOP)
    label:SetWrapMode(TEXT_WRAP_MODE_ELLIPSIS)
    return label
end

local function PaintButton(button)
    local text, accent, muted = Color("text"), Color("accent"), Color("muted")
    button:SetNormalFontColor(unpack(text))
    button:SetMouseOverFontColor(unpack(accent))
    button:SetPressedFontColor(unpack(accent))
    button:SetDisabledFontColor(muted[1], muted[2], muted[3], 0.55 * muted[4])
end

local function Button(parent, text, width, callback)
    local button = wm:CreateControl(nil, parent, CT_BUTTON)
    button:SetDimensions(width, 30)
    button:SetMouseEnabled(true)
    button:EnableMouseButton(MOUSE_BUTTON_INDEX_LEFT, true)
    button:SetHorizontalAlignment(TEXT_ALIGN_CENTER)
    button:SetVerticalAlignment(TEXT_ALIGN_CENTER)
    button:SetDrawLayer(DL_TEXT)
    Font(button, 13, true)
    PaintButton(button)
    button:SetText(text)
    local skin = HudStyle()
    if skin then skin.StyleButton(button) else Backdrop(button, false) end
    button:SetHandler("OnClicked", function(_, mouseButton)
        if mouseButton == MOUSE_BUTTON_INDEX_LEFT then callback() end
    end)
    return button
end

local function Divider(parent, left, right, y)
    local line = wm:CreateControl(nil, parent, CT_BACKDROP)
    line:SetAnchor(left, parent, left, 24, y)
    line:SetAnchor(right, parent, right, -24, y)
    line:SetHeight(1)
    line:SetDrawLayer(DL_CONTROLS)
    line:SetCenterColor(unpack(Color("border")))
    return line
end

local function CurrentZone()
    return GetZoneId(GetUnitZoneIndex("player"))
end

local function CaptureSettings(settings)
    local snapshot = {}
    for _, setting in ipairs(settings) do snapshot[setting.key] = tuning.Read(setting) end
    return snapshot
end

local function SnapshotsMatch(settings, first, second)
    for _, setting in ipairs(settings) do
        if not tuning.Equivalent(first[setting.key], second[setting.key]) then return false end
    end
    return true
end

local function StartWizard(panelData)
    if IsConsoleUI() then return end
    local saved = ZO_SavedVars:NewAccountWide("GeurtsESOBeastPerformanceWizardSaved", 1, nil,
        { undo = {}, dungeonRuns = {}, dungeonTargetFps = 60 })
    local settings = tuning.CreateSettings(panelData)
    local history = type(saved.dungeonRuns) == "table" and saved.dungeonRuns or {}
    if #history == 0 and type(saved.dungeonResult) == "table" then
        history[1] = saved.dungeonResult
    end
    saved.dungeonRuns = history
    saved.dungeonTargetFps = recommendations.Target(saved.dungeonTargetFps)
    local wizard = { page = 0, draft = {}, originals = {}, restartPending = {},
        undo = type(saved.undo) == "table" and saved.undo or {}, runIndex = 1 }
    local reviewPage, resultsPage = #settings + 1, #settings + 2
    local ui, Show

    local extraVideoSettings = {
        "FULLSCREEN", "ACTIVE_DISPLAY", "RESOLUTION", "ANTIALIASING_TYPE", "DLSS_MODE", "FSR_MODE",
        "CHARACTER_RESOLUTION", "SHOW_ADDITIONAL_ALLY_EFFECTS", "VFX_SELF_INTENSITY", "VFX_FRIENDLY_INTENSITY",
        "VFX_ENEMY_INTENSITY",
    }
    local graphics = panelData and panelData[SETTING_TYPE_GRAPHICS] or {}
    local function CaptureDungeonSettings(withDetails)
        local snapshot = CaptureSettings(settings)
        local values = withDetails and {} or nil
        if values then
            for _, setting in ipairs(settings) do
                local restart = wizard.restartPending[setting.key] and " (restart pending)" or ""
                values[#values + 1] = setting.name .. ": " .. tuning.FormatValue(setting, snapshot[setting.key]) .. restart
            end
        end
        for _, suffix in ipairs(extraVideoSettings) do
            local key = "GRAPHICS_SETTING_" .. suffix
            local id = _G[key]
            local data = graphics[id]
            if data and data.exists ~= false and (type(data.exists) ~= "function" or data.exists()) then
                local value = GetSetting(SETTING_TYPE_GRAPHICS, id)
                if value and value ~= "" then
                    snapshot[key] = value
                    if values then
                        local numeric = tonumber(value)
                        if numeric and data.valueStringPrefix then
                            value = GetString(data.valueStringPrefix, numeric)
                        elseif numeric and data.controlType == OPTIONS_CHECKBOX then
                            value = GetString(numeric == 1 and SI_CHECK_BUTTON_ON or SI_CHECK_BUTTON_OFF)
                        end
                        values[#values + 1] = GetString(data.text) .. ": " .. value
                    end
                end
            end
        end
        if not values then return snapshot end
        local presetData = graphics[GRAPHICS_SETTING_PRESETS]
        local preset = presetData and tonumber(GetSetting(SETTING_TYPE_GRAPHICS, GRAPHICS_SETTING_PRESETS))
        local presetName = preset and GetString(presetData.valueStringPrefix, preset)
        return snapshot, table.concat(values, "\n"), presetName, next(wizard.restartPending) ~= nil
    end

    local function GetPlan(restoring)
        local plan = {}
        for _, setting in ipairs(settings) do
            local before = wizard.originals[setting.key]
            local target = wizard.draft[setting.key]
            if restoring then
                local change = wizard.undo[setting.key]
                before, target = nil, nil
                if type(change) == "table" then before, target = change.applied, change.original end
            end
            if type(before) == "string" and type(target) == "string" and not tuning.Equivalent(before, target) then
                plan[#plan + 1] = { setting = setting, before = before, target = target }
            end
        end
        return plan
    end

    local function GetResultsText()
        local lines = {}
        for _, result in ipairs(wizard.results or {}) do
            local setting = result.setting
            local text = setting.name .. "  |c86ccaa" .. result.status .. "|r\n"
            text = text .. tuning.FormatValue(setting, result.before) .. " → " .. tuning.FormatValue(setting, result.actual)
            if not tuning.Equivalent(result.actual, result.target) then
                text = text .. " (requested " .. tuning.FormatValue(setting, result.target) .. ")"
            end
            lines[#lines + 1] = text .. "\n" .. setting.info.performance
        end
        return table.concat(lines, "\n\n")
    end

    local function DescribeSample(sample)
        return string.format("%.1f FPS avg  ·  %.1f ms p95", sample.fps, sample.p95)
    end

    local function GetMeasurementText()
        if wizard.sample then return "Measuring… keep ESO focused and the camera still." end
        local before, after = wizard.baseline, wizard.after
        if before and after then
            return string.format("Before: %s\nAfter: %s (%+.1f FPS, %+.1f ms p95)",
                DescribeSample(before), DescribeSample(after), after.fps - before.fps, after.p95 - before.p95)
        end
        if before then return "Before: " .. DescribeSample(before) end
        if after then return "Measured: " .. DescribeSample(after) end
        return "Measure for 15 seconds in the same place with the same camera angle. Lower p95 means faster frame times near the slow end."
    end

    local function SetButton(button, show, enabled)
        button:SetHidden(not show)
        button:SetEnabled(not not enabled)
        if show then PaintButton(button) end
    end

    local function DungeonResultsText(result)
        if not result then
            return "Choose an FPS target and start a dungeon benchmark. For a highest-quality baseline, select ESO's highest Graphics Quality preset in Settings > Video and apply it before starting. You can also start with your current settings.\n\n"
                .. "Repeat the same dungeon and difficulty with a similar group and route. For manually finished tests, stop at the same point each time."
        end
        local status = ({ complete = "Dungeon complete", left = "Left dungeon · partial run",
            manual = "Finished manually" })[result.reason] or "Run saved"
        local lines = {
            result.name .. " · " .. (result.veteran and "Veteran" or "Normal"),
            status,
            string.format("Elapsed %dm %02ds  ·  %.1fs measured  ·  %d frames",
                math.floor(result.duration / 60), math.floor(result.duration % 60), result.measured, result.frames),
        }
        if result.preset then lines[#lines + 1] = "Video preset: " .. result.preset end
        if result.baseline then lines[#lines + 1] = "Marked as baseline." end
        if result.fps then
            local function FrameTime(value) return value == 1000 and "999+ ms" or string.format("%d ms", value) end
            lines[#lines + 1] = string.format("%.1f FPS avg  ·  p95 %s  ·  p99 %s",
                result.fps, FrameTime(result.p95), FrameTime(result.p99))
            lines[#lines + 1] = string.format("Worst %.1f ms  ·  %d hitches (>50 ms)  ·  %.1f/min",
                result.longest, result.hitches, 60 * result.hitches / result.measured)
        else
            lines[#lines + 1] = "No foreground gameplay frames were captured."
        end
        if result.ping then
            lines[#lines + 1] = string.format("Latency %.0f ms avg  ·  %d ms peak", result.ping, result.peakPing)
        end
        if result.settingsChanged then lines[#lines + 1] = "Tracked settings changed during this run." end
        if result.groupChanged then lines[#lines + 1] = "Group size changed during this run." end
        if result.focusLost then lines[#lines + 1] = "Background frames were excluded." end
        local baseline, previous = recommendations.References(history, result)
        if baseline then
            local function AddComparison(label, reference)
                lines[#lines + 1] = string.format("\n|c86ccaa%s|r\nAverage FPS %.1f → %.1f (%+.1f)   ·   p95 %d → %d ms (%+d)",
                    label, reference.fps, result.fps, result.fps - reference.fps,
                    reference.p95, result.p95, result.p95 - reference.p95)
                lines[#lines + 1] = string.format("p99 %d → %d ms (%+d)   ·   Hitches/min %.1f → %.1f", reference.p99,
                    result.p99, result.p99 - reference.p99, 60 * reference.hitches / reference.measured,
                    60 * result.hitches / result.measured)
                for _, setting in ipairs(settings) do
                    local before, after = reference.snapshot[setting.key], result.snapshot[setting.key]
                    if not tuning.Equivalent(before, after) then
                        lines[#lines + 1] = setting.name .. ": " .. tuning.FormatValue(setting, before)
                            .. " → " .. tuning.FormatValue(setting, after)
                    end
                end
            end
            AddComparison("Compared with baseline", baseline)
            if previous ~= baseline then AddComparison("Compared with previous matching run", previous) end
            lines[#lines + 1] = "Compare similar routes, encounters, and groups when judging a settings change."
        else
            lines[#lines + 1] = "\nRepeat this dungeon on the same difficulty with a similar group and route for a before-and-after comparison."
        end
        if wizard.runIndex == 1 then
            local change, reason = recommendations.Recommend(history, result, settings, saved.dungeonTargetFps)
            lines[#lines + 1] = "\n|c86ccaaNext test|r\n" .. reason
            if change then
                local item = change.setting
                lines[#lines + 1] = item.name .. ": " .. tuning.FormatValue(item, result.snapshot[item.key])
                    .. " → " .. tuning.FormatValue(item, change.target)
            end
        end
        lines[#lines + 1] = "\n|c86ccaaSettings at dungeon entry|r\n" .. result.settings
        return table.concat(lines, "\n")
    end

    local function Refresh(keepScroll)
        local page = wizard.page
        local setting = settings[page]
        local home, review, results = page == 0, page == reviewPage, page == resultsPage
        local plan = GetPlan(false)
        local buttons = ui.buttons
        local body, footer = "", ""
        local hasPlan, measuring = #plan > 0, wizard.sample ~= nil
        local dungeonStatus, dungeonRunning = benchmark:Status()
        local lastDungeonResult = history[wizard.runIndex]
        local choices, inputs, canEdit, showUncap

        if home then
            ui.heading:SetText("Choose a tuning profile")
            body = "|c86ccaaBalanced|r\nTrim costly shadows, reflections, clutter and distant detail while keeping the foreground cap and render resolution.\n\n"
                .. "|c86ccaaLower load|r\nReduce more visual detail and suggest a 60 FPS foreground cap if the current cap is higher.\n\n"
                .. "|c86ccaaManual|r\nReview settings with your current values as the starting point.\n\n"
                .. "Profiles only prepare changes. Review the estimated trade-offs before you apply them. Use ESO’s Video settings for resolution, display mode, DLSS and FSR."
                .. "\n\nOpen Dungeon benchmarks to choose a target, record runs, and compare settings."
            footer = GetMeasurementText()
        elseif setting then
            local before = wizard.originals[setting.key]
            local selected = wizard.draft[setting.key] or before
            local editable, reason = tuning.IsEditable(setting)
            canEdit = editable and before ~= nil
            ui.heading:SetText(setting.name)
            body = (setting.fps and "|c86ccaaAdvanced · client setting|r\n\n" or "|c86ccaaESO Video setting|r\n\n")
                .. setting.info.description .. "\n\n|c86ccaaPerformance and trade-offs|r\n" .. setting.info.performance
            if type(setting.info.values) == "string" then
                body = body .. "\n\n" .. setting.info.values
            elseif setting.data and setting.data.valueStringPrefix then
                local descriptions = {}
                for constant, explanation in pairs(setting.info.values) do
                    descriptions[_G[constant] or false] = explanation
                end
                for _, choice in ipairs(tuning.GetChoices(setting) or {}) do
                    if descriptions[choice] then
                        body = body .. "\n\n" .. tuning.FormatValue(setting, choice) .. " · " .. descriptions[choice]
                    end
                end
            end
            if setting.data and setting.data.mustRestartToApply then
                body = body .. "\n\nRestart ESO after applying this setting."
            end
            if not canEdit then body = body .. "\n\n" .. (reason or "This setting is currently unavailable.") end
            footer = "Current: " .. tuning.FormatValue(setting, before) .. "     Planned: " .. tuning.FormatValue(setting, selected)
            if canEdit then
                choices = tuning.GetChoices(setting)
                inputs = choices == nil
                showUncap = setting.fps
                if choices then
                    local combo = ui.combo
                    combo:HideDropdown()
                    combo:ClearItems()
                    for _, choice in ipairs(choices) do
                        local value = tostring(choice)
                        local entry = combo:CreateItemEntry(tuning.FormatValue(setting, value), function()
                            wizard.draft[setting.key] = value
                            wizard.message = nil
                            ui.footer:SetText("Current: " .. tuning.FormatValue(setting, before)
                                .. "     Planned: " .. tuning.FormatValue(setting, value))
                        end)
                    combo:AddItem(entry, ZO_COMBOBOX_SUPPRESS_UPDATE)
                    end
                    combo:UpdateItems()
                    combo:SetSelectedItemText(tuning.FormatValue(setting, selected))
                else
                    footer = footer .. "\nEnter " .. tuning.GetInputRange(setting) .. " and select Set value."
                    if not keepScroll then
                        local input = tuning.FormatValue(setting, selected):match("^[%d.]+")
                        ui.edit:SetText(input or "")
                    end
                end
            end
        elseif review then
            ui.heading:SetText("Review changes and measure")
            local lines = {}
            for _, change in ipairs(plan) do
                local item = change.setting
                local restart = item.data and item.data.mustRestartToApply and " · Restart ESO" or ""
                lines[#lines + 1] = item.name .. "  |c86ccaa" .. tuning.FormatValue(item, change.before)
                    .. " → " .. tuning.FormatValue(item, change.target) .. restart .. "|r\n" .. item.info.performance
            end
            local operationResults = GetResultsText()
            body = table.concat(lines, "\n\n")
            if operationResults ~= "" then
                if body ~= "" then body = body .. "\n\n" end
                body = body .. "|c86ccaaLast operation|r\n\n" .. operationResults
            elseif body == "" then
                body = "No changes queued."
            end
            footer = dungeonStatus or GetMeasurementText()
            if next(wizard.restartPending) and not dungeonStatus then
                footer = "Some saved graphics settings need an ESO restart to take effect."
            end
        elseif results then
            ui.heading:SetText("Dungeon benchmarks")
            body = DungeonResultsText(lastDungeonResult)
            footer = dungeonStatus or ""
        end

        ui.step:SetText(results and (#history > 0 and string.format("Run %d of %d", #history - wizard.runIndex + 1, #history)
            or "Before and after") or string.format("Step %d of %d", page + 1, #settings + 2))
        local accent = Color("accent")
        body = body:gsub("|c86ccaa", "|c" .. ZO_ColorDef.FloatsToHex(accent[1], accent[2], accent[3], 1))
        local text, muted = Color("text"), Color("muted")
        ui.combo:SetNormalColor(unpack(text))
        ui.combo:SetHighlightedColor(unpack(accent))
        ui.combo:SetDisabledColor(unpack(muted))
        local border = Color("border")
        ui.titleDivider:SetCenterColor(unpack(border))
        ui.footerDivider:SetCenterColor(unpack(border))
        ui.body:SetText(body)
        ui.footer:SetText(footer)
        ui.notice:SetText(wizard.message or "")
        ui.comboControl:SetHidden(not choices)
        ui.editBackdrop:SetHidden(not inputs)
        if not keepScroll then ui.scroll:GetNamedChild("ScrollBar"):SetValue(0) end

        SetButton(buttons.balanced, home, not measuring and #settings > 0)
        SetButton(buttons.low, home, not measuring and #settings > 0)
        SetButton(buttons.manual, home, not measuring and #settings > 0)
        SetButton(buttons.undo, review, not measuring and not dungeonStatus and #GetPlan(true) > 0)
        SetButton(buttons.review, setting ~= nil, not measuring)
        SetButton(buttons.openReview, home, not measuring)
        SetButton(buttons.back, not home, not measuring)
        SetButton(buttons.next, setting ~= nil, not measuring)
        SetButton(buttons.apply, review, not measuring and not dungeonStatus and hasPlan)
        SetButton(buttons.measure, review, not measuring and not dungeonStatus)
        SetButton(buttons.dungeon, review or results, not measuring and (dungeonStatus or not hasPlan))
        buttons.dungeon:SetText(dungeonRunning and "Finish benchmark"
            or dungeonStatus and "Cancel benchmark" or "Start dungeon benchmark")
        SetButton(buttons.dungeonResults, home or review, not measuring)
        SetButton(buttons.dungeonTarget, results, not dungeonStatus)
        buttons.dungeonTarget:SetText(string.format("Target: %d FPS", saved.dungeonTargetFps))
        SetButton(buttons.olderRun, results, wizard.runIndex < #history)
        SetButton(buttons.newerRun, results, wizard.runIndex > 1)
        SetButton(buttons.markBaseline, results, lastDungeonResult and not lastDungeonResult.baseline
            and recommendations.IsQualified(lastDungeonResult))
        local nextChange = results and wizard.runIndex == 1 and lastDungeonResult
            and recommendations.Recommend(history, lastDungeonResult, settings, saved.dungeonTargetFps)
        SetButton(buttons.stageDungeon, results, nextChange and not dungeonStatus and not hasPlan)
        buttons.measure:SetText(wizard.appliedSnapshot and "Measure after" or "Measure before")
        SetButton(buttons.stage, inputs, inputs)
        SetButton(buttons.uncap, showUncap, showUncap)
        SetButton(buttons.keep, setting ~= nil, canEdit)
    end

    local function GoTo(page)
        ui.combo:HideDropdown()
        ui.edit:LoseFocus()
        wizard.page = page
        wizard.message = nil
        Refresh()
    end

    local function SelectProfile(profile)
        wizard.originals = CaptureSettings(settings)
        wizard.draft = {}
        if wizard.appliedSnapshot then
            wizard.baseline, wizard.after, wizard.appliedSnapshot = nil, nil, nil
        end
        for _, setting in ipairs(settings) do
            wizard.draft[setting.key] = tuning.GetProfileValue(setting, wizard.originals[setting.key], profile)
        end
        GoTo(#settings > 0 and 1 or #settings + 1)
    end

    local function ChangeSettings(restoring)
        local before = CaptureSettings(settings)
        local changes, undoOrError = tuning.ProcessChanges(GetPlan(restoring), restoring)
        if not changes then
            wizard.message = undoOrError
            Refresh(true)
            return
        end

        if restoring or next(undoOrError) then
            wizard.undo = undoOrError
            saved.undo = undoOrError
        end
        wizard.results = changes
        for _, result in ipairs(changes) do
            local setting = result.setting
            if setting.data and setting.data.mustRestartToApply and result.actual
                and not tuning.Equivalent(result.before, result.actual) then
                local original = wizard.restartPending[setting.key] or result.before
                if tuning.Equivalent(original, result.actual) then
                    wizard.restartPending[setting.key] = nil
                else
                    wizard.restartPending[setting.key] = original
                end
            end
        end
        wizard.originals = CaptureSettings(settings)
        wizard.draft = {}

        if restoring then
            wizard.baseline, wizard.after, wizard.appliedSnapshot = nil, nil, nil
        elseif next(undoOrError) then
            if wizard.baseline and (CurrentZone() ~= wizard.baseline.zone
                    or not SnapshotsMatch(settings, wizard.baseline.snapshot, before)) then
                wizard.baseline = nil
            end
            wizard.after = nil
            wizard.appliedSnapshot = wizard.originals
        end
        wizard.message = nil
        Refresh(false)
    end

    local function FinishMeasurement(message, result)
        local sample = wizard.sample
        wizard.sample = nil
        ui.window:SetHandler("OnUpdate", nil)
        EVENT_MANAGER:UnregisterForEvent(ADDON_NAME, EVENT_GAME_FOCUS_CHANGED)
        EVENT_MANAGER:UnregisterForEvent(ADDON_NAME, EVENT_PLAYER_DEACTIVATED)
        if result then
            if sample.after then
                wizard.after = result
            else
                wizard.baseline = result
                wizard.after = nil
            end
        end
        wizard.message = message
        Refresh(true)
    end

    local function Measure()
        if not IsPlayerActivated() or IsUnitInCombat("player") then
            wizard.message = "Measure while your character is active and out of combat."
            Refresh(true)
            return
        end
        local snapshot = CaptureSettings(settings)
        if wizard.appliedSnapshot and not SnapshotsMatch(settings, snapshot, wizard.appliedSnapshot) then
            wizard.appliedSnapshot, wizard.baseline, wizard.after = nil, nil, nil
        end
        local zone = CurrentZone()
        if wizard.baseline and wizard.baseline.zone ~= zone then wizard.baseline = nil end
        local sample = { start = GetFrameTimeMilliseconds() + WARMUP_MS, frames = {}, seconds = 0, lastSeconds = -1,
            zone = zone, snapshot = snapshot, after = wizard.appliedSnapshot ~= nil }
        wizard.sample = sample
        wizard.message = nil
        Refresh(true)
        EVENT_MANAGER:RegisterForEvent(ADDON_NAME, EVENT_GAME_FOCUS_CHANGED, function(_, hasFocus)
            if not hasFocus then FinishMeasurement("Measurement canceled because ESO lost focus.") end
        end)
        EVENT_MANAGER:RegisterForEvent(ADDON_NAME, EVENT_PLAYER_DEACTIVATED, function()
            FinishMeasurement("Measurement canceled during a loading screen.")
        end)
        ui.window:SetHandler("OnUpdate", function()
            local elapsed = GetFrameTimeMilliseconds() - sample.start
            if elapsed < 0 then return end
            local delta = GetFrameDeltaTimeSeconds()
            if delta > 0 then
                sample.frames[#sample.frames + 1] = delta
                sample.seconds = sample.seconds + delta
            end
            if elapsed < BENCHMARK_MS then
                local left = math.ceil((BENCHMARK_MS - elapsed) / 1000)
                if left ~= sample.lastSeconds then
                    sample.lastSeconds = left
                    ui.footer:SetText(string.format("Measuring… %d seconds remaining. Keep the camera still.", left))
                end
                return
            end
            if #sample.frames == 0 or CurrentZone() ~= sample.zone
                    or not SnapshotsMatch(settings, sample.snapshot, CaptureSettings(settings)) then
                FinishMeasurement("Measurement canceled because the scene or settings changed.")
                return
            end
            table.sort(sample.frames)
            FinishMeasurement(nil, {
                fps = #sample.frames / sample.seconds,
                p95 = 1000 * sample.frames[math.ceil(#sample.frames * 0.95)],
                snapshot = sample.snapshot, zone = sample.zone,
            })
        end)
    end

    local function ReceiveDungeonResult(result)
        if not result then
            wizard.message = "Dungeon benchmark canceled before entering a dungeon."
            Refresh(true)
            return
        end
        saved.dungeonResult = result
        recommendations.AddRun(history, result)
        wizard.runIndex = 1
        if SCENE_MANAGER:GetCurrentSceneName() == SCENE_NAME then
            Show(resultsPage)
            return
        end
        EVENT_MANAGER:RegisterForUpdate(BENCHMARK_RESULTS_UPDATE, 250, function()
            local scene = SCENE_MANAGER:GetCurrentSceneName()
            if IsPlayerActivated() and not IsUnitInCombat("player") and not ZO_Dialogs_IsShowingDialog()
                and (scene == "hud" or scene == "hudui" or scene == SCENE_NAME) then
                Show(resultsPage)
            end
        end)
    end

    local function ToggleDungeonBenchmark()
        if benchmark:Status() then
            benchmark:Stop()
            return
        end
        if wizard.sample or #GetPlan(false) > 0 or not IsPlayerActivated() or IsUnitInCombat("player") then
            wizard.message = "Apply your planned changes and start while out of combat."
            Refresh(true)
            return
        end
        benchmark:Arm(function() return CaptureDungeonSettings(true) end, function(snapshot)
            local current = CaptureDungeonSettings()
            return recommendations.SameSettings(snapshot, current)
        end, ReceiveDungeonResult)
        SCENE_MANAGER:HideCurrentScene()
    end

    local function StageDungeonRecommendation()
        local result = history[1]
        local change = recommendations.Recommend(history, result, settings, saved.dungeonTargetFps)
        if not change then return end
        local current = CaptureDungeonSettings()
        if not recommendations.SameSettings(result.snapshot, current) then
            wizard.message = "Video settings changed since this benchmark. Run another test to get a recommendation for the current settings."
            Refresh(true)
            return
        end
        wizard.originals = CaptureSettings(settings)
        wizard.draft = { [change.setting.key] = change.target }
        GoTo(reviewPage)
    end

    local function StageInput()
        local setting = settings[wizard.page]
        local value = tuning.GetInputValue(setting, ui.edit:GetText())
        if value then
            wizard.draft[setting.key] = value
            wizard.message = nil
            ui.edit:LoseFocus()
        else
            wizard.message = "Enter a whole number within " .. tuning.GetInputRange(setting) .. "."
        end
        Refresh(true)
    end

    local function CreateWindow()
        local window = wm:CreateTopLevelWindow(ADDON_NAME .. "Wizard")
        window:SetDimensions(math.min(760, GuiRoot:GetWidth() - 32), math.min(590, GuiRoot:GetHeight() - 32))
        window:SetAnchor(CENTER, GuiRoot, CENTER)
        window:SetClampedToScreen(true)
        window:SetDrawTier(DT_HIGH)
        window:SetMouseEnabled(true)
        window:SetHidden(true)

        Backdrop(window, true)
        local titleDivider = Divider(window, TOPLEFT, TOPRIGHT, 72)
        local footerDivider = Divider(window, BOTTOMLEFT, BOTTOMRIGHT, -173)

        local title = At(Label(window, 25, true, "accent"), TOPLEFT, window, TOPLEFT, 24, 18)
        title:SetText("ESO Beast Performance")
        local step = At(Label(window, 14, false, "muted"),
            TOPLEFT, title, BOTTOMLEFT, 0, 4)
        At(Button(window, "Close", 92, function() SCENE_MANAGER:HideCurrentScene() end),
            TOPRIGHT, window, TOPRIGHT, -20, 16)
        local heading = At(Label(window, 20, true, "accent"), TOPLEFT, window, TOPLEFT, 24, 84)
        heading:SetAnchor(TOPRIGHT, window, TOPRIGHT, -24, 84)

        local scroll = wm:CreateControlFromVirtual(ADDON_NAME .. "WizardScroll", window, "ZO_ScrollContainer")
        At(scroll, TOPLEFT, heading, BOTTOMLEFT, -2, 6)
        scroll:SetAnchor(BOTTOMRIGHT, window, BOTTOMRIGHT, -22, -175)
        ZO_Scroll_SetUseFadeGradient(scroll, false)
        local contents = scroll:GetNamedChild("ScrollChild")
        contents:SetResizeToFitPadding(0, 8)
        local body = At(Label(contents, 15), TOPLEFT, contents, TOPLEFT, 2, 0)
        body:SetWidth(window:GetWidth() - 75)
        body:SetWrapMode(TEXT_WRAP_MODE_TRUNCATE)

        local footer = At(Label(window, 15, true), BOTTOMLEFT, window, BOTTOMLEFT, 24, -165)
        footer:SetAnchor(BOTTOMRIGHT, window, BOTTOMRIGHT, -24, -125)
        footer:SetWrapMode(TEXT_WRAP_MODE_TRUNCATE)
        local notice = At(Label(window, 14, false, "notice"),
            BOTTOMLEFT, window, BOTTOMLEFT, 24, -63)
        notice:SetAnchor(BOTTOMRIGHT, window, BOTTOMRIGHT, -24, -40)

        local comboControl = wm:CreateControlFromVirtual(ADDON_NAME .. "WizardChoice", window, "ZO_ComboBox")
        comboControl:SetDimensions(206, 30)
        At(comboControl, BOTTOMLEFT, window, BOTTOMLEFT, 24, -84)
        local combo = ZO_ComboBox_ObjectFromContainer(comboControl)
        comboControl:GetNamedChild("BG"):SetHidden(true)
        Backdrop(comboControl, false)
        Font(combo, 15)
        SetColor(comboControl:GetNamedChild("SelectedItemText"), "text")
        combo:SetSortsItems(false)

        local editBackdrop = wm:CreateControl(ADDON_NAME .. "WizardValue", window, CT_CONTROL)
        editBackdrop:SetDimensions(86, 30)
        Backdrop(editBackdrop, false)
        At(editBackdrop, BOTTOMLEFT, window, BOTTOMLEFT, 24, -84)
        local edit = wm:CreateControlFromVirtual(ADDON_NAME .. "WizardInput", editBackdrop, "ZO_DefaultEditForBackdrop")
        Font(edit, 15)
        SetColor(edit, "text")
        edit:SetMaxInputChars(10)
        edit:SetHandler("OnEnter", StageInput)
        edit:SetHandler("OnEscape", function(control) control:LoseFocus() end)

        local buttons = {}
        buttons.stage = At(Button(window, "Set value", 104, StageInput), BOTTOMLEFT, editBackdrop, BOTTOMRIGHT, 6, 0)
        buttons.uncap = At(Button(window, "Uncapped", 106, function()
            wizard.draft[settings[wizard.page].key] = "-1.00000000"
            Refresh()
        end), BOTTOMLEFT, window, BOTTOMLEFT, 225, -84)
        buttons.keep = At(Button(window, "Keep current", 125, function()
            wizard.draft[settings[wizard.page].key] = nil
            wizard.message = nil
            Refresh()
        end), BOTTOMRIGHT, window, BOTTOMRIGHT, -24, -84)

        buttons.balanced = At(Button(window, "Balanced", 112, function() SelectProfile("balanced") end),
            BOTTOMLEFT, window, BOTTOMLEFT, 24, -84)
        buttons.low = At(Button(window, "Lower load", 122, function() SelectProfile("low") end),
            BOTTOMLEFT, buttons.balanced, BOTTOMRIGHT, 8, 0)
        buttons.manual = At(Button(window, "Manual", 104, function() SelectProfile("manual") end),
            BOTTOMLEFT, buttons.low, BOTTOMRIGHT, 8, 0)
        buttons.openReview = At(Button(window, "Review / undo", 140, function() GoTo(#settings + 1) end),
            BOTTOMRIGHT, window, BOTTOMRIGHT, -24, -12)
        buttons.back = At(Button(window, "Back", 85, function() GoTo(wizard.page - 1) end),
            BOTTOMLEFT, window, BOTTOMLEFT, 24, -12)
        buttons.next = At(Button(window, "Next", 85, function() GoTo(wizard.page + 1) end),
            BOTTOMRIGHT, window, BOTTOMRIGHT, -24, -12)
        buttons.review = At(Button(window, "Review", 108, function() GoTo(#settings + 1) end),
            BOTTOMRIGHT, buttons.next, BOTTOMLEFT, -8, 0)
        buttons.apply = At(Button(window, "Apply changes", 138, function() ChangeSettings(false) end),
            BOTTOMRIGHT, window, BOTTOMRIGHT, -24, -12)
        buttons.undo = At(Button(window, "Undo last apply", 143, function() ChangeSettings(true) end),
            BOTTOMRIGHT, buttons.apply, BOTTOMLEFT, -8, 0)
        buttons.measure = At(Button(window, "Measure before", 155, Measure),
            BOTTOMLEFT, window, BOTTOMLEFT, 24, -84)
        buttons.dungeon = At(Button(window, "Start dungeon benchmark", 186, ToggleDungeonBenchmark),
            BOTTOMLEFT, buttons.measure, BOTTOMRIGHT, 8, 0)
        buttons.dungeonResults = At(Button(window, "Dungeon benchmarks", 172, function() Show(resultsPage) end),
            BOTTOMLEFT, window, BOTTOMLEFT, 120, -12)
        buttons.dungeonTarget = At(Button(window, "", 155, function()
            saved.dungeonTargetFps = recommendations.Target(saved.dungeonTargetFps, true)
            Refresh(true)
        end), BOTTOMLEFT, window, BOTTOMLEFT, 24, -84)
        buttons.stageDungeon = At(Button(window, "Stage next change", 154, StageDungeonRecommendation),
            BOTTOMLEFT, buttons.dungeon, BOTTOMRIGHT, 8, 0)
        buttons.newerRun = At(Button(window, "Newer run", 100, function()
            wizard.runIndex = wizard.runIndex - 1
            GoTo(resultsPage)
        end), BOTTOMRIGHT, window, BOTTOMRIGHT, -24, -12)
        buttons.olderRun = At(Button(window, "Older run", 100, function()
            wizard.runIndex = wizard.runIndex + 1
            GoTo(resultsPage)
        end), BOTTOMRIGHT, buttons.newerRun, BOTTOMLEFT, -8, 0)
        buttons.markBaseline = At(Button(window, "Mark as baseline", 147, function()
            history[wizard.runIndex].baseline = true
            Refresh(false)
        end), BOTTOMLEFT, window, BOTTOMLEFT, 120, -12)

        local scene = ZO_Scene:New(SCENE_NAME, SCENE_MANAGER)
        scene:AddFragment(MOUSE_UI_MODE_FRAGMENT)
        scene:AddFragment(ZO_FadeSceneFragment:New(window))
        scene:AddFragment(performance.overlayFragment)
        scene:RegisterCallback("StateChange", function(_, state)
            if state == SCENE_HIDING then
                combo:HideDropdown()
                edit:LoseFocus()
                if wizard.sample then FinishMeasurement("Measurement canceled when the wizard closed.") end
            end
        end)
        ui = { window = window, heading = heading, step = step, body = body, footer = footer, notice = notice,
            scroll = scroll, combo = combo, comboControl = comboControl, edit = edit, editBackdrop = editBackdrop,
            titleDivider = titleDivider, footerDivider = footerDivider, buttons = buttons }
    end

    Show = function(page)
        if not IsPlayerActivated() then return end
        if not ui then CreateWindow() end
        if page == resultsPage then EVENT_MANAGER:UnregisterForUpdate(BENCHMARK_RESULTS_UPDATE) end
        if page then GoTo(page) else Refresh() end
        if SCENE_MANAGER:GetCurrentSceneName() ~= SCENE_NAME then
            SCENE_MANAGER:Push(SCENE_NAME)
        end
    end

    SLASH_COMMANDS["/esoperformance"] = function() Show() end
end

performance.StartWizard = StartWizard
