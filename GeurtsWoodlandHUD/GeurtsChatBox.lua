GeurtsWoodlandChatBox = {}

local chat = GeurtsWoodlandChatBox
local NAME = "GeurtsWoodlandChatBox"
local WIDTH, HEIGHT = 402, 232
local MESSAGE_LIMIT, TAB_LIMIT, COMMAND_LIMIT = 300, 16, 50
local TAB_HEIGHT, GAP, SMALL_BUTTON = 21, 4, 26

local function Trim(text)
    return text:match("^%s*(.-)%s*$")
end

local function Matches(tab, category)
    return tab and (not tab.filters or tab.filters[category] == true)
end

function chat:Initialize(root, settings, style)
    self.root, self.settings, self.style = root, settings, style
    self.messages, self.buttons, self.commands, self.hiddenContainers = {}, {}, {}, {}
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

    self.tabBar = style.Control(window, CT_CONTROL, 1, TAB_HEIGHT, 0, 0)
    self.plus, self.plusLabel = style.Button(self.tabBar, SMALL_BUTTON, TAB_HEIGHT, 0, 0, function()
        if #self.saved.tabs < TAB_LIMIT then self:BeginRename(nil) end
    end)
    self.plusLabel:SetText("+")
    self.more, self.moreLabel = style.Button(self.tabBar, SMALL_BUTTON, TAB_HEIGHT, 0, 0, function()
        self:OpenOverflow()
    end)
    self.moreLabel:SetText("…")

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
    self.channel, self.channelLabel = style.Button(composer, 91, 20, 2, 2, function()
        self:OpenChannels()
    end)
    self.edit = self:CreateEdit(composer, "Input")
    self.edit:SetHandler("OnMouseDown", function(_, button)
        if button == MOUSE_BUTTON_INDEX_LEFT then self:OpenInput() end
    end)
    self.edit:SetHandler("OnEnter", function() self.session:SubmitTextEntry() end)
    self.edit:SetHandler("OnEscape", function() self:CloseInput(false) end)
    self.edit:SetHandler("OnUpArrow", function() self:RecallCommand(-1) end)
    self.edit:SetHandler("OnDownArrow", function() self:RecallCommand(1) end)
    self.edit:SetHandler("OnTextChanged", function(edit)
        if self.session and edit:HasFocus() then self.session:OnTextEntryChanged(edit:GetText()) end
    end)
    for _, event in ipairs({"OnFocusGained", "OnFocusLost"}) do
        self.edit:SetHandler(event, function() self:RefreshVisibility() end)
    end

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
        height = math.min(HEIGHT * 1.25, math.max(HEIGHT, self.root:GetHeight() * 0.5 / scale))
    end
    local fontSize = self.native:GetFontSizeFromSetting()
    local font = settings.showMatrixChatFont
        and string.format(self.style.font, fontSize) or self.native.primaryContainer:GetChatFontFormatString(fontSize)
    if self.font ~= font then
        self.font = font
        self.buffer:SetFont(font)
        self.edit:SetFont(font)
        self.rename:SetFont(font)
    end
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
        self.edit:ClearAnchors()
        self.edit:SetAnchor(TOPLEFT, self.composer, TOPLEFT, 98, 3)
        self.edit:SetAnchor(BOTTOMRIGHT, self.composer, BOTTOMRIGHT, -4, -3)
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
    local available = self.width - 2 * self.sides
    local width = math.min(103, math.max(50, math.floor((available - SMALL_BUTTON - GAP) / #tabs) - GAP))
    local overflow = #tabs * (width + GAP) + SMALL_BUTTON > available
    local slots = overflow and math.max(1, math.floor((available - 2 * (SMALL_BUTTON + GAP)) / (width + GAP))) or #tabs
    local first = math.max(1, math.min(self.selected - slots + 1, #tabs - slots + 1))
    local x = 0
    for slot = 1, slots do
        local entry = self.buttons[slot]
        if not entry then
            entry = {}
            entry.button, entry.label = self.style.Button(self.tabBar, width, TAB_HEIGHT, 0, 0, function()
                self:SelectTab(entry.index)
            end, {stretch = true})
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
    self.style.Anchor(self.more, TOPLEFT, self.tabBar, x + SMALL_BUTTON + GAP, 0)
    self.more:SetHidden(not overflow)
end

function chat:SelectTab(index)
    self.selected, self.saved.selected = index, index
    self:LayoutTabs()
    self:RenderMessages()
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
    AddMenuItem("Filter channels", function() self:OpenFilters(button, tab) end)
    if #tabs > 1 then
        AddMenuItem("Remove tab", function()
            table.remove(tabs, index)
            local selected = self.selected > index and self.selected - 1 or self.selected
            self:SelectTab(math.min(selected, #tabs))
        end)
    end
    ShowMenu(button)
end

function chat:OpenFilters(button, tab)
    ClearMenu()
    AddMenuItem("All channels", function() tab.filters = nil; self:RenderMessages() end)
    AddMenuItem("Clear channels", function() tab.filters = {}; self:RenderMessages() end)
    local groups = {
        {"Say and yell", CHAT_CHANNEL_SAY, CHAT_CHANNEL_YELL},
        {"Zone", CHAT_CHANNEL_ZONE, CHAT_CHANNEL_ZONE_LANGUAGE_1, CHAT_CHANNEL_ZONE_LANGUAGE_2,
            CHAT_CHANNEL_ZONE_LANGUAGE_3, CHAT_CHANNEL_ZONE_LANGUAGE_4, CHAT_CHANNEL_ZONE_LANGUAGE_5,
            CHAT_CHANNEL_ZONE_LANGUAGE_6, CHAT_CHANNEL_ZONE_LANGUAGE_7},
        {"Group", CHAT_CHANNEL_PARTY},
        {"Whispers", CHAT_CHANNEL_WHISPER, CHAT_CHANNEL_WHISPER_SENT},
        {"Guilds", CHAT_CHANNEL_GUILD_1, CHAT_CHANNEL_GUILD_2, CHAT_CHANNEL_GUILD_3, CHAT_CHANNEL_GUILD_4,
            CHAT_CHANNEL_GUILD_5, CHAT_CHANNEL_OFFICER_1, CHAT_CHANNEL_OFFICER_2, CHAT_CHANNEL_OFFICER_3,
            CHAT_CHANNEL_OFFICER_4, CHAT_CHANNEL_OFFICER_5},
        {"Emotes", CHAT_CHANNEL_EMOTE},
        {"System", CHAT_CHANNEL_SYSTEM},
    }
    for _, group in ipairs(groups) do
        local categories, showing = {}, false
        for index = 2, 16 do
            local channel = group[index]
            if channel then
                local category = GetChannelCategoryFromChannel(channel)
                if category and category > 0 then
                    categories[#categories + 1] = category
                    showing = showing or Matches(tab, category)
                end
            end
        end
        if #categories > 0 then
            AddMenuItem((showing and "✓ " or "    ") .. group[1], function()
                if not tab.filters then
                    tab.filters = {}
                    for category = 1, GetNumChatCategories() do tab.filters[category] = true end
                end
                for _, category in ipairs(categories) do tab.filters[category] = not showing end
                self:RenderMessages()
            end)
        end
    end
    ShowMenu(button)
end

function chat:BeginRename(index)
    self:CloseInput(true)
    self.renaming = index or 0
    self.edit:SetHidden(true)
    self.channel:SetHidden(true)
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
    self.edit:SetHidden(false)
    self.channel:SetHidden(false)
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
    if type(message) ~= "string" or message == "" then return end
    category = category or CHAT_CATEGORY_SYSTEM
    local r, g, b
    if color then r, g, b = color:UnpackRGB() else r, g, b = GetChatCategoryColor(category) end
    local record = {text = message, category = category, r = r, g = g, b = b}
    local messages = self.messages
    if #messages >= MESSAGE_LIMIT then table.remove(messages, 1) end
    messages[#messages + 1] = record
    if self.active and Matches(self.saved.tabs[self.selected], category) then
        self:Append(record)
        if self.onCombatMessage then self.onCombatMessage(message, r, g, b) end
    end
end

function chat:Append(record)
    self.buffer:AddMessage(record.text, record.r, record.g, record.b, record.category)
end

function chat:RenderMessages()
    local tab = self.saved.tabs[self.selected]
    self.buffer:Clear()
    for _, record in ipairs(self.messages) do
        if Matches(tab, record.category) then self:Append(record) end
    end
    self.buffer:SetScrollPosition(0)
end

function chat:OpenChannels()
    ClearMenu()
    local session = self.session
    local switches = {}
    for channel in pairs(session.channelData) do
        local switch = session.switchLookup[channel]
        if switch then switches[#switches + 1] = switch end
    end
    table.sort(switches)
    for _, switch in ipairs(switches) do
        local data = session.switchLookup[switch]
        if data and (not data.requires or data.requires(data.id))
            and not IsChannelCategoryCommunicationRestricted(GetChannelCategoryFromChannel(data.id)) then
            AddMenuItem(switch, function()
                if data.target then self:OpenInput(switch .. " ") else self:OpenInput(nil, data.id) end
            end)
        end
    end
    ShowMenu(self.channel)
end

function chat:UpdateChannel(data, target)
    local label = GetChannelName(data.id) or data.name
    if target then label = target end
    self.channelLabel:SetText(label)
    local r, g, b = ZO_ChatSystem_GetCategoryColorFromChannel(data.id)
    self.edit:SetColor(r, g, b, 1)
end

function chat:CreateSession(native)
    local session = setmetatable({
        channelData = native.channelData, switchLookup = native.switchLookup,
        targets = native.targets, commandPrefixes = native.commandPrefixes,
    }, {__index = SharedChatSystem})
    local edit = self.edit
    -- Run ESO's channel switch and slash-command dispatcher against the Beast composer.
    session.textEntry = {
        GetText = function() return edit:GetText() end,
        SetText = function(_, text) edit:SetText(text) end,
        GetCursorPosition = function() return edit:GetCursorPosition() end,
        SetCursorPosition = function(_, position) edit:SetCursorPosition(math.max(0, position)) end,
        Close = function() self:CloseInput(false) end,
        CloseAutoComplete = function() end,
        AutoCompleteTarget = function() end,
        SetChannel = function(_, data, target) self:UpdateChannel(data, target) end,
        AddCommandHistory = function(_, text)
            if self.commands[#self.commands] ~= text then
                if #self.commands >= COMMAND_LIMIT then table.remove(self.commands, 1) end
                self.commands[#self.commands + 1] = text
            end
        end,
    }
    function session:SetChannel(channel, target)
        local data = self.channelData[channel]
        if not data or (target and IsCommunicationRestricted() and not CanCommunicateWith(target)) then return end
        if channel ~= self.currentChannel or target ~= self.currentTarget then
            self.lastValidChannel, self.lastValidTarget = self.currentChannel, self.currentTarget
            self.currentChannel, self.currentTarget = channel, target
            self.channelRequirement = data.requires
        end
        self.textEntry:SetChannel(data, target)
        GetTrialChatIsRestrictedAndWarn(channel, target)
    end
    self.session = session
    local data, target = native:GetCurrentChannelData()
    session:SetChannel(data and data.id or native:GetDefaultChatChannel(), target)
end

function chat:RecallCommand(direction)
    local oldIndex = self.commandIndex or (#self.commands + 1)
    if oldIndex > #self.commands then self.commandDraft = self.edit:GetText() end
    local index = math.max(1, math.min(#self.commands + 1, oldIndex + direction))
    self.commandIndex = index
    local text = self.commands[index] or self.commandDraft or ""
    self.edit:SetText(text, true)
    self.edit:SetCursorPosition(zo_strlen(text))
end

function chat:CloseInput(keepText)
    self.edit:LoseFocus()
    if not keepText then self.edit:SetText("", true) end
    self.commandIndex, self.commandDraft = nil, nil
end

function chat:OpenInput(text, channel, target)
    if not self.active or self.native:ShouldTextEntryBeBlocked() or GetGuiHidden("ingame")
        or not DoesGameHaveFocus() or not IsPlayerActivated() then return false end
    if target and IsCommunicationRestricted() and not CanCommunicateWith(target) then return true end
    self:FinishRename(false)
    if channel then self.session:SetChannel(channel, target) end
    self.control:SetHidden(false)
    self.edit:TakeFocus()
    if text ~= nil then
        self.edit:SetText(text)
        self.edit:SetCursorPosition(zo_strlen(self.edit:GetText()))
    end
    self:RefreshVisibility()
    return true
end

function chat:IsEditing()
    return self.active and (self.edit:HasFocus() or self.renaming ~= nil)
end

function chat:HookNative(native)
    local nativeHidden = native.IsHidden
    native.IsHidden = function(system)
        return self.active or nativeHidden(system)
    end
    ZO_PreHook(native, "StartTextEntry", function(_, text, channel, target, dontShowHUDWindow)
        return not dontShowHUDWindow and not self.nativeAutoSend and self:OpenInput(text, channel, target)
    end)
    local autoSend = native.AutoSendTextEntry
    native.AutoSendTextEntry = function(system, ...)
        self.nativeAutoSend = true
        autoSend(system, ...)
        self.nativeAutoSend = false
    end
    local nativeInsert = native.HandleTryInsertLink
    native.HandleTryInsertLink = function(system, link)
        if self:OpenInput() then
            self.edit:InsertText(link)
            return true
        end
        return nativeInsert(system, link)
    end
end

function chat:SetEnabled(enabled, native, locked)
    self.locked = locked
    if enabled and not self.native then
        self.native = native
        self:LoadTabs(native)
        self:CreateSession(native)
        self:HookNative(native)
        self.selected = math.max(1, math.min(self.saved.selected or 1, #self.saved.tabs))
    end
    if enabled ~= self.active then
        self.active = enabled
        if self.native then self.native:RefreshVisibility() end
        if enabled then
            self:RenderMessages()
        else
            self:FinishRename(false)
            self:CloseInput(true)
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
    self:RefreshVisibility()
end

function chat:RefreshVisibility()
    if not self.active then return end
    local editing = self:IsEditing()
    self.control:SetHidden(self.combat and not editing)
    if editing and not self.wasEditing and self.onCombatOpen then self.onCombatOpen() end
    self.wasEditing = editing
    local mouse = not self.control:IsHidden() and MouseIsOver(self.control)
    local fade = editing or mouse
    local idle = math.max(0.22, 1 - self.settings.chatFadeAmount / 100)
    self.frame:SetAlpha(self.settings.chatOpacity / 100)
    self.control:SetAlpha(fade and 1 or idle)
end
