GeurtsWoodlandInteractionPanel = {}
local panel = GeurtsWoodlandInteractionPanel

local TRAVEL_UPDATE = "GeurtsWoodlandHUDTravelPrompt"
local TRAVEL_DIALOGS = {"FAST_TRAVEL_CONFIRM", "RECALL_CONFIRM", "TRAVEL_TO_HOUSE_CONFIRM"}
local INSET_X, INSET_Y, GAP = 14, 4, 2
local MIN_FONT_SIZE, MAX_FONT_SIZE = 9, 12
local WARNING = {1, 0.55, 0.41, 1}

local function IsVisible(control)
    return control and not control:IsControlHidden()
end

local function ReadLabel(label)
    if IsVisible(label) then
        local text = label:GetText()
        if text and text ~= "" then return text end
    end
end

local function AddOption(prompt, button, canClick)
    if not IsVisible(button) or not button.nameText or button.nameText == "" then return end
    local prefix = ReadLabel(button:GetNamedChild("ReviveText"))
    prompt.options[#prompt.options + 1] = {
        button = button,
        name = button.nameText,
        tooltipName = prefix and (prefix .. " " .. button.nameText) or button.nameText,
        key = ReadLabel(button.keyLabel) or "",
        enabled = button:IsEnabled(),
        canClick = canClick,
    }
    if canClick then prompt.originals[button] = true end
end

function panel:ReadHudPrompt()
    if ZO_Dialogs_IsShowingDialog() then return end
    local deathType = DEATH and DEATH.currentType and DEATH.types[DEATH.currentType]
    if deathType and IsVisible(deathType.control) then
        local prompt = {source = deathType.control, options = {}, originals = {}, title = "Respawn"}
        for index = 1, 3 do AddOption(prompt, deathType.buttons[index], true) end
        -- A waiting state may have only a timer or message. Leave that presentation with ESO.
        if #prompt.options == 0 then return end
        AddOption(prompt, deathType.deathRecapToggleButton, true)
        local message = deathType.control:GetNamedChild("Message")
        local messageText = message and message.GetText and ReadLabel(message)
        if messageText then
            prompt.title = messageText
            prompt.originals[message] = false
        end
        prompt.detail = ReadLabel(deathType.cyclicRespawnLabel)
        if prompt.detail then prompt.originals[deathType.cyclicRespawnLabel] = false end
        return prompt
    end

    if not IsGameCameraActive() or IsGameCameraUIModeActive() or not RETICLE or not IsVisible(RETICLE.interact) then return end
    local prompt = {
        source = RETICLE.interact,
        title = ReadLabel(RETICLE.interactContext),
        detail = ReadLabel(RETICLE.additionalInfo),
        options = {},
        originals = {[RETICLE.interact] = false},
    }
    AddOption(prompt, RETICLE.interactKeybindButton, false)
    if #prompt.options == 0 then return end
    local _, _, _, owned, _, _, _, criminal = GetGameCameraInteractableActionInfo()
    local warning = criminal and "Criminal action" or (owned and "Owned")
    if not prompt.options[1].enabled then
        warning = warning and (warning .. "  ·  Unavailable") or "Unavailable"
    end
    if warning then
        prompt.detail = prompt.detail and (warning .. "  ·  " .. prompt.detail) or warning
        prompt.warning = true
    end
    return prompt
end

function panel:SuppressOriginals(originals)
    for control, saved in pairs(self.suppressed) do
        if originals[control] == nil then
            control:SetAlpha(saved.alpha)
            if saved.mouse ~= nil then control:SetMouseEnabled(saved.mouse) end
            self.suppressed[control] = nil
        end
    end
    for control, hideMouse in pairs(originals) do
        if not self.suppressed[control] then
            local saved = {alpha = control:GetAlpha()}
            if hideMouse then
                saved.mouse = control:IsMouseEnabled()
                control:SetMouseEnabled(false)
            end
            self.suppressed[control] = saved
            control:SetAlpha(0)
        end
    end
end

local function EnableWrapping(label)
    label:SetWrapMode(TEXT_WRAP_MODE_TRUNCATE)
    label:SetMaxLineCount(0)
end

function panel:Initialize(parent, skillPanel, style)
    self.skillPanel = skillPanel
    self.style, self.rows, self.suppressed, self.travelViews = style, {}, {}, {}
    self.control = style.Control(parent, CT_CONTROL, 1, 1, 0, 0)
    self.control:SetHidden(true)
    self.face, self.restartPulse = self:CreatePromptBackdrop(self.control, true)
    style.Anchor(self.face, CENTER, self.control, 0, 0)
    self.face:SetHidden(false)
    self.title = style.Label(self.face, 1, 1, INSET_X, 0, MAX_FONT_SIZE, style.colors.gold, nil, true, true)
    self.detail = style.Label(self.face, 1, 1, INSET_X, 0, MAX_FONT_SIZE, style.colors.text, nil, false, true)
    EnableWrapping(self.title)
    EnableWrapping(self.detail)
    self.title:SetDrawLayer(DL_TEXT)
    self.detail:SetDrawLayer(DL_TEXT)
end

function panel:CreatePromptBackdrop(parent, grow)
    local style = self.style
    local control = style.Backdrop(parent, 1, 1, 0, 0, style.colors.panel, style.colors.border)
    style.RoundPanel(control)
    control:SetInheritAlpha(false)
    control:SetHidden(true)
    local function StartPulse()
        local started = GetFrameTimeSeconds()
        style.Pulse(control, 0, 2, grow)
        control:SetHandler("OnUpdate", function(_, now)
            if not style.Pulse(control, now - started, 2, grow) then
                control:SetHandler("OnUpdate", nil)
            end
        end)
    end
    control:SetHandler("OnEffectivelyShown", StartPulse)
    control:SetHandler("OnEffectivelyHidden", function()
        control:SetHandler("OnUpdate", nil)
        style.Pulse(control, math.huge, 2, grow)
    end, "GeurtsInteractionPulse")
    return control, StartPulse
end

function panel:CreateRow()
    local style = self.style
    local button = style.Control(self.face, CT_BUTTON, 1, 1, 0, 0)
    local key = style.Label(button, 1, 1, 0, 0, 12, style.colors.gold, TEXT_ALIGN_CENTER, true, true)
    local keycap = style.Backdrop(button, 1, 1, 0, 0, style.colors.counterBackground, style.colors.border)
    keycap:ClearAnchors()
    keycap:SetAnchorFill(key)
    style.RoundPanel(keycap, 3, false)
    local name = style.Label(button, 1, 1, 0, 0, 14, style.colors.text, nil, true, true)
    key:SetDrawLayer(DL_TEXT)
    name:SetDrawLayer(DL_TEXT)
    EnableWrapping(key)
    EnableWrapping(name)
    local row = {button = button, key = key, name = name, keycap = keycap}
    button:SetHandler("OnMouseEnter", function(control)
        if row.tooltip then ZO_Tooltips_ShowTextTooltip(control, TOP, row.tooltip) end
    end)
    local function ClearTooltip(control)
        if InformationTooltip and InformationTooltip:GetOwner() == control then ZO_Tooltips_HideTextTooltip() end
    end
    button:SetHandler("OnMouseExit", ClearTooltip)
    button:SetHandler("OnEffectivelyHidden", ClearTooltip)
    button:EnableMouseButton(MOUSE_BUTTON_INDEX_LEFT, true)
    button:SetHandler("OnClicked", function(_, mouseButton)
        if mouseButton ~= MOUSE_BUTTON_INDEX_LEFT or not self.active then return end
        local current = self:ReadHudPrompt()
        for _, option in ipairs(current and current.options or {}) do
            if option.button == row.source and option.canClick and option.enabled then
                option.button:OnClicked()
                return
            end
        end
    end)
    return row
end

function panel:UpdateHud(enabled)
    local previous = self.prompt
    local prompt = enabled and self:ReadHudPrompt()
    self.active = not not prompt
    self.prompt = prompt
    self.control:SetHidden(not self.active)
    if not prompt then
        if next(self.suppressed) then self:SuppressOriginals({}) end
        return false
    end

    if previous and (previous.source ~= prompt.source or previous.title ~= prompt.title
        or previous.options[1].name ~= prompt.options[1].name) then
        self.restartPulse()
    end
    local style = self.style
    self.title:SetHidden(not prompt.title)
    self.title:SetText(prompt.title or "")
    self.detail:SetHidden(not prompt.detail)
    self.detail:SetText(prompt.detail or "")
    style.Color(self.detail, prompt.warning and WARNING or style.colors.text)
    for index, option in ipairs(prompt.options) do
        local row = self.rows[index] or self:CreateRow()
        self.rows[index] = row
        row.source = option.button
        row.tooltip = (prompt.title and prompt.title .. "\n" or "") .. option.tooltipName
            .. (prompt.detail and "\n" .. prompt.detail or "")
        row.button:SetHidden(false)
        row.button:SetMouseEnabled(option.canClick)
        row.key:SetText(option.key)
        row.keycap:SetHidden(option.key == "")
        row.name:SetText(option.name)
        style.Color(row.key, option.enabled and style.colors.gold or style.colors.muted)
        style.Color(row.name, option.enabled and style.colors.text or style.colors.muted)
    end
    for index = #prompt.options + 1, #self.rows do
        self.rows[index].button:SetHidden(true)
    end
    self:SuppressOriginals(prompt.originals)
    return true
end

local function MeasureHudLabel(style, label, width, preferredSize)
    style.Width(label, width)
    label:SetHeight(0)
    for size = preferredSize, MIN_FONT_SIZE, -1 do
        style.SetLabelSize(label, size)
        if label:GetNumLines() <= 1 and not label:WasTruncated() then break end
    end
    local textHeight = math.max(label:GetTextHeight(), label:GetFontHeight() * label:GetNumLines())
    return math.max(label:GetFontHeight(), math.ceil(textHeight)) + 2
end

function panel:Layout(width, height, widthRatio, theme)
    local prompt = self.prompt
    local texts = {prompt.title or "", prompt.detail or ""}
    for _, option in ipairs(prompt.options) do
        texts[#texts + 1] = option.key
        texts[#texts + 1] = option.name
    end
    local textKey = table.concat(texts, "\0")
    if self.layoutWidth == width and self.layoutBaseHeight == height and self.layoutWidthRatio == widthRatio
        and self.layoutTheme == theme and self.layoutText == textKey then return self.layoutHeight * self.style.pulseScale end
    self.layoutWidth, self.layoutBaseHeight, self.layoutWidthRatio = width, height, widthRatio
    self.layoutTheme, self.layoutText = theme, textKey

    local style = self.style
    local count = #prompt.options
    local lines = count + (prompt.title and 1 or 0) + (prompt.detail and 1 or 0)
    local preferredSize = math.min(MAX_FONT_SIZE, math.max(MIN_FONT_SIZE,
        math.floor((height - 2 * INSET_Y - (lines - 1) * GAP) / lines) - 3))
    local keySize = math.max(MIN_FONT_SIZE, preferredSize - 1)
    local contentWidth = width - 2 * INSET_X
    local keyWidth = 0
    for index, option in ipairs(prompt.options) do
        if option.key ~= "" then
            local key = self.rows[index].key
            style.SetLabelSize(key, keySize)
            keyWidth = math.max(keyWidth, math.ceil((key:GetStringWidth(option.key) + 6) / widthRatio))
        end
    end
    if keyWidth > 0 then keyWidth = math.min(76, contentWidth * 0.3, math.max(24, keyWidth)) end
    local nameX = keyWidth > 0 and keyWidth + 6 or 0

    local headerHeight, rowHeights, totalHeight = {}, {}, 0
    local function MeasureHeader(label)
        headerHeight[label] = MeasureHudLabel(style, label, contentWidth, preferredSize)
        totalHeight = totalHeight + headerHeight[label] + GAP
    end
    if prompt.title then MeasureHeader(self.title) end
    if prompt.detail then MeasureHeader(self.detail) end
    for index, option in ipairs(prompt.options) do
        local row = self.rows[index]
        local nameHeight = MeasureHudLabel(style, row.name, contentWidth - nameX, preferredSize)
        local keyHeight = option.key ~= "" and MeasureHudLabel(style, row.key, keyWidth, keySize) or 0
        rowHeights[index] = math.max(nameHeight, keyHeight)
        row.key:SetHeight(keyHeight)
        row.name:SetHeight(rowHeights[index])
        style.Anchor(row.key, TOPLEFT, row.button, 0, (rowHeights[index] - keyHeight) / 2)
        style.Anchor(row.name, TOPLEFT, row.button, nameX, 0)
        totalHeight = totalHeight + rowHeights[index] + GAP
    end

    totalHeight = totalHeight - GAP
    self.layoutHeight = math.max(height, totalHeight + 2 * INSET_Y)
    -- Reserve the largest animated footprint so the surrounding HUD stays anchored.
    style.Width(self.control, width * style.pulseScale)
    self.control:SetHeight(self.layoutHeight * style.pulseScale)
    style.Width(self.face, width)
    self.face:SetHeight(self.layoutHeight)
    local y = math.floor((self.layoutHeight - totalHeight) / 2)
    for _, label in ipairs({self.title, self.detail}) do
        if headerHeight[label] then
            label:SetHeight(headerHeight[label])
            style.Anchor(label, TOPLEFT, self.face, INSET_X, y)
            y = y + headerHeight[label] + GAP
        end
    end
    for index, rowHeight in ipairs(rowHeights) do
        local button = self.rows[index].button
        style.Width(button, contentWidth)
        button:SetHeight(rowHeight)
        style.Anchor(button, TOPLEFT, self.face, INSET_X, y)
        y = y + rowHeight + GAP
    end
    return self.layoutHeight * style.pulseScale
end

local function ReadTravelDestination(dialog)
    local data = dialog.data
    if not data then return end
    if data.nodeIndex then return select(2, GetFastTravelNodeInfo(data.nodeIndex)) end
    if data.houseId then
        local name = GetCollectibleName(GetCollectibleIdForHouse(data.houseId))
        if name and name ~= "" then
            local textId = data.travelOutside and SI_WORLD_MAP_ACTION_TRAVEL_TO_HOUSE_OUTSIDE
                or SI_WORLD_MAP_ACTION_TRAVEL_TO_HOUSE_INSIDE
            return zo_strformat(textId, name)
        end
    end
end

local function ReadTravelCost(dialog)
    if dialog.name ~= "RECALL_CONFIRM" then return "Free" end
    local node = dialog.data.nodeIndex
    local cost = GetRecallCost(node)
    if cost <= 0 then return "Free" end
    local currency = GetRecallCurrency(node)
    return ZO_CommaDelimitNumber(cost) .. " " .. GetCurrencyName(currency, cost == 1, true),
        cost > GetCurrencyAmount(currency, CURRENCY_LOCATION_CHARACTER)
end

local function TravelButtonEnabled(button)
    return not button:IsControlHidden() and button:IsEnabled()
end

function panel:GetTravelView(dialog, nativeButtons)
    local cached = self.travelViews[dialog]
    if cached then return cached end

    local style = self.style
    local view = {labels = {}, buttons = {}}
    local control = self:CreatePromptBackdrop(dialog)
    control:SetExcludeFromResizeToFitExtents(true)
    control:ClearAnchors()
    -- Both anchors follow the skill panel through scale changes, offsets and map scene transitions.
    control:SetAnchorFill(self.skillPanel)
    view.control = control

    for index = 1, 3 do
        local label = style.Label(control, 1, 1, 0, 0, 14, style.colors.text, nil, index == 2, true)
        label:SetDrawLayer(DL_TEXT)
        label:SetMaxLineCount(1)
        view.labels[index] = label
    end

    for index, nativeButton in ipairs(nativeButtons) do
        local button, label = style.Button(control, 1, 1, 0, 0, function()
            local active = self.travel
            if active and active.dialog == dialog and active.data == dialog.data
                and ZO_Dialogs_FindDialog(active.name) == dialog and TravelButtonEnabled(nativeButton) then
                nativeButton:OnClicked()
            end
        end, {border = index == 1 and style.colors.green or style.colors.border, rounded = true, stretch = true})
        label:SetText(index == 1 and GetString(SI_DIALOG_CONFIRM) or GetString(SI_DIALOG_CANCEL))
        view.buttons[index] = {control = button, label = label, native = nativeButton}
    end

    control:SetMouseEnabled(true)
    control:SetHandler("OnMouseEnter", function()
        if view.tooltip then ZO_Tooltips_ShowTextTooltip(control, TOP, view.tooltip) end
    end)
    local function ClearTooltip()
        if InformationTooltip and InformationTooltip:GetOwner() == control then ZO_Tooltips_HideTextTooltip() end
    end
    control:SetHandler("OnMouseExit", ClearTooltip)
    control:SetHandler("OnEffectivelyHidden", ClearTooltip)
    -- Restore before ESO can reuse the keyboard dialog for the next prompt in its queue.
    ZO_PreHookHandler(dialog, "OnEffectivelyHidden", function()
        if self.travel and self.travel.dialog == dialog then self:RestoreTravel() end
    end)

    self.travelViews[dialog] = view
    return view
end

local function FitTravelText(style, label, text, width, fontSize)
    label:SetText(text)
    style.SetLabelSize(label, fontSize)
    local textWidth = label:GetTextWidth()
    if textWidth > width then
        style.SetLabelSize(label, math.max(9, math.floor(fontSize * width / textWidth)))
    end
end

local function LayoutTravel(style, view, quest, destination, cost, insufficient)
    local width, height = view.control:GetDimensions()
    if view.width == width and view.height == height and view.quest == quest
        and view.destination == destination and view.cost == cost and view.insufficient == insufficient then return end

    view.width, view.height = width, height
    view.quest, view.destination, view.cost, view.insufficient = quest, destination, cost, insufficient
    local fields = {quest, destination, cost}

    local pad = math.min(INSET_X, height * 0.14)
    local gap = math.min(4, height * 0.08)
    local buttonWidth = math.min(104, width * 0.32)
    local buttonHeight = math.min(26, (height - 2 * pad - gap) / 2)
    local labelCount = quest and 3 or 2
    local labelWidth = width - buttonWidth - 3 * pad
    local lineHeight = math.min(20, (height - 2 * pad) / labelCount)
    local fieldY = (height - lineHeight * labelCount) / 2
    for index, label in ipairs(view.labels) do
        local value = fields[index]
        label:SetHidden(not value)
        if value then
            label:SetDimensions(labelWidth, lineHeight)
            label:ClearAnchors()
            label:SetAnchor(TOPLEFT, view.control, TOPLEFT, pad, fieldY)
            local color = index == 2 and style.colors.gold or style.colors.text
            style.Color(label, index == 3 and insufficient and WARNING or color)
            FitTravelText(style, label, value, labelWidth, math.max(9, math.min(15, math.floor(lineHeight - 1))))
            fieldY = fieldY + lineHeight
        end
    end

    local buttonY = (height - 2 * buttonHeight - gap) / 2
    for _, row in ipairs(view.buttons) do
        row.control:SetDimensions(buttonWidth, buttonHeight)
        row.control:ClearAnchors()
        row.control:SetAnchor(TOPRIGHT, view.control, TOPRIGHT, -pad, buttonY)
        FitTravelText(style, row.label, row.label:GetText(), buttonWidth - 4,
            math.max(9, math.min(13, math.floor(buttonHeight - 2))))
        buttonY = buttonY + buttonHeight + gap
    end
end

function panel:RestoreTravel()
    local saved = self.travel
    if not saved then return end
    self.travel = nil
    saved.view.control:SetHidden(true)
    saved.dialog:SetAlpha(saved.alpha)
    saved.dialog:SetMouseEnabled(saved.mouse)
    saved.underlay:SetInheritAlpha(saved.underlayInheritsAlpha)
    for index, row in ipairs(saved.view.buttons) do row.native:SetMouseEnabled(saved.buttonMouse[index]) end
end

function panel:UpdateTravel()
    local dialog
    if not IsInGamepadPreferredMode() then
        for _, name in ipairs(TRAVEL_DIALOGS) do
            dialog = ZO_Dialogs_FindDialog(name)
            if dialog then break end
        end
    end
    local active = self.travel
    if active and (dialog ~= active.dialog or dialog.data ~= active.data or dialog.name ~= active.name) then
        self:RestoreTravel()
        active = nil
    end
    if not dialog or not dialog.data or self.skillPanel:GetHeight() <= 1 then return end
    local destination = ReadTravelDestination(dialog)
    if not destination or destination == "" then
        self:RestoreTravel()
        return
    end

    if not active then
        local primary, cancel = dialog:GetNamedChild("Button1"), dialog:GetNamedChild("Button2")
        local underlay = dialog:GetNamedChild("ModalUnderlay")
        if not primary or not cancel or not underlay then return end
        local view = self:GetTravelView(dialog, {primary, cancel})
        active = {
            dialog = dialog, data = dialog.data, name = dialog.name, view = view,
            alpha = dialog:GetAlpha(), mouse = dialog:IsMouseEnabled(), underlay = underlay,
            underlayInheritsAlpha = underlay:GetInheritsAlpha(),
            buttonMouse = {primary:IsMouseEnabled(), cancel:IsMouseEnabled()},
        }
        self.travel = active
        underlay:SetInheritAlpha(false)
        dialog:SetAlpha(0)
        dialog:SetMouseEnabled(false)
        primary:SetMouseEnabled(false)
        cancel:SetMouseEnabled(false)
        view.control:SetHidden(false)
    end

    local quest = dialog.data.geurtsQuestName
    local price, insufficient = ReadTravelCost(dialog)
    local cost = "Cost  " .. price .. (insufficient and "  ·  Insufficient funds" or "")
    quest = quest and quest ~= "" and "Quest  " .. quest or nil
    destination = "Destination  " .. destination
    local view = active.view
    LayoutTravel(self.style, view, quest, destination, cost, insufficient)
    view.tooltip = (quest and quest .. "\n" or "") .. destination .. "\n" .. cost
    if dialog.name == "RECALL_CONFIRM" then
        local remaining = GetRecallCooldown()
        if remaining > 0 then
            view.tooltip = view.tooltip .. "\nIncreased fee for " .. ZO_FormatTimeMilliseconds(remaining,
                TIME_FORMAT_STYLE_SHOW_LARGEST_TWO_UNITS, TIME_FORMAT_PRECISION_SECONDS)
        end
    end
    local colors = self.style.colors
    for index, row in ipairs(view.buttons) do
        local enabled = TravelButtonEnabled(row.native)
        row.control:SetEnabled(enabled)
        self.style.Color(row.label, enabled and (index == 1 and colors.gold or colors.text) or colors.muted)
    end
end

function panel:ConfigureTravel(enabled)
    if enabled == self.watchingTravel then return end
    self.watchingTravel = enabled
    if enabled then
        self:UpdateTravel()
        EVENT_MANAGER:RegisterForUpdate(TRAVEL_UPDATE, 125, function() self:UpdateTravel() end)
    else
        EVENT_MANAGER:UnregisterForUpdate(TRAVEL_UPDATE)
        self:RestoreTravel()
    end
end
