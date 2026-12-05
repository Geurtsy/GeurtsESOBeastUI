local trace = GeurtsESOBeastLog.For("Minimap", "QuestOffers")
GeurtsESOBeastQuestOffers = {}
local questOffers = GeurtsESOBeastQuestOffers
local cachedMap, cachedRows, cachedRepeatTypes

local function IsMapCoordinate(value)
    return type(value) == "number" and value >= 0 and value <= 1
end

local function ReadRepeatType(library, questId)
    local repeatType = GetQuestRepeatableType and GetQuestRepeatableType(questId)
    if (type(repeatType) ~= "number" or repeatType < 0) and library.get_quest_repeat then
        repeatType = library:get_quest_repeat(questId)
    end
    return type(repeatType) == "number" and repeatType or -1
end

local function ReadOfferDetails(library, hidden, id)
    local completed, started = library.completed_quests, library.started_quests
    -- Quest Map tracks active aliases that a single native ID can miss.
    if (hidden and hidden[id]) or (started and started[id]) or HasQuest(id) then return false end

    local repeatType = cachedRepeatTypes[id]
    if repeatType == nil then
        repeatType = ReadRepeatType(library, id)
        if repeatType >= 0 then cachedRepeatTypes[id] = repeatType end
    end
    -- A previous completion does not block an unrestricted repeat.
    if repeatType ~= QUEST_REPEAT_REPEATABLE and ((completed and completed[id]) or HasCompletedQuest(id)) then
        return false
    end
    local name = GetQuestName(id)
    if not name or name == "" then return false end
    return {name = name, repeatable = repeatType >= 0 and repeatType ~= QUEST_REPEAT_NOT_REPEATABLE}
end

function questOffers.Invalidate()
    cachedMap, cachedRows, cachedRepeatTypes = nil, nil, nil
end

function questOffers.Read(mapId)
    local library = LibQuestData
    local index = library and library.quest_map_pin_index
    if not index or not library.get_quest_list then return {} end

    if not cachedRows or cachedMap ~= mapId then
        trace.Sample("read-offers", mapId)
        -- Quest Map keys its quest-giver data by the first tile's path relative to /maps/.
        local tile = GetMapTileTextureForMapId(mapId, 1)
        if not tile or tile == "" then return {} end
        local texture = tile:lower():gsub("^.*/maps/", ""):gsub("%.dds$", "")
        local success, rows = pcall(library.get_quest_list, library, texture)
        trace.Sample("read-offers-result", "success", success and type(rows) == "table")
        if not success or type(rows) ~= "table" then return {} end
        cachedMap, cachedRows, cachedRepeatTypes = mapId, rows, {}
    end

    local questMapSettings = QuestMap and QuestMap.settings
    local hidden = questMapSettings and questMapSettings.hiddenQuests
    local available, positions, detailsById = {}, {}, {}
    for _, row in ipairs(cachedRows) do
        local id = row[index.quest_id]
        local details
        if type(id) == "number" and id > 0 then
            details = detailsById[id]
            if details == nil then
                details = ReadOfferDetails(library, hidden, id)
                detailsById[id] = details
            end
        end
        if details then
            local x, y = row[index.local_x], row[index.local_y]
            local globalX, globalY = row[index.global_x], row[index.global_y]
            if IsMapCoordinate(globalX) and IsMapCoordinate(globalY) and LibGPS3 and LibGPS3.GlobalToLocal then
                local mapX, mapY = LibGPS3:GlobalToLocal(globalX, globalY)
                if mapX ~= nil and mapY ~= nil then x, y = mapX, mapY end
            end
            if IsMapCoordinate(x) and IsMapCoordinate(y) then
                local key = string.format("%d:%.5f:%.5f", id, x, y)
                if not positions[key] then
                    positions[key] = true
                    available[#available + 1] = {
                        id = id, name = details.name, x = x, y = y, category = "questAvailable", exact = true,
                        repeatable = details.repeatable,
                    }
                end
            end
        end
    end
    return available
end
