local sampleDistance = 1000 -- World coordinates are in centimeters.
local guideHeight = 200
local allowedPlayerOffset = 800
local renderDepth = 80 -- GUI render distance, independent of the distance to an objective.
local maxWorldCoordinate = 2147483647 -- The position conversion takes signed world-coordinate integers.
local canProject = GetUnitRawWorldPosition and GetNormalizedWorldPosition and WorldPositionToGuiRender3DPosition

GeurtsESOBeastWorldGuide = {}
local worldGuide = GeurtsESOBeastWorldGuide

local function IsFinite(value)
    return type(value) == "number" and value > -math.huge and value < math.huge
end

local function Round(value)
    return math.floor(value + 0.5)
end

function worldGuide.CreateProjector(playerX, playerY)
    if not canProject or not IsFinite(playerX) or not IsFinite(playerY) then return end

    local zoneId, worldX, worldY, worldZ = GetUnitRawWorldPosition("player")
    if not zoneId or zoneId <= 0 or not IsFinite(worldX) or not IsFinite(worldY) or not IsFinite(worldZ) then return end

    local originX, originY = GetNormalizedWorldPosition(zoneId, worldX, worldY, worldZ)
    local sampleXX, sampleXY = GetNormalizedWorldPosition(zoneId, worldX + sampleDistance, worldY, worldZ)
    local sampleZX, sampleZY = GetNormalizedWorldPosition(zoneId, worldX, worldY, worldZ + sampleDistance)
    if not IsFinite(originX) or not IsFinite(originY) or not IsFinite(sampleXX) or not IsFinite(sampleXY)
        or not IsFinite(sampleZX) or not IsFinite(sampleZY) then return end

    -- Invert the current map's horizontal axes, including maps rotated relative to the world.
    local axisXX, axisXY = sampleXX - originX, sampleXY - originY
    local axisZX, axisZY = sampleZX - originX, sampleZY - originY
    local determinant = axisXX * axisZY - axisXY * axisZX
    if not IsFinite(determinant) or math.abs(determinant) < 1e-12 then return end

    local function WorldOffset(mapX, mapY)
        local offsetX, offsetY = mapX - originX, mapY - originY
        return sampleDistance * (offsetX * axisZY - offsetY * axisZX) / determinant,
            sampleDistance * (axisXX * offsetY - axisXY * offsetX) / determinant
    end

    -- During map changes, the projection and the player map pin can briefly refer to different maps.
    local playerOffsetX, playerOffsetZ = WorldOffset(playerX, playerY)
    if playerOffsetX^2 + playerOffsetZ^2 > allowedPlayerOffset^2 then return end

    return function(target, maxDistance)
        if not target or not IsFinite(target.x) or not IsFinite(target.y) then return end
        local offsetX, offsetZ = WorldOffset(target.x, target.y)
        -- Map pins provide a horizontal position without altitude.
        local targetX, targetY, targetZ = worldX + offsetX, worldY + guideHeight, worldZ + offsetZ
        if not IsFinite(targetX) or not IsFinite(targetZ) or math.abs(targetX) > maxWorldCoordinate
            or math.abs(targetY) > maxWorldCoordinate or math.abs(targetZ) > maxWorldCoordinate then return end

        targetX, targetY, targetZ = Round(targetX), Round(targetY), Round(targetZ)
        local distance = math.sqrt((targetX - worldX)^2 + (targetZ - worldZ)^2) / 100
        if maxDistance and distance > maxDistance then return end
        local x, y, z = WorldPositionToGuiRender3DPosition(targetX, targetY, targetZ)
        if IsFinite(x) and IsFinite(y) and IsFinite(z) then
            return {x = x, y = y, z = z, distance = distance}
        end
    end
end

function worldGuide.CreateCameraReader(parent, name)
    if not canProject or not GUI_RENDER_3D_SPACE_SYSTEM_WORLD then return end

    local measurement
    if Set3DRenderSpaceToCurrentCamera then
        measurement = WINDOW_MANAGER:CreateControl(name, parent, CT_CONTROL)
        measurement:SetHidden(true)
        measurement:Create3DRenderSpace()
        measurement:Set3DRenderSpaceSystem(GUI_RENDER_3D_SPACE_SYSTEM_WORLD)
    end

    return function()
        local heading = GetPlayerCameraHeading()
        if not IsFinite(heading) then return end

        local camera = {heading = heading}
        if measurement then
            Set3DRenderSpaceToCurrentCamera(name)
            local x, y, z = measurement:Get3DRenderSpaceOrigin()
            if IsFinite(x) and IsFinite(y) and IsFinite(z) then camera.x, camera.y, camera.z = x, y, z end
        end
        return camera
    end
end

local function GetRenderPosition(point, camera)
    if not camera.x then return point.x, point.y, point.z, point.distance end

    local dx, dy, dz = point.x - camera.x, point.y - camera.y, point.z - camera.z
    local distance = math.sqrt(dx^2 + dy^2 + dz^2)
    if distance <= renderDepth then return point.x, point.y, point.z, distance end

    -- Put a distant icon on the same camera ray, inside the GUI's renderable range.
    local fraction = renderDepth / distance
    return camera.x + dx * fraction, camera.y + dy * fraction, camera.z + dz * fraction, renderDepth
end

function worldGuide.Create(parent, guideName, icon, color)
    if not canProject or not GUI_RENDER_3D_SPACE_SYSTEM_WORLD then return end

    local guide = WINDOW_MANAGER:CreateControl(guideName, parent, CT_TEXTURE)
    guide:SetHidden(true)
    guide:SetMouseEnabled(false)
    guide:SetTexture(icon)
    if color then guide:SetColor(unpack(color)) end
    guide:Create3DRenderSpace()
    guide:Set3DRenderSpaceSystem(GUI_RENDER_3D_SPACE_SYSTEM_WORLD)
    guide:Set3DRenderSpaceUsesDepthBuffer(false)

    local visible, currentIcon = false, icon
    local lastX, lastY, lastZ, lastSize, lastHeading
    return function(point, markerIcon, camera)
        if not point or not camera then
            if visible then guide:SetHidden(true) end
            visible = false
            return
        end

        markerIcon = markerIcon or icon
        if markerIcon ~= currentIcon then
            guide:SetTexture(markerIcon)
            currentIcon = markerIcon
        end
        local x, y, z, distance = GetRenderPosition(point, camera)
        local size = math.max(0.35, math.min(renderDepth, distance) * 0.032)
        if x ~= lastX or y ~= lastY or z ~= lastZ then
            guide:Set3DRenderSpaceOrigin(x, y, z)
            lastX, lastY, lastZ = x, y, z
        end
        if size ~= lastSize then
            guide:Set3DLocalDimensions(size, size)
            lastSize = size
        end
        if camera.heading ~= lastHeading then
            guide:Set3DRenderSpaceOrientation(0, camera.heading, 0)
            lastHeading = camera.heading
        end
        if not visible then guide:SetHidden(false) end
        visible = true
    end
end

function worldGuide.CreateNativeVisibility()
    if not SetFloatingMarkerGlobalAlpha or not SecurePostHook then return end

    local suppressing, masked, writing = false, false, false
    local nativeAlpha = 1
    local function Apply(alpha)
        writing = true
        SetFloatingMarkerGlobalAlpha(alpha)
        writing = false
    end

    -- Observe visibility only. ESO still owns every native marker and its texture.
    SecurePostHook("SetFloatingMarkerGlobalAlpha", function(alpha)
        if writing then return end
        nativeAlpha = alpha
        masked = suppressing and alpha > 0
        if masked then Apply(0) end
    end)

    return function(replaceNative, worldReady)
        if not worldReady then
            suppressing = false
            return
        end
        if replaceNative then
            if not suppressing then
                masked = nativeAlpha > 0
                if masked then Apply(0) end
            end
        elseif masked then
            Apply(nativeAlpha)
            masked = false
        end
        suppressing = replaceNative
    end
end
