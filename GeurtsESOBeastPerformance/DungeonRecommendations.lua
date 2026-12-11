local performance = GeurtsESOBeast.performance
local tuning = performance.tuning
local MAX_RUNS = 40
local MIN_SECONDS = 30
local TARGETS = { 30, 60, 90, 120, 144 }

local candidates = {
    { "SHADOWS" }, { "SCREENSPACE_WATER_REFLECTION_QUALITY" }, { "PLANAR_WATER_REFLECTION_QUALITY" },
    { "AMBIENT_OCCLUSION_TYPE" }, { "VIEW_DISTANCE", 0.25 }, { "PFX_GLOBAL_MAXIMUM", 256 },
    { "CLUTTER_2D_QUALITY" }, { "PFX_SUPPRESS_DISTANCE", 10 }, { "DEPTH_OF_FIELD_MODE" },
    { "GOD_RAYS" }, { "DISTORTION" }, { "BLOOM" }, { "SUB_SAMPLING" },
}

local function SameSettings(first, second)
    for key, value in pairs(first) do
        if not tuning.Equivalent(value, second[key]) then return false end
    end
    for key in pairs(second) do
        if first[key] == nil then return false end
    end
    return true
end

local function AddRun(history, result)
    table.insert(history, 1, result)
    if #history > MAX_RUNS then table.remove(history, #history) end
end

local function IsQualified(run)
    return type(run) == "table" and type(run.zoneId) == "number" and type(run.snapshot) == "table"
        and (run.reason == "complete" or run.reason == "manual")
        and type(run.fps) == "number" and type(run.p95) == "number" and type(run.p99) == "number"
        and type(run.measured) == "number" and run.measured >= MIN_SECONDS
        and not run.settingsChanged and not run.groupChanged and not run.restartPending
end

local function IsComparable(reference, other)
    if not IsQualified(reference) or not IsQualified(other) then return false end
    if reference.zoneId ~= other.zoneId or reference.veteran ~= other.veteran
        or reference.groupSize ~= other.groupSize or reference.reason ~= other.reason
        or reference.clientVersion ~= other.clientVersion then
        return false
    end
    -- Manually ended runs should cover similar portions of the dungeon.
    return reference.reason ~= "manual"
        or math.min(reference.measured, other.measured) / math.max(reference.measured, other.measured) >= 0.75
end

local function References(history, latest)
    if latest.baseline then return nil, nil end
    local baseline, previous
    local older = false
    for _, other in ipairs(history) do
        if other == latest then
            older = true
        elseif older and IsComparable(latest, other) then
            previous = previous or other
            baseline = other
            if other.baseline then break end
        end
    end
    return baseline, previous
end

local function EffectiveLowerValue(setting, value, step)
    local numeric = tonumber(value)
    if not numeric or not tuning.IsEditable(setting) then return nil end
    if step then
        local floor = setting.data.minValue
        local target = math.max(floor, numeric - step)
        if target < numeric and not tuning.Equivalent(target, numeric) then
            return string.format(setting.data.valueFormat, target)
        end
        return nil
    end
    local choices = setting.config.tiers or tuning.GetChoices(setting)
    for index = 2, #choices do
        if choices[index] == numeric then return tostring(choices[index - 1]) end
    end
end

local function PreviousSettingChange(latest, previous)
    local changed
    for key, value in pairs(latest.snapshot) do
        if not tuning.Equivalent(value, previous.snapshot[key]) then
            if changed then return end
            changed = key
        end
    end
    for key in pairs(previous.snapshot) do
        if latest.snapshot[key] == nil then return end
    end
    return changed
end

local function Tried(history, latest, key, target)
    for _, other in ipairs(history) do
        if other ~= latest and IsComparable(latest, other) and tuning.Equivalent(other.snapshot[key], target) then
            local trial = {}
            for setting, value in pairs(latest.snapshot) do
                trial[setting] = setting == key and target or value
            end
            if SameSettings(trial, other.snapshot) then return true end
        end
    end
    return false
end

local function Recommend(history, latest, settings, targetFps)
    if not IsQualified(latest) then
        return nil, "Recommendations need at least 30 seconds of gameplay with a stable group and applied settings."
    end
    local budget = 1000 / targetFps
    if latest.fps >= targetFps * 0.95 and latest.p95 <= budget + 1 then
        return nil, string.format("This run met the %d FPS target. Keep these settings or repeat the run to confirm.", targetFps)
    end

    local _, previous = References(history, latest)
    local lastChange = previous and PreviousSettingChange(latest, previous)
    local settingsByKey = {}
    for _, setting in ipairs(settings) do settingsByKey[setting.key] = setting end

    local limit = tonumber(latest.snapshot.foregroundFps)
    local cap = settingsByKey.foregroundFps
    if cap and limit and limit > 0 and 1 / limit < targetFps - 0.5 then
        local nextCap = tuning.GetInputValue(cap, tostring(targetFps))
        if not Tried(history, latest, cap.key, nextCap) then
            return {setting = cap, target = nextCap}, "The foreground FPS limit is below your target. Test the target cap first."
        end
    end

    for _, candidate in ipairs(candidates) do
        local key = "GRAPHICS_SETTING_" .. candidate[1]
        local setting = settingsByKey[key]
        if setting and lastChange == key then
            local oldValue = previous.snapshot[key]
            local earlierLowerValue = EffectiveLowerValue(setting, oldValue, candidate[2])
            if earlierLowerValue and tuning.Equivalent(earlierLowerValue, latest.snapshot[key])
                and latest.p95 >= previous.p95 and latest.fps < previous.fps * 1.05 then
                return {setting = setting, target = oldValue},
                    "The previous reduction did not improve p95 or raise average FPS by 5%. Restore that detail before testing another setting."
            end
        end
    end

    for _, candidate in ipairs(candidates) do
        local key = "GRAPHICS_SETTING_" .. candidate[1]
        local setting = settingsByKey[key]
        local target = setting and EffectiveLowerValue(setting, latest.snapshot[key], candidate[2])
        if target and not Tried(history, latest, key, target) then
            return {setting = setting, target = target},
                string.format("The run missed the %d FPS target. Test one video change on another run of the same dungeon.", targetFps)
        end
    end
    return nil, "The remaining video settings have reached their lower values or already been tested from this setup."
end

local function Target(value, advance)
    for index, fps in ipairs(TARGETS) do
        if value == fps then return TARGETS[(index + (advance and 0 or -1)) % #TARGETS + 1] end
    end
    return 60
end

performance.dungeonRecommendations = {
    AddRun = AddRun, References = References, Recommend = Recommend, Target = Target, SameSettings = SameSettings,
    IsQualified = IsQualified,
}
