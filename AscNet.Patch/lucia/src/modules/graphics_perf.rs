//! Lightweight frame-spike profiler: Present only measures frame deltas and pushes rare events
//! into a try_lock buffer; the graphics worker drains and writes `ascnet-perf.log` (never I/O in Present).
use std::{
    collections::VecDeque,
    fs::OpenOptions,
    io::Write,
    sync::{LazyLock, Mutex, Once},
    time::{Duration, Instant},
};

use super::graphics_control::json_str;
use super::graphics_live;

const LOG_FILE: &str = "ascnet-perf.log";
const MAX_BYTES: u64 = 1 << 20;
const SPIKE_THRESHOLD: Duration = Duration::from_millis(50);
const SUMMARY_INTERVAL: Duration = Duration::from_secs(15);
const MAX_SPIKES_PER_WINDOW: u32 = 40;
const MAX_QUEUED_EVENTS: usize = 128;
const MAX_RECENT_SPIKES: usize = 20;
const SAMPLES: usize = 512;

#[derive(Default)]
struct PerfSnapshot {
    last_summary: String,
    recent_spikes: VecDeque<String>,
}

static EVENTS: Mutex<Vec<String>> = Mutex::new(Vec::new());
static SNAPSHOT: LazyLock<Mutex<PerfSnapshot>> = LazyLock::new(|| Mutex::new(PerfSnapshot::default()));

pub(super) fn snapshot_json() -> String {
    let Ok(guard) = SNAPSHOT.lock() else {
        return "{\"summary\":\"\",\"spikes\":[]}".to_owned();
    };
    let mut spikes = String::from("[");
    for (i, line) in guard.recent_spikes.iter().enumerate() {
        if i > 0 { spikes.push(','); }
        spikes.push_str(&json_str(line));
    }
    spikes.push(']');
    format!("{{\"summary\":{},\"spikes\":{spikes}}}", json_str(&guard.last_summary))
}

pub(super) fn reset_snapshot() {
    if let Ok(mut guard) = SNAPSHOT.lock() {
        guard.last_summary.clear();
        guard.recent_spikes.clear();
    }
}

pub(super) fn flush_log() {
    let batch = {
        let Ok(mut guard) = EVENTS.try_lock() else { return };
        if guard.is_empty() {
            return;
        }
        std::mem::take(&mut *guard)
    };
    if let Ok(mut snap) = SNAPSHOT.lock() {
        for line in &batch {
            if line.starts_with("[perf] STAT ") {
                snap.last_summary.clone_from(line);
            } else if line.starts_with("[perf] SPIKE ") {
                if snap.recent_spikes.len() == MAX_RECENT_SPIKES {
                    snap.recent_spikes.pop_front();
                }
                snap.recent_spikes.push_back(line.clone());
            }
        }
    }
    static TRIM: Once = Once::new();
    let Some(path) = std::env::current_exe().ok().and_then(|exe| Some(exe.parent()?.join(LOG_FILE))) else { return };
    TRIM.call_once(|| {
        if std::fs::metadata(&path).is_ok_and(|meta| meta.len() > MAX_BYTES) {
            let _ = std::fs::remove_file(&path);
        }
    });
    if let Ok(mut file) = OpenOptions::new().create(true).append(true).open(path) {
        for line in batch {
            let _ = writeln!(file, "{line}");
        }
    }
}

fn push_event(line: String) {
    if let Ok(mut guard) = EVENTS.try_lock() {
        if guard.len() < MAX_QUEUED_EVENTS {
            guard.push(line);
        }
    }
}

fn p99_us(samples: &[u32]) -> u32 {
    if samples.is_empty() {
        return 0;
    }
    let mut copy = [0u32; SAMPLES];
    let n = samples.len().min(SAMPLES);
    copy[..n].copy_from_slice(&samples[..n]);
    let slice = &mut copy[..n];
    slice.sort_unstable();
    slice[(n * 99 / 100).min(n - 1)]
}

fn format_gc(prev: (i32, i32, i32, i64), curr: (i32, i32, i32, i64)) -> String {
    if curr.0 < 0 || curr.3 < 0 {
        return "gc=n/a".into();
    }
    let d0 = if prev.0 >= 0 { curr.0 - prev.0 } else { 0 };
    let d1 = if prev.1 >= 0 { curr.1 - prev.1 } else { 0 };
    let d2 = if prev.2 >= 0 { curr.2 - prev.2 } else { 0 };
    let mem_mb = curr.3 as f64 / 1024.0;
    let prev_mb = if prev.3 >= 0 { prev.3 as f64 / 1024.0 } else { mem_mb };
    format!("gc={d0}/{d1}/{d2} mem={prev_mb:.1}->{mem_mb:.1}MB")
}

pub(super) struct FrameTracker {
    active: bool,
    last_frame: Option<Instant>,
    window_start: Instant,
    frames: u32,
    sum_us: u64,
    max_us: u32,
    over33: u32,
    over50: u32,
    over100: u32,
    over250: u32,
    spikes_logged: u32,
    samples: [u32; SAMPLES],
    sample_idx: usize,
    sample_len: usize,
    prev_gc: (i32, i32, i32, i64),
    window_gc: (i32, i32, i32, i64),
}

impl Default for FrameTracker {
    fn default() -> Self {
        let now = Instant::now();
        Self {
            active: false,
            last_frame: None,
            window_start: now,
            frames: 0,
            sum_us: 0,
            max_us: 0,
            over33: 0,
            over50: 0,
            over100: 0,
            over250: 0,
            spikes_logged: 0,
            samples: [0; SAMPLES],
            sample_idx: 0,
            sample_len: 0,
            prev_gc: (-1, -1, -1, -1),
            window_gc: (-1, -1, -1, -1),
        }
    }
}

impl FrameTracker {
    pub(super) fn tick(&mut self, enabled: bool) {
        if !enabled {
            self.active = false;
            self.last_frame = None;
            return;
        }
        let now = Instant::now();
        if !self.active {
            self.active = true;
            self.last_frame = Some(now);
            self.reset_window(now, graphics_live::gc_snapshot());
            return;
        }
        let Some(prev) = self.last_frame.replace(now) else { return };
        let dt = now.saturating_duration_since(prev);
        let dt_us = dt.as_micros().min(u32::MAX as u128) as u32;
        self.frames = self.frames.saturating_add(1);
        self.sum_us = self.sum_us.saturating_add(u64::from(dt_us));
        if dt_us > self.max_us {
            self.max_us = dt_us;
        }
        self.samples[self.sample_idx] = dt_us;
        self.sample_idx = (self.sample_idx + 1) % SAMPLES;
        if self.sample_len < SAMPLES {
            self.sample_len += 1;
        }
        if dt_us >= 33_333 {
            self.over33 += 1;
        }
        if dt_us >= 50_000 {
            self.over50 += 1;
        }
        if dt_us >= 100_000 {
            self.over100 += 1;
        }
        if dt_us >= 250_000 {
            self.over250 += 1;
        }

        if dt >= SPIKE_THRESHOLD {
            let curr_gc = graphics_live::gc_snapshot();
            if self.spikes_logged < MAX_SPIKES_PER_WINDOW {
                self.spikes_logged += 1;
                let scene = graphics_live::try_scene().unwrap_or_else(|| "?".into());
                let avg_fps = if self.sum_us > 0 { self.frames as f64 * 1_000_000.0 / self.sum_us as f64 } else { 0.0 };
                push_event(format!(
                    "[perf] SPIKE {:.1}ms scene={scene:?} avg={avg_fps:.1}fps {} (win_spikes={})",
                    dt_us as f64 / 1000.0,
                    format_gc(self.prev_gc, curr_gc),
                    self.over50,
                ));
            }
            self.prev_gc = curr_gc;
        }

        if now.saturating_duration_since(self.window_start) >= SUMMARY_INTERVAL {
            let curr_gc = graphics_live::gc_snapshot();
            if self.frames > 0 && self.sum_us > 0 {
                let avg_ms = self.sum_us as f64 / self.frames as f64 / 1000.0;
                let avg_fps = 1000.0 / avg_ms;
                let p99 = p99_us(&self.samples[..self.sample_len]);
                let low1_fps = if p99 > 0 { 1_000_000.0 / p99 as f64 } else { 0.0 };
                let scene = graphics_live::try_scene().unwrap_or_else(|| "?".into());
                push_event(format!(
                    "[perf] STAT frames={} avg={avg_fps:.1}fps ({avg_ms:.2}ms) 1%low={low1_fps:.1}fps p99={:.2}ms max={:.1}ms >33/50/100/250={}/{}/{}/{} scene={scene:?} {}",
                    self.frames,
                    p99 as f64 / 1000.0,
                    self.max_us as f64 / 1000.0,
                    self.over33,
                    self.over50,
                    self.over100,
                    self.over250,
                    format_gc(self.window_gc, curr_gc),
                ));
            }
            self.reset_window(now, curr_gc);
        }
    }

    fn reset_window(&mut self, now: Instant, gc: (i32, i32, i32, i64)) {
        self.window_start = now;
        self.frames = 0;
        self.sum_us = 0;
        self.max_us = 0;
        self.over33 = 0;
        self.over50 = 0;
        self.over100 = 0;
        self.over250 = 0;
        self.spikes_logged = 0;
        self.sample_idx = 0;
        self.sample_len = 0;
        self.prev_gc = gc;
        self.window_gc = gc;
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn p99_and_gc_formatting() {
        assert_eq!(p99_us(&[]), 0);
        let mut samples = [8_000u32; 100];
        samples[99] = 42_000;
        assert_eq!(p99_us(&samples), 42_000);
        assert_eq!(format_gc((-1, -1, -1, -1), (-1, -1, -1, -1)), "gc=n/a");
        assert_eq!(
            format_gc((10, 2, 1, 102_400), (12, 3, 1, 104_448)),
            "gc=2/1/0 mem=100.0->102.0MB"
        );
    }
}
