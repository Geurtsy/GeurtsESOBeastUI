local ADDON_NAME = "GeurtsESOBeastPerformance"
local SCENE_NAME = "geurtsESOBeastPerformance"
local BENCHMARK_MS = 15000
local WARMUP_MS = 1000
local performance = GeurtsESOBeast.performance
local tuning = performance.tuning
local wm = WINDOW_MANAGER

local function At(control, point, parent, relativePoint, x, y)
    control:SetAnchor(point, parent, relativePoint, x, y)
    return control
end

local function Label(parent, font)
    local label = wm:CreateControl(nil, parent, CT_LABEL)
    label:SetFont(font)
    label:SetHorizontalAlignment(TEXT_ALIGN_LEFT)
    label:SetVerticalAlignment(TEXT_ALIGN_TOP)
    label:SetWrapMode(TEXT_WRAP_MODE_ELLIPSIS)
    return label
end

local function Button(parent, text, width, callback)
    local button = wm:CreateControlFromVirtual(nil, parent, "ZO_DefaultButton")
    button:SetDimensions(width, 30)
    button:SetText(text)
    button:SetHandler("OnClicked", callback)
    return button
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
    local saved = ZO_SavedVars:NewAccountWide("GeurtsESOBeastPerformanceWizardSaved", 1, nil, { undo = {} })
    local settings = tuning.CreateSettings(panelData)
    local wizard = { page = 0, draft = {}, originals = {}, undo = type(saved.undo) == "table" and saved.undo or {} }
    local ui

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
    end

    local function Refresh(keepScroll)
        local page = wizard.page
        local setting = settings[page]
        local home, review = page == 0, page == #settings + 1
        local plan = GetPlan(false)
        local buttons = ui.buttons
        local body, footer = "", ""
        local hasPlan, measuring = #plan > 0, wizard.sample ~= nil
        local choices, inputs, canEdit, showUncap

        if home then
            ui.heading:SetText("Choose a tuning profile")
            body = "|c86ccaaBalanced|r\nTrim costly shadows, reflections, clutter and distant detail while keeping the foreground cap and render resolution.\n\n"
                .. "|c86ccaaLower load|r\nReduce more visual detail and suggest a 60 FPS foreground cap if the current cap is higher.\n\n"
                .. "|c86ccaaManual|r\nReview settings with your current values as the starting point.\n\n"
                .. "Profiles only prepare changes. Review the estimated trade-offs before you apply them. Use ESO’s Video settings for resolution, display mode, DLSS and FSR."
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
            local results = GetResultsText()
            body = table.concat(lines, "\n\n")
            if results ~= "" then
                if body ~= "" then body = body .. "\n\n" end
                body = body .. "|c86ccaaLast operation|r\n\n" .. results
            elseif body == "" then
                body = "No changes queued."
            end
            footer = GetMeasurementText()
        end

        ui.step:SetText(string.format("Step %d of %d", page + 1, #settings + 2))
        ui.body:SetText(body)
        ui.footer:SetText(footer)
        ui.notice:SetText(wizard.message or "")
        ui.comboControl:SetHidden(not choices)
        ui.editBackdrop:SetHidden(not inputs)
        if not keepScroll then ui.scroll:GetNamedChild("ScrollBar"):SetValue(0) end

        SetButton(buttons.balanced, home, not measuring and #settings > 0)
        SetButton(buttons.low, home, not measuring and #settings > 0)
        SetButton(buttons.manual, home, not measuring and #settings > 0)
        SetButton(buttons.undo, review, not measuring and #GetPlan(true) > 0)
        SetButton(buttons.review, not review and not home, not measuring)
        SetButton(buttons.openReview, home, not measuring)
        SetButton(buttons.back, not home, not measuring)
        SetButton(buttons.next, setting ~= nil, not measuring)
        SetButton(buttons.apply, review, not measuring and hasPlan)
        SetButton(buttons.measure, review, not measuring)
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

        local background = wm:CreateControl(nil, window, CT_BACKDROP)
        background:SetAnchorFill(window)
        background:SetCenterColor(0.025, 0.047, 0.044, 0.98)
        background:SetEdgeTexture("", 8, 1, 1, 0)
        background:SetEdgeColor(0.29, 0.53, 0.43, 1)

        local title = At(Label(window, "ZoFontWinH2"), TOPLEFT, window, TOPLEFT, 24, 18)
        title:SetText("ESO Beast Performance")
        local step = At(Label(window, "ZoFontGame"), TOPLEFT, title, BOTTOMLEFT, 0, 4)
        step:SetColor(0.56, 0.79, 0.69, 1)
        At(Button(window, "Close", 92, function() SCENE_MANAGER:HideCurrentScene() end),
            TOPRIGHT, window, TOPRIGHT, -20, 16)
        local heading = At(Label(window, "ZoFontWinH3"), TOPLEFT, window, TOPLEFT, 24, 84)
        heading:SetAnchor(TOPRIGHT, window, TOPRIGHT, -24, 84)

        local scroll = wm:CreateControlFromVirtual(ADDON_NAME .. "WizardScroll", window, "ZO_ScrollContainer")
        At(scroll, TOPLEFT, window, TOPLEFT, 22, 119)
        scroll:SetAnchor(BOTTOMRIGHT, window, BOTTOMRIGHT, -22, -175)
        ZO_Scroll_SetUseFadeGradient(scroll, false)
        local contents = scroll:GetNamedChild("ScrollChild")
        contents:SetResizeToFitPadding(0, 8)
        local body = At(Label(contents, "ZoFontGame"), TOPLEFT, contents, TOPLEFT, 2, 0)
        body:SetWidth(window:GetWidth() - 75)
        body:SetWrapMode(TEXT_WRAP_MODE_TRUNCATE)

        local footer = At(Label(window, "ZoFontGameBold"), BOTTOMLEFT, window, BOTTOMLEFT, 24, -165)
        footer:SetAnchor(BOTTOMRIGHT, window, BOTTOMRIGHT, -24, -125)
        footer:SetWrapMode(TEXT_WRAP_MODE_TRUNCATE)
        local notice = At(Label(window, "ZoFontGame"), BOTTOMLEFT, window, BOTTOMLEFT, 24, -61)
        notice:SetAnchor(BOTTOMRIGHT, window, BOTTOMRIGHT, -24, -41)
        notice:SetColor(1, 0.78, 0.44, 1)

        local comboControl = wm:CreateControlFromVirtual(ADDON_NAME .. "WizardChoice", window, "ZO_ComboBox")
        comboControl:SetDimensions(206, 30)
        At(comboControl, BOTTOMLEFT, window, BOTTOMLEFT, 24, -84)
        local combo = ZO_ComboBox_ObjectFromContainer(comboControl)
        combo:SetSortsItems(false)

        local editBackdrop = wm:CreateControlFromVirtual(ADDON_NAME .. "WizardValue", window, "ZO_EditBackdrop")
        editBackdrop:SetDimensions(86, 30)
        At(editBackdrop, BOTTOMLEFT, window, BOTTOMLEFT, 24, -84)
        local edit = wm:CreateControlFromVirtual(ADDON_NAME .. "WizardInput", editBackdrop, "ZO_DefaultEditForBackdrop")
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
            buttons = buttons }
    end

    SLASH_COMMANDS["/esoperformance"] = function()
        if not IsPlayerActivated() then return end
        if not ui then CreateWindow() end
        if SCENE_MANAGER:GetCurrentSceneName() ~= SCENE_NAME then
            Refresh()
            SCENE_MANAGER:Push(SCENE_NAME)
        end
    end
end

performance.StartWizard = StartWizard
