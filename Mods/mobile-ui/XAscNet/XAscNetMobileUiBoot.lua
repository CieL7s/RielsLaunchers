-- Mobile UI boot: required by core's XAscNetModList when "mobile-ui" is enabled in the launcher.
-- Forces XDataCenter.UiPcManager.IsPc() -> false and GetUiPcMode() -> XUiPcMode.Default for touch/stream play
-- (e.g. Apollo + Artemis), while keeping PC window/resolution/ESC helpers intact. Never throws.
local XAscNetSubMenu = require("XAscNet/XAscNetSubMenu")
local MobileUi = {}
local state = rawget(_G, "XAscNetMobileUiState")
if not state then
    state = {enabled = true, patchedMgr = nil, origIsPc = nil, origGetMode = nil, origCreator = nil}
    rawset(_G, "XAscNetMobileUiState", state)
end
state.enabled = true

local function defaultMode(mgr)
    local modeEnum = (mgr and mgr.XUiPcMode) or (CS and CS.XUiPc and CS.XUiPc.XUiPcMode)
    return modeEnum and modeEnum.Default or 0
end

local function patchManager(mgr)
    if type(mgr) ~= "table" then return end
    if state.patchedMgr ~= mgr then
        state.patchedMgr = mgr
        state.origIsPc = mgr.IsPc
        state.origGetMode = mgr.GetUiPcMode
    end
    mgr.IsPc = function()
        if state.enabled then return false end
        return state.origIsPc and state.origIsPc() or false
    end
    mgr.GetUiPcMode = function()
        if state.enabled then return defaultMode(mgr) end
        return state.origGetMode and state.origGetMode() or defaultMode(mgr)
    end
end

local function apply()
    local dc = rawget(_G, "XDataCenter")
    if dc and dc.UiPcManager then
        patchManager(dc.UiPcManager)
    end
    local creator = rawget(_G, "XUiPcManagerCreator")
    if type(creator) == "function" and creator ~= state.wrappedCreator then
        state.origCreator = creator
        state.wrappedCreator = function(...)
            local mgr = state.origCreator(...)
            patchManager(mgr)
            return mgr
        end
        rawset(_G, "XUiPcManagerCreator", state.wrappedCreator)
    end
end

function MobileUi.SetEnabled(on)
    state.enabled = on and true or false
    apply()
end

local ok, err = pcall(function()
    apply()
    XAscNetSubMenu.OnInitDependency("mobile-ui", function()
        pcall(apply)
    end)
end)
if not ok and rawget(_G, "XLog") and XLog.Error then
    XLog.Error("AscNet Mobile UI boot failed: " .. tostring(err))
end
return MobileUi
