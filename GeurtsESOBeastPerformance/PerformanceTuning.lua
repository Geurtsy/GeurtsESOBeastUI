local performance = GeurtsESOBeast.performance
local FPS_CVAR = "MinFrameTime.2"
local FPS_MIN, FPS_MAX = 30, 500

-- The order and tier definitions also drive the dungeon recommendations.
local videoSettings = {
    { "VSYNC" }, { "RENDERTHREAD" }, { "USE_BACKGROUND_FPS_LIMIT" }, { "BACKGROUND_FPS_LIMIT" },
    { "MIP_LOAD_SKIP_LEVELS" },
    { "SUB_SAMPLING", tiers = { SUB_SAMPLING_MODE_LOW, SUB_SAMPLING_MODE_MEDIUM, SUB_SAMPLING_MODE_NORMAL } },
    { "SHADOWS" }, { "SCREENSPACE_WATER_REFLECTION_QUALITY" }, { "PLANAR_WATER_REFLECTION_QUALITY" },
    { "AMBIENT_OCCLUSION_TYPE", tiers = { AMBIENT_OCCLUSION_TYPE_NONE, AMBIENT_OCCLUSION_TYPE_SSAO,
        AMBIENT_OCCLUSION_TYPE_HBAO, AMBIENT_OCCLUSION_TYPE_LSAO, AMBIENT_OCCLUSION_TYPE_SSGI } },
    { "VIEW_DISTANCE" }, { "PFX_GLOBAL_MAXIMUM" }, { "PFX_SUPPRESS_DISTANCE" },
    { "CLUTTER_2D_QUALITY" }, { "DEPTH_OF_FIELD_MODE" }, { "BLOOM" }, { "DISTORTION" }, { "GOD_RAYS" },
    { "OCCLUSION_CULLING_ENABLED" }, { "SHOW_ADDITIONAL_ALLY_EFFECTS" },
}

local fpsInfo = {
    description = "Limits the frames ESO draws while the window is focused. ESO stores this as seconds per frame in MinFrameTime.2.",
    performance = "A lower cap can reduce CPU and GPU work, heat, and power use when ESO reaches it. A higher cap allows smoother motion if the system can keep up. VSync or an external limiter can impose a lower ceiling.",
    values = "Enter a cap from 30 to 500 FPS, or choose Uncapped. If ESO restricts in-game access, close the game and check SET MinFrameTime.2 in UserSettings.txt.",
}
local foregroundLimit = { key = "foregroundFps", fps = true, cvar = FPS_CVAR, name = "Foreground FPS limit", info = fpsInfo }

local function Read(setting)
    if setting.cvar then
        local ok, value = pcall(GetCVar, setting.cvar)
        return ok and tonumber(value) and tostring(value) or nil
    end
    return GetSetting(SETTING_TYPE_GRAPHICS, setting.id)
end

local function Equivalent(left, right)
    if left == right then return true end
    local a, b = tonumber(left), tonumber(right)
    -- ESO can round values to engine float precision on readback.
    return a ~= nil and b ~= nil and math.abs(a - b) <= 0.0000001 * math.max(math.abs(a), math.abs(b), 0.1)
end

local function IsAvailable(setting)
    if setting.cvar then return not IsConsoleUI() end
    local exists = setting.data.exists
    if type(exists) == "function" then return exists() end
    return exists ~= false
end

local function IsEditable(setting)
    if setting.fileOnly then return false end
    if not IsAvailable(setting) then return false end
    if setting.suffix == "SUB_SAMPLING" then
        local aa = tonumber(GetSetting(SETTING_TYPE_GRAPHICS, GRAPHICS_SETTING_ANTIALIASING_TYPE))
        local fsrEnabled = ShouldShowFSRSetting()
            and tonumber(GetSetting(SETTING_TYPE_GRAPHICS, GRAPHICS_SETTING_FSR_MODE)) ~= FSR_MODE_OFF
        return aa ~= ANTIALIASING_TYPE_DLSS and not fsrEnabled,
            "SubSampling is controlled by DLSS or FSR. Choose your upscaler in ESO's Video settings."
    end
    return true
end

local function ValidValues(setting)
    local valid = setting.data.valid
    if type(valid) == "function" then return valid() end
    return valid
end

local function IsValid(setting, value)
    local number = tonumber(value)
    if not number or math.abs(number) == math.huge or number ~= number then return false end
    if setting.fps then return true end
    if setting.data.controlType == OPTIONS_CHECKBOX then return number == 0 or number == 1 end
    if setting.data.controlType == OPTIONS_SLIDER then
        return number >= setting.data.minValue and number <= setting.data.maxValue
    end
    for _, choice in ipairs(ValidValues(setting)) do
        if choice == number then return true end
    end
    return false
end

local function SliderDisplayValue(data, value)
    if data.showValueMin and data.showValueMax then
        local fraction = (value - data.minValue) / (data.maxValue - data.minValue)
        return math.floor(data.showValueMin + fraction * (data.showValueMax - data.showValueMin) + 0.5)
    end
    return value
end

local function FormatValue(setting, value)
    if setting.fileOnly then return value or "Read in UserSettings.txt" end
    local number = tonumber(value)
    if not number then return "Unavailable" end
    if setting.fps then
        if number <= 0 then return "Uncapped" end
        return string.format("%d FPS", math.floor(1 / number + 0.5))
    end
    if setting.data.controlType == OPTIONS_CHECKBOX then
        return GetString(number == 1 and SI_CHECK_BUTTON_ON or SI_CHECK_BUTTON_OFF)
    end
    if setting.data.controlType == OPTIONS_SLIDER then
        local label = setting.suffix == "BACKGROUND_FPS_LIMIT" and "%d FPS" or "%d"
        return string.format(label, SliderDisplayValue(setting.data, number))
    end
    return GetString(setting.data.valueStringPrefix, number)
end

local function GetInputValue(setting, text)
    local value = tonumber(text)
    if not value or value ~= value or math.abs(value) == math.huge then return nil end
    if setting.fps then
        if value < FPS_MIN or value > FPS_MAX or value % 1 ~= 0 then return nil end
        return string.format("%.8f", 1 / value)
    end
    if value % 1 ~= 0 then return nil end
    local data = setting.data
    if data.showValueMin and data.showValueMax then
        if value < data.showValueMin or value > data.showValueMax then return nil end
        local fraction = (value - data.showValueMin) / (data.showValueMax - data.showValueMin)
        value = data.minValue + fraction * (data.maxValue - data.minValue)
    end
    if IsValid(setting, value) then return string.format(data.valueFormat, value) end
end

local function GetInputRange(setting)
    if setting.fps then return string.format("%d–%d FPS", FPS_MIN, FPS_MAX) end
    return FormatValue(setting, setting.data.minValue) .. " to " .. FormatValue(setting, setting.data.maxValue)
end

local function CreateSettings(panelData)
    local settings = { foregroundLimit }
    local nativeSettings = panelData and panelData[SETTING_TYPE_GRAPHICS]
    if nativeSettings then
        for _, config in ipairs(videoSettings) do
            local suffix = config[1]
            local key = "GRAPHICS_SETTING_" .. suffix
            local id = _G[key]
            local data = nativeSettings[id]
            local info = performance.descriptions[key]
            if data and info then
                local setting = { key = key, id = id, suffix = suffix, data = data, info = info, config = config,
                    name = GetString(data.text) }
                if IsAvailable(setting) and tonumber(Read(setting)) then
                    settings[#settings + 1] = setting
                end
            end
        end
    end
    for _, setting in ipairs(performance.hiddenSettings) do settings[#settings + 1] = setting end
    return settings
end

local function GetChoices(setting)
    if setting.cvar or setting.data.controlType == OPTIONS_SLIDER then return nil end
    if setting.data.controlType == OPTIONS_CHECKBOX then return { 0, 1 } end
    return ValidValues(setting)
end

local function CanWrite()
    return IsPlayerActivated() and not IsUnitInCombat("player")
end

local function ProcessChanges(changes, restoring)
    if not CanWrite() then return nil, "Settings can be changed while your character is active and out of combat." end
    local results, pending, needsApply = {}, {}, false
    local function AddResult(change, status, actual)
        results[#results + 1] = { setting = change.setting, before = change.before, target = change.target,
            actual = actual, status = status }
    end
    for _, change in ipairs(changes) do
        local setting = change.setting
        local current = Read(setting)
        if current == nil or not IsEditable(setting) or not IsValid(setting, change.target) then
            AddResult(change, "Unavailable", current)
        elseif Equivalent(current, change.target) then
            AddResult(change, "Already set", current)
        elseif not Equivalent(current, change.before) then
            AddResult(change, "Changed outside Performance. Kept current value", current)
        else
            local ok
            if setting.fps then
                ok = pcall(SetCVar, FPS_CVAR, change.target)
            else
                ok = pcall(SetSetting, SETTING_TYPE_GRAPHICS, setting.id, change.target)
                needsApply = needsApply or (ok and setting.data.mustPushApply)
            end
            pending[#pending + 1] = { change = change, writeOK = ok }
        end
    end

    local applied = not needsApply or pcall(ApplySettings)
    local undo, remaining = {}, {}
    for _, entry in ipairs(pending) do
        local change = entry.change
        local setting = change.setting
        local actual = Read(setting)
        local status
        if not entry.writeOK or (not applied and setting.data and setting.data.mustPushApply) then
            status = setting.fps and "ESO rejected the write. See MinFrameTime.2 in UserSettings.txt"
                or "ESO reported an error"
        elseif not Equivalent(actual, change.target) then
            status = setting.fps and "ESO kept the previous value. See MinFrameTime.2 in UserSettings.txt"
                or "ESO did not confirm this value"
        elseif setting.data and setting.data.mustRestartToApply then
            status = "Saved. Restart ESO to take effect"
        else
            status = restoring and "Restored" or "Applied"
        end
        if actual and not Equivalent(actual, change.before) and not restoring then
            undo[setting.key] = { original = change.before, applied = actual }
        elseif restoring and not Equivalent(actual, change.target) then
            remaining[setting.key] = { original = change.target, applied = actual or change.before }
        end
        AddResult(change, status, actual)
    end
    if restoring then
        for _, result in ipairs(results) do
            if result.status == "Unavailable" then
                remaining[result.setting.key] = { original = result.target, applied = result.before }
            end
        end
    end
    return results, restoring and remaining or undo
end

performance.tuning = {
    Read = Read, Equivalent = Equivalent, IsEditable = IsEditable, FormatValue = FormatValue,
    GetChoices = GetChoices, GetInputValue = GetInputValue, GetInputRange = GetInputRange,
    CreateSettings = CreateSettings, ProcessChanges = ProcessChanges,
    GetForegroundLimit = function() return FormatValue(foregroundLimit, Read(foregroundLimit)) end,
}
