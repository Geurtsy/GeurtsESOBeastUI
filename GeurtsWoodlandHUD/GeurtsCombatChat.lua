GeurtsWoodlandCombatChat = {}

local combatChat = GeurtsWoodlandCombatChat
local INSET_X, INSET_Y = 12, 7
local FADE_IN, FADE_OUT, READ_TIME = 0.18, 0.45, 5
local MAX_CARDS = 8

function combatChat:Initialize(root, style)
    self.root, self.style = root, style
    self.cards, self.free, self.hooked = {}, {}, {}
    local lane = style.Control(root, CT_CONTROL, 1, 1, 0, 0)
    self.lane = lane
    lane:SetMouseEnabled(false)
    lane:SetHidden(true)
    lane:SetHandler("OnUpdate", function(_, now) self:Update(now) end)
end

function combatChat:CreateCard()
    local style = self.style
    local backdrop = style.Backdrop(self.lane, 1, 1, 0, 0, style.colors.panel, style.colors.border)
    style.RoundPanel(backdrop)
    backdrop:SetMouseEnabled(false)
    local label = style.Label(backdrop, 1, 0, INSET_X, INSET_Y, 14, style.colors.text, nil, false, true)
    label:SetMouseEnabled(false)
    return {control = backdrop, label = label}
end

function combatChat:ReleaseCard(index)
    local card = table.remove(self.cards, index)
    card.control:SetHidden(true)
    card.label:SetText("")
    self.free[#self.free + 1] = card
end

function combatChat:ClearCards()
    self.lane:SetHidden(true)
    while #self.cards > 0 do self:ReleaseCard(#self.cards) end
end

function combatChat:Layout()
    local usedHeight = 0
    for index = #self.cards, 1, -1 do
        local card = self.cards[index]
        if card.width ~= self.width or card.maxHeight ~= self.height then
            card.width, card.maxHeight = self.width, self.height
            card.control:SetWidth(self.width)
            card.label:SetWidth(math.max(1, self.width - 2 * INSET_X))
            card.label:SetHeight(0)
            local lineHeight = math.max(1, card.label:GetFontHeight())
            card.label:SetMaxLineCount(math.max(1, math.floor((self.height - 2 * INSET_Y - 2) / lineHeight)))
            local height = math.max(card.label:GetTextHeight(), card.label:GetNumLines() * lineHeight)
            card.label:SetHeight(math.ceil(height) + 2)
            card.height = card.label:GetHeight() + 2 * INSET_Y
            card.control:SetHeight(card.height)
        end
        if index < #self.cards and usedHeight + card.height > self.height then
            while index > 0 do
                self:ReleaseCard(index)
                index = index - 1
            end
            break
        end
        self.style.Anchor(card.control, BOTTOMLEFT, self.lane, 0, -usedHeight)
        usedHeight = usedHeight + card.height + self.gap
    end
end

function combatChat:AddMessage(message, r, g, b)
    if not self.receiving or not self.hiddenControl or type(message) ~= "string" or not message:find("%S") then return end
    if #self.cards == MAX_CARDS then self:ReleaseCard(1) end
    local card = table.remove(self.free) or self:CreateCard()
    card.start, card.width = GetFrameTimeSeconds(), nil
    card.label:SetText(message)
    card.label:SetColor(r or 1, g or 1, b or 1, 1)
    card.control:SetAlpha(0)
    self.cards[#self.cards + 1] = card
    self:Layout()
    card.control:SetHidden(false)
    self.lane:SetHidden(false)
end

function combatChat:Update(now)
    local changed = false
    for index = #self.cards, 1, -1 do
        local card = self.cards[index]
        local elapsed = now - card.start
        if elapsed >= FADE_IN + READ_TIME + FADE_OUT then
            self:ReleaseCard(index)
            changed = true
        else
            local alpha = math.min(1, elapsed / FADE_IN, (FADE_IN + READ_TIME + FADE_OUT - elapsed) / FADE_OUT)
            card.control:SetAlpha(self.style.Ease(math.max(0, alpha)))
        end
    end
    if changed then self:Layout() end
    if #self.cards == 0 then self.lane:SetHidden(true) end
end

function combatChat:IsHiding(system)
    return system and self.hiddenControl == system.control
end

function combatChat:RestoreNativeChat()
    if not self.hiddenControl then return end
    self.hiddenControl:SetHidden(self.wasHidden)
    self.hiddenControl, self.wasHidden = nil, nil
end

function combatChat:SyncNativeChat()
    local system = self.system
    if not system or not self.width or system:IsTextEntryOpen() then
        self:RestoreNativeChat()
        self.lane:SetHidden(true)
        return
    end
    if not self.hiddenControl then
        self.hiddenControl = system.control
        self.wasHidden = system.control:IsHidden()
    end
    if not system.control:IsHidden() then system.control:SetHidden(true) end
    self.lane:SetHidden(#self.cards == 0)
end

function combatChat:HookChat(system, container)
    if not self.hooked[container] then
        SecurePostHook(container, "AddMessageToWindow", function(source, window, message, r, g, b)
            if source == self.container and window.buffer and window.buffer == source.currentBuffer then
                self:AddMessage(message, r, g, b)
            end
        end)
        self.hooked[container] = true
    end
    if self.hooked[system] then return end
    -- ESO takes focus from the native edit box on Open, so reveal it first.
    ZO_PreHook(system.textEntry, "Open", function()
        if self.system ~= system then return end
        self:RestoreNativeChat()
        self:ClearCards()
    end)
    for _, method in ipairs({"Open", "Close"}) do
        SecurePostHook(system.textEntry, method, function()
            if self.system == system then self:SyncNativeChat() end
        end)
    end
    SecurePostHook(system, "RefreshVisibility", function()
        if self.system ~= system then return end
        if self.hiddenControl then self.wasHidden = system.control:IsHidden() end
        self:SyncNativeChat()
    end)
    self.hooked[system] = true
end

function combatChat:SetState(system, frame, receiving, alpha, gap)
    if self.system ~= system then
        self:RestoreNativeChat()
        self:ClearCards()
        self.width = nil
    end
    self.system, self.receiving = system, receiving
    self.container = system and system.primaryContainer
    if not system then return end

    self:HookChat(system, self.container)
    local left, top, right, bottom = frame:GetLeft(), frame:GetTop(), frame:GetRight(), frame:GetBottom()
    local width, height = right - left, bottom - top
    if width > 0 and height > 0 then
        local x, y = 0, 0
        if not system:IsMinimized() and not self.container:IsMinimizingOrMaximizing() then
            x, y = left - self.root:GetLeft(), bottom - self.root:GetBottom()
        end
        if x ~= self.x or y ~= self.y then
            self.style.Anchor(self.lane, BOTTOMLEFT, self.root, x, y)
            self.x, self.y = x, y
        end
        if width ~= self.width or height ~= self.height or gap ~= self.gap then
            self.width, self.height, self.gap = width, height, gap
            self:Layout()
        end
    end
    self.lane:SetAlpha(alpha)
    self:SyncNativeChat()
end
