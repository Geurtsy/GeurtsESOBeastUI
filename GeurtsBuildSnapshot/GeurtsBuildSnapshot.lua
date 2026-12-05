local trace = GeurtsESOBeastLog.For("BuildSnapshot", "Snapshot")
local ADDON_NAME = "GeurtsBuildSnapshot"
local PLAYER = "player"
local FIRST_SKILL_SLOT = ACTION_BAR_FIRST_NORMAL_SLOT_INDEX + 1
local ULTIMATE_SLOT = ACTION_BAR_ULTIMATE_SLOT_INDEX + 1

local EQUIPMENT_SLOTS = {
    head = EQUIP_SLOT_HEAD,
    shoulders = EQUIP_SLOT_SHOULDERS,
    chest = EQUIP_SLOT_CHEST,
    hands = EQUIP_SLOT_HAND,
    waist = EQUIP_SLOT_WAIST,
    legs = EQUIP_SLOT_LEGS,
    feet = EQUIP_SLOT_FEET,
    neck = EQUIP_SLOT_NECK,
    ring1 = EQUIP_SLOT_RING1,
    ring2 = EQUIP_SLOT_RING2,
    frontMainHand = EQUIP_SLOT_MAIN_HAND,
    frontOffHand = EQUIP_SLOT_OFF_HAND,
    frontPoison = EQUIP_SLOT_POISON,
    backMainHand = EQUIP_SLOT_BACKUP_MAIN,
    backOffHand = EQUIP_SLOT_BACKUP_OFF,
    backPoison = EQUIP_SLOT_BACKUP_POISON,
    costume = EQUIP_SLOT_COSTUME,
}

local WEAPON_PAIRS = {
    [ACTIVE_WEAPON_PAIR_MAIN] = "front",
    [ACTIVE_WEAPON_PAIR_BACKUP] = "back",
}

local playerActive = false
local queuedCaptures
local skillsDirty = true
local keybindingsDirty = true
local saved
local defaults = {
    captureOnLogin = true,
    captureOnChange = true,
    captureGearChanges = true,
    captureSkillChanges = true,
    captureBindingChanges = true,
    captureDelayMs = 150,
    includeSkillMenu = true,
    includeKeybindings = true,
    includeGuildCharacters = true,
}

local function CleanName(name)
    if name and name ~= "" then
        return zo_strformat("<<1>>", name)
    end
end

local function ReadCraftedAbility(id, slotName)
    local abilityId = GetAbilityIdForCraftedAbilityId(id)
    local name = CleanName(GetCraftedAbilityDisplayName(id)) or slotName
    if not name and abilityId > 0 then
        name = CleanName(GetAbilityName(abilityId, PLAYER))
    end

    local scripts = {}
    local scriptIds = { GetCraftedAbilityActiveScriptIds(id) }
    for index = 1, 3 do
        local scriptId = scriptIds[index]
        if scriptId and scriptId > 0 then
            scripts[index] = {
                id = scriptId,
                name = CleanName(GetCraftedAbilityScriptDisplayName(scriptId)),
            }
        end
    end

    return {
        name = name or "Unknown scribed ability",
        craftedAbilityId = id,
        abilityId = abilityId,
        scripts = scripts,
    }
end

local function ReadAction(slot, category)
    local actionType = GetSlotType(slot, category)
    if actionType == ACTION_TYPE_NOTHING then
        return { empty = true }
    end

    local id = GetSlotBoundId(slot, category)
    local slotName = CleanName(GetSlotName(slot, category))
    if actionType == ACTION_TYPE_CRAFTED_ABILITY and id > 0 then
        return ReadCraftedAbility(id, slotName)
    end

    if actionType == ACTION_TYPE_ABILITY and id > 0 then
        return {
            name = slotName or CleanName(GetAbilityName(id, PLAYER)) or "Unknown ability",
            abilityId = id,
        }
    end

    return { name = slotName or "Unknown action", actionType = actionType, actionId = id }
end

local function ReadBar(category)
    local bar = { skills = {} }
    for slot = FIRST_SKILL_SLOT, ULTIMATE_SLOT - 1 do
        bar.skills[slot - FIRST_SKILL_SLOT + 1] = ReadAction(slot, category)
    end
    bar.ultimate = ReadAction(ULTIMATE_SLOT, category)
    return bar
end

local function ReadEquipment()
    local equipment = {}
    for label, slot in pairs(EQUIPMENT_SLOTS) do
        local link = GetItemLink(BAG_WORN, slot, LINK_STYLE_DEFAULT)
        if link ~= "" then
            local hasSet, setName = GetItemLinkSetInfo(link, false)
            local trait = GetItemLinkTraitInfo(link)
            equipment[label] = {
                name = CleanName(GetItemLinkName(link)) or "Unknown item",
                set = hasSet and CleanName(setName) or nil,
                trait = trait ~= ITEM_TRAIT_TYPE_NONE and CleanName(GetString("SI_ITEMTRAITTYPE", trait)) or nil,
                level = GetItemLinkRequiredLevel(link),
                championPoints = GetItemLinkRequiredChampionPoints(link),
                itemId = GetItemLinkItemId(link),
            }
        end
    end
    return equipment
end

local function ReadMenuSkill(skillData)
    local learned = skillData:IsPurchased()
    local kind = skillData:IsUltimate() and "ultimate" or "active"
    local skill

    if skillData:IsCraftedAbility() then
        local id = skillData:GetCraftedAbilityId()
        skill = ReadCraftedAbility(id)
        skill.unlocked = IsCraftedAbilityUnlocked(id)
        skill.scribed = IsCraftedAbilityScribed(id)
    elseif skillData:IsPassive() then
        kind = "passive"
        -- ESO uses rank 1 for the preview of an unlearned passive.
        local rank = learned and skillData:GetCurrentRank() or 0
        local progression = skillData:GetRankData(math.max(1, rank))
        skill = {
            name = progression and CleanName(progression:GetName()),
            abilityId = progression and progression:GetAbilityId(),
            rank = rank,
            maxRank = skillData:GetNumRanks(),
        }
    else
        local base = skillData:GetMorphData(MORPH_SLOT_BASE)
        local progression = learned and skillData:GetCurrentProgressionData() or base
        local morphSlot = learned and skillData:GetCurrentMorphSlot()
        skill = {
            name = progression and CleanName(progression:GetName()),
            abilityId = progression and progression:GetAbilityId(),
            baseName = base and CleanName(base:GetName()),
            morphSlot = morphSlot and morphSlot ~= MORPH_SLOT_BASE and morphSlot or nil,
            rank = learned and progression and progression:GetCurrentRank() or 0,
        }
    end

    skill.name = skill.name or "Unknown skill"
    skill.kind = kind
    skill.learned = learned
    skill.index = skillData:GetSkillIndex()
    skill.pointsAllocated = skillData:GetNumPointsAllocated()
    skill.requiredLineRank = skillData:GetLineRankNeededToPurchase()
    skill.requiredCharacterLevel = skillData:GetCharacterLevelNeededToPurchase()
    return skill
end

local function ReadSkillMenu(capturedAt)
    local manager = SKILLS_DATA_MANAGER
    if not manager or not manager:IsDataReady() then
        return nil
    end

    local menu = {
        capturedAtUnix = capturedAt,
        availableSkillPoints = GetAvailableSkillPoints(),
        categories = {},
    }

    -- Match the Skills screen's line and ability visibility.
    for _, categoryData in manager:SkillTypeIterator() do
        local lines = {}
        for _, lineData in categoryData:SkillLineIterator() do
            local available = lineData:IsAvailable()
            local advised = lineData:IsAdvised()
            if available or advised then
                local line = {
                    id = lineData:GetId(),
                    name = CleanName(lineData:GetName()),
                    rank = lineData:GetCurrentRank(),
                    discovered = lineData:IsDiscovered(),
                    active = lineData:IsActive(),
                    available = available,
                    advised = advised,
                    classMastery = lineData:IsClassMastery(),
                    abilities = {},
                }
                for _, skillData in lineData:SkillIterator() do
                    if not skillData:IsHidden() then
                        table.insert(line.abilities, ReadMenuSkill(skillData))
                    end
                end
                table.insert(lines, line)
            end
        end
        if #lines > 0 then
            table.insert(menu.categories, {
                id = categoryData:GetSkillType(),
                name = CleanName(categoryData:GetName()),
                lines = lines,
            })
        end
    end
    return menu
end

local function ReadBindingInput(keyId)
    local device = "unknown"
    if IsKeyCodeMouseKey(keyId) then
        device = "mouse"
    elseif IsKeyCodeGamepadKey(keyId) then
        device = "gamepad"
    elseif IsKeyCodeKeyboardKey(keyId) then
        device = "keyboard"
    end
    return {
        id = keyId,
        name = CleanName(GetKeyName(keyId)) or CleanName(GetKeyNarrationText(keyId)) or tostring(keyId),
        device = device,
    }
end

local function ReadBindingSlots(layerIndex, categoryIndex, actionIndex, maxSlots)
    local slots = {}
    for slot = 1, maxSlots do
        local keyId, mod1, mod2, mod3, mod4 = GetActionBindingInfo(layerIndex, categoryIndex, actionIndex, slot)
        if keyId and keyId ~= KEY_INVALID then
            local key = ReadBindingInput(keyId)
            local modifierIds = { mod1, mod2, mod3, mod4 }
            local modifiers = {}
            local names = {}
            for index = 1, 4 do
                local modifierId = modifierIds[index]
                if modifierId and modifierId ~= KEY_INVALID then
                    local modifier = ReadBindingInput(modifierId)
                    modifiers[index] = modifier
                    table.insert(names, modifier.name)
                end
            end
            table.insert(names, key.name)
            slots[slot] = {
                key = key,
                modifiers = modifiers,
                chord = table.concat(names, " + "),
            }
        end
    end
    return slots
end

local function ReadKeybindings(capturedAt)
    local layers = {}
    local maxSlots = GetMaxBindingsPerAction()
    for layerIndex = 1, GetNumActionLayers() do
        local layerName, categoryCount = GetActionLayerInfo(layerIndex)
        local categories = {}
        for categoryIndex = 1, categoryCount do
            local categoryName, actionCount = GetActionLayerCategoryInfo(layerIndex, categoryIndex)
            local actions = {}
            for actionIndex = 1, actionCount do
                local actionId, rebindable, hidden = GetActionInfo(layerIndex, categoryIndex, actionIndex)
                if actionId and rebindable and not hidden then
                    -- The Controls menu shows actions with a localized binding label.
                    local labelId = _G["SI_BINDING_NAME_" .. actionId]
                    local name = labelId and CleanName(GetString(labelId))
                    if name then
                        table.insert(actions, {
                            id = actionId,
                            name = name,
                            index = actionIndex,
                            slots = ReadBindingSlots(layerIndex, categoryIndex, actionIndex, maxSlots),
                        })
                    end
                end
            end
            if #actions > 0 then
                table.insert(categories, { index = categoryIndex, name = categoryName, actions = actions })
            end
        end
        if #categories > 0 then
            table.insert(layers, { index = layerIndex, name = layerName, categories = categories })
        end
    end

    if #layers > 0 then
        return {
            capturedAtUnix = capturedAt,
            keyboardLayout = GetKeyboardLayout(),
            maxSlots = maxSlots,
            layers = layers,
        }
    end
end

local function CaptureBuild(forceRefresh)
    local characterId = GetCurrentCharacterId()
    local characterName = CleanName(GetUnitName(PLAYER))
    local world = GetWorldName()
    local level = GetUnitLevel(PLAYER)
    if not characterName or not characterId or characterId == "" or world == "" or level < 1 then
        return false
    end

    local capturedAt = GetTimeStamp()
    trace.Sample("capture", "forced", forceRefresh == true, "skill-tree-dirty", skillsDirty, "bindings-dirty", keybindingsDirty)
    local previous = saved.characters[characterId]
    local options = saved.options
    local skillMenu, keybindings
    if options.includeSkillMenu then
        skillMenu = previous and previous.skillMenu
        -- Rebuild the skill tree after skill changes or an explicit capture.
        if forceRefresh or skillsDirty or not skillMenu then
            local refreshedMenu = ReadSkillMenu(capturedAt)
            skillsDirty = refreshedMenu == nil
            skillMenu = refreshedMenu or skillMenu
        end
    end

    if options.includeKeybindings then
        keybindings = previous and previous.keybindings
        if forceRefresh or keybindingsDirty or not keybindings then
            local refreshedBindings = ReadKeybindings(capturedAt)
            keybindingsDirty = refreshedBindings == nil
            keybindings = refreshedBindings or keybindings
        end
    end

    saved.characters[characterId] = {
        characterName = characterName,
        characterId = characterId,
        server = world,
        capturedAtUnix = capturedAt,
        level = level,
        class = CleanName(GetUnitClass(PLAYER)),
        race = CleanName(GetUnitRace(PLAYER)),
        championPoints = GetUnitChampionPoints(PLAYER),
        activeWeaponBar = WEAPON_PAIRS[GetActiveWeaponPairInfo()],
        attributes = {
            health = GetAttributeSpentPoints(ATTRIBUTE_HEALTH),
            magicka = GetAttributeSpentPoints(ATTRIBUTE_MAGICKA),
            stamina = GetAttributeSpentPoints(ATTRIBUTE_STAMINA),
            unspent = GetAttributeUnspentPoints(),
        },
        stats = {
            maxHealth = GetPlayerStat(STAT_HEALTH_MAX),
            maxMagicka = GetPlayerStat(STAT_MAGICKA_MAX),
            maxStamina = GetPlayerStat(STAT_STAMINA_MAX),
            magickaRecovery = GetPlayerStat(STAT_MAGICKA_REGEN_COMBAT),
            staminaRecovery = GetPlayerStat(STAT_STAMINA_REGEN_COMBAT),
            physicalResistance = GetPlayerStat(STAT_PHYSICAL_RESIST),
            spellResistance = GetPlayerStat(STAT_SPELL_RESIST),
            weaponDamage = GetPlayerStat(STAT_POWER),
            spellDamage = GetPlayerStat(STAT_SPELL_POWER),
        },
        bars = {
            front = ReadBar(HOTBAR_CATEGORY_PRIMARY),
            back = ReadBar(HOTBAR_CATEGORY_BACKUP),
        },
        equipment = ReadEquipment(),
        skillMenu = skillMenu,
        skillMenuUnavailable = options.includeSkillMenu and skillsDirty or nil,
        keybindings = keybindings,
        keybindingsUnavailable = options.includeKeybindings and keybindingsDirty or nil,
    }
    return true
end

local function QueueCapture(trigger)
    local options = saved.options
    if not playerActive or not options.captureOnChange or not options[trigger] then return end
    if queuedCaptures then
        queuedCaptures[trigger] = true
        return
    end

    local pending = {[trigger] = true}
    queuedCaptures = pending
    zo_callLater(function()
        if queuedCaptures ~= pending then return end
        queuedCaptures = nil
        if not playerActive or not options.captureOnChange then return end
        for reason in pairs(pending) do
            if options[reason] then
                CaptureBuild()
                break
            end
        end
    end, options.captureDelayMs)
end

local function ExportGuildRoster(guildSlotText)
    trace.Event("guild-export-requested")
    if not playerActive then
        d("Geurts Build Snapshot: wait until your character has finished loading.")
        return
    end

    local guildCount = GetNumGuilds()
    if guildCount == 0 then
        d("Geurts Build Snapshot: no guilds are available to export.")
        return
    end

    local guildSlot = tonumber(guildSlotText)
    if guildCount == 1 and (not guildSlotText or guildSlotText:match("^%s*$")) then
        guildSlot = 1
    end
    if not guildSlot or guildSlot % 1 ~= 0 or guildSlot < 1 or guildSlot > guildCount then
        d("Geurts Build Snapshot: choose a guild with /geurtsguild followed by its number:")
        for slot = 1, guildCount do
            d(string.format("%d. %s", slot, GetGuildName(GetGuildId(slot))))
        end
        return
    end

    local guildId = GetGuildId(guildSlot)
    local guildName = GetGuildName(guildId)
    local memberCount = GetNumGuildMembers(guildId)
    local expectedCount = GetGuildInfo(guildId)
    if guildName == "" or memberCount == 0 or memberCount < expectedCount then
        d("Geurts Build Snapshot: the guild roster is still loading. Open it in ESO and try again.")
        return
    end

    local members = {}
    local characterCount = 0
    for memberIndex = 1, memberCount do
        local accountName = GetGuildMemberInfo(guildId, memberIndex)
        if not accountName or accountName == "" then
            d("Geurts Build Snapshot: the guild roster is still loading. Open it in ESO and try again.")
            return
        end

        local member = { accountName = accountName }
        if saved.options.includeGuildCharacters then
            local hasCharacter, rawName, _, classId, _, level, championPoints =
                GetGuildMemberCharacterInfo(guildId, memberIndex)
            if hasCharacter then
                member.characterName = CleanName(rawName)
                if classId > 0 then
                    member.classId = classId
                    member.class = CleanName(GetClassName(GetGenderFromNameDescriptor(rawName), classId))
                end
                if level > 0 then
                    member.level = level
                    member.championPoints = championPoints
                end
                if member.characterName then
                    characterCount = characterCount + 1
                end
            end
        end
        members[memberIndex] = member
    end

    trace.Event("guild-export-complete", "members", memberCount, "characters", characterCount)
    saved.guildRoster = {
        guildId = guildId,
        guildName = guildName,
        world = GetWorldName(),
        capturedAt = GetTimeStamp(),
        members = members,
    }
    d(string.format("Geurts Build Snapshot: captured %s (%d members, %d character names). Use /reloadui or log out to save the export.",
        guildName, memberCount, characterCount))
end

local function ManualCapture(reload)
    if not playerActive or not CaptureBuild(true) then
        d("Geurts Build Snapshot: character data is not ready. Try again after loading finishes.")
        return
    end
    if reload then
        ReloadUI("ingame")
    else
        d("Geurts Build Snapshot: build captured. ESO saves it when you reload or log out.")
    end
end

local function SetCaptureDelay(value)
    value = tonumber(value)
    if not value or value ~= value then value = defaults.captureDelayMs end
    saved.options.captureDelayMs = math.max(50, math.min(2000, math.floor(value / 50 + 0.5) * 50))
end

local function RegisterSettings()
    local function Checkbox(name, key, tooltip, disabled)
        return {
            type = "checkbox", name = name, tooltip = tooltip, default = defaults[key], disabled = disabled,
            getFunc = function() return saved.options[key] end,
            setFunc = function(value) saved.options[key] = value end,
        }
    end
    local function ChangeCaptureIsOff() return not saved.options.captureOnChange end
    GeurtsSettingsMenu.Register(ADDON_NAME, {
        Checkbox("Capture when entering the world", "captureOnLogin",
            "Update the snapshot on login and after loading into a new area."),
        Checkbox("Capture when the build changes", "captureOnChange",
            "Update the snapshot after equipment, skill, keybind or progression changes."),
        { type = "button", name = "Capture current build", func = function() ManualCapture(false) end,
            disabled = function() return not playerActive end,
            tooltip = "ESO saves the snapshot when you reload the UI or log out. Use /geurtsbuild to capture and reload now." },
        { type = "header", name = "Guild roster export" },
        Checkbox("Include character details in guild exports", "includeGuildCharacters",
            "Include character names, classes, levels and Champion Points alongside account names in future exports."),
        { type = "description", text = "Run /geurtsguild, then /reloadui to save. If you belong to several guilds, add the guild number to the command." },
        { type = "submenu", name = "Advanced", controls = {
            Checkbox("Include the full skill tree", "includeSkillMenu",
                "Include skill lines, progression and unlocks in future snapshots. Your equipped ability bars are always captured."),
            Checkbox("Include keybindings", "includeKeybindings",
                "Include keyboard and gamepad bindings in future snapshots."),
            { type = "header", name = "Automatic capture triggers" },
            Checkbox("Equipment and action bar changes", "captureGearChanges",
                "Capture when worn equipment, slotted abilities or the active weapon bar changes.", ChangeCaptureIsOff),
            Checkbox("Skill and progression changes", "captureSkillChanges",
                "Capture when skills, attributes, character levels or Champion Points change.", ChangeCaptureIsOff),
            Checkbox("Keybinding changes", "captureBindingChanges",
                "Capture after an edit to your keybindings or a change to your input language.", ChangeCaptureIsOff),
            { type = "slider", name = "Delay after first build change (ms)", min = 50, max = 2000, step = 50,
                default = defaults.captureDelayMs, setFunc = SetCaptureDelay,
                getFunc = function() return saved.options.captureDelayMs end,
                disabled = ChangeCaptureIsOff,
                tooltip = "Group several rapid changes into one automatic capture." },
        } },
    })
end

local function OnLoaded(_, addonName)
    if addonName ~= ADDON_NAME then
        return
    end
    EVENT_MANAGER:UnregisterForEvent(ADDON_NAME, EVENT_ADD_ON_LOADED)
    GeurtsESOBeastLog.Attach("BuildSnapshot", "GeurtsBuildSnapshotVerboseLog")
    trace.Event("initialize", GetAPIVersion())
    saved = ZO_SavedVars:NewAccountWide("GeurtsBuildSnapshotSavedVariables", 1, nil,
        {characters = {}, options = defaults}, GetWorldName())
    SetCaptureDelay(saved.options.captureDelayMs)

    EVENT_MANAGER:RegisterForEvent(ADDON_NAME, EVENT_PLAYER_ACTIVATED, function()
        trace.Event("player-activated")
        playerActive = true
        skillsDirty = true
        if saved.options.captureOnLogin then CaptureBuild() end
    end)
    EVENT_MANAGER:RegisterForEvent(ADDON_NAME, EVENT_PLAYER_DEACTIVATED, function()
        trace.Event("player-deactivated")
        playerActive, queuedCaptures = false, nil
    end)

    local buildEvents = {
        EVENT_ACTION_SLOT_UPDATED,
        EVENT_ACTION_SLOTS_ACTIVE_HOTBAR_UPDATED,
        EVENT_ACTION_SLOTS_ALL_HOTBARS_UPDATED,
        EVENT_ACTIVE_WEAPON_PAIR_CHANGED,
        EVENT_INVENTORY_FULL_UPDATE,
        EVENT_INVENTORY_SINGLE_SLOT_UPDATE,
    }
    local function OnBuildChanged() QueueCapture("captureGearChanges") end
    for _, event in ipairs(buildEvents) do
        EVENT_MANAGER:RegisterForEvent(ADDON_NAME, event, OnBuildChanged)
    end
    EVENT_MANAGER:AddFilterForEvent(ADDON_NAME, EVENT_INVENTORY_SINGLE_SLOT_UPDATE, REGISTER_FILTER_BAG_ID, BAG_WORN)

    local function OnSkillsChanged()
        skillsDirty = true
        QueueCapture("captureSkillChanges")
    end
    local skillEvents = {
        EVENT_SKILLS_FULL_UPDATE,
        EVENT_SKILL_LINE_ADDED,
        EVENT_SKILL_RANK_UPDATE,
        EVENT_SKILL_POINTS_CHANGED,
        EVENT_SKILL_RESPEC_RESULT,
        EVENT_ABILITY_PROGRESSION_RANK_UPDATE,
        EVENT_CRAFTED_ABILITY_LOCK_STATE_CHANGED,
        EVENT_CRAFTED_ABILITY_RESET,
        EVENT_SKILL_BUILD_SELECTION_UPDATED,
    }
    for _, event in ipairs(skillEvents) do
        EVENT_MANAGER:RegisterForEvent(ADDON_NAME, event, OnSkillsChanged)
    end
    if SKILLS_DATA_MANAGER then
        SKILLS_DATA_MANAGER:RegisterCallback("CraftedAbilityUpdated", OnSkillsChanged)
    end
    EVENT_MANAGER:RegisterForEvent(ADDON_NAME, EVENT_ATTRIBUTE_UPGRADE_UPDATED, function()
        QueueCapture("captureSkillChanges")
    end)

    local function OnKeybindingsChanged()
        keybindingsDirty = true
        QueueCapture("captureBindingChanges")
    end
    local bindingEvents = {
        EVENT_KEYBINDINGS_LOADED,
        EVENT_KEYBINDING_SET,
        EVENT_KEYBINDING_CLEARED,
        EVENT_INPUT_LANGUAGE_CHANGED,
    }
    for _, event in ipairs(bindingEvents) do
        EVENT_MANAGER:RegisterForEvent(ADDON_NAME, event, OnKeybindingsChanged)
    end

    local function OnPlayerProgress(_, unitTag)
        if unitTag == PLAYER then QueueCapture("captureSkillChanges") end
    end
    EVENT_MANAGER:RegisterForEvent(ADDON_NAME, EVENT_LEVEL_UPDATE, OnPlayerProgress)
    EVENT_MANAGER:RegisterForEvent(ADDON_NAME, EVENT_CHAMPION_POINT_UPDATE, OnPlayerProgress)

    SLASH_COMMANDS["/geurtsguild"] = ExportGuildRoster

    -- ESO writes SavedVariables at its normal UI reload and logout boundaries.
    SLASH_COMMANDS["/geurtsbuild"] = function() ManualCapture(true) end
    RegisterSettings()
end

EVENT_MANAGER:RegisterForEvent(ADDON_NAME, EVENT_ADD_ON_LOADED, OnLoaded)
