GeurtsWoodlandChatBox = {}

local chat = GeurtsWoodlandChatBox
local NAME = "GeurtsWoodlandChatBox"
local HISTORY_SAVED_VARIABLES = "GeurtsWoodlandHUDChatHistory"
local WIDTH, HEIGHT = 402, 232
local MESSAGE_LIMIT, TAB_LIMIT = 300, 16
local BUTTON_HEIGHT, GAP, ICON_WIDTH = 30, 5, 34
local TAB_MIN_WIDTH, TAB_MAX_WIDTH = 68, 124
local FILTER_WIDTH, COMPACT_FILTER_WIDTH = 136, 74
local BUTTON_STYLE = {stretch = true, fontSize = 14}
local ICON_STYLE = {stretch = true, fontSize = 17}
local COMPOSER_INSET = 2
local TIMESTAMP_COLOR = "|c91B6A3"

local function Trim(text)
    return text:match("^%s*(.-)%s*$")
end

local function Matches(tab, category)
    return tab and (not tab.filters or tab.filters[category] == true)
end

local function IsGuildCategory(category)
    return category >= CHAT_CATEGORY_GUILD_1 and category <= CHAT_CATEGORY_OFFICER_5
end

local function IsClockText(text)
    local clock = text:upper():gsub("%s*[AP]M$", "")
    return clock:match("^%d%d?:%d%d$") or clock:match("^%d%d?:%d%d:%d%d%.?%d*$")
end

local function HasTimestamp(message)
    -- pChat links its timestamps, while ChatTabSelector can put a copy link before a colored clock.
    local prefix = message:gsub("|[cC]%x%x%x%x%x%x", ""):gsub("^%s*|[tT][^|]+|[tT]", "")
    prefix = prefix:gsub("^%s*|Hignore:c_button:%d+|h[^|]*|h|r%s*", "")
    local label = prefix:match("^%s*%[([^%]]+)%]")
        or prefix:match("^%s*|H%d+:p:[^|]+|h([^|]+)|h")
        or prefix:match("^%s*([%d:.]+)|r%s")
    return label and IsClockText(label:match("^%[(.+)%]$") or label)
end

local function LoadHistory()
    local history = ZO_SavedVars:NewCharacterIdSettings(HISTORY_SAVED_VARIABLES, 1, nil, {}, GetWorldName())
    local stored = history.messages
    local messages = {}
    if type(stored) == "table" then
        local maxCategory = GetNumChatCategories()
        for index = math.max(1, #stored - MESSAGE_LIMIT + 1), #stored do
            local entry = stored[index]
            if type(entry) == "table" and type(entry.text) == "string" and entry.text ~= ""
                and type(entry.category) == "number" and entry.category >= 1 and entry.category <= maxCategory
                and entry.category == math.floor(entry.category) then
                local r, g, b = entry.r, entry.g, entry.b
                if type(r) ~= "number" or type(g) ~= "number" or type(b) ~= "number" then
                    r, g, b = GetChatCategoryColor(entry.category)
                end
                local timestamp = entry.timestamp
                if type(timestamp) ~= "number" or not (timestamp > 0 and timestamp < 4294967296) then
                    timestamp = nil
                end
                messages[#messages + 1] = {
                    text = entry.text, timestamp = timestamp, category = entry.category, r = r, g = g, b = b,
                }
            end
        end
    end
    history.messages = messages
    return messages
end

function chat:Initialize(root, settings, style)
    self.root, self.settings, self.style = root, settings, style
    self.messages, self.buttons, self.hiddenContainers = LoadHistory(), {}, {}
    settings.chatBox = settings.chatBox or {}
    self.saved = settings.chatBox

    local window = style.Control(root, CT_CONTROL, WIDTH, HEIGHT, 0, 0)
    self.control = window
    window:SetClampedToScreen(true)
    window:SetHidden(true)
    self:Anchor()
    local colors = style.colors
    local frame = style.Backdrop(window, WIDTH, HEIGHT, 0, 0, colors.panel, colors.border)
    frame:ClearAnchors()
    frame:SetAnchorFill(window)
    style.RoundPanel(frame)
    self.frame = frame

    self.tabBar = style.Control(window, CT_CONTROL, 1, BUTTON_HEIGHT, 0, 0)
    self.plus, self.plusLabel = style.Button(self.tabBar, ICON_WIDTH, BUTTON_HEIGHT, 0, 0, function()
        if #self.saved.tabs < TAB_LIMIT then self:BeginRename(nil) end
    end, ICON_STYLE)
    self.plusLabel:SetText("+")
    self.more, self.moreLabel = style.Button(self.tabBar, ICON_WIDTH, BUTTON_HEIGHT, 0, 0, function()
        self:OpenOverflow()
    end, ICON_STYLE)
    self.moreLabel:SetText("…")
    self.filterButton, self.filterLabel = style.Button(self.tabBar, FILTER_WIDTH, BUTTON_HEIGHT, 0, 0, function()
        if self.filterTab then self:CloseFilters() else self:OpenFilters(self.saved.tabs[self.selected]) end
    end, BUTTON_STYLE)

    self.buffer = WINDOW_MANAGER:CreateControlFromVirtual(NAME .. "Messages", window, "ZO_KeyboardChatBuffer")
    self.buffer:SetLinkEnabled(true)
    self.buffer:SetMouseEnabled(true)
    self.buffer:SetMaxHistoryLines(MESSAGE_LIMIT)
    self.buffer:SetLineFade(0, 0)
    self.buffer:SetLinesInheritAlpha(true)
    self.buffer:SetHandler("OnMouseEnter", function() self:RefreshVisibility() end)
    self.buffer:SetHandler("OnMouseWheel", function(buffer, delta)
        buffer:MoveScrollPosition(delta * 3)
    end)

    local composer = style.Backdrop(window, 1, 24, 0, 0, colors.panel, colors.border)
    self.composer = composer
    self.rename = self:CreateEdit(composer, "TabName")
    self.rename:SetMaxInputChars(28)
    self.rename:SetHidden(true)
    self.rename:SetHandler("OnEnter", function() self:FinishRename(true) end)
    self.rename:SetHandler("OnEscape", function() self:FinishRename(false) end)

    local target = {
        control = window,
        move = function(dx, dy)
            self.saved.position = {
                point = TOPLEFT, x = window:GetLeft() - root:GetLeft() + dx,
                y = window:GetTop() - root:GetTop() + dy,
            }
            self:Anchor()
        end,
        reset = function()
            self.saved.position = nil
            self:Anchor()
        end,
    }
    style.panels:EnableResize(target, "chat", function() self:ApplyAppearance() end)
    style.panels:Bind(frame, target)
    style.panels:AddCorners(frame)

    CHAT_ROUTER:RegisterCallback("FormattedChatMessage", function(message, category, _, _, _, _, color)
        self:AddMessage(message, category, color)
    end)
end

function chat:CreateEdit(parent, suffix)
    local edit = WINDOW_MANAGER:CreateControl(NAME .. suffix, parent, CT_EDITBOX)
    edit:SetMouseEnabled(true)
    edit:SetEditEnabled(true)
    edit:SetPasteEnabled(true)
    edit:SetCopyEnabled(true)
    edit:SetMaxInputChars(350)
    return edit
end

function chat:Anchor()
    local position = not self.locked and self.saved.position
    local point = position and position.point or BOTTOMLEFT
    local x, y = self.style.Inset()
    self.style.Anchor(self.control, point, self.root, position and position.x or x, position and position.y or -y)
end

function chat:ApplyAppearance()
    if not self.active then return end
    local settings, panels = self.settings, self.style.panels
    local scale = panels:Scale("chat") * panels:ModeScale()
    local width, height = WIDTH, HEIGHT
    if self.locked then
        local column = self.style.DockWidth()
        scale = math.min(scale, column / 240)
        width = column / scale
        local defaultHeight = math.min(HEIGHT * 1.25, math.max(HEIGHT, self.root:GetHeight() * 0.5 / scale)) * 1.25
        height = math.min(defaultHeight * settings.geurtsyChatHeightPercent / 100, self.style.DockHeightLimit() / scale)
    end
    local fontSize = self.native:GetFontSizeFromSetting()
    local font = settings.showMatrixChatFont
        and string.format(self.style.font, fontSize) or self.native.primaryContainer:GetChatFontFormatString(fontSize)
    if self.font ~= font then
        self.font = font
        self.buffer:SetFont(font)
        self.rename:SetFont(font)
    end
    local composerHeight = math.max(24, self.mounted.control:GetHeight() + 2 * COMPOSER_INSET)
    if self.composer:GetHeight() ~= composerHeight then self.composer:SetHeight(composerHeight) end
    local sides, top, bottom = settings.chatSidePadding, settings.chatTopPadding, settings.chatBottomPadding
    if scale ~= self.scale or width ~= self.width or height ~= self.height
        or sides ~= self.sides or top ~= self.top or bottom ~= self.bottom then
        self.scale, self.sides, self.top, self.bottom = scale, sides, top, bottom
        self.width, self.height = width, height
        self.control:SetScale(scale)
        self.control:SetDimensions(width, height)
        local window = self.control
        self.tabBar:SetWidth(width - 2 * sides)
        self.style.Anchor(self.tabBar, TOPLEFT, window, sides, top)
        self.composer:ClearAnchors()
        self.composer:SetAnchor(BOTTOMLEFT, window, BOTTOMLEFT, sides, -bottom)
        self.composer:SetAnchor(BOTTOMRIGHT, window, BOTTOMRIGHT, -sides, -bottom)
        self.buffer:ClearAnchors()
        self.buffer:SetAnchor(TOPLEFT, self.tabBar, BOTTOMLEFT, 1, 5)
        self.buffer:SetAnchor(BOTTOMRIGHT, self.composer, TOPRIGHT, -1, -5)
        self.rename:ClearAnchors()
        self.rename:SetAnchor(TOPLEFT, self.composer, TOPLEFT, 6, 3)
        self.rename:SetAnchor(BOTTOMRIGHT, self.composer, BOTTOMRIGHT, -4, -3)
        self:LayoutTabs()
    end
    self:RefreshVisibility()
end

function chat:LoadTabs(native)
    if self.saved.tabs and #self.saved.tabs > 0 then return end
    local container = native.primaryContainer
    local tabs = {}
    local selected = container.tabGroup and container.tabGroup:GetClickedButton()
    for index = 1, math.min(#container.windows, TAB_LIMIT) do
        local filters = {}
        for category = 1, GetNumChatCategories() do
            if IsChatContainerTabCategoryEnabled(container.id, index, category) then filters[category] = true end
        end
        tabs[index] = {name = container:GetTabName(index), filters = filters}
        if selected == container.windows[index].tab then self.saved.selected = index end
    end
    if #tabs == 0 then tabs[1] = {name = "General"} end
    self.saved.tabs = tabs
end

function chat:LayoutTabs()
    local tabs = self.saved.tabs
    local rowWidth = self.width - 2 * self.sides
    local oneIcon = ICON_WIDTH + GAP
    local twoIcons = ICON_WIDTH + oneIcon
    local minTabsWidth = TAB_MIN_WIDTH + GAP + (#tabs > 1 and twoIcons or ICON_WIDTH)
    local fullLabel = rowWidth >= 300
    local filterWidth = fullLabel and FILTER_WIDTH or COMPACT_FILTER_WIDTH
    local available = rowWidth - filterWidth - GAP
    local filterY = 0
    if available < minTabsWidth then
        available, filterWidth, fullLabel = rowWidth, FILTER_WIDTH, true
        filterY = BUTTON_HEIGHT + GAP
    end
    self.tabBar:SetHeight(BUTTON_HEIGHT + filterY)
    self.filterButton:SetWidth(filterWidth)
    self.filterButton:ClearAnchors()
    self.filterButton:SetAnchor(TOPRIGHT, self.tabBar, TOPRIGHT, 0, filterY)
    self.filterLabel:SetText(fullLabel and "Filter Channels" or "Filters")
    local slots = #tabs
    local width = math.floor((available - ICON_WIDTH) / slots) - GAP
    local overflow = width < TAB_MIN_WIDTH
    if overflow then
        slots = math.max(1, math.floor((available - twoIcons) / (TAB_MIN_WIDTH + GAP)))
        width = math.floor((available - twoIcons) / slots) - GAP
    end
    width = math.min(TAB_MAX_WIDTH, width)
    local first = math.max(1, math.min(self.selected - slots + 1, #tabs - slots + 1))
    local x = 0
    for slot = 1, slots do
        local entry = self.buttons[slot]
        if not entry then
            entry = {}
            entry.button, entry.label = self.style.Button(self.tabBar, width, BUTTON_HEIGHT, 0, 0, function()
                self:SelectTab(entry.index)
            end, BUTTON_STYLE)
            entry.button:EnableMouseButton(MOUSE_BUTTON_INDEX_RIGHT, true)
            entry.button:SetHandler("OnMouseUp", function(button, mouseButton, inside)
                if inside and mouseButton == MOUSE_BUTTON_INDEX_RIGHT then self:OpenTabMenu(button, entry.index) end
            end)
            self.buttons[slot] = entry
        end
        local index = first + slot - 1
        entry.index = index
        entry.button:SetWidth(width)
        self.style.Anchor(entry.button, TOPLEFT, self.tabBar, x, 0)
        self.style.Color(entry.label, index == self.selected and self.style.colors.gold or self.style.colors.text)
        entry.label:SetText(tabs[index].name)
        entry.button:SetHidden(false)
        x = x + width + GAP
    end
    for slot = slots + 1, #self.buttons do self.buttons[slot].button:SetHidden(true) end
    self.style.Anchor(self.plus, TOPLEFT, self.tabBar, x, 0)
    self.plus:SetEnabled(#tabs < TAB_LIMIT)
    self.style.Anchor(self.more, TOPLEFT, self.tabBar, x + oneIcon, 0)
    self.more:SetHidden(not overflow)
end

function chat:SelectTab(index)
    self.selected, self.saved.selected = index, index
    self:LayoutTabs()
    self:RenderMessages()
    if self.filterTab then self:OpenFilters(self.saved.tabs[index]) end
end

function chat:OpenOverflow()
    ClearMenu()
    for index, tab in ipairs(self.saved.tabs) do
        AddMenuItem(tab.name, function() self:SelectTab(index) end)
    end
    ShowMenu(self.more)
end

function chat:OpenTabMenu(button, index)
    local tabs = self.saved.tabs
    local tab = tabs[index]
    ClearMenu()
    AddMenuItem("Rename tab", function() self:BeginRename(index) end)
    AddMenuItem("Filter Channels", function() self:OpenFilters(tab) end)
    if #tabs > 1 then
        AddMenuItem("Remove tab", function()
            table.remove(tabs, index)
            local selected = self.selected > index and self.selected - 1 or self.selected
            self:SelectTab(math.min(selected, #tabs))
        end)
    end
    ShowMenu(button)
end

function chat:CreateFilterPanel()
    local style, colors = self.style, self.style.colors
    local width, height, inset = 328, 344, 12
    local panel = style.Control(self.control, CT_CONTROL, width, height, 0, 0)
    panel:SetDrawTier(DT_HIGH)
    panel:SetClampedToScreen(true)
    panel:SetMouseEnabled(true)
    panel:SetHidden(true)
    self.filterPanel = panel
    local frame = style.Backdrop(panel, width, height, 0, 0, colors.panel, colors.border)
    style.RoundPanel(frame)

    local title = style.Label(panel, width - 2 * inset, 21, inset, 8, 15, colors.gold, nil, true, true)
    title:SetText("Filter Channels")
    self.filterTabName = style.Label(panel, width - 2 * inset, 18, inset, 29, 12, colors.text, nil, false, true)

    local scroll = WINDOW_MANAGER:CreateControlFromVirtual(NAME .. "FilterScroll", panel, "ZO_ScrollContainer")
    scroll:ClearAnchors()
    scroll:SetAnchor(TOPLEFT, panel, TOPLEFT, inset, 53)
    scroll:SetAnchor(BOTTOMRIGHT, panel, BOTTOMRIGHT, -inset, -49)
    ZO_Scroll_SetUseFadeGradient(scroll, false)
    self.filterScroll = scroll
    local body = scroll:GetNamedChild("ScrollChild")
    body:SetResizeToFitPadding(0, 4)
    self.filterRows = {}

    local rowWidth, y = width - 2 * inset - 20, 0
    local function AddSection(name, first, last, belongs)
        local heading = style.Label(body, rowWidth, 20, 0, y, 11, colors.gold, nil, true, true)
        heading:SetText(name)
        y = y + 22
        for category = first, last do
            local label = GetString("SI_CHATCHANNELCATEGORIES", category)
            if label ~= "" and (not belongs or belongs(category)) and not IsChannelCategoryCommunicationRestricted(category) then
                local _, check = style.Button(body, 28, 26, 0, y, function() self:ToggleCategory(category) end, ICON_STYLE)
                local text = style.Label(body, rowWidth - 36, 26, 36, y, 13, colors.text, nil, false, true)
                text:SetText(label)
                text:SetMouseEnabled(true)
                text:SetHandler("OnMouseUp", function(_, mouseButton, inside)
                    if inside and mouseButton == MOUSE_BUTTON_INDEX_LEFT then self:ToggleCategory(category) end
                end)
                self.filterRows[#self.filterRows + 1] = {category = category, check = check, label = text, name = label}
                y = y + 30
            end
        end
        y = y + 6
    end

    AddSection("Channels", CHAT_CATEGORY_HEADER_CHANNELS, CHAT_CATEGORY_HEADER_COMBAT - 1,
        function(category) return not IsGuildCategory(category) end)
    AddSection("Guilds", CHAT_CATEGORY_GUILD_1, CHAT_CATEGORY_OFFICER_5)
    AddSection("Combat and rewards", CHAT_CATEGORY_HEADER_COMBAT, GetNumChatCategories())

    local footerY = height - BUTTON_HEIGHT - inset
    local _, all = style.Button(panel, 72, BUTTON_HEIGHT, inset, footerY, function()
        self:SetChannelFilters(nil)
    end, BUTTON_STYLE)
    all:SetText("All")
    local _, none = style.Button(panel, 72, BUTTON_HEIGHT, inset + 78, footerY, function()
        self:SetChannelFilters({})
    end, BUTTON_STYLE)
    none:SetText("None")
    local _, done = style.Button(panel, 78, BUTTON_HEIGHT, width - inset - 78, footerY, function()
        self:CloseFilters()
    end, BUTTON_STYLE)
    done:SetText("Done")
end

function chat:OpenFilters(tab)
    if not self.filterPanel then self:CreateFilterPanel() end
    self.filterTab = tab
    self.filterTabName:SetText(tab.name)
    local scale = self.control:GetScale()
    local above = self.control:GetTop() - self.root:GetTop()
    local point, relative, offset = BOTTOMLEFT, TOPLEFT, -GAP
    if above < self.filterPanel:GetHeight() * scale
        and above < self.root:GetBottom() - self.control:GetBottom() then
        point, relative, offset = TOPLEFT, BOTTOMLEFT, GAP
    end
    self.filterPanel:ClearAnchors()
    self.filterPanel:SetAnchor(point, self.control, relative, 0, offset)
    self.filterPanel:SetHidden(false)
    self.filterScroll:GetNamedChild("ScrollBar"):SetValue(0)
    self:RefreshFilterRows()
end

function chat:CloseFilters()
    self.filterTab = nil
    if self.filterPanel then self.filterPanel:SetHidden(true) end
end

function chat:RefreshFilterRows()
    local tab = self.filterTab
    for _, row in ipairs(self.filterRows) do
        local category = row.category
        row.check:SetText(Matches(tab, category) and "✓" or "")
        if IsGuildCategory(category) then
            local officer = category >= CHAT_CATEGORY_OFFICER_1
            local index = category - (officer and CHAT_CATEGORY_OFFICER_1 or CHAT_CATEGORY_GUILD_1) + 1
            local guildId = index <= GetNumGuilds() and GetGuildId(index)
            local name = guildId and guildId > 0 and GetGuildName(guildId)
            row.label:SetText(name and (officer and name .. " (Officer)" or name) or row.name)
        end
    end
end

function chat:SetChannelFilters(filters)
    local tab = self.filterTab
    if not tab then return end
    tab.filters = filters
    if tab == self.saved.tabs[self.selected] then self:RenderMessages() end
    self:RefreshFilterRows()
end

function chat:ToggleCategory(category)
    local tab = self.filterTab
    if not tab then return end
    local enabled = Matches(tab, category)
    local filters = tab.filters
    if not filters then
        filters = {}
        for id = 1, GetNumChatCategories() do filters[id] = true end
    end
    if enabled then filters[category] = nil else filters[category] = true end
    self:SetChannelFilters(filters)
end

function chat:BeginRename(index)
    self:CloseFilters()
    if self.native:IsTextEntryOpen() then self.native:CloseTextEntry(true) end
    self.renaming = index or 0
    self.mounted.control:SetHidden(true)
    local name = index and self.saved.tabs[index].name or GetString(SI_CHAT_DIALOG_NEW_TAB)
    self.rename:SetText(name)
    self.rename:SetHidden(false)
    self.rename:TakeFocus()
    self.rename:SetSelection(0, zo_strlen(name))
end

function chat:FinishRename(accept)
    local index = self.renaming
    if not index then return end
    local name = Trim(self.rename:GetText())
    self.renaming = nil
    self.rename:LoseFocus()
    self.rename:SetHidden(true)
    self.mounted.control:SetHidden(false)
    if accept and name ~= "" then
        if index == 0 then
            index = #self.saved.tabs + 1
            self.saved.tabs[index] = {name = name}
        else
            self.saved.tabs[index].name = name
        end
        self:SelectTab(index)
    end
end

function chat:AddMessage(message, category, color)
    if not self.settings.enabled or not self.settings.showMatrixChat or self.settings.hudTheme ~= "matrix" then return end
    if type(message) ~= "string" or message == "" then return end
    category = category or CHAT_CATEGORY_SYSTEM
    local r, g, b
    if color then r, g, b = color:UnpackRGB() else r, g, b = GetChatCategoryColor(category) end
    local record = {text = message, timestamp = GetTimeStamp(), category = category, r = r, g = g, b = b}
    local messages = self.messages
    if #messages >= MESSAGE_LIMIT then table.remove(messages, 1) end
    messages[#messages + 1] = record
    if self.active and Matches(self.saved.tabs[self.selected], category) then
        self:Append(record)
        if self.onCombatMessage then self.onCombatMessage(message, r, g, b) end
    end
end

function chat:Append(record)
    local message = record.text
    if record.timestamp and not HasTimestamp(message) then
        message = TIMESTAMP_COLOR .. os.date("[%H:%M:%S]", record.timestamp) .. "|r " .. message
    end
    self.buffer:AddMessage(message, record.r, record.g, record.b, record.category)
end

function chat:RenderMessages()
    local tab = self.saved.tabs[self.selected]
    self.buffer:Clear()
    for _, record in ipairs(self.messages) do
        if Matches(tab, record.category) then self:Append(record) end
    end
    self.buffer:SetScrollPosition(0)
end

function chat:IsEditing()
    return self.active and (self.renaming ~= nil or self.native:IsTextEntryOpen())
end

function chat:RestoreNative()
    if not self.hidingNative then return end
    self.hidingNative = nil
    self.native.control:SetHidden(self.native:IsHidden())
end

function chat:MountComposer()
    local control = self.native.textEntry:GetControl()
    local state = {control = control, parent = control:GetParent(), hidden = control:IsHidden(), anchors = {}}
    for index = 0, control:GetNumAnchors() - 1 do
        local anchor = {control:GetAnchor(index)}
        if anchor[1] then state.anchors[#state.anchors + 1] = anchor end
    end
    self.mounted = state

    -- Move the whole native input group so its EditBox keeps its game-owned event handlers.
    local ok = pcall(function()
        control:SetParent(self.composer)
        if control:GetParent() ~= self.composer then return end
        control:ClearAnchors()
        control:SetAnchor(TOPLEFT, self.composer, TOPLEFT, COMPOSER_INSET, COMPOSER_INSET)
        control:SetAnchor(TOPRIGHT, self.composer, TOPRIGHT, -COMPOSER_INSET, COMPOSER_INSET)
        control:SetHidden(false)
    end)
    if ok and control:GetParent() == self.composer then return true end
    self:RestoreComposer()
    return false
end

function chat:RestoreComposer()
    local state = self.mounted
    if not state then return end
    self.mounted = nil
    local control = state.control
    if control:GetParent() == self.composer then
        control:SetParent(state.parent)
        control:ClearAnchors()
        for _, anchor in ipairs(state.anchors) do control:SetAnchor(unpack(anchor, 2, 7)) end
        control:SetHidden(state.hidden)
    end
end

function chat:HookNative(native)
    -- ChatTabSelector can send formatted player messages straight to the native container.
    SecurePostHook(native.primaryContainer, "AddEventMessageToContainer", function(_, message, category, _, color)
        if CHAT_ROUTER:GetFireCallbackDepth() == 0 then
            self:AddMessage(message, category, color)
        end
    end)

    -- In combat the Beast window may be hidden until the native input is about to take focus.
    ZO_PreHook(native.textEntry, "Open", function()
        if not self.active then return end
        self.openingNative = true
        self:FinishRename(false)
        self:RefreshVisibility()
    end)
    SecurePostHook(native.textEntry, "Open", function()
        self.openingNative = nil
        self:RefreshVisibility()
    end)
    SecurePostHook(native, "RefreshVisibility", function() self:RefreshVisibility() end)
end

function chat:SetEnabled(enabled, native, locked)
    self.locked = locked
    enabled = enabled and not self.composerUnavailable
    if enabled and not self.native then
        self.native = native
        self:LoadTabs(native)
        self:HookNative(native)
        self.selected = math.max(1, math.min(self.saved.selected or 1, #self.saved.tabs))
    end
    if enabled ~= self.active then
        if enabled and not self:MountComposer() then
            self.composerUnavailable = true
            enabled = false
        end
        self.active = enabled
        if enabled then
            self:RenderMessages()
        else
            self:FinishRename(false)
            self:CloseFilters()
            self:RestoreNative()
            self:RestoreComposer()
            for control, hidden in pairs(self.hiddenContainers) do control:SetHidden(hidden) end
            self.hiddenContainers = {}
            self.control:SetHidden(true)
        end
    end
    if not enabled then return end
    for index, container in ipairs(native.containers) do
        if index > 1 then
            local control = container.control
            if self.hiddenContainers[control] == nil then self.hiddenContainers[control] = control:IsHidden() end
            if not control:IsHidden() then control:SetHidden(true) end
        end
    end
    if self.controlLocked ~= locked then
        self.controlLocked = locked
        self:Anchor()
    end
    self:ApplyAppearance()
end

function chat:SetCombat(active, onMessage, onOpen)
    self.combat, self.onCombatMessage, self.onCombatOpen = active, onMessage, onOpen
    if active and self.filterTab and not self:IsEditing() then self:CloseFilters() end
    self:RefreshVisibility()
end

function chat:RefreshVisibility()
    if not self.active then return end
    local nativeEditing = self.openingNative or self.native:IsTextEntryOpen()
    if not self.native.control:IsHidden() then
        self.hidingNative = true
        self.native.control:SetHidden(true)
    end
    local editing = nativeEditing or self.renaming ~= nil
    self.control:SetHidden(self.combat and not editing)
    if editing and not self.wasEditing and self.onCombatOpen then self.onCombatOpen() end
    self.wasEditing = editing
    local mouse = not self.control:IsHidden() and MouseIsOver(self.control)
    local fade = editing or mouse
    local idle = math.max(0.22, 1 - self.settings.chatFadeAmount / 100)
    self.frame:SetAlpha(self.settings.chatOpacity / 100)
    self.control:SetAlpha(fade and 1 or idle)
end
