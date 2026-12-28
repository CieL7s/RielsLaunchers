-- Mobile UI boot: required by core's XAscNetModList when "mobile-ui" is enabled in the launcher.
-- Forces Lua XDataCenter.UiPcManager.IsPc()/GetUiPcMode() AND (via reflection, if writable) the underlying
-- C# CS.XUiPc.XUiPcManager mode to Default for touch/stream play (Apollo + Artemis), keeping PC window/ESC intact.
local XAscNetSubMenu = require("XAscNet/XAscNetSubMenu")
local MobileUi = {}
local state = rawget(_G, "XAscNetMobileUiState")
if not state then
    state = {enabled = true, patchedMgr = nil, origIsPc = nil, origGetMode = nil, origCreator = nil, csLogged = false}
    rawset(_G, "XAscNetMobileUiState", state)
end
state.enabled = true

local function logDebug(msg)
    local xlog = rawget(_G, "XLog")
    if xlog and xlog.Debug then
        pcall(xlog.Debug, "[MobileUi] " .. tostring(msg))
    end
end

local function defaultMode(mgr)
    local modeEnum = (mgr and mgr.XUiPcMode) or (CS and CS.XUiPc and CS.XUiPc.XUiPcMode)
    return modeEnum and modeEnum.Default or 0
end

local function patchCsUiPcManager()
    local ok, err = pcall(function()
        local cls = CS and CS.XUiPc and CS.XUiPc.XUiPcManager
        local modeEnum = CS and CS.XUiPc and CS.XUiPc.XUiPcMode
        if not cls or not modeEnum then return end
        local t = typeof(cls)
        if not t then return end
        -- BindingFlags: Public (16) | NonPublic (32) | Static (8) = 56
        local flags = 56
        local fields = t:GetFields(flags)
        local props = t:GetProperties(flags)
        local methods = t:GetMethods(flags)
        local targetMode = modeEnum.Default

        local info = {}
        local changed = {}

        if fields then
            for i = 0, fields.Length - 1 do
                local f = fields[i]
                local fname = f.Name
                local ft = f.FieldType
                local ftName = ft and ft.Name or "?"
                info[#info + 1] = "F:" .. fname .. ":" .. ftName
                if not f.IsInitOnly and not f.IsLiteral then
                    if ft == typeof(modeEnum) then
                        local okSet = pcall(function() f:SetValue(nil, targetMode) end)
                        if okSet then changed[#changed + 1] = "F:" .. fname .. "=Default" end
                    elseif ftName == "Boolean" then
                        local low = fname:lower()
                        if (low:find("ispc") or low:find("pcmode")) and not low:find("server") then
                            local okSet = pcall(function() f:SetValue(nil, false) end)
                            if okSet then changed[#changed + 1] = "F:" .. fname .. "=false" end
                        end
                    end
                end
            end
        end

        if props then
            for i = 0, props.Length - 1 do
                local p = props[i]
                local pname = p.Name
                local pt = p.PropertyType
                local ptName = pt and pt.Name or "?"
                info[#info + 1] = "P:" .. pname .. ":" .. ptName .. (p.CanWrite and "(rw)" or "(ro)")
                if p.CanWrite then
                    if pt == typeof(modeEnum) then
                        pcall(function() p:SetValue(nil, targetMode, nil) end)
                        changed[#changed + 1] = "P:" .. pname .. "=Default"
                    elseif ptName == "Boolean" then
                        local low = pname:lower()
                        if (low:find("ispc") or low:find("pcmode")) and not low:find("server") then
                            pcall(function() p:SetValue(nil, false, nil) end)
                            changed[#changed + 1] = "P:" .. pname .. "=false"
                        end
                    end
                end
            end
        end

        if methods then
            for i = 0, methods.Length - 1 do
                local m = methods[i]
                local mname = m.Name
                local ps = m:GetParameters()
                local plen = ps and ps.Length or 0
                if mname:lower():find("mode") or mname:lower():find("pc") or mname:lower():find("init") then
                    info[#info + 1] = "M:" .. mname .. "/" .. tostring(plen)
                end
                if plen == 1 then
                    local low = mname:lower()
                    local ptype = ps[0].ParameterType
                    if ptype == typeof(modeEnum) and (low:find("set") or low:find("change")) and low:find("mode") then
                        pcall(function() m:Invoke(nil, {targetMode}) end)
                        changed[#changed + 1] = "M:" .. mname .. "(Default)"
                    end
                end
            end
        end

        if not state.csLogged then
            state.csLogged = true
            logDebug("XUiPcManager members: " .. table.concat(info, ", "))
            logDebug("XUiPcManager changed: " .. table.concat(changed, ", "))
            pcall(function()
                logDebug("After patch: IsPcMode=" .. tostring(cls.IsPcMode()) .. " GetUiPcMode=" .. tostring(cls.GetUiPcMode()))
            end)
        end
    end)
    if not ok then
        logDebug("patchCsUiPcManager failed: " .. tostring(err))
    end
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
    if state.enabled then
        patchCsUiPcManager()
    end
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
