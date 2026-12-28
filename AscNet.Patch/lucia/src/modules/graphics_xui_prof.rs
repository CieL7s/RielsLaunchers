//! Native microsecond profiler for `XUi` / `XResourceManager` lifecycle methods.
//! Hooks are installed lazily on `XUIPROF_ON` (from the worker thread) and stay silent while disabled.
use std::{
    ffi::{c_void, CString},
    ptr::null_mut,
    sync::atomic::{AtomicBool, AtomicU64, Ordering::Relaxed},
    time::Instant,
};

use ilhook::x64::Registers;

use super::graphics_control::json_str;
use super::graphics_tweaks::{code, QUITTING};
use crate::interceptor::Interceptor;
use crate::modules::il2cpp::{self, export, Il2cpp, FLAG_STATIC};

struct Target {
    class: &'static str,
    method: &'static str,
    params: i32,
    is_static: bool,
}

const TARGETS: [Target; 15] = [
    Target { class: "XUi", method: "DestroyInternal", params: 0, is_static: false },
    Target { class: "XUi", method: "UnloadUIInternal", params: 0, is_static: false },
    Target { class: "XUi", method: "ReleaseLocalization", params: 0, is_static: false },
    Target { class: "XUi", method: "DestroyUiSprites", params: 0, is_static: false },
    Target { class: "XUi", method: "DestroyUiBackground", params: 0, is_static: false },
    Target { class: "XUi", method: "DestroyIUIComp", params: 1, is_static: false },
    Target { class: "XUi", method: "UnLoadUiModelAndScene", params: 1, is_static: false },
    Target { class: "XUi", method: "DisableInternal", params: 0, is_static: false },
    Target { class: "XUi", method: "ReleaseOnly", params: 0, is_static: false },
    Target { class: "XUi", method: "EnableInternal", params: 1, is_static: false },
    Target { class: "XUi", method: "OnInitInternalStartAsync", params: 2, is_static: false },
    Target { class: "XUi", method: "OnInitInternalEndAsync", params: 2, is_static: false },
    Target { class: "XResourceManager", method: "Unload", params: 1, is_static: true },
    Target { class: "XResourceManager", method: "ForceUnload", params: 1, is_static: true },
    Target { class: "XResourceManager", method: "AutoUnload", params: 2, is_static: true },
];

struct Slot {
    calls: AtomicU64,
    total_ns: AtomicU64,
    max_ns: AtomicU64,
    hooked: AtomicBool,
}

impl Slot {
    const fn new() -> Self {
        Self {
            calls: AtomicU64::new(0),
            total_ns: AtomicU64::new(0),
            max_ns: AtomicU64::new(0),
            hooked: AtomicBool::new(false),
        }
    }

    fn record(&self, ns: u64) {
        self.calls.fetch_add(1, Relaxed);
        self.total_ns.fetch_add(ns, Relaxed);
        let mut cur = self.max_ns.load(Relaxed);
        while ns > cur {
            match self.max_ns.compare_exchange_weak(cur, ns, Relaxed, Relaxed) {
                Ok(_) => break,
                Err(next) => cur = next,
            }
        }
    }

    fn reset(&self) {
        self.calls.store(0, Relaxed);
        self.total_ns.store(0, Relaxed);
        self.max_ns.store(0, Relaxed);
    }
}

static SLOTS: [Slot; TARGETS.len()] = [const { Slot::new() }; TARGETS.len()];
static WANT_ENABLED: AtomicBool = AtomicBool::new(false);
static INSTALLED: AtomicBool = AtomicBool::new(false);
static ACTIVE: AtomicBool = AtomicBool::new(false);

pub(super) fn set_enabled(on: bool) {
    WANT_ENABLED.store(on, Relaxed);
    ACTIVE.store(on, Relaxed);
}

pub(super) fn is_installed() -> bool {
    INSTALLED.load(Relaxed)
}

pub(super) fn reset() {
    for slot in &SLOTS {
        slot.reset();
    }
}

pub(super) fn snapshot_json() -> String {
    let mut rows: Vec<(u64, u64, u64, String)> = TARGETS
        .iter()
        .enumerate()
        .filter_map(|(i, t)| {
            if !SLOTS[i].hooked.load(Relaxed) {
                return None;
            }
            let calls = SLOTS[i].calls.load(Relaxed);
            if calls == 0 {
                return None;
            }
            let total_ns = SLOTS[i].total_ns.load(Relaxed);
            let max_ns = SLOTS[i].max_ns.load(Relaxed);
            Some((total_ns, max_ns, calls, format!("{}.{}", t.class, t.method)))
        })
        .collect();
    rows.sort_by(|a, b| b.0.cmp(&a.0));
    let mut out = String::from("{\"enabled\":");
    out.push_str(if ACTIVE.load(Relaxed) { "true" } else { "false" });
    out.push_str(",\"hooked\":");
    let hooked_count = SLOTS.iter().filter(|s| s.hooked.load(Relaxed)).count();
    out.push_str(&hooked_count.to_string());
    out.push_str(",\"rows\":[");
    for (idx, (total_ns, max_ns, calls, name)) in rows.iter().enumerate() {
        if idx > 0 {
            out.push(',');
        }
        let total_ms = *total_ns as f64 / 1_000_000.0;
        let max_ms = *max_ns as f64 / 1_000_000.0;
        let avg_ms = total_ms / (*calls as f64);
        out.push_str(&format!(
            "{{\"name\":{},\"calls\":{calls},\"total_ms\":{total_ms:.3},\"avg_ms\":{avg_ms:.3},\"max_ms\":{max_ms:.3}}}",
            json_str(name)
        ));
    }
    out.push_str("]}");
    out
}

unsafe extern "win64" fn on_timed_void(regs: *mut Registers, original: usize, slot: usize) -> usize {
    let r = &*regs;
    let call: unsafe extern "win64" fn(usize, usize, usize, usize) -> usize = std::mem::transmute(original);
    if QUITTING.load(Relaxed) || !ACTIVE.load(Relaxed) {
        return call(r.rcx as usize, r.rdx as usize, r.r8 as usize, r.r9 as usize);
    }
    let start = Instant::now();
    let ret = call(r.rcx as usize, r.rdx as usize, r.r8 as usize, r.r9 as usize);
    if let Some(s) = SLOTS.get(slot) {
        s.record(start.elapsed().as_nanos().min(u64::MAX as u128) as u64);
    }
    ret
}

#[derive(Default)]
pub(super) struct XuiProfiler {
    interceptor: Option<Interceptor>,
    installed: bool,
}

impl XuiProfiler {
    pub(super) unsafe fn update(&mut self, il: &Il2cpp, assemblies: &[*mut c_void]) {
        if !WANT_ENABLED.load(Relaxed) || self.installed || QUITTING.load(Relaxed) {
            return;
        }
        self.installed = true;
        let Ok(return_type) = export::<unsafe extern "system" fn(*mut c_void) -> *mut c_void>("il2cpp_method_get_return_type") else {
            il2cpp::failed("xui profiler", "missing il2cpp_method_get_return_type", "profiler unavailable");
            return;
        };
        let xui_class = il.find_class(assemblies, "", "XUi").map(|(c, _)| c);
        let xres_class = il.find_class(assemblies, "", "XResourceManager").map(|(c, _)| c);
        let mut interceptor = Interceptor::new();
        let mut hooked = Vec::new();
        let mut skipped = Vec::new();

        for (slot_idx, target) in TARGETS.iter().enumerate() {
            let class = match target.class {
                "XUi" => xui_class,
                "XResourceManager" => xres_class,
                _ => None,
            };
            let Some(class) = class else {
                skipped.push(format!("{}.{} (class missing)", target.class, target.method));
                continue;
            };
            let Ok(c_name) = CString::new(target.method) else { continue };
            let method = (il.class_method)(class, c_name.as_ptr(), target.params);
            if method.is_null() {
                skipped.push(format!("{}.{} (missing)", target.class, target.method));
                continue;
            }
            let is_static = (il.method_flags)(method, null_mut()) & FLAG_STATIC != 0;
            let param_count = (il.param_count)(method) as i32;
            let native_args = param_count + i32::from(!is_static) + 1; // + MethodInfo*
            if is_static != target.is_static || param_count != target.params || native_args > 4 {
                skipped.push(format!("{}.{} (sig mismatch)", target.class, target.method));
                continue;
            }
            if il.type_name_of(return_type(method)) != "System.Void" {
                skipped.push(format!("{}.{} (non-void)", target.class, target.method));
                continue;
            }
            let float_param = (0..param_count as u32).any(|i| {
                let name = il.type_name_of((il.param)(method, i));
                name == "System.Single" || name == "System.Double"
            });
            if float_param {
                skipped.push(format!("{}.{} (float param)", target.class, target.method));
                continue;
            }
            let label = format!("{}.{}", target.class, target.method);
            match code(method, &label).and_then(|addr| interceptor.replace_with_data(addr, on_timed_void, slot_idx)) {
                Ok(()) => {
                    SLOTS[slot_idx].hooked.store(true, Relaxed);
                    hooked.push(label);
                }
                Err(error) => skipped.push(format!("{label} ({error:#})")),
            }
        }
        il2cpp::ok("xui profiler", &format!("hooked {}/{}: {}", hooked.len(), TARGETS.len(), hooked.join(", ")));
        if !skipped.is_empty() {
            il2cpp::ok("xui profiler skipped", &skipped.join(", "));
        }
        self.interceptor = Some(interceptor);
        INSTALLED.store(true, Relaxed);
    }
}
