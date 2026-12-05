-- Each package carries this file so the add-ons can run independently.
if GeurtsESOBeastLog then return end

local log = {}
GeurtsESOBeastLog = log

local capacity = 500
local histories = {}
local mirror

function log.Attach(addon, savedVariable)
    local history = _G[savedVariable]
    if type(history) ~= "table" or history.capacity ~= capacity or type(history.entries) ~= "table"
        or type(history.next) ~= "number" or history.next % 1 ~= 0 or history.next < 1 or history.next > capacity then
        history = {capacity = capacity, next = 1, entries = {}}
        _G[savedVariable] = history
    end
    histories[addon] = history

    if not mirror and LibDebugLogger and LibDebugLogger.Create then
        mirror = LibDebugLogger:Create("ESOBeast")
        if mirror.SetMinLevelOverride then mirror:SetMinLevelOverride(LibDebugLogger.LOG_LEVEL_DEBUG) end
        if mirror.SetLogTracesOverride then mirror:SetLogTracesOverride(false) end
    end
end

function log.For(addon, feature)
    local logger, lastSample = {}, {}
    local prefix = addon .. "/" .. feature

    function logger.Event(event, ...)
        local history = histories[addon]
        if not history then return end
        local parts = {prefix, event}
        for index = 1, select("#", ...) do
            local value = select(index, ...)
            local kind = type(value)
            if kind == "boolean" or kind == "number" or kind == "string" then
                parts[#parts + 1] = tostring(value)
            end
        end
        local message = table.concat(parts, " ")
        history.entries[history.next] = {
            time = GetTimeStamp(),
            elapsed = GetGameTimeMilliseconds(),
            message = message,
        }
        history.next = history.next % capacity + 1
        -- LibDebugLogger reserves the Verbose level for its own explicit whitelist.
        if mirror then mirror:Debug("[verbose] %s", message) end
    end

    function logger.Sample(event, ...)
        local now = GetFrameTimeMilliseconds()
        if lastSample[event] and now - lastSample[event] < 30000 then return end
        lastSample[event] = now
        logger.Event(event, ...)
    end

    return logger
end

SLASH_COMMANDS["/esobeastlog"] = function()
    local recent = {}
    for _, history in pairs(histories) do
        for _, entry in pairs(history.entries) do
            if type(entry) == "table" and type(entry.time) == "number" and type(entry.elapsed) == "number"
                and type(entry.message) == "string" then
                recent[#recent + 1] = entry
            end
        end
    end
    table.sort(recent, function(left, right)
        if left.time ~= right.time then return left.time > right.time end
        return left.elapsed > right.elapsed
    end)
    for index = math.min(12, #recent), 1, -1 do d(recent[index].message) end
end
