local performance = GeurtsESOBeast.performance
local trace = GeurtsESOBeast.log.For("Performance", "DungeonBenchmark")
local NAME = "GeurtsESOBeastDungeonBenchmark"
local MAX_FRAME_BIN = 1000

local benchmark = {}
performance.dungeonBenchmark = benchmark

local run, dungeonZones
local activityTypes = { LFG_ACTIVITY_DUNGEON, LFG_ACTIVITY_MASTER_DUNGEON }

local function PlayerDungeon()
    local index = GetUnitZoneIndex("player")
    if not index or index <= 0 then return end
    local zone = GetZoneId(index)
    if not zone or zone <= 0 then return end
    if not IsUnitInDungeon("player") then return zone end
    if not dungeonZones then
        dungeonZones = {}
        for _, kind in ipairs(activityTypes) do
            for i = 1, GetNumActivitiesByType(kind) do
                local id = GetActivityIdByTypeAndIndex(kind, i)
                local activityZone = GetActivityZoneId(id)
                if activityZone and activityZone > 0 then dungeonZones[activityZone] = true end
            end
        end
    end
    local activityId = GetCurrentLFGActivityId()
    if activityId and activityId > 0 and GetActivityZoneId(activityId) == zone then
        local kind = GetActivityType(activityId)
        if kind == LFG_ACTIVITY_DUNGEON or kind == LFG_ACTIVITY_MASTER_DUNGEON then
            return zone, GetZoneNameByIndex(index), activityId, kind
        end
    end
    if dungeonZones[zone] then
        return zone, GetZoneNameByIndex(index), nil, IsGroupUsingVeteranDifficulty()
            and LFG_ACTIVITY_MASTER_DUNGEON or LFG_ACTIVITY_DUNGEON
    end
    return zone
end

local function Percentile(sample, fraction)
    local goal = math.ceil(sample.frames * fraction)
    local count = 0
    for milliseconds = 1, MAX_FRAME_BIN do
        count = count + (sample.bins[milliseconds] or 0)
        if count >= goal then return milliseconds end
    end
end

local function Finish(reason)
    local sample = run
    if not sample then return end
    run = nil
    EVENT_MANAGER:UnregisterForEvent(NAME, EVENT_PLAYER_ACTIVATED)
    EVENT_MANAGER:UnregisterForEvent(NAME, EVENT_PLAYER_DEACTIVATED)
    EVENT_MANAGER:UnregisterForEvent(NAME, EVENT_ZONE_CHANGED)
    EVENT_MANAGER:UnregisterForEvent(NAME, EVENT_ACTIVITY_FINDER_ACTIVITY_COMPLETE)
    EVENT_MANAGER:UnregisterForEvent(NAME, EVENT_GAME_FOCUS_CHANGED)
    performance.SetDungeonMeters(false)

    local result
    if sample.started then
        if IsPlayerActivated() then
            sample.changed = sample.changed or not sample.matchesSettings(sample.settings)
        end
        result = {
            name = sample.name, zoneId = sample.zone, veteran = sample.veteran, reason = reason,
            groupSize = sample.groupSize, groupChanged = sample.groupChanged == true,
            snapshot = sample.settings, clientVersion = sample.clientVersion,
            restartPending = sample.restartPending, focusLost = sample.focusLost == true,
            preset = sample.preset,
            duration = math.max(0, GetGameTimeMilliseconds() - sample.started) / 1000,
            measured = sample.totalMs / 1000, frames = sample.frames,
            hitches = sample.hitches, longest = sample.longest,
            settings = sample.settingsText, settingsChanged = sample.changed == true,
        }
        if sample.frames > 0 then
            result.fps = sample.frames * 1000 / sample.totalMs
            result.p95 = Percentile(sample, 0.95)
            result.p99 = Percentile(sample, 0.99)
        end
        if sample.pingCount > 0 then
            result.ping = sample.pingSum / sample.pingCount
            result.peakPing = sample.pingPeak
        end
    end
    trace.Event("finished", "reason", reason, "frames", result and result.frames or 0,
        "zone-id", sample.zone or 0, "settings-changed", result and result.settingsChanged or false)
    sample.onResult(result)
end

local function CheckZone()
    if not run or not IsPlayerActivated() then return end
    local zone, name, activity, kind = PlayerDungeon()
    if not zone then return end
    if run.started then
        if zone ~= run.zone or not name then
            Finish("left")
        elseif activity and (not run.activity or activity == run.activity) and IsCurrentLFGActivityComplete() then
            Finish("complete")
        else
            run.activity = run.activity or activity
            run.playable = true
        end
        return
    end
    if not name or (activity and IsCurrentLFGActivityComplete()) then return end

    run.zone, run.name, run.activity = zone, name, activity
    run.veteran = kind == LFG_ACTIVITY_MASTER_DUNGEON
    run.groupSize = math.max(1, GetGroupSize())
    run.clientVersion = GetESOVersionString()
    run.started = GetGameTimeMilliseconds()
    run.settings, run.settingsText, run.preset, run.restartPending = run.captureSettings()
    run.playable = true
    trace.Event("entered", "zone-id", zone, "activity-id", activity or 0, "veteran", run.veteran)
end

function benchmark:Arm(captureSettings, matchesSettings, onResult)
    if run then return end
    run = {
        captureSettings = captureSettings, matchesSettings = matchesSettings, onResult = onResult,
        bins = {}, frames = 0, totalMs = 0, hitches = 0, longest = 0,
        pingCount = 0, pingSum = 0, pingPeak = 0, nextSettings = 0, focused = true,
    }
    EVENT_MANAGER:RegisterForEvent(NAME, EVENT_PLAYER_ACTIVATED, CheckZone)
    EVENT_MANAGER:RegisterForEvent(NAME, EVENT_ZONE_CHANGED, CheckZone)
    EVENT_MANAGER:RegisterForEvent(NAME, EVENT_PLAYER_DEACTIVATED, function()
        run.playable = false
        run.skipFrame = true
    end)
    EVENT_MANAGER:RegisterForEvent(NAME, EVENT_GAME_FOCUS_CHANGED, function(_, hasFocus)
        run.focused = hasFocus
        if run.started and not hasFocus then
            run.focusLost = true
            run.skipFrame = true
        end
    end)
    EVENT_MANAGER:RegisterForEvent(NAME, EVENT_ACTIVITY_FINDER_ACTIVITY_COMPLETE, function()
        if not run.started or not run.playable then return end
        local zone, name, activity = PlayerDungeon()
        local current = GetCurrentLFGActivityId()
        local matches = not current or current <= 0 or (activity and (not run.activity or activity == run.activity))
        if zone == run.zone and name and matches then
            Finish("complete")
        end
    end)
    trace.Event("armed")
    performance.SetDungeonMeters(true)
    CheckZone()
end

function benchmark:Stop()
    if run then Finish(run.started and "manual" or "canceled") end
end

function benchmark:Status()
    if not run then return end
    if not run.started then return "Dungeon Benchmark · waiting for a group dungeon", false end
    return "Dungeon Benchmark · " .. run.name, true
end

function benchmark:Sample(now, frameMs)
    local sample = run
    if not sample or not sample.playable or not sample.focused
        or frameMs <= 0 or frameMs == math.huge or frameMs ~= frameMs then return end
    local scene = SCENE_MANAGER:GetCurrentSceneName()
    if scene ~= "hud" and scene ~= "hudui" then return end
    if sample.skipFrame then
        sample.skipFrame = false
        return
    end
    local bin = math.min(MAX_FRAME_BIN, math.ceil(frameMs))
    sample.bins[bin] = (sample.bins[bin] or 0) + 1
    sample.frames = sample.frames + 1
    sample.totalMs = sample.totalMs + frameMs
    sample.longest = math.max(sample.longest, frameMs)
    if frameMs > 50 then sample.hitches = sample.hitches + 1 end
    if now >= sample.nextSettings then
        sample.nextSettings = now + 2000
        sample.changed = sample.changed or not sample.matchesSettings(sample.settings)
        sample.groupChanged = sample.groupChanged or sample.groupSize ~= math.max(1, GetGroupSize())
    end
end

function benchmark:SampleLatency(ping)
    if not run or not run.playable or not run.focused or ping <= 0 then return end
    local scene = SCENE_MANAGER:GetCurrentSceneName()
    if scene ~= "hud" and scene ~= "hudui" then return end
    run.pingCount = run.pingCount + 1
    run.pingSum = run.pingSum + ping
    run.pingPeak = math.max(run.pingPeak, ping)
end
