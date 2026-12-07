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
local statColors = {{1, 0.55, 0.54, 1}, {0.53, 0.89, 0.68, 1}, {0.56, 0.78, 1, 1}}
local ink, muted = {0.94, 0.94, 0.96, 1}, {0.68, 0.70, 0.76, 1}
local accent = {1, 0.67, 0.54, 1}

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

local function Solid(parent, color, layer)
    local control = WINDOW_MANAGER:CreateControl(nil, parent, CT_BACKDROP)
    control:SetCenterColor(unpack(color))
    control:SetEdgeColor(0, 0, 0, 0)
    control:SetDrawLayer(layer or DL_BACKGROUND)
    return control
end

local function Label(parent, text, x, y, width, height, font, color, align)
    local control = WINDOW_MANAGER:CreateControl(nil, parent, CT_LABEL)
    control:SetAnchor(TOPLEFT, parent, TOPLEFT, x, y)
    control:SetDimensions(width, height)
    control:SetFont(font)
    control:SetColor(unpack(color or ink))
    control:SetDrawLayer(DL_TEXT)
    control:SetVerticalAlignment(TEXT_ALIGN_CENTER)
    control:SetHorizontalAlignment(align or TEXT_ALIGN_LEFT)
    control:SetWrapMode(TEXT_WRAP_MODE_ELLIPSIS)
    control:SetText(text)
    return control
end

function recap:CreateView()
    local root = WINDOW_MANAGER:CreateTopLevelWindow(NAME .. "Window")
    root:SetHidden(true)
    root:SetAnchorFill(GuiRoot)
    root:SetDrawTier(DT_HIGH)
    root:SetDrawLayer(DL_OVERLAY)
    Solid(root, {0.025, 0.018, 0.029, 1}):SetAnchorFill(root)

    local panel = WINDOW_MANAGER:CreateControl(nil, root, CT_CONTROL)
    panel:SetDimensions(PANEL_WIDTH, PANEL_HEIGHT)
    panel:SetAnchor(CENTER, root, CENTER)
    Solid(panel, {0.060, 0.056, 0.079, 1}):SetAnchorFill(panel)
    local rule = Solid(panel, {0.96, 0.36, 0.27, 1}, DL_CONTROLS)
    rule:SetAnchor(TOPLEFT, panel, TOPLEFT)
    rule:SetDimensions(PANEL_WIDTH, 3)

    Label(panel, "You died", 28, 18, 500, 50, "ZoFontWinH1", accent)
    self.timer = Label(panel, "", 642, 23, 242, 43, "ZoFontWinH3", ink, TEXT_ALIGN_RIGHT)
    self.statHeading = Label(panel, "", 28, 72, 856, 25, "ZoFontWinH4", muted)
    self.statLabels = {}
    for index, title in ipairs(statTitles) do
        local x = 28 + (index - 1) * 290
        local card = Solid(panel, {0.100, 0.095, 0.126, 1}, DL_CONTROLS)
        card:SetAnchor(TOPLEFT, panel, TOPLEFT, x, 103)
        card:SetDimensions(276, 68)
        Label(card, title, 12, 5, 252, 23, "ZoFontWinH4", muted)
        self.statLabels[index] = Label(card, "", 12, 27, 252, 36, "ZoFontWinH2", statColors[index])
    end

    self.attackHeading = Label(panel, "Attacks leading to death", 28, 189, 535, 29, "ZoFontWinH3")
    Label(panel, "Before death", 600, 189, 136, 29, "ZoFontWinH4", muted, TEXT_ALIGN_RIGHT)
    Label(panel, "Damage", 756, 189, 116, 29, "ZoFontWinH4", muted, TEXT_ALIGN_RIGHT)
    self.emptyMessage = Label(panel, "", 40, 235, 820, 29, "ZoFontWinH4", muted)
    self.rows = {}
    for index = 1, ATTACK_ROWS do
        local row = Solid(panel, {0.104, 0.097, 0.121, index % 2 == 0 and 0.42 or 0.9}, DL_CONTROLS)
        row:SetAnchor(TOPLEFT, panel, TOPLEFT, 28, 225 + (index - 1) * 43)
        row:SetDimensions(856, 41)
        local icon = WINDOW_MANAGER:CreateControl(nil, row, CT_TEXTURE)
        icon:SetAnchor(LEFT, row, LEFT, 7, 0)
        icon:SetDimensions(27, 27)
        icon:SetDrawLayer(DL_TEXT)
        self.rows[index] = {
            control = row, icon = icon,
            name = Label(row, "", 44, 1, 548, 21, "ZoFontWinH4"),
            source = Label(row, "", 44, 21, 548, 18, "ZoFontGameSmall", muted),
            time = Label(row, "", 600, 0, 108, 41, "ZoFontWinH4", muted, TEXT_ALIGN_RIGHT),
            damage = Label(row, "", 728, 0, 116, 41, "ZoFontWinH3", ink, TEXT_ALIGN_RIGHT),
        }
    end

    self.loss = Label(panel, "", 28, 495, 500, 35, "ZoFontWinH4", muted)
    local button = WINDOW_MANAGER:CreateControl(nil, panel, CT_BUTTON)
    button:SetAnchor(TOPRIGHT, panel, TOPRIGHT, -28, 495)
    button:SetDimensions(320, 35)
    button:SetMouseEnabled(true)
    button:SetHandler("OnClicked", function() self:Close() end)
    self.closeLabel = Label(button, "", 0, 0, 320, 35, "ZoFontWinH4", accent, TEXT_ALIGN_RIGHT)
    self.control, self.panel = root, panel
end

function recap:Render(now)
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
            row.name:SetColor(unpack(attack.killingBlow and accent or ink))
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

function recap:Initialize()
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
