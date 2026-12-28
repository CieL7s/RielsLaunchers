//! State shared between the graphics worker (IL2CPP side, `graphics.rs`/`graphics_tweaks.rs`) and the in-game
//! overlay (render thread, `graphics_overlay.rs`). The overlay never touches IL2CPP: it edits `desired` and reads
//! `catalogue`/`status`; the worker applies `desired` every tick and republishes the rest.
use std::sync::{
    atomic::{AtomicBool, AtomicI32, AtomicI64, Ordering::Relaxed},
    LazyLock, Mutex, RwLock,
};

use super::graphics_params::Override;
use super::graphics_dps::DpsSnapshot;

pub(crate) static OVERLAY_ENABLED: AtomicBool = AtomicBool::new(false);
pub(crate) static OVERLAY_VISIBLE: AtomicBool = AtomicBool::new(false);
pub(crate) static DPS_COMPACT_ACTIVE: AtomicBool = AtomicBool::new(false);
pub(crate) static FRAMESTATS_ENABLED: AtomicBool = AtomicBool::new(false);
pub(crate) static FORCE_CATALOGUE: AtomicBool = AtomicBool::new(false);

static GC0_COUNT: AtomicI32 = AtomicI32::new(-1);
static GC1_COUNT: AtomicI32 = AtomicI32::new(-1);
static GC2_COUNT: AtomicI32 = AtomicI32::new(-1);
static GC_MEM_KB: AtomicI64 = AtomicI64::new(-1);
static SCENE_CACHE: LazyLock<RwLock<String>> = LazyLock::new(|| RwLock::new(String::new()));

pub(crate) fn set_gc_snapshot(gc0: i32, gc1: i32, gc2: i32, mem_kb: i64) {
    GC0_COUNT.store(gc0, Relaxed);
    GC1_COUNT.store(gc1, Relaxed);
    GC2_COUNT.store(gc2, Relaxed);
    GC_MEM_KB.store(mem_kb, Relaxed);
}

pub(crate) fn gc_snapshot() -> (i32, i32, i32, i64) {
    (GC0_COUNT.load(Relaxed), GC1_COUNT.load(Relaxed), GC2_COUNT.load(Relaxed), GC_MEM_KB.load(Relaxed))
}

pub(crate) fn set_scene(scene: &str) {
    if let Ok(mut guard) = SCENE_CACHE.write() {
        if guard.as_str() != scene {
            guard.clear();
            guard.push_str(scene);
        }
    }
}

pub(crate) fn try_scene() -> Option<String> {
    SCENE_CACHE.try_read().ok().map(|s| s.clone()).filter(|s| !s.is_empty())
}

/// What the player wants; the same data as `ascnet-graphics.ini`. Override values stay text in the ini syntax
/// (`on`/`off`, numbers, enum names, comma lists); the worker types them against the live field.
#[derive(Clone, Debug, PartialEq)]
pub(crate) struct Desired {
    pub render_scale: Option<f32>,
    pub overrides: Vec<Override>,
    pub dump: bool,
    pub overlay: bool,
    /// `dpsmeter = on`: sample recorded normal-fight damage for the overlay.
    pub dps_meter: bool,
    /// DPS window corner: 0 top-right, 1 top-left, 2 bottom-right, 3 bottom-left.
    pub dps_corner: u8,
    pub dps_details: bool,
    pub dps_scale: f32,
    pub dps_hide_outside: bool,
    pub dps_compact: bool,
    /// `fps = <n>`: `Application.targetFrameRate = n` (and `vSyncCount = 0`) while set; `None` = the game's own.
    pub fps: Option<i32>,
    /// `nofade = on`: camera/character proximity fade disabled while true.
    pub nofade: bool,
    /// `ultrawide = on`: fullscreen at the monitor's own resolution, past the game's 2560x2048 cap.
    pub ultrawide: bool,
    /// `ui16x9 = on`: on screens wider than 16:9, menus and the fight HUD keep to a centred 16:9 safe area.
    pub ui16x9: bool,
    /// `uifov = <scale>`: UI-scene cameras' vertical field of view widened by this factor (on tan(fov/2)).
    pub ui_fov: Option<f32>,
    /// `fightfov = <scale>`: supported perspective fight cameras' FOV factor (on tan(fov/2)).
    pub fight_fov: Option<f32>,
    /// `uiscale = <scale>`: UI content scale relative to the game's own canvas scale.
    pub ui_scale: Option<f32>,
    /// `cnvnvoices = on`: unmute story VN scenes listed in MovieVoiceMuteList when CN voice is selected.
    pub cn_vn_voices: bool,
    /// `framestats = on`: log >50 ms frame spikes and 15 s summaries to `ascnet-perf.log`.
    pub framestats: bool,
    /// `aniso = disable|enable|force`: `QualitySettings.anisotropicFiltering` (0, 1, 2).
    pub aniso: Option<i32>,
    /// `fastload = on`: higher `backgroundLoadingPriority` and async GPU upload budget (zero visual loss).
    pub fastload: bool,
    /// `control = on`: opt-in localhost TCP control endpoint (`127.0.0.1:47379`).
    pub control: bool,
}

impl Default for Desired {
    fn default() -> Self {
        Self {
            render_scale: None,
            overrides: Vec::new(),
            dump: false,
            overlay: false,
            dps_meter: false,
            dps_corner: 0,
            dps_details: false,
            dps_scale: 1.0,
            dps_hide_outside: false,
            dps_compact: true,
            fps: None,
            nofade: false,
            ultrawide: false,
            ui16x9: false,
            ui_fov: None,
            fight_fov: None,
            ui_scale: None,
            cn_vn_voices: false,
            framestats: false,
            aniso: None,
            fastload: false,
            control: false,
        }
    }
}

#[derive(Clone, Debug, PartialEq)]
pub(crate) enum FieldKind {
    Bool,
    Int,
    Float,
    /// Constant name and value, in declaration order.
    Enum(Vec<(String, i32)>),
    Ints,
    Floats,
    /// Shown, not editable (structs, objects, other types).
    ReadOnly,
}

#[derive(Clone, Debug, PartialEq)]
pub(crate) struct FieldInfo {
    pub name: String,
    pub kind: FieldKind,
    /// Current live value, formatted in ini syntax (enum = constant name, arrays = comma list).
    pub value: String,
    /// The game's own value while this field is overridden (what removing the override restores).
    pub game_value: Option<String>,
}

#[derive(Clone, Debug, PartialEq)]
pub(crate) struct SettingInfo {
    /// Field name on `RenderPipelineQualityRuntimeData`, e.g. `ShadowSetting` (the `<Setting>` in an override key).
    pub name: String,
    pub fields: Vec<FieldInfo>,
}

#[derive(Clone, Debug, Default, PartialEq)]
pub(crate) struct Status {
    pub scene: String,
    /// Last scale the game itself asked for through `SetupExtraRenderScale`.
    pub game_render_scale: Option<f32>,
    /// `GetRenderScale()` as the pipeline reports it.
    pub effective_render_scale: Option<f32>,
    /// Latest problem per override key (`Setting.Field`), `renderscale`, `fps`, `nofade` or `ultrawide`; cleared when the key
    /// applies cleanly.
    pub errors: Vec<(String, String)>,
    /// `Application.targetFrameRate` and `QualitySettings.vSyncCount` as last read (None until read).
    pub target_frame_rate: Option<i32>,
    pub vsync_count: Option<i32>,
    /// `Screen.width/height` and `Screen.fullScreen` as the main thread last read them (None until read).
    pub screen: Option<(i32, i32)>,
    pub fullscreen: Option<bool>,
}

#[derive(Debug, Default)]
pub(crate) struct Live {
    pub desired: Desired,
    /// Empty until IL2CPP and `GetRuntimeData()` are ready; refreshed by the worker every tick.
    pub catalogue: Vec<SettingInfo>,
    pub status: Status,
    pub dps: Option<DpsSnapshot>,
    /// Overlay reset requests; the worker consumes changes without calling Lua on the render thread.
    pub dps_reset: u64,
}

pub(crate) static LIVE: LazyLock<Mutex<Live>> = LazyLock::new(|| Mutex::new(Live::default()));
