local NAME = "GeurtsWoodlandEquipmentRepair"
local repair = {}

local function IsKitBag(bag)
    return bag == BAG_BACKPACK or (bag == BAG_VENGEANCE and IsCurrentCampaignVengeanceRuleset())
end

local function ReadKits()
    local single, crown, display, byName = {}, {}, {}, {}
    local function ReadBag(bag)
        for slot in ZO_IterateBagSlots(bag) do
            local itemType = GetItemType(bag, slot)
            local kind, usable
            if itemType == ITEMTYPE_CROWN_REPAIR then
                kind, usable = "Repair all", crown
            elseif itemType == ITEMTYPE_GROUP_REPAIR then
                kind = "Group repair"
            elseif itemType ~= ITEMTYPE_AVA_REPAIR and IsItemNonCrownRepairKit(bag, slot) then
                kind, usable = "Single item", single
            end
            if kind then
                local icon, count = GetItemInfo(bag, slot)
                if count > 0 then
                    local name = zo_strformat(SI_TOOLTIP_ITEM_NAME, GetItemName(bag, slot))
                    local key = kind .. name
                    local entry = byName[key]
                    if not entry then
                        entry = { name = name, kind = kind, icon = icon, count = 0 }
                        byName[key] = entry
                        display[#display + 1] = entry
                    end
                    entry.count = entry.count + count
                    if usable and CanInteractWithItem(bag, slot) then
                        usable[#usable + 1] = {
                            bag = bag, slot = slot, count = count, link = GetItemLink(bag, slot),
                            tier = GetRepairKitTier(bag, slot),
                        }
                    end
                end
            end
        end
    end
    ReadBag(BAG_BACKPACK)
    if IsCurrentCampaignVengeanceRuleset() then ReadBag(BAG_VENGEANCE) end
    table.sort(display, function(a, b) return a.name < b.name end)
    return single, crown, display
end

local function BestSingleKit(item, kits)
    local best, bestAmount
    local missing = 100 - item.condition
    if missing <= 0 then return end
    for _, kit in ipairs(kits) do
        local amount = math.min(missing, GetAmountRepairKitWouldRepairItem(BAG_WORN, item.slot, kit.bag, kit.slot))
        if amount > 0 and (not best or amount > bestAmount or amount == bestAmount and kit.tier < best.tier) then
            best, bestAmount = kit, amount
        end
    end
    return best
end

local function CurrentCondition(item)
    local slot = item.slot
    if not DoesItemHaveDurability(BAG_WORN, slot) then return end
    local id = GetItemUniqueId(BAG_WORN, slot)
    if item.id and id then
        if not AreId64sEqual(item.id, id) then return end
    elseif GetItemLink(BAG_WORN, slot) ~= item.link then
        return
    end
    return GetItemCondition(BAG_WORN, slot)
end

function repair:ReadEquipment()
    local items = {}
    self.readCondition(function(slot, condition)
        local icon = GetItemInfo(BAG_WORN, slot)
        items[#items + 1] = {
            slot = slot, condition = condition, icon = icon, id = GetItemUniqueId(BAG_WORN, slot),
            link = GetItemLink(BAG_WORN, slot), location = GetString("SI_EQUIPSLOT", slot),
            name = zo_strformat(SI_TOOLTIP_ITEM_NAME, GetItemName(BAG_WORN, slot)),
        }
    end)
    return items
end

function repair:Refresh()
    if not self.open then return end
    local items = self:ReadEquipment()
    local single, crown, kits = ReadKits()
    local canRepair, damaged = false, false
    for index, item in ipairs(items) do
        local row = self.gearRows[index] or self:CreateGearRow(index)
        row.item = item
        local eligible = BestSingleKit(item, single) ~= nil
        local enabled = eligible and not self.pending
        damaged = damaged or item.condition < 100
        canRepair = canRepair or eligible
        row.control:SetHidden(false)
        row.control:SetEnabled(enabled)
        row.control:SetAlpha(enabled and 1 or 0.46)
        row.icon:SetTexture(item.icon)
        row.name:SetText(item.name)
        row.location:SetText(item.location)
        row.condition:SetText(zo_strformat(SI_ITEM_CONDITION_PERCENT, item.condition))
    end
    for index = #items + 1, #self.gearRows do self.gearRows[index].control:SetHidden(true) end
    for index, kit in ipairs(kits) do
        local row = self.kitRows[index] or self:CreateKitRow(index)
        row.control:SetHidden(false)
        row.icon:SetTexture(kit.icon)
        row.name:SetText(kit.name)
        row.kind:SetText(kit.kind)
        row.count:SetText(string.format("×%d", kit.count))
    end
    for index = #kits + 1, #self.kitRows do self.kitRows[index].control:SetHidden(true) end
    self.gearEmpty:SetHidden(#items > 0)
    self.kitsEmpty:SetHidden(#kits > 0)
    local enabled = not self.pending and (canRepair or damaged and #crown > 0 and not IsUnitInCombat("player"))
    self.allButton:SetEnabled(enabled)
    self.allButton:SetAlpha(enabled and 1 or 0.46)
end

function repair:Finish(message)
    EVENT_MANAGER:UnregisterForUpdate(NAME)
    self.pending, self.batch = nil, nil
    if self.open then
        self.status:SetText(message)
        self:Refresh()
    end
end

function repair:CheckRequest()
    local pending = self.pending
    local condition = CurrentCondition(pending.item)
    if not condition then
        self:Finish("Equipped gear changed.")
        return
    end
    local kit = pending.kit
    local count = GetItemLink(kit.bag, kit.slot) == kit.link and GetSlotStackSize(kit.bag, kit.slot) or 0
    if condition > pending.condition and count < kit.count then
        EVENT_MANAGER:UnregisterForUpdate(NAME)
        self.pending = nil
        if self.batch then
            if condition < 100 then self.batch[#self.batch + 1] = pending.item end
            self:RepairNext()
        else
            self:Finish(pending.crown and "Crown repair kit used." or "Item repaired.")
        end
    elseif GetFrameTimeSeconds() >= pending.expires then
        self:Finish("ESO did not confirm the repair.")
    end
end

function repair:Request(item, kit, crown)
    self.pending = {
        item = item, kit = kit, condition = item.condition,
        crown = crown, expires = GetFrameTimeSeconds() + 5,
    }
    if crown then
        if not CallSecureProtected("UseItem", kit.bag, kit.slot) then
            self:Finish("ESO couldn't use the Crown repair kit.")
            return
        end
    else
        RepairItemWithRepairKit(BAG_WORN, item.slot, kit.bag, kit.slot)
    end
    if not self.pending then return end
    self.status:SetText(self.batch and "Repairing equipped gear…" or "Repairing…")
    self:Refresh()
    EVENT_MANAGER:RegisterForUpdate(NAME, 100, function() self:CheckRequest() end)
end

function repair:RepairOne(item)
    if not self.open or self.pending then return end
    local condition = CurrentCondition(item)
    if not condition then
        self.status:SetText("Equipped gear changed. Select an item again.")
        self:Refresh()
        return
    end
    item.condition = condition
    local single = ReadKits()
    local kit = BestSingleKit(item, single)
    if not kit then
        self.status:SetText("No single-item kit can repair this piece.")
        self:Refresh()
        return
    end
    self:Request(item, kit)
end

function repair:RepairNext()
    local single = ReadKits()
    while #self.batch > 0 do
        local item = table.remove(self.batch, 1)
        local condition = CurrentCondition(item)
        if condition then
            item.condition = condition
            local kit = BestSingleKit(item, single)
            if kit then
                self:Request(item, kit)
                return
            end
        end
    end
    local lowest = self.readCondition()
    self:Finish(lowest and lowest < 100 and "Some gear still needs repair." or "All equipped gear repaired.")
end

function repair:RepairAll()
    if not self.open or self.pending then return end
    local damaged = {}
    for _, item in ipairs(self:ReadEquipment()) do
        if item.condition < 100 then damaged[#damaged + 1] = item end
    end
    if #damaged == 0 then self:Refresh() return end
    local _, crown = ReadKits()
    if crown[1] and not IsUnitInCombat("player") then
        self:Request(damaged[1], crown[1], true)
        return
    end
    table.sort(damaged, function(a, b) return a.condition < b.condition end)
    self.batch = damaged
    self:RepairNext()
end

function repair:Close()
    if not self.open then return end
    self.open, self.batch = nil, nil
    self.control:SetHidden(true)
end

function repair:Toggle()
    if self.open then self:Close() return end
    self.open = true
    self.status:SetText(self.pending and "Repairing…" or "")
    for _, row in ipairs(self.gearRows) do row.pressed = nil end
    ZO_Scroll_ResetToTop(self.gearScroll)
    ZO_Scroll_ResetToTop(self.kitScroll)
    self:Refresh()
    self.control:SetHidden(false)
end

function repair:CreateGearRow(index)
    local ui, width, height = self.ui, 344, 35
    local row = {}
    row.control = ui.Button(self.gearBody, width, height, 0, (index - 1) * 38, function()
        local item = row.pressed
        row.pressed = nil
        if item then self:RepairOne(item) end
    end, { rounded = true })
    row.control:SetHandler("OnMouseDown", function(_, mouseButton)
        if mouseButton == MOUSE_BUTTON_INDEX_LEFT then row.pressed = row.item end
    end)
    row.icon = ui.Control(row.control, CT_TEXTURE, 27, 27, 5, 4)
    row.icon:SetDrawLayer(DL_CONTROLS)
    row.name = ui.Label(row.control, width - 100, 18, 39, 2, 16, ui.colors.text)
    row.location = ui.Label(row.control, width - 100, 14, 39, 19, 12, ui.colors.muted)
    row.condition = ui.Label(row.control, 47, height, width - 55, 0, 16, ui.colors.text, TEXT_ALIGN_RIGHT)
    self.gearRows[index] = row
    return row
end

function repair:CreateKitRow(index)
    local ui, width = self.ui, 246
    local control = ui.Control(self.kitBody, CT_CONTROL, width, 35, 0, (index - 1) * 38)
    local icon = ui.Control(control, CT_TEXTURE, 25, 25, 4, 5)
    icon:SetDrawLayer(DL_CONTROLS)
    local row = {
        control = control, icon = icon,
        name = ui.Label(control, width - 81, 18, 34, 2, 16, ui.colors.text),
        kind = ui.Label(control, width - 81, 14, 34, 19, 12, ui.colors.muted),
        count = ui.Label(control, 40, 35, width - 43, 0, 15, ui.colors.text, TEXT_ALIGN_RIGHT),
    }
    self.kitRows[index] = row
    return row
end

function repair:Initialize(parent, ui, readCondition)
    local width, height = 660, 420
    local panel = ui.Control(parent, CT_CONTROL, width, height, 0, 0)
    panel:ClearAnchors()
    panel:SetAnchor(CENTER, GuiRoot, CENTER)
    panel:SetDrawTier(DT_HIGH)
    panel:SetMouseEnabled(true)
    panel:SetHidden(true)
    self.control, self.ui, self.readCondition = panel, ui, readCondition
    self.gearRows, self.kitRows = {}, {}
    local colors = ui.colors
    local background = ui.Backdrop(panel, width, height, 0, 0, colors.panel, colors.border)
    ui.RoundPanel(background)
    ui.Label(panel, 260, 32, 14, 8, 23, colors.gold, nil, true):SetText("Repair")
    local function Button(text, buttonWidth, x, callback)
        local button, label = ui.Button(panel, buttonWidth, 30, x, 9, callback, { rounded = true })
        ui.SetLabelSize(label, 14)
        label:SetText(text)
        return button
    end
    self.allButton = Button("Repair All", 110, width - 205, function() self:RepairAll() end)
    Button("Close", 70, width - 84, function() self:Close() end)
    local function CreateList(name, x, listWidth, title, emptyText)
        ui.Label(panel, listWidth, 24, x, 43, 15, colors.gold, nil, true):SetText(title)
        local scroll = WINDOW_MANAGER:CreateControlFromVirtual(NAME .. name, panel, "ZO_ScrollContainer")
        scroll:SetDimensions(listWidth, 311)
        scroll:SetAnchor(TOPLEFT, panel, TOPLEFT, x, 70)
        ZO_Scroll_SetUseFadeGradient(scroll, false)
        local body = scroll:GetNamedChild("ScrollChild")
        body:SetResizeToFitPadding(0, 4)
        local empty = ui.Label(panel, listWidth, 35, x, 70, 16, colors.muted)
        empty:SetText(emptyText)
        return scroll, body, empty
    end
    self.gearScroll, self.gearBody, self.gearEmpty = CreateList("Gear", 14, 366, "Equipped gear", "No gear with durability equipped")
    self.kitScroll, self.kitBody, self.kitsEmpty = CreateList("Kits", 382, 264, "Repair kits", "No repair kits in your inventory")
    self.status = ui.Label(panel, width - 28, 27, 14, 384, 15, colors.text)
    local function FitToScreen()
        panel:SetScale(math.min(1, GuiRoot:GetWidth() / (width + 20), GuiRoot:GetHeight() / (height + 20)))
    end
    FitToScreen()
    EVENT_MANAGER:RegisterForEvent(NAME, EVENT_SCREEN_RESIZED, FitToScreen)
    EVENT_MANAGER:RegisterForEvent(NAME, EVENT_PLAYER_COMBAT_STATE, function() self:Refresh() end)
    EVENT_MANAGER:RegisterForEvent(NAME, EVENT_INVENTORY_FULL_UPDATE, function() self:Refresh() end)
    EVENT_MANAGER:RegisterForEvent(NAME, EVENT_INVENTORY_SINGLE_SLOT_UPDATE, function(_, bag)
        if self.open and (bag == BAG_WORN or IsKitBag(bag)) then self:Refresh() end
    end)
    EVENT_MANAGER:RegisterForEvent(NAME, EVENT_ITEM_REPAIR_FAILURE, function(_, reason)
        if self.pending then self:Finish(GetString("SI_ITEMREPAIRREASON", reason)) end
    end)
end

GeurtsWoodlandEquipmentRepair = repair
