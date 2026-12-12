local wm = WINDOW_MANAGER
local colors = {
    text = {0.89, 1, 0.93, 1}, accent = {0.49, 1, 0.65, 1}, muted = {0.58, 0.76, 0.66, 1},
    notice = {1, 0.89, 0.62, 1}, panel = {0.013, 0.042, 0.029, 0.97},
    border = {0.17, 0.46, 0.29, 1}, field = {0.01, 0.035, 0.021, 0.98},
}

local function HudStyle()
    local hud = GeurtsESOBeast.hud
    return hud and hud.windowStyle
end

local function Color(role)
    local hud = HudStyle()
    return hud and hud.GetColor(role) or colors[role]
end

local function Font(control, size, bold)
    local hud = HudStyle()
    if hud then
        hud.SetFont(control, size, bold)
    else
        control:SetFont(string.format("%s|%d|soft-shadow-thin", bold and "$(BOLD_FONT)" or "$(MEDIUM_FONT)", size))
    end
end

local function SetColor(control, role)
    local hud = HudStyle()
    if hud then hud.SetColor(control, role) else control:SetColor(unpack(Color(role))) end
end

local function Backdrop(parent, frame, resolve)
    local hud = HudStyle()
    if hud and hud.CreateRule then return hud.CreateBackdrop(parent, frame, resolve) end

    local fill, edge = Color(frame and "panel" or "field"), Color("border")
    if resolve then fill, edge = resolve(fill, edge) end
    local backdrop = wm:CreateControl(nil, parent, CT_BACKDROP)
    backdrop:SetAnchorFill(parent)
    backdrop:SetEdgeTexture("", 8, 1, 1, 0)
    backdrop:SetCenterColor(unpack(fill))
    backdrop:SetEdgeColor(unpack(edge))
    backdrop:SetDrawLayer(DL_BACKGROUND)
    return backdrop
end

local function Rule(parent)
    local hud = HudStyle()
    if hud and hud.CreateRule then return hud.CreateRule(parent) end

    local rule = wm:CreateControl(nil, parent, CT_BACKDROP)
    rule:SetCenterColor(unpack(Color("border")))
    rule:SetDrawLayer(DL_BACKGROUND)
    return rule
end

local function ColorTag(role)
    local r, g, b = unpack(Color(role))
    return "|c" .. ZO_ColorDef.FloatsToHex(r, g, b, 1)
end

GeurtsESOBeast.performance.skin = {
    HudStyle = HudStyle, Color = Color, Font = Font, SetColor = SetColor,
    Backdrop = Backdrop, Rule = Rule, ColorTag = ColorTag,
}
