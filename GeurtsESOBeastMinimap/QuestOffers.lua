local trace = GeurtsESOBeastLog.For("Minimap", "QuestOffers")
GeurtsESOBeastQuestOffers = {}
local questOffers = GeurtsESOBeastQuestOffers
local cachedMap, cachedRows

local function IsMapCoordinate(value)
    return type(value) == "number" and value >= 0 and value <= 1
end

local function IsRepeatable(library, questId)
    local repeatType = GetQuestRepeatableType and GetQuestRepeatableType(questId)
    if (repeatType == nil or repeatType < 0) and library.get_quest_repeat then
        repeatType = library:get_quest_repeat(questId)
    end
    return type(repeatType) == "number" and repeatType >= 0 and repeatType ~= QUEST_REPEAT_NOT_REPEATABLE
end

function questOffers.Invalidate()
    cachedMap, cachedRows = nil, nil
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
        cachedMap, cachedRows = mapId, rows
    end

    local questMapSettings = QuestMap and QuestMap.settings
    local hidden = questMapSettings and questMapSettings.hiddenQuests
    -- Quest Map also tracks completion and active aliases that a single native ID can miss.
    local completed, started = library.completed_quests, library.started_quests
    local available, positions = {}, {}
    for _, row in ipairs(cachedRows) do
        local id = row[index.quest_id]
        if type(id) == "number" and id > 0 and not (hidden and hidden[id])
            and not (completed and completed[id]) and not (started and started[id])
            and not HasQuest(id) and not HasCompletedQuest(id) then
            local name = GetQuestName(id)
            local x, y = row[index.local_x], row[index.local_y]
            local globalX, globalY = row[index.global_x], row[index.global_y]
            if IsMapCoordinate(globalX) and IsMapCoordinate(globalY) and LibGPS3 and LibGPS3.GlobalToLocal then
                local mapX, mapY = LibGPS3:GlobalToLocal(globalX, globalY)
                if mapX ~= nil and mapY ~= nil then x, y = mapX, mapY end
            end
            if name and name ~= "" and IsMapCoordinate(x) and IsMapCoordinate(y) then
                local key = string.format("%d:%.5f:%.5f", id, x, y)
                if not positions[key] then
                    positions[key] = true
                    available[#available + 1] = {
                        id = id, name = name, x = x, y = y, category = "questAvailable", exact = true,
                        repeatable = IsRepeatable(library, id),
                    }
                end
            end
        end
    end
    return available
end
