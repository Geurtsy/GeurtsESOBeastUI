GeurtsWoodlandQuestTravel = {}
local travel = GeurtsWoodlandQuestTravel

local LOOKUP_TIMEOUT_MS, LOOKUP_INTERVAL_MS = 3000, 100
local pending

local function Alert(message)
    ZO_Alert(UI_ALERT_CATEGORY_ERROR, SOUNDS.NEGATIVE_CLICK, message)
end

local function IsMapPoint(x, y)
    return type(x) == "number" and type(y) == "number" and x >= 0 and x <= 1 and y >= 0 and y <= 1
end

local function ReadObjectivePoint(questIndex)
    local breadcrumbs = WORLD_MAP_QUEST_BREADCRUMBS
    local steps = breadcrumbs and breadcrumbs:GetSteps(questIndex)
    local bestStep, bestCondition, x, y
    for stepIndex, conditions in pairs(steps or {}) do
        for conditionIndex, point in pairs(conditions) do
            if point.insideCurrentMapWorld and not point.isBreadcrumb
                and point.symbolicState ~= QUEST_PIN_STATE_IS_SYMBOLIC_POSITION and IsMapPoint(point.xLoc, point.yLoc)
                and (not bestStep or stepIndex < bestStep or (stepIndex == bestStep and conditionIndex < bestCondition)) then
                bestStep, bestCondition, x, y = stepIndex, conditionIndex, point.xLoc, point.yLoc
            end
        end
    end
    if bestStep then return x, y end

    local _, _, zoneIndex, poiIndex = GetJournalQuestLocationInfo(questIndex)
    if zoneIndex and zoneIndex > 0 and poiIndex and poiIndex > 0 then
        local poiX, poiY, _, _, shown = GetPOIMapInfo(zoneIndex, poiIndex)
        if shown and IsMapPoint(poiX, poiY) then return poiX, poiY end
    end
end

local function ReadMapBounds(mapId)
    local x, y, width, height = GetUniversallyNormalizedMapInfo(mapId)
    if width and height and width > 0 and height > 0 then return x, y, width, height end
end

local function FindNearestWayshrine(mapId, x, y)
    local left, top, width, height = ReadMapBounds(mapId)
    local worldX, worldY
    if left then worldX, worldY = left + x * width, top + y * height end
    local originalFloor = GetMapFloorInfo()
    local closest, name, distance
    local visited = {}

    -- Enclosing maps provide wayshrines for objectives inside dungeons and towns.
    for _ = 1, 4 do
        local currentMapId = GetCurrentMapId()
        if visited[currentMapId] then break end
        visited[currentMapId] = true
        left, top, width, height = ReadMapBounds(currentMapId)
        if currentMapId == mapId or (worldX and left) then
            if not worldX then
                width, height = GetMapNumTiles()
                width, height = math.max(1, width or 1), math.max(1, height or 1)
            end
            for node = 1, GetNumFastTravelNodes() do
                local known, nodeName, nodeX, nodeY, _, _, poiType, shown, locked = GetFastTravelNodeInfo(node)
                if known and nodeName and not locked and shown and poiType == POI_TYPE_WAYSHRINE
                    and IsMapPoint(nodeX, nodeY) and not GetFastTravelNodeOutboundOnlyInfo(node) then
                    local dx, dy
                    if worldX then
                        dx, dy = left + nodeX * width - worldX, top + nodeY * height - worldY
                    else
                        dx, dy = (nodeX - x) * width, (nodeY - y) * height
                    end
                    local squared = dx * dx + dy * dy
                    if not distance or squared < distance or (squared == distance and node < closest) then
                        closest, name, distance = node, nodeName, squared
                    end
                end
            end
        end
        if not worldX or GetMapType() == MAPTYPE_WORLD or MapZoomOut() ~= SET_MAP_RESULT_MAP_CHANGED then break end
    end
    -- Restore the map before any callbacks or travel dialogs can observe the temporary map reads.
    if GetCurrentMapId() ~= mapId and SetMapToMapId(mapId) == SET_MAP_RESULT_FAILED then
        CALLBACK_MANAGER:FireCallbacks("OnWorldMapChanged")
        return
    end
    if originalFloor and originalFloor > 0 and GetMapFloorInfo() ~= originalFloor then SetMapFloor(originalFloor) end
    return closest, name
end

local function CanTravel()
    return IsPlayerActivated() and not IsUnitDead("player") and not IsUnitInCombat("player")
        and (ZO_Map_GetFastTravelNode() or (not IsInCampaign() and CanLeaveCurrentLocationViaTeleport()))
end

local function ConfirmTravel(node, name, questName)
    if not CanTravel() then
        Alert("You cannot travel to a wayshrine right now.")
        return
    end
    local origin = ZO_Map_GetFastTravelNode()
    if origin == node then
        ZO_Alert(UI_ALERT_CATEGORY_ALERT, nil, "You are already at the closest wayshrine.")
        return
    end
    if not origin then
        local _, cooldown = GetRecallCooldown()
        if cooldown > 0 then
            Alert(zo_strformat(SI_FAST_TRAVEL_RECALL_COOLDOWN, name,
                ZO_FormatTimeMilliseconds(cooldown, TIME_FORMAT_STYLE_DESCRIPTIVE, TIME_FORMAT_PRECISION_SECONDS)))
            return
        end
    end
    ZO_Dialogs_ShowPlatformDialog(origin and "FAST_TRAVEL_CONFIRM" or "RECALL_CONFIRM",
        {nodeIndex = node, geurtsQuestName = questName}, {mainTextParams = {name}})
end

local function ResolveDestination(request)
    if pending ~= request then return end
    local ping = ZO_WorldMap_GetQuestPingData()
    local mapShowing = ZO_WorldMap_IsWorldMapShowing()
    if not IsPlayerActivated() or not IsValidQuestIndex(request.index) or GetJournalQuestId(request.index) ~= request.id
        or GetCurrentMapId() ~= request.mapId or not ping or ping.questIndex ~= request.index
        or (request.sawMap and not mapShowing) or ZO_Dialogs_IsShowingDialog() then
        pending = nil
        return
    end
    request.sawMap = mapShowing
    local expired = GetFrameTimeMilliseconds() >= request.deadline
    local breadcrumbs = WORLD_MAP_QUEST_BREADCRUMBS
    if not expired and (not mapShowing or (breadcrumbs and breadcrumbs:DoesQuestHavePendingTasks(request.index))) then
        zo_callLater(function() ResolveDestination(request) end, LOOKUP_INTERVAL_MS)
        return
    end

    pending = nil
    if not mapShowing or not WORLD_MAP_MANAGER:IsMapChangingAllowed() then return end
    local x, y = ReadObjectivePoint(request.index)
    if not x then
        Alert("ESO has no map location for the current quest objective.")
        return
    end
    local node, name = FindNearestWayshrine(request.mapId, x, y)
    if node then
        ConfirmTravel(node, name, GetJournalQuestInfo(request.index))
    else
        Alert("No unlocked wayshrine was found near that objective.")
    end
end

function travel.Open(questIndex, questId)
    if ZO_Dialogs_IsShowingDialog() then return end
    if not CanTravel() or not WORLD_MAP_MANAGER:IsMapChangingAllowed() then
        Alert("You cannot travel to a wayshrine right now.")
        return
    end
    pending = nil
    ZO_WorldMap_ShowQuestOnMap(questIndex)
    local ping = ZO_WorldMap_GetQuestPingData()
    if not ping or ping.questIndex ~= questIndex then return end
    local request = {
        index = questIndex, id = questId, mapId = GetCurrentMapId(),
        deadline = GetFrameTimeMilliseconds() + LOOKUP_TIMEOUT_MS,
    }
    pending = request
    zo_callLater(function() ResolveDestination(request) end, LOOKUP_INTERVAL_MS)
end
