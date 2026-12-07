GeurtsWoodlandModeLayout = {}

local editor = GeurtsWoodlandModeLayout
local NAME = "GeurtsWoodlandModeLayout"

function editor:Initialize(root, settings, button, refresh)
    self.root, self.refresh = root, refresh
    self.settings = settings
    self.saved = settings.geurtsyLayout
    for _, key in ipairs({"sizes", "exploration", "combat"}) do self.saved[key] = self.saved[key] or {} end
    self.handles = {}
    self.overlay = WINDOW_MANAGER:CreateControl(nil, root, CT_CONTROL)
    self.overlay:SetAnchorFill(root)
    self.overlay:SetDrawTier(DT_HIGH)
    self.overlay:SetHidden(true)
    self.overlay:SetHandler("OnUpdate", function() self:Drag() end)
    self.overlay:SetHandler("OnEffectivelyHidden", function() self.drag = nil end)
    self.makeButton = button
    EVENT_MANAGER:RegisterForEvent(NAME, EVENT_GLOBAL_MOUSE_UP, function(_, mouseButton)
        if mouseButton == MOUSE_BUTTON_INDEX_LEFT and self.drag then
            self:Drag(true)
            self.drag = nil
        end
    end)
end

function editor:Get(key, horizontal, fallback)
    local value = self.saved and self.saved.sizes[key]
    if not value then return fallback end
    return value * (horizontal and self.root:GetWidth() or self.root:GetHeight())
end

function editor:Set(key, horizontal, size)
    local viewport = horizontal and self.root:GetWidth() or self.root:GetHeight()
    if viewport > 0 then self.saved.sizes[key] = math.max(0, size) / viewport end
end

function editor:ProfileValue(combat, key, fallback)
    local values = combat and self.saved.combat or self.saved.exploration
    local value = values[key] or self.settings[key]
    if value == nil and fallback then return values[fallback] or self.settings[fallback] end
    return value
end

function editor:SetProfileValue(combat, key, value)
    local values = combat and self.saved.combat or self.saved.exploration
    values[key] = value
end

function editor:SetActive(active, combat)
    self.active, self.preview, self.drag = active, combat == true, nil
    self.overlay:SetHidden(not active)
end

function editor:SwitchPreview()
    self.drag = nil
    self.preview = not self.preview
end

function editor:RightHeights(height, defaultMap, expanded)
    local minimum = math.min(90, height / 3)
    local map = math.max(minimum, math.min(height - 2 * minimum, self:Get("minimapHeight", false, defaultMap)))
    local logDefault = (height - map) * (expanded == "journal" and 0.25 or 0.75)
    local log = math.max(minimum, math.min(height - map - minimum, self:Get("lootHeight", false, logDefault)))
    return log, height - log - map, map
end

function editor:Bind(target, point, horizontal, direction, title, read, write, centered, offset)
    local button, label = self.makeButton(self.overlay, 20, 16, 0, 0, function() end, {stretch = true})
    label:SetText(horizontal and "W" or "H")
    button:SetHidden(true)
    button:SetHandler("OnMouseEnter", function(control) ZO_Tooltips_ShowTextTooltip(control, BOTTOM, title) end)
    button:SetHandler("OnMouseExit", ZO_Tooltips_HideTextTooltip)
    button:SetHandler("OnEffectivelyHidden", ZO_Tooltips_HideTextTooltip)
    button:SetHandler("OnMouseDown", function(_, mouseButton)
        if mouseButton ~= MOUSE_BUTTON_INDEX_LEFT or not self.active then return end
        local panel = target()
        if not panel then return end
        local x, y = GetUIMousePosition()
        local width, height = panel:GetRight() - panel:GetLeft(), panel:GetBottom() - panel:GetTop()
        local size = horizontal and width or height
        if size <= 0 then return end
        local symmetric = centered == true or type(centered) == "function" and centered()
        local position = horizontal and x or y
        self.drag = { horizontal = horizontal, start = position, position = position, size = size,
            direction = direction * (symmetric and 2 or 1), value = read and read(size) or size, write = write }
        self.nextDrag = 0
    end)
    self.handles[#self.handles + 1] = {button = button, target = target, point = point, offset = offset or 0}
end

function editor:Drag(force)
    if not self.drag or not self.active then return end
    local now = GetFrameTimeMilliseconds()
    if not force and now < self.nextDrag then return end
    local drag = self.drag
    local x, y = GetUIMousePosition()
    local position = drag.horizontal and x or y
    if position == drag.position then return end
    drag.position = position
    self.nextDrag = now + 25
    local size = drag.size + (position - drag.start) * drag.direction
    drag.write(math.max(1, size), drag.value, drag.size)
    self.refresh()
    self:UpdateHandles()
end

function editor:UpdateHandles()
    if not self.active then return end
    for _, handle in ipairs(self.handles) do
        local target = handle.target()
        local visible = target and not target:IsControlHidden() and target:GetWidth() > 0 and target:GetHeight() > 0
        if visible and handle.anchor ~= target then
            handle.button:ClearAnchors()
            handle.button:SetAnchor(CENTER, target, handle.point, handle.offset, 0)
            handle.anchor = target
        end
        handle.button:SetHidden(not visible)
    end
end
