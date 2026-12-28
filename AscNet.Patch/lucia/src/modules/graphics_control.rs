//! Opt-in localhost TCP control endpoint (`control = on` in `ascnet-graphics.ini`, default off).
//! Bound strictly to `127.0.0.1:47379`; handles one line-delimited command per connection and never
//! calls IL2CPP directly (only `LIVE`, `graphics_perf`, and `graphics_lua::queue_console`).
use std::{
    fmt::Write as _,
    io::{BufRead, BufReader, Read, Write},
    net::{TcpListener, TcpStream},
    sync::atomic::{AtomicBool, Ordering::Relaxed},
    thread,
    time::{Duration, Instant},
};

use super::graphics_live::{self, FieldKind, LIVE};
use super::graphics_lua;
use super::graphics_overlay;
use super::graphics_params::{self, Config};
use super::graphics_perf;
use super::graphics_xui_prof;
use super::il2cpp;

pub(super) const ADDR: &str = "127.0.0.1:47379";
const MAX_LINE: usize = 64 * 1024;
const LUA_TIMEOUT: Duration = Duration::from_secs(5);

static STARTED: AtomicBool = AtomicBool::new(false);
static ENABLED: AtomicBool = AtomicBool::new(false);

pub(super) fn update(enabled: bool) {
    ENABLED.store(enabled, Relaxed);
    if !enabled || STARTED.swap(true, Relaxed) {
        return;
    }
    thread::spawn(|| {
        let listener = match TcpListener::bind(ADDR) {
            Ok(listener) => {
                il2cpp::ok("control", &format!("listening on {ADDR} (localhost only)"));
                listener
            }
            Err(error) => {
                il2cpp::failed("control", &format!("bind {ADDR} failed: {error}"), "remote control unavailable");
                return;
            }
        };
        for incoming in listener.incoming() {
            let Ok(stream) = incoming else { continue };
            let _ = stream.set_read_timeout(Some(Duration::from_secs(2)));
            let _ = stream.set_write_timeout(Some(Duration::from_secs(2)));
            handle(stream);
        }
    });
}

fn handle(mut stream: TcpStream) {
    let mut line = String::new();
    let Ok(read) = BufReader::new(&stream).take(MAX_LINE as u64).read_line(&mut line) else { return };
    if read == 0 {
        return;
    }
    let reply = if !ENABLED.load(Relaxed) {
        "ERR disabled".to_owned()
    } else {
        dispatch(line.trim_end_matches(['\r', '\n']))
    };
    let _ = writeln!(stream, "{reply}");
    let _ = stream.flush();
}

fn dispatch(line: &str) -> String {
    let (cmd, arg) = line.split_once(' ').map_or((line, ""), |(c, a)| (c, a.trim()));
    match cmd.to_ascii_uppercase().as_str() {
        "PING" => {
            let scene = graphics_live::try_scene().unwrap_or_default();
            format!("OK {{\"pid\":{},\"scene\":{}}}", std::process::id(), json_str(&scene))
        }
        "STATUS" => format!("OK {}", status_json()),
        "PERF" => format!("OK {}", graphics_perf::snapshot_json()),
        "RESET_PERF" => {
            graphics_perf::reset_snapshot();
            "OK reset".to_owned()
        }
        "XUIPROF" => match arg.to_ascii_lowercase().as_str() {
            "on" => {
                graphics_xui_prof::set_enabled(true);
                let start = Instant::now();
                while start.elapsed() < Duration::from_millis(1200) {
                    if graphics_xui_prof::is_installed() {
                        break;
                    }
                    thread::sleep(Duration::from_millis(25));
                }
                format!("OK {}", graphics_xui_prof::snapshot_json())
            }
            "off" => {
                graphics_xui_prof::set_enabled(false);
                "OK off".to_owned()
            }
            "reset" => {
                graphics_xui_prof::reset();
                "OK reset".to_owned()
            }
            _ => format!("OK {}", graphics_xui_prof::snapshot_json()),
        },
        "CATALOGUE" => {
            graphics_live::FORCE_CATALOGUE.store(true, Relaxed);
            // Wait briefly for the worker loop (500 ms tick) if catalogue is still empty.
            let start = Instant::now();
            while start.elapsed() < Duration::from_millis(800) {
                if !graphics_live::FORCE_CATALOGUE.load(Relaxed) {
                    break;
                }
                thread::sleep(Duration::from_millis(25));
            }
            format!("OK {}", catalogue_json(arg))
        }
        "SET" => set_option(arg),
        "UNSET" => unset_option(arg),
        "SAVE" => {
            let text = {
                let live = LIVE.lock().unwrap_or_else(|p| p.into_inner());
                graphics_params::render(&live.desired)
            };
            format!("OK {}", graphics_overlay::save_ini(&text))
        }
        "LUA_B64" => match decode_b64(arg).and_then(|bytes| String::from_utf8(bytes).map_err(|_| "invalid utf-8".to_owned())) {
            Ok(code) => run_lua(&code),
            Err(error) => format!("ERR {error}"),
        },
        "LUA" => {
            if arg.is_empty() {
                "ERR empty lua source".to_owned()
            } else {
                run_lua(arg)
            }
        }
        _ => format!("ERR unknown command `{cmd}` (PING, STATUS, PERF, RESET_PERF, XUIPROF [on|off|reset], CATALOGUE [filter], SET <k> <v>, UNSET <k>, SAVE, LUA <code>, LUA_B64 <b64>)"),
    }
}

fn set_option(arg: &str) -> String {
    let Some((key, value)) = arg.split_once(' ').or_else(|| arg.split_once('=')) else {
        return "ERR usage: SET <key> <value>".to_owned();
    };
    let (key, value) = (key.trim(), value.trim());
    let parsed = Config::parse(&format!("{key} = {value}"));
    if !parsed.problems.is_empty() {
        return format!("ERR {}", parsed.problems.join("; "));
    }
    let mut live = LIVE.lock().unwrap_or_else(|p| p.into_inner());
    let d = &mut live.desired;
    match key.to_ascii_lowercase().as_str() {
        "dump" => d.dump = parsed.dump,
        "overlay" => d.overlay = parsed.overlay,
        "dpsmeter" => d.dps_meter = parsed.dps_meter,
        "dpscorner" => d.dps_corner = parsed.dps_corner,
        "dpsdetails" => d.dps_details = parsed.dps_details,
        "dpsscale" => d.dps_scale = parsed.dps_scale,
        "dpshideoutside" => d.dps_hide_outside = parsed.dps_hide_outside,
        "dpscompact" => d.dps_compact = parsed.dps_compact,
        "fps" => d.fps = parsed.fps,
        "nofade" => d.nofade = parsed.nofade,
        "ultrawide" => d.ultrawide = parsed.ultrawide,
        "ui16x9" => d.ui16x9 = parsed.ui16x9,
        "uifov" => d.ui_fov = parsed.ui_fov,
        "fightfov" => d.fight_fov = parsed.fight_fov,
        "uiscale" => d.ui_scale = parsed.ui_scale,
        "renderscale" => d.render_scale = parsed.render_scale,
        "cnvnvoices" => d.cn_vn_voices = parsed.cn_vn_voices,
        "framestats" => d.framestats = parsed.framestats,
        "aniso" => d.aniso = parsed.aniso,
        "fastload" => d.fastload = parsed.fastload,
        "control" => d.control = parsed.control,
        _ => {
            for incoming in parsed.overrides {
                match d.overrides.iter_mut().find(|o| o.setting == incoming.setting && o.field == incoming.field) {
                    Some(existing) => existing.value = incoming.value,
                    None => d.overrides.push(incoming),
                }
            }
        }
    }
    format!("OK set {key}={value}")
}

fn unset_option(arg: &str) -> String {
    let key = arg.trim();
    if key.is_empty() {
        return "ERR usage: UNSET <key>".to_owned();
    }
    let mut live = LIVE.lock().unwrap_or_else(|p| p.into_inner());
    let d = &mut live.desired;
    match key.to_ascii_lowercase().as_str() {
        "renderscale" => d.render_scale = None,
        "fps" => d.fps = None,
        "uifov" => d.ui_fov = None,
        "fightfov" => d.fight_fov = None,
        "uiscale" => d.ui_scale = None,
        "aniso" => d.aniso = None,
        "nofade" => d.nofade = false,
        "fastload" => d.fastload = false,
        "framestats" => d.framestats = false,
        "ultrawide" => d.ultrawide = false,
        "ui16x9" => d.ui16x9 = false,
        "dump" => d.dump = false,
        "overlay" => d.overlay = false,
        "dpsmeter" => d.dps_meter = false,
        "cnvnvoices" => d.cn_vn_voices = false,
        _ => {
            let before = d.overrides.len();
            if let Some((setting, field)) = key.split_once('.') {
                d.overrides.retain(|o| !(o.setting == setting && o.field == field));
            }
            if d.overrides.len() == before {
                return format!("ERR `{key}` is not set");
            }
        }
    }
    format!("OK unset {key}")
}

fn run_lua(source: &str) -> String {
    let seq = graphics_lua::queue_console(source);
    let start = Instant::now();
    while start.elapsed() < LUA_TIMEOUT {
        if graphics_lua::console_done_seq() == seq {
            if let Some((done_seq, result)) = graphics_lua::console_outcome() {
                if done_seq == seq {
                    return match result {
                        Ok(value) => format!("OK {}", json_str(&value)),
                        Err(error) => format!("ERR {}", error.replace(['\r', '\n'], " ")),
                    };
                }
            }
        }
        thread::sleep(Duration::from_millis(20));
    }
    "ERR timed out waiting for main-thread Lua (is game in loading screen?)".to_owned()
}

fn status_json() -> String {
    let live = LIVE.lock().unwrap_or_else(|p| p.into_inner());
    let s = &live.status;
    let d = &live.desired;
    let opt_f = |v: Option<f32>| v.map_or_else(|| "null".into(), |x| format!("{x}"));
    let opt_i = |v: Option<i32>| v.map_or_else(|| "null".into(), |x| format!("{x}"));
    let opt_b = |v: Option<bool>| v.map_or_else(|| "null".into(), |x| format!("{x}"));
    let screen = s.screen.map_or_else(|| "null".into(), |(w, h)| format!("[{w},{h}]"));
    let mut errors = String::from("[");
    for (i, (k, m)) in s.errors.iter().enumerate() {
        if i > 0 { errors.push(','); }
        let _ = write!(errors, "{{\"key\":{},\"message\":{}}}", json_str(k), json_str(m));
    }
    errors.push(']');
    let mut overrides = String::from("{");
    for (i, o) in d.overrides.iter().enumerate() {
        if i > 0 { overrides.push(','); }
        let _ = write!(overrides, "{}:{}", json_str(&format!("{}.{}", o.setting, o.field)), json_str(&o.value));
    }
    overrides.push('}');
    let perf = graphics_perf::snapshot_json();
    let gc = graphics_live::gc_snapshot();
    format!(
        "{{\"scene\":{},\"game_scale\":{},\"effective_scale\":{},\"target_fps\":{},\"vsync\":{},\"screen\":{screen},\"fullscreen\":{},\"desired\":{{\"renderscale\":{},\"fps\":{},\"aniso\":{},\"fastload\":{},\"framestats\":{},\"overlay\":{},\"ultrawide\":{},\"nofade\":{},\"overrides\":{overrides}}},\"gc\":[{},{},{},{}],\"perf\":{perf},\"errors\":{errors}}}",
        json_str(&s.scene),
        opt_f(s.game_render_scale),
        opt_f(s.effective_render_scale),
        opt_i(s.target_frame_rate),
        opt_i(s.vsync_count),
        opt_b(s.fullscreen),
        opt_f(d.render_scale),
        opt_i(d.fps),
        opt_i(d.aniso),
        d.fastload,
        d.framestats,
        d.overlay,
        d.ultrawide,
        d.nofade,
        gc.0,
        gc.1,
        gc.2,
        gc.3,
    )
}

fn catalogue_json(filter: &str) -> String {
    let filter_lc = filter.to_ascii_lowercase();
    let live = LIVE.lock().unwrap_or_else(|p| p.into_inner());
    let mut out = String::from("[");
    let mut first_setting = true;
    for setting in &live.catalogue {
        if !filter_lc.is_empty() && !setting.name.to_ascii_lowercase().contains(&filter_lc) {
            continue;
        }
        if !first_setting { out.push(','); }
        first_setting = false;
        let _ = write!(out, "{{\"name\":{},\"fields\":[", json_str(&setting.name));
        for (fi, f) in setting.fields.iter().enumerate() {
            if fi > 0 { out.push(','); }
            let kind = match &f.kind {
                FieldKind::Bool => "\"bool\"".to_owned(),
                FieldKind::Int => "\"int\"".to_owned(),
                FieldKind::Float => "\"float\"".to_owned(),
                FieldKind::Ints => "\"int[]\"".to_owned(),
                FieldKind::Floats => "\"float[]\"".to_owned(),
                FieldKind::ReadOnly => "\"readonly\"".to_owned(),
                FieldKind::Enum(items) => {
                    let mut e = String::from("[");
                    for (ei, (name, val)) in items.iter().enumerate() {
                        if ei > 0 { e.push(','); }
                        let _ = write!(e, "{{\"name\":{},\"value\":{val}}}", json_str(name));
                    }
                    e.push(']');
                    e
                }
            };
            let gv = f.game_value.as_deref().map_or_else(|| "null".into(), json_str);
            let _ = write!(out, "{{\"name\":{},\"kind\":{kind},\"value\":{},\"game_value\":{gv}}}", json_str(&f.name), json_str(&f.value));
        }
        out.push_str("]}");
    }
    out.push(']');
    out
}

pub(super) fn json_str(value: &str) -> String {
    let mut out = String::with_capacity(value.len() + 2);
    out.push('"');
    for ch in value.chars() {
        match ch {
            '"' => out.push_str("\\\""),
            '\\' => out.push_str("\\\\"),
            '\n' => out.push_str("\\n"),
            '\r' => out.push_str("\\r"),
            '\t' => out.push_str("\\t"),
            c if (c as u32) < 0x20 => { let _ = write!(out, "\\u{:04x}", c as u32); }
            c => out.push(c),
        }
    }
    out.push('"');
    out
}

fn decode_b64(input: &str) -> Result<Vec<u8>, String> {
    let val = |b: u8| -> Result<u8, String> {
        match b {
            b'A'..=b'Z' => Ok(b - b'A'),
            b'a'..=b'z' => Ok(b - b'a' + 26),
            b'0'..=b'9' => Ok(b - b'0' + 52),
            b'+' => Ok(62),
            b'/' => Ok(63),
            _ => Err("invalid base64 character".to_owned()),
        }
    };
    let clean: Vec<u8> = input.bytes().filter(|b| !b.is_ascii_whitespace()).collect();
    if clean.len() % 4 != 0 {
        return Err("invalid base64 length".to_owned());
    }
    let mut out = Vec::with_capacity(clean.len() * 3 / 4);
    for chunk in clean.chunks_exact(4) {
        let a = val(chunk[0])?;
        let b = val(chunk[1])?;
        out.push((a << 2) | (b >> 4));
        if chunk[2] != b'=' {
            let c = val(chunk[2])?;
            out.push((b << 4) | (c >> 2));
            if chunk[3] != b'=' {
                let d = val(chunk[3])?;
                out.push((c << 6) | d);
            }
        }
    }
    Ok(out)
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn b64_and_json_escape() {
        assert_eq!(decode_b64("bG9jYWwgeD0x\n").unwrap(), b"local x=1");
        assert_eq!(decode_b64("YQ==").unwrap(), b"a");
        assert_eq!(decode_b64("YWI=").unwrap(), b"ab");
        assert!(decode_b64("!!!").is_err());
        assert_eq!(json_str("a\"\\\n\x08"), "\"a\\\"\\\\\\n\\u0008\"");
    }
}
