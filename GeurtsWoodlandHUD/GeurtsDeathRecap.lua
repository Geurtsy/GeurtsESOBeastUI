GeurtsWoodlandDeathRecap = {}
local recap = GeurtsWoodlandDeathRecap

local NAME = "GeurtsWoodlandDeathRecap"
local LOOKBACK_MS = 10000
local BUCKET_MS = 100
local BUCKET_COUNT = LOOKBACK_MS / BUCKET_MS + 1
local ATTACK_ROWS = 6
local NATIVE_DATA_WAIT_MS = 2500
local PANEL_WIDTH, PANEL_HEIGHT = 912, 544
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

    local title = Label(panel, "You died", 28, 18, 500, 50, 34, colors.gold, nil, true)
    style.Caption(title, "You died")
    self.timer = Label(panel, "", 642, 23, 242, 43, 18, colors.gold, TEXT_ALIGN_RIGHT, true)
    style.Backdrop(panel, 856, 2, 28, 70, colors.border, colors.border):SetDrawLayer(DL_CONTROLS)
    self.statHeading = Label(panel, "", 28, 75, 856, 23, 16, colors.muted)
    self.statLabels = {}
    for index, title in ipairs(statTitles) do
        local x = 28 + (index - 1) * 290
        local card = style.Backdrop(panel, 276, 68, x, 103, colors.counterBackground, colors.border)
        style.RoundPanel(card, 5, false)
        Label(card, title, 12, 5, 252, 23, 16, colors.muted)
        self.statLabels[index] = Label(card, "", 12, 27, 252, 36, 28, colors[statColors[index]], nil, true)
    end

    self.attackHeading = Label(panel, "Attacks leading to death", 28, 189, 535, 29, 18, colors.gold, nil, true)
    Label(panel, "Before death", 600, 189, 136, 29, 16, colors.muted, TEXT_ALIGN_RIGHT)
    Label(panel, "Damage", 756, 189, 116, 29, 16, colors.muted, TEXT_ALIGN_RIGHT)
    self.emptyMessage = Label(panel, "", 40, 235, 820, 29, 16, colors.muted)
    self.rows = {}
    for index = 1, ATTACK_ROWS do
        local fill = index % 2 == 0 and colors.panel or colors.counterBackground
        local row = style.Backdrop(panel, 856, 41, 28, 225 + (index - 1) * 43, fill, fill)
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

    self.loss = Label(panel, "", 28, 495, 500, 35, 16, colors.muted)
    local _, closeLabel = style.Button(panel, 260, 35, 624, 495, function() self:Close() end,
        {rounded = true, text = colors.gold})
    style.SetLabelSize(closeLabel, 16)
    self.closeLabel = closeLabel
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
    self.loss:SetText(lost > 0 and ("Tel Var Stones lost  %s"):format(Amount(lost))
        or "Close recap to view respawn options")
end

function recap:Close()
    self.remaining, self.lastVisibleAt = nil, nil
    EVENT_MANAGER:UnregisterForUpdate(NAME)
    if self.control then self.control:SetHidden(true) end
end

function recap:Update()
    if not IsUnitDead(PLAYER) or IsSpectatorCameraActive() then
        self:Close()
        return
    end
    local now = GetFrameTimeMilliseconds()
    if not self.attacks then
        local attacks = ReadAttacks()
        if #attacks > 0 or now >= self.deathTime + NATIVE_DATA_WAIT_MS then self.attacks = attacks end
    end
    local visible = (HUD_SCENE:IsShowing() or HUD_UI_SCENE:IsShowing()) and not ZO_Dialogs_IsShowingDialog()
    if self.lastVisibleAt then self.remaining = self.remaining - (now - self.lastVisibleAt) end
    if self.remaining <= 0 then
        self:Close()
        return
    end
    self.lastVisibleAt = visible and self.attacks and now or nil
    self.control:SetHidden(not visible)
    if not visible then return end

    local scale = math.min(1, (GuiRoot:GetWidth() - 32) / PANEL_WIDTH, (GuiRoot:GetHeight() - 32) / PANEL_HEIGHT)
    if self.scale ~= scale then
        self.scale = scale
        self.panel:SetScale(scale)
    end
    local time = self.attacks and ("Closes in %ds"):format(math.ceil(self.remaining / 1000)) or ""
    if time ~= self.timer:GetText() then self.timer:SetText(time) end
    local key = ZO_Keybindings_GetHighestPriorityBindingStringFromAction("DEATH_RECAP_HIDE")
    local closeText = key and key ~= "" and (key .. "   Close recap") or "Close recap"
    if closeText ~= self.closeLabel:GetText() then self.closeLabel:SetText(closeText) end
    if self.needsRender or self.attacks ~= self.renderedAttacks then
        self:Render(now)
        self.renderedAttacks, self.needsRender = self.attacks, false
    end
end

function recap:Open()
    if not self.deathTime or not IsUnitDead(PLAYER) then return end
    if not self.control then self:CreateView() end
    local seconds = tonumber(self.settings.deathRecapSeconds) or self.defaultSeconds
    self.remaining = 1000 * math.max(self.minSeconds, math.min(self.maxSeconds, seconds))
    self.lastVisibleAt = nil
    self.needsRender = true
    EVENT_MANAGER:UnregisterForUpdate(NAME)
    EVENT_MANAGER:RegisterForUpdate(NAME, 100, function() self:Update() end)
    self:Update()
end

function recap:OnDeath()
    if self.deathTime then return end
    self.deathTime = GetFrameTimeMilliseconds()
    self.attacks = nil
    self:Open()
end

function recap:Reset()
    self.buckets, self.deathTime, self.attacks, self.renderedAttacks = {}, nil, nil, nil
    self:Close()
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
        if open then self:Open() else self:Close() end
        return true
    end)
    local nativeHide = DEATH_RECAP_TOGGLE.Hide
    DEATH_RECAP_TOGGLE.Hide = function(toggle)
        if self.remaining then
            self:Close()
            return true
        end
        return nativeHide(toggle)
    end
    EVENT_MANAGER:RegisterForEvent(NAME, EVENT_PLAYER_DEAD, function()
        if self.enabled then self:OnDeath() end
    end)
    EVENT_MANAGER:RegisterForEvent(NAME, EVENT_PLAYER_ALIVE, function() self:Reset() end)
    EVENT_MANAGER:RegisterForEvent(NAME, EVENT_PLAYER_DEACTIVATED, function() self:Reset() end)
    DEATH_RECAP:RegisterCallback("OnDeathRecapAvailableChanged", function(available)
        if available and self.remaining then self.attacks = ReadAttacks() end
    end)
    EVENT_MANAGER:RegisterForEvent(NAME, EVENT_PLAYER_ACTIVATED, function(_, initial)
        if initial and self.enabled and IsUnitDead(PLAYER) then self:OnDeath() end
    end)
end
