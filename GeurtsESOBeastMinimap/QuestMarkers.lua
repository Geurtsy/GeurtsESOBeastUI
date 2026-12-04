GeurtsESOBeastQuestMarkers = {}
local markers = GeurtsESOBeastQuestMarkers
local updateName = "GeurtsESOBeastQuestFloatingMarkers"
local assetRoot = "/GeurtsESOBeastMinimap/"
local floatingMarkerSize = 44
local compassMarkerSize = 32
local questFamilies = {
    {name = "QUEST_", assistedDrawLevel = 9, trackedDrawLevel = 15},
    {name = "QUEST_REPEATABLE_", assistedDrawLevel = 12, trackedDrawLevel = 18},
    {name = "QUEST_ZONE_STORY_", assistedDrawLevel = 13, trackedDrawLevel = 18},
}
local styles = {
    quest = {setting = "trackedQuestMarkerColor", color = {0.25, 1, 0.42, 1}, texture = "Green"},
    questTurnIn = {setting = "untrackedQuestMarkerColor", color = {1, 0.84, 0.20, 1}, texture = "Yellow"},
    questInProgress = {setting = "unfinishedQuestMarkerColor", color = {1, 0.27, 0.24, 1}, texture = "Red"},
}
for _, style in pairs(styles) do
    style.icon = assetRoot .. "QuestReticle" .. style.texture .. ".dds"
end
local floatingStyles, pending = {}, {}
local endingPinTypes = {}
local compassDrawLevels = {}
local scheduled = false
local compassStyled = false

function markers.Category(level, ending, pinType)
    if level == TRACKING_LEVEL_ASSISTED or level == TRACKING_LEVEL_TRACKED then return "quest" end
    if pinType and endingPinTypes[pinType] ~= nil then ending = endingPinTypes[pinType] end
    return ending and "questTurnIn" or "questInProgress"
end

function markers.Icon(category)
    return styles[category].icon
end

function markers.Color(category)
    local style = styles[category]
    local tracker = GeurtsWoodlandQuestTracker
    local color = tracker and tracker.settings and tracker.settings[style.setting]
    if color then return color.r, color.g, color.b, 1 end
    return unpack(style.color)
end

function markers.GetFocusedCompassDistance(quest)
    local compass = ZO_CompassContainer
    if not compass or not compass.GetCenterOveredPinInfo or quest.level ~= TRACKING_LEVEL_ASSISTED
        or not quest.pinType or not quest.stepIndex or not quest.conditionIndex then return end
    local pinType = GetQuestPinTypeForTrackingLevel(quest.pinType, quest.level)
    if not compassDrawLevels[pinType] or compass:GetNumCenterOveredPins() == 0 then return end

    local descriptions = quest.compassDescriptions
    if not descriptions then
        local function AddDescription(text)
            if text and text ~= "" then descriptions[text] = true end
        end

        descriptions = {}
        AddDescription(GetJournalQuestConditionInfo(quest.index, quest.stepIndex, quest.conditionIndex, false))
        AddDescription(GetJournalQuestConditionInfo(quest.index, quest.stepIndex, quest.conditionIndex, true))
        if endingPinTypes[pinType] then AddDescription(GetJournalQuestEnding(quest.index)) end
        quest.compassDescriptions = descriptions
    end

    -- Centered pins expose a type and description, without a quest or condition index.
    local distance
    for index = 1, compass:GetNumCenterOveredPins() do
        local description, candidateType, centimeters, _, _, suppressed = compass:GetCenterOveredPinInfo(index)
        if not suppressed and candidateType == pinType and descriptions[description]
            and type(centimeters) == "number" and centimeters >= 0 and centimeters < math.huge then
            if distance and distance ~= centimeters then return end
            distance = centimeters
        end
    end
    if distance then return distance / 100 end
end

local function RegisterQuestPinStyles()
    for _, family in ipairs(questFamilies) do
        for _, stage in ipairs({"CONDITION", "OPTIONAL_CONDITION", "ENDING"}) do
            for _, prefix in ipairs({"", "TRACKED_", "ASSISTED_"}) do
                local pinType = _G["MAP_PIN_TYPE_" .. prefix .. family.name .. stage]
                if pinType then
                    local ending = stage == "ENDING"
                    local level = prefix ~= "" and TRACKING_LEVEL_TRACKED or TRACKING_LEVEL_UNTRACKED
                    floatingStyles[pinType] = styles[markers.Category(level, ending)]
                    endingPinTypes[pinType] = ending
                    if prefix ~= "" then
                        compassDrawLevels[pinType] = prefix == "ASSISTED_"
                            and family.assistedDrawLevel or family.trackedDrawLevel
                    end
                end
            end
        end
    end
end

local function SetCompassPinStyle(compass, pinType, icon, layer, drawLevel)
    -- Use one texture for all variants, with constant scale and alpha at every distance.
    compass:SetPinInfo(pinType, compassMarkerSize, icon, icon, icon, icon, icon,
        true, false, COMPASS_PIN_NO_MAX_DISTANCE,
        1, 1, 0, 200,
        1, 1, 0, 85,
        "", "", "", layer, drawLevel)
end

local function ApplyCompassStyles()
    if compassStyled then return end
    local compass = ZO_CompassContainer
    if not compass or not compass.SetPinInfo then return end

    for pinType, drawLevel in pairs(compassDrawLevels) do
        SetCompassPinStyle(compass, pinType, styles.quest.icon, DL_TEXT, drawLevel)
    end
    if MAP_PIN_TYPE_PLAYER_WAYPOINT then
        SetCompassPinStyle(compass, MAP_PIN_TYPE_PLAYER_WAYPOINT,
            "/esoui/art/compass/Target_Blue_Square.dds", DL_OVERLAY, 129)
    end
    compassStyled = true
end

local function QueuePinStyles(pinType)
    if pinType then
        pending[pinType] = true
    else
        for key in pairs(floatingStyles) do pending[key] = true end
    end
    if scheduled then return end
    scheduled = true
    zo_callLater(function()
        scheduled = false
        if not IsPlayerActivated() then return end
        ApplyCompassStyles()
        local changes = pending
        pending = {}
        if not SetFloatingMarkerInfo then return end
        for key in pairs(changes) do
            local style = floatingStyles[key]
            SetFloatingMarkerInfo(key, floatingMarkerSize, style.icon, style.icon, false, false)
        end
    end, 75)
end

function markers.Initialize()
    RegisterQuestPinStyles()
    if SecurePostHook then
        if COMPASS and COMPASS.OnAreaAnimationStarted then
            SecurePostHook(COMPASS, "OnAreaAnimationStarted", function(_, timeline)
                if compassDrawLevels[timeline.pinType] and timeline.pin then
                    timeline.pin:SetTexture(styles.quest.icon)
                end
            end)
        end
        if SetFloatingMarkerInfo then
            SecurePostHook("SetFloatingMarkerInfo", function(pinType, size, objective, door)
                local style = floatingStyles[pinType]
                if style and (size ~= floatingMarkerSize or objective ~= style.icon or door ~= style.icon) then
                    QueuePinStyles(pinType)
                end
            end)
        end
    end
    EVENT_MANAGER:RegisterForEvent(updateName, EVENT_PLAYER_ACTIVATED, function() QueuePinStyles() end)
    QueuePinStyles()
end
