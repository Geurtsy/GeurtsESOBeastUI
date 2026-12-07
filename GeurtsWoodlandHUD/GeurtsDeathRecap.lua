GeurtsWoodlandDeathRecap = {}
local recap = GeurtsWoodlandDeathRecap

local NAME = "GeurtsWoodlandDeathRecap"
local LOOKBACK_MS = 10000
local BUCKET_MS = 100
local BUCKET_COUNT = LOOKBACK_MS / BUCKET_MS + 1
local ATTACK_ROWS = 6
local NATIVE_DATA_WAIT_MS = 2500
local PANEL_WIDTH, PANEL_HEIGHT, COMPACT_HEIGHT = 912, 656, 220
local PLAYER = "player"

recap.defaultSeconds, recap.minSeconds, recap.maxSeconds = 10, 1, 60

local resultKinds = {
    [ACTION_RESULT_DAMAGE] = "damage",
    [ACTION_RESULT_CRITICAL_DAMAGE] = "damage",
    [ACTION_RESULT_BLOCKED_DAMAGE] = "damage",
    [ACTION_RESULT_DOT_TICK] = "damage",
    [ACTION_RESULT_DOT_TICK_CRITICAL] = "damage",
    [ACTION_RESULT_FALL_DAMAGE] = "damage",
    [ACTION_RESULT_PRECISE_DAMAGE] = "damage",
    [ACTION_RESULT_WRECKING_DAMAGE] = "damage",
    [ACTION_RESULT_HEAL] = "healing",
    [ACTION_RESULT_CRITICAL_HEAL] = "healing",
    [ACTION_RESULT_HOT_TICK] = "healing",
    [ACTION_RESULT_HOT_TICK_CRITICAL] = "healing",
    [ACTION_RESULT_DAMAGE_SHIELDED] = "absorbed",
}
local statKeys = {"damage", "healing", "absorbed"}
local statTitles = {"Damage taken", "Effective healing", "Damage absorbed"}
local statColors = {"red", "green", "shield"}

local function Amount(value)
    return ZO_CommaDelimitNumber(value)
end

function recap:RecordCombat(result, hitValue)
    local kind = resultKinds[result]
    if not kind or hitValue <= 0 then return end

    -- Keep a fixed-size rolling history even in very high-frequency encounters.
    local now = GetFrameTimeMilliseconds()
    local tick = math.floor(now / BUCKET_MS)
    local index = tick % BUCKET_COUNT + 1
    local bucket = self.buckets[index]
    if not bucket or bucket.tick ~= tick then
        bucket = {tick = tick, damage = 0, healing = 0, absorbed = 0}
        self.buckets[index] = bucket
    end
    -- For heals, ESO reports the effective amount in hitValue and overhealing separately.
    bucket[kind] = bucket[kind] + hitValue
    if self.deathTime then self.needsRender = true end
end

function recap:Summarize()
    local earliest = math.floor((self.deathTime - LOOKBACK_MS) / BUCKET_MS)
    local latest = math.floor(self.deathTime / BUCKET_MS)
    local totals, recorded = {damage = 0, healing = 0, absorbed = 0}, false
    for _, bucket in pairs(self.buckets) do
        if bucket.tick >= earliest and bucket.tick <= latest then
            recorded = true
            for _, key in ipairs(statKeys) do totals[key] = totals[key] + bucket[key] end
        end
    end
    return totals, recorded
end

local function ReadAttacks()
    local attacks = {}
    for index = 1, GetNumKillingAttacks() do
        local name, damage, icon, killingBlow, castAge, duration, hits = GetKillingAttackInfo(index)
        local source
        if DoesKillingAttackHaveAttacker(index) then
            local attacker, _, _, _, _, _, _, minion, displayName = GetKillingAttackerInfo(index)
            source = attacker ~= "" and zo_strformat(SI_UNIT_NAME, attacker) or displayName
            if minion and minion ~= "" then
                minion = zo_strformat(SI_UNIT_NAME, minion)
                source = source and source ~= "" and minion .. " (" .. source .. ")" or minion
            end
        end
        attacks[index] = {
            name = name ~= "" and zo_strformat(SI_UNIT_NAME, name) or "Unknown attack",
            damage = damage, icon = icon, killingBlow = killingBlow,
            ago = math.max(0, castAge - duration), hits = hits,
            source = source and source ~= "" and source or "Unknown source",
        }
    end
    table.sort(attacks, function(left, right)
        if left.killingBlow ~= right.killingBlow then return left.killingBlow end
        return left.ago < right.ago
    end)
    return attacks
end

function recap:ApplyTheme()
    if not self.shade then return end
    local color = self.style.ThemeColor(self.style.colors.counterBackground)
    self.shade:SetCenterColor(color[1], color[2], color[3], 1)
end

function recap:CreateView()
    local style = self.style
    local colors = style.colors
    local function Label(parent, text, x, y, width, height, size, color, align, bold)
        local label = style.Label(parent, width, height, x, y, size, color or colors.text, align, bold, true)
        label:SetDrawLayer(DL_TEXT)
        label:SetText(text)
        return label
    end

    local root = WINDOW_MANAGER:CreateTopLevelWindow(NAME .. "Window")
    root:SetHidden(true)
    root:SetAnchorFill(GuiRoot)
    root:SetDrawTier(DT_HIGH)
    root:SetDrawLayer(DL_OVERLAY)
    self.shade = WINDOW_MANAGER:CreateControl(nil, root, CT_BACKDROP)
    self.shade:SetDrawLayer(DL_BACKGROUND)
    self.shade:SetEdgeColor(0, 0, 0, 0)
    self.shade:SetAnchorFill(root)
    self:ApplyTheme()

    local panel = style.Backdrop(root, PANEL_WIDTH, PANEL_HEIGHT, 0, 0, colors.panel, colors.border)
    panel:ClearAnchors()
    panel:SetAnchor(CENTER, root, CENTER)
    style.RoundPanel(panel)

    local title = Label(panel, "You died", 28, 18, 410, 50, 34, colors.gold, nil, true)
    style.Caption(title, "You died")
    self.timer = Label(panel, "", 454, 23, 180, 42, 16, colors.muted, TEXT_ALIGN_RIGHT)
    local _, toggleLabel = style.Button(panel, 224, 35, 660, 28, function() self:ToggleStats() end,
        {rounded = true, text = colors.gold})
    style.SetLabelSize(toggleLabel, 16)
    self.toggleLabel = toggleLabel
    self.shade:SetMouseEnabled(true)

    local stats = style.Control(panel, CT_CONTROL, PANEL_WIDTH, 442, 0, 70)
    self.stats = stats
    style.Backdrop(stats, 856, 2, 28, 0, colors.border, colors.border):SetDrawLayer(DL_CONTROLS)
    self.statHeading = Label(stats, "", 28, 5, 856, 23, 16, colors.muted)
    self.statLabels = {}
    for index, title in ipairs(statTitles) do
        local x = 28 + (index - 1) * 290
        local card = style.Backdrop(stats, 276, 68, x, 33, colors.counterBackground, colors.border)
        style.RoundPanel(card, 5, false)
        Label(card, title, 12, 5, 252, 23, 16, colors.muted)
        self.statLabels[index] = Label(card, "", 12, 27, 252, 36, 28, colors[statColors[index]], nil, true)
    end

    self.attackHeading = Label(stats, "Attacks leading to death", 28, 119, 535, 29, 18, colors.gold, nil, true)
    Label(stats, "Before death", 600, 119, 136, 29, 16, colors.muted, TEXT_ALIGN_RIGHT)
    Label(stats, "Damage", 756, 119, 116, 29, 16, colors.muted, TEXT_ALIGN_RIGHT)
    self.emptyMessage = Label(stats, "", 40, 165, 820, 29, 16, colors.muted)
    self.rows = {}
    for index = 1, ATTACK_ROWS do
        local fill = index % 2 == 0 and colors.panel or colors.counterBackground
        local row = style.Backdrop(stats, 856, 41, 28, 155 + (index - 1) * 43, fill, fill)
        row:SetDrawLayer(DL_CONTROLS)
        local icon = WINDOW_MANAGER:CreateControl(nil, row, CT_TEXTURE)
        icon:SetAnchor(LEFT, row, LEFT, 7, 0)
        icon:SetDimensions(27, 27)
        icon:SetDrawLayer(DL_TEXT)
        self.rows[index] = {
            control = row, icon = icon,
            name = Label(row, "", 44, 1, 548, 21, 16, colors.text, nil, true),
            source = Label(row, "", 44, 21, 548, 18, 14, colors.muted),
            time = Label(row, "", 600, 0, 108, 41, 16, colors.muted, TEXT_ALIGN_RIGHT),
            damage = Label(row, "", 728, 0, 116, 41, 18, colors.text, TEXT_ALIGN_RIGHT, true),
        }
    end

    self.loss = Label(stats, "", 28, 420, 856, 22, 16, colors.muted)

    local footer = style.Control(panel, CT_CONTROL, PANEL_WIDTH, 128, 0, 0)
    style.Anchor(footer, BOTTOM, panel, 0, -14)
    style.Backdrop(footer, 856, 2, 28, 0, colors.border, colors.border):SetDrawLayer(DL_CONTROLS)
    self.respawnTitle = Label(footer, "", 28, 6, 856, 28, 18, colors.gold, nil, true)
    self.respawnDetail = Label(footer, "", 28, 34, 856, 32, 15, colors.muted)
    self.respawnButtons = {}
    for index = 1, 3 do
        local button, label = style.Button(footer, 276, 46, 28 + (index - 1) * 290, 70,
            function() self:ActivateRespawn(index) end, {rounded = true, stretch = true})
        style.SetLabelSize(label, 17)
        button:SetHidden(true)
        self.respawnButtons[index] = {control = button, label = label}
    end
    self.respawnFooter = footer
    self.control, self.panel = root, panel
end

function recap:Render(now)
    local style = self.style
    local totals, recorded = self:Summarize()
    self.statHeading:SetText(recorded and "Combat in the last 10 seconds" or "No recent combat events recorded")
    for index, key in ipairs(statKeys) do
        self.statLabels[index]:SetText(recorded and Amount(totals[key]) or "–")
    end

    local attacks = self.attacks or {}
    local count = #attacks
    self.attackHeading:SetText(count > ATTACK_ROWS and ("Attacks leading to death  ·  %d of %d"):format(ATTACK_ROWS, count)
        or "Attacks leading to death")
    self.emptyMessage:SetHidden(count > 0)
    if count == 0 then
        self.emptyMessage:SetText(now < self.deathTime + NATIVE_DATA_WAIT_MS
            and "Waiting for attack details…" or "ESO recorded no killing attacks.")
    end
    for index, row in ipairs(self.rows) do
        local attack = attacks[index]
        row.control:SetHidden(not attack)
        if attack then
            row.icon:SetHidden(not attack.icon or attack.icon == "")
            if attack.icon and attack.icon ~= "" then row.icon:SetTexture(attack.icon) end
            row.name:SetText(attack.name)
            style.Color(row.name, attack.killingBlow and style.colors.gold or style.colors.text)
            row.source:SetText(attack.source
                .. (attack.hits > 1 and ("  ·  %d hits"):format(attack.hits) or "")
                .. (attack.killingBlow and "  ·  Killing blow" or ""))
            row.time:SetText(("%.1fs"):format(attack.ago / 1000))
            row.damage:SetText(Amount(attack.damage))
        end
    end
    local lost = GetNumTelvarStonesLost()
    self.loss:SetText(lost > 0 and ("Tel Var Stones lost  %s"):format(Amount(lost)) or "")
end

function recap:OwnsRespawnPrompt()
    return self.control and not self.control:IsHidden()
end

function recap:SuppressNativePrompt(control)
    if control == self.nativePrompt then return end
    if self.nativePrompt then self.nativePrompt:SetAlpha(self.nativePromptAlpha) end
    self.nativePrompt = control
    if control then
        -- Keep ESO's death scene, button callbacks, and binding layer running.
        self.nativePromptAlpha = control:GetAlpha()
        control:SetAlpha(0)
    end
end

local function RespawnLabel(kind, option)
    if kind == "Resurrect" then
        return option.slot == 1 and "Accept Revive" or "Decline Revive"
    end
    if option.slot == 1 and (kind == "Death" or kind == "ImperialPvE") then
        local cost = option.name ~= GetString(SI_DEATH_PROMPT_HERE) and option.tooltipName or nil
        return "Respawn Here", cost
    end
    if (kind == "Death" and option.slot == 2)
        or (kind == "ReleaseOnly" and option.name == GetString(SI_DEATH_PROMPT_WAYSHRINE)) then
        return "Respawn at Wayshrine"
    end
    return option.tooltipName
end

function recap:UpdateRespawn()
    local style = self.style
    local prompt = GeurtsWoodlandInteractionPanel:ReadDeathPrompt()
    local title, detail = "Respawn", "Waiting for respawn options…"
    local options = prompt and prompt.options or {}
    self:SuppressNativePrompt(prompt and prompt.source)
    if IsResurrectPending() then
        local character, timeLeft, account = GetPendingResurrectInfo()
        title = zo_strformat(SI_DEATH_PROMPT_RESURRECT_TEXT, ZO_GetPrimaryPlayerName(account, character))
        detail = ("Revive offer expires in %ds"):format(math.max(0, math.ceil(timeLeft / 1000)))
        if not prompt or prompt.kind ~= "Resurrect" then options = {} end
    elseif prompt then
        title = prompt.title
        detail = prompt.detail or ""
        if prompt.kind == "Resurrect" then
            title, options = "Respawn", {}
        elseif prompt.kind == "InEncounter" then
            detail = GetString(SI_DEATH_PROMPT_IN_ENCOUNTER)
        elseif IsUnitBeingResurrected(PLAYER) then
            detail = "A revive is in progress…"
        end
    end

    local count = #options
    for index, view in ipairs(self.respawnButtons) do
        local option = options[index]
        view.option = option
        if option then
            local label, cost = RespawnLabel(prompt.kind, option)
            if cost and detail == "" then detail = cost end
            if option.key ~= "" then label = option.key .. "   " .. label end
            if self.respawnButtonCount ~= count then
                local width = math.floor((856 - (count - 1) * 14) / count)
                view.control:SetWidth(width)
                style.Anchor(view.control, TOPLEFT, self.respawnFooter, 28 + (index - 1) * (width + 14), 70)
            end
            if view.label:GetText() ~= label then view.label:SetText(label) end
            if view.enabled ~= option.enabled then
                view.enabled = option.enabled
                view.control:SetEnabled(option.enabled)
                style.Color(view.label, option.enabled and style.colors.gold or style.colors.muted)
            end
        end
        view.control:SetHidden(not option)
    end
    self.respawnButtonCount = count
    if self.respawnTitle:GetText() ~= title then self.respawnTitle:SetText(title) end
    if self.respawnDetail:GetText() ~= detail then self.respawnDetail:SetText(detail) end
end

function recap:ActivateRespawn(index)
    if not self:OwnsRespawnPrompt() or not IsUnitDead(PLAYER) or ZO_Dialogs_IsShowingDialog() then return end
    local shown = self.respawnButtons[index].option
    local prompt = GeurtsWoodlandInteractionPanel:ReadDeathPrompt()
    local current = prompt and prompt.options[index]
    if current and shown and current.button == shown.button and current.enabled
        and (prompt.kind == "Resurrect") == IsResurrectPending()
        and (prompt.kind ~= "Resurrect" or prompt.title == self.respawnTitle:GetText()) then
        current.button:OnClicked()
    end
end

function recap:SetStatsVisible(visible)
    if visible == self.statsVisible then return end
    self.statsVisible = visible
    self.stats:SetHidden(not visible)
    self.panel:SetHeight(visible and PANEL_HEIGHT or COMPACT_HEIGHT)
end

function recap:Update()
    if not IsUnitDead(PLAYER) then
        self:Reset()
        return
    end
    local now = GetFrameTimeMilliseconds()
    if self.remaining and not self.attacks then
        local attacks = ReadAttacks()
        if #attacks > 0 or now >= self.deathTime + NATIVE_DATA_WAIT_MS then self.attacks = attacks end
    end
    local visible = (HUD_SCENE:IsShowing() or HUD_UI_SCENE:IsShowing()) and not ZO_Dialogs_IsShowingDialog()
        and (not IsSpectatorCameraActive() or IsResurrectPending())
    if self.lastVisibleAt then self.remaining = self.remaining - (now - self.lastVisibleAt) end
    if self.remaining and self.remaining <= 0 then self.remaining = nil end
    self.lastVisibleAt = visible and self.remaining and self.attacks and now or nil
    self.control:SetHidden(not visible)
    if not visible then
        self:SuppressNativePrompt(nil)
        return
    end

    local showStats = self.remaining ~= nil
    self:SetStatsVisible(showStats)
    local scale = math.min(1, (GuiRoot:GetWidth() - 32) / PANEL_WIDTH, (GuiRoot:GetHeight() - 32) / self.panel:GetHeight())
    if self.scale ~= scale then
        self.scale = scale
        self.panel:SetScale(scale)
    end
    local time = showStats and self.attacks and ("Combat stats  %ds"):format(math.ceil(self.remaining / 1000)) or ""
    if time ~= self.timer:GetText() then self.timer:SetText(time) end
    local key = ZO_Keybindings_GetHighestPriorityBindingStringFromAction("DEATH_RECAP_TOGGLE")
    local toggleText = showStats and "Hide stats" or "Show stats"
    if key and key ~= "" then toggleText = key .. "   " .. toggleText end
    if self.toggleLabel:GetText() ~= toggleText then self.toggleLabel:SetText(toggleText) end
    self:UpdateRespawn()
    if showStats and (self.needsRender or self.attacks ~= self.renderedAttacks) then
        self:Render(now)
        self.renderedAttacks, self.needsRender = self.attacks, false
    end
end

function recap:ShowStats()
    local seconds = tonumber(self.settings.deathRecapSeconds) or self.defaultSeconds
    self.remaining = 1000 * math.max(self.minSeconds, math.min(self.maxSeconds, seconds))
    self.lastVisibleAt = nil
    self.needsRender = true
end

function recap:ToggleStats()
    if not self.deathTime then return end
    if self.remaining then
        self.remaining, self.lastVisibleAt = nil, nil
    else
        self:ShowStats()
    end
    self:Update()
end

function recap:OnDeath()
    if self.deathTime or not IsUnitDead(PLAYER) then return end
    if not self.control then self:CreateView() end
    self.deathTime = GetFrameTimeMilliseconds()
    self.attacks = nil
    self:ShowStats()
    EVENT_MANAGER:RegisterForUpdate(NAME, 100, function() self:Update() end)
    self:Update()
end

function recap:Reset()
    self.buckets, self.deathTime, self.attacks, self.renderedAttacks = {}, nil, nil, nil
    self.remaining, self.lastVisibleAt = nil, nil
    EVENT_MANAGER:UnregisterForUpdate(NAME)
    if self.control then self.control:SetHidden(true) end
    self:SuppressNativePrompt(nil)
end

function recap:Configure(settings)
    self.settings = settings
    local enabled = settings.enabled and settings.showDeathRecap
    if enabled == self.enabled then return end
    self.enabled = enabled
    DEATH_RECAP_FRAGMENT:SetHiddenForReason(NAME, enabled)
    if enabled then
        EVENT_MANAGER:RegisterForEvent(NAME, EVENT_COMBAT_EVENT, function(_, result, _, _, _, _, _, _, _, _, hitValue)
            if not self.deathTime or GetFrameTimeMilliseconds() == self.deathTime then
                self:RecordCombat(result, hitValue)
            end
        end)
        EVENT_MANAGER:AddFilterForEvent(NAME, EVENT_COMBAT_EVENT,
            REGISTER_FILTER_TARGET_COMBAT_UNIT_TYPE, COMBAT_UNIT_TYPE_PLAYER, REGISTER_FILTER_IS_ERROR, false)
        if IsUnitDead(PLAYER) then self:OnDeath() end
    else
        EVENT_MANAGER:UnregisterForEvent(NAME, EVENT_COMBAT_EVENT)
        self:Reset()
    end
end

function recap:Initialize(style)
    self.style = style
    self.buckets = {}
    local nativeIsOpen = DEATH_RECAP.IsWindowOpen
    DEATH_RECAP.IsWindowOpen = function(manager)
        if self.enabled and self.deathTime then return self.remaining ~= nil end
        return nativeIsOpen(manager)
    end
    -- Route the existing recap button and keybind without changing ESO's saved preference.
    ZO_PreHook(DEATH_RECAP, "SetWindowOpen", function(_, open)
        if not self.enabled or not self.deathTime then return false end
        if open ~= (self.remaining ~= nil) then self:ToggleStats() end
        return true
    end)
    ZO_PreHook(DEATH_RECAP_TOGGLE, "Toggle", function()
        if not self:OwnsRespawnPrompt() then return false end
        self:ToggleStats()
        return true
    end)
    local nativeHide = DEATH_RECAP_TOGGLE.Hide
    DEATH_RECAP_TOGGLE.Hide = function(toggle)
        -- The native hide binding doubles as the cursor key. Let it reach cursor mode.
        if self.enabled and self.deathTime then return false end
        return nativeHide(toggle)
    end
    EVENT_MANAGER:RegisterForEvent(NAME, EVENT_PLAYER_DEAD, function()
        if self.enabled then self:OnDeath() end
    end)
    EVENT_MANAGER:RegisterForEvent(NAME, EVENT_PLAYER_ALIVE, function() self:Reset() end)
    EVENT_MANAGER:RegisterForEvent(NAME, EVENT_PLAYER_DEACTIVATED, function() self:Reset() end)
    DEATH_RECAP:RegisterCallback("OnDeathRecapAvailableChanged", function(available)
        if available and self.deathTime then self.attacks = ReadAttacks() end
    end)
    EVENT_MANAGER:RegisterForEvent(NAME, EVENT_PLAYER_ACTIVATED, function()
        if self.enabled and IsUnitDead(PLAYER) then self:OnDeath() end
    end)
end
