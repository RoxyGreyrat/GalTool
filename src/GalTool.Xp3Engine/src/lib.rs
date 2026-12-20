use std::collections::{HashMap, HashSet, VecDeque};
use std::ffi::{CStr, CString};
use std::fs::{self, File};
use std::io::{Read, Seek, SeekFrom};
use std::os::raw::c_char;
use std::path::{Path, PathBuf};
use std::sync::{Mutex, OnceLock};

use flate2::read::ZlibDecoder;
use serde::{Deserialize, Serialize};
use xp3_brute::{
    analyze_krkr_exe, analyze_script_names, decode_kirikiri_text, decode_psb_with_key, decode_tlg,
    export_decoded_tlg, generation_from_probe, hxv4_filename_hash, hxv4_path_hash, is_amv_bytes,
    is_pbd_bytes, probe_cxdec_path, recover_hxv4_keys_auto, visit_name_candidates, Archive,
    CxdecNativeFilter, Hxv4NameMap, Hxv4NativeFilterManager, TlgExportFormat, TlgExportOptions,
};

enum DecryptMode {
    Hxv4 {
        filter: Hxv4NativeFilterManager,
        by_id: HashMap<u64, (u64, u16, Option<String>)>,
    },
    Cxdec {
        filter: CxdecNativeFilter,
    },
    Plain,
}

#[derive(Clone, Serialize)]
#[serde(rename_all = "camelCase")]
struct EntryDto {
    index: usize,
    name: String,
    #[serde(rename = "type")]
    entry_type: String,
    size: u64,
    offset: u64,
    extension: String,
    kind: String,
}

struct CachedXp3 {
    archive_path: String,
    archive: Archive,
    scheme_label: String,
    mode: DecryptMode,
    entries: Vec<EntryDto>,
    name_to_raw_index: HashMap<String, usize>,
}

static SESSIONS: OnceLock<Mutex<VecDeque<CachedXp3>>> = OnceLock::new();

fn sessions() -> &'static Mutex<VecDeque<CachedXp3>> {
    SESSIONS.get_or_init(|| Mutex::new(VecDeque::new()))
}

fn cstr_to_string(ptr: *const c_char) -> Option<String> {
    if ptr.is_null() {
        return None;
    }
    unsafe { CStr::from_ptr(ptr).to_str().ok().map(|s| s.to_string()) }
}

fn to_c_json<T: Serialize>(value: &T) -> *mut c_char {
    let json = serde_json::to_string(value)
        .unwrap_or_else(|e| format!("{{\"ok\":false,\"error\":\"{}\"}}", e));
    let safe = json.replace('\0', "");
    CString::new(safe)
        .unwrap_or_else(|_| CString::new("{\"ok\":false,\"error\":\"json encoding error\"}").unwrap())
        .into_raw()
}

fn path_ext(name: &str) -> String {
    let slash = name.rfind(['/', '\\']).map(|i| i as isize).unwrap_or(-1);
    match name.rfind('.') {
        Some(dot) if (dot as isize) > slash => name[dot..].to_ascii_lowercase(),
        _ => String::new(),
    }
}

fn kind_from_ext(ext: &str) -> &'static str {
    match ext {
        ".pimg" | ".psb" => "psb",
        ".png" | ".jpg" | ".jpeg" | ".bmp" | ".webp" | ".tlg" | ".g00" | ".hg3" | ".hg2"
        | ".pna" | ".tga" | ".dds" | ".gif" | ".psd" => "image",
        ".ogg" | ".wav" | ".mp3" | ".opus" | ".flac" | ".m4a" | ".wma" | ".adx" | ".owp" => "audio",
        ".ks" | ".tjs" | ".txt" | ".json" | ".xml" | ".ini" | ".csv" | ".scn" | ".rpy"
        | ".lua" | ".ast" | ".asd" | ".cfg" | ".log" | ".tsv" | ".yaml" | ".yml" | ".sli" => "text",
        ".mp4" | ".webm" | ".mpg" | ".mpeg" | ".wmv" | ".avi" | ".ogv" | ".omv" | ".mkv" => "video",
        _ => "other",
    }
}

fn sniff_magic(b: &[u8]) -> Option<(&'static str, &'static str)> {
    if b.len() < 2 {
        return None;
    }
    if b.len() >= 4 && (&b[..4] == b"PSB\0" || &b[..4] == b"mdf\0") {
        return Some(("psb", ".pimg"));
    }
    if b.len() >= 8 && &b[..8] == b"\x89PNG\r\n\x1a\n" {
        return Some(("image", ".png"));
    }
    if b.len() >= 4 && &b[..3] == b"TLG" && matches!(b[3], b'0' | b'5' | b'6') {
        return Some(("image", ".tlg"));
    }
    if b.len() >= 3 && b[0] == 0xFF && b[1] == 0xD8 && b[2] == 0xFF {
        return Some(("image", ".jpg"));
    }
    if b.len() >= 12 && &b[..4] == b"RIFF" && &b[8..12] == b"WEBP" {
        return Some(("image", ".webp"));
    }
    if b.len() >= 4 && &b[..4] == b"GIF8" {
        return Some(("image", ".gif"));
    }
    if b.len() >= 14 && &b[..2] == b"BM" && b[6..10] == [0, 0, 0, 0] {
        return Some(("image", ".bmp"));
    }
    if b.len() >= 4 && &b[..4] == b"8BPS" {
        return Some(("image", ".psd"));
    }
    if b.len() >= 4 && &b[..4] == b"DDS " {
        return Some(("image", ".dds"));
    }
    if b.len() >= 4 && &b[..4] == b"OggS" {
        return Some(("audio", ".ogg"));
    }
    if b.len() >= 12 && &b[..4] == b"RIFF" && &b[8..12] == b"WAVE" {
        return Some(("audio", ".wav"));
    }
    if b.len() >= 4 && &b[..4] == b"fLaC" {
        return Some(("audio", ".flac"));
    }
    if b.len() >= 3 && &b[..3] == b"ID3" {
        return Some(("audio", ".mp3"));
    }
    if b.len() >= 8 && b[..8] == [0x30, 0x26, 0xB2, 0x75, 0x8E, 0x66, 0xCF, 0x11] {
        return Some(("video", ".wmv"));
    }
    if b.len() >= 8 && &b[4..8] == b"ftyp" {
        return Some(("video", ".mp4"));
    }
    if b.len() >= 4 && b[..4] == [0x1A, 0x45, 0xDF, 0xA3] {
        return Some(("video", ".webm"));
    }
    if b.len() >= 5 && b[0] == 0xFE && b[1] == 0xFE && b[2] <= 2 && b[3] == 0xFF && b[4] == 0xFE {
        return Some(("text", ".txt"));
    }
    if is_amv_bytes(b) {
        return Some(("video", ".amv"));
    }
    if is_pbd_bytes(b) {
        return Some(("other", ".pbd"));
    }
    if b.len() >= 2 && ((b[0] == 0xFF && b[1] == 0xFE) || (b[0] == 0xFE && b[1] == 0xFF)) {
        return Some(("text", ".txt"));
    }
    if b.len() >= 3 && b[..3] == [0xEF, 0xBB, 0xBF] {
        return Some(("text", ".txt"));
    }
    let check_len = b.len().min(48);
    if check_len >= 4 && !b[..check_len].contains(&0) {
        let printable = b[..check_len]
            .iter()
            .filter(|&&c| c == 9 || c == 10 || c == 13 || (32..=126).contains(&c))
            .count();
        if printable * 100 >= check_len * 88 {
            return Some(("text", ".txt"));
        }
    }
    None
}

fn load_rule_names(rules_dir: Option<&str>) -> Hxv4NameMap {
    let mut merged = Hxv4NameMap::default();
    let Some(dir) = rules_dir.filter(|s| !s.trim().is_empty()) else {
        return merged;
    };
    let Ok(read_dir) = fs::read_dir(dir) else {
        return merged;
    };
    for item in read_dir.flatten() {
        let path = item.path();
        if path
            .extension()
            .and_then(|e| e.to_str())
            .is_some_and(|e| e.eq_ignore_ascii_case("lst"))
        {
            if let Ok(map) = Hxv4NameMap::load(&path) {
                merged.paths.extend(map.paths);
                merged.names.extend(map.names);
            }
        }
    }
    merged
}

fn read_prefix_from_file(file: &mut File, entry: &xp3_brute::Entry, max_bytes: usize) -> Option<Vec<u8>> {
    let seg = entry.segments.first()?;
    file.seek(SeekFrom::Start(seg.archive_offset)).ok()?;
    let method = seg.flags & 7;
    let mut buf = vec![0u8; max_bytes];
    let n = match method {
        0 => {
            let to_read = (seg.archive_size as usize).min(max_bytes);
            file.read(&mut buf[..to_read]).ok()?
        }
        1 => {
            let limited = file.take(seg.archive_size);
            let mut decoder = ZlibDecoder::new(limited);
            let mut total = 0;
            while total < max_bytes {
                match decoder.read(&mut buf[total..]) {
                    Ok(0) => break,
                    Ok(k) => total += k,
                    Err(_) => break,
                }
            }
            total
        }
        _ => return None,
    };
    buf.truncate(n);
    Some(buf)
}

fn apply_mode(mode: &mut DecryptMode, entry: &xp3_brute::Entry, bytes: &mut [u8]) -> Result<(), String> {
    match mode {
        DecryptMode::Hxv4 { filter, by_id } => {
            if let Some(hx_id) = entry.hxv4_id {
                if let Some(&(entry_key, filter_flag, _)) = by_id.get(&hx_id) {
                    filter.apply_entry(entry_key, filter_flag, 0, bytes);
                }
            }
            Ok(())
        }
        DecryptMode::Cxdec { filter } => {
            let hash = entry.adler.unwrap_or(0);
            filter.apply(0, hash, bytes).map_err(|e| e.to_string())
        }
        DecryptMode::Plain => Ok(()),
    }
}

fn open_or_get(archive_path: &str, rules_dir: Option<&str>) -> Result<(), String> {
    let norm = archive_path.to_ascii_lowercase();
    {
        let mut guard = sessions().lock().map_err(|_| "session lock poisoned".to_string())?;
        if let Some(pos) = guard
            .iter()
            .position(|s| s.archive_path.to_ascii_lowercase() == norm)
        {
            let existing = guard.remove(pos).unwrap();
            guard.push_front(existing);
            return Ok(());
        }
    }

    let path = Path::new(archive_path);
    if !path.is_file() {
        return Err(format!("封包文件不存在: {archive_path}"));
    }
    let archive = Archive::open(path).map_err(|e| format!("无法解析 XP3 封包: {e}"))?;

    let mut scheme_label = String::from("内置原生引擎 · 未加密");
    let mut mode = DecryptMode::Plain;

    if let (Some(desc), Some(special_blob)) = (&archive.hxv4, archive.hxv4_special_index_bytes()) {
        match recover_hxv4_keys_auto(path, special_blob, desc.kind, None) {
            Ok(Some(mut recovery)) => {
                let name_map = load_rule_names(rules_dir);
                if !name_map.names.is_empty() || !name_map.paths.is_empty() {
                    recovery.index.apply_names(&name_map);
                }
                let exe_name = recovery
                    .exe
                    .file_name()
                    .and_then(|s| s.to_str())
                    .unwrap_or("主程序")
                    .to_string();
                let mut by_id = HashMap::new();
                for item in recovery.index.by_id().values() {
                    let display = match (&item.path, &item.name) {
                        (Some(p), Some(n)) if !p.is_empty() && p != "/" => {
                            Some(format!("{}/{}", p.trim_end_matches('/'), n))
                        }
                        (_, Some(n)) => Some(n.clone()),
                        _ => None,
                    };
                    by_id.insert(item.id, (item.entry_key, item.filter_flag, display));
                }
                scheme_label = format!("内置原生解密 · HxV4 ({exe_name})");
                mode = DecryptMode::Hxv4 {
                    filter: recovery.native_filter,
                    by_id,
                };
            }
            Ok(None) => {
                return Err("未在游戏目录找到可用于自动提取 HxV4 密钥的 KirikiriZ 主程序".to_string());
            }
            Err(err) => {
                return Err(format!("HxV4 密钥自动提取失败: {err}"));
            }
        }
    } else {
        // Only probe .tpm files for classic CxDec (standard plugin/*.dll like wuvorbis/krmovie are never CxDec and take 30s+ to scan).
        let mut native_cxdec: Option<(String, CxdecNativeFilter)> = None;
        if let Some(parent) = path.parent() {
            let mut tpms = Vec::new();
            for search_dir in [parent.to_path_buf(), parent.join("plugin")] {
                if let Ok(rd) = fs::read_dir(&search_dir) {
                    for e in rd.flatten() {
                        let p = e.path();
                        if p.is_file()
                            && p.extension()
                                .and_then(|s| s.to_str())
                                .is_some_and(|s| s.eq_ignore_ascii_case("tpm"))
                        {
                            tpms.push(p);
                        }
                    }
                }
            }
            for tpm in tpms {
                if let Ok(candidates) = probe_cxdec_path(&tpm) {
                    for cand in candidates {
                        if !cand.native_complete() {
                            continue;
                        }
                        if let Ok(filter) = CxdecNativeFilter::open(&cand.path) {
                            if filter.probe().native_complete() {
                                let label = format!("{:?}", generation_from_probe(filter.probe()));
                                native_cxdec = Some((label, filter));
                                break;
                            }
                        }
                    }
                }
                if native_cxdec.is_some() {
                    break;
                }
            }
        }
        if let Some((label, filter)) = native_cxdec {
            scheme_label = format!("内置原生解密 · CxDec ({label})");
            mode = DecryptMode::Cxdec { filter };
        } else {
            let has_encrypted = archive.entries.iter().any(|e| (e.flags & 0x8000_0000) != 0);
            if has_encrypted {
                return Err("该 XP3 需要选择解密方案".to_string());
            }
        }
    }

    let mut entries = Vec::with_capacity(archive.entries.len());
    let mut name_to_raw_index = HashMap::with_capacity(archive.entries.len());
    let mut used_names: HashSet<String> = HashSet::with_capacity(archive.entries.len());
    let mut file_for_sniff = File::open(path).ok();

    let sniff_limit = if archive.entries.len() <= 2000 {
        archive.entries.len()
    } else {
        800
    };
    let mut sniffed_count = 0usize;

    for (raw_idx, entry) in archive.entries.iter().enumerate() {
        if entry.is_protected_dummy() {
            continue;
        }
        let mut display_name = entry.preferred_name().to_string();
        if let DecryptMode::Hxv4 { by_id, .. } = &mode {
            if let Some(hx_id) = entry.hxv4_id {
                if let Some((_, _, Some(recovered_name))) = by_id.get(&hx_id) {
                    display_name = recovered_name.clone();
                }
            }
        }

        let mut ext = path_ext(&display_name);
        let mut kind = kind_from_ext(&ext).to_string();

        if kind == "other" && ext.is_empty() && sniffed_count < sniff_limit {
            if let Some(ref mut f) = file_for_sniff {
                if let Some(mut prefix) = read_prefix_from_file(f, entry, 64) {
                    if apply_mode(&mut mode, entry, &mut prefix).is_ok() {
                        if let Some((sk, se)) = sniff_magic(&prefix) {
                            kind = sk.to_string();
                            ext = se.to_string();
                        }
                    }
                }
            }
            sniffed_count += 1;
        }

        if !used_names.insert(display_name.clone()) {
            display_name = format!("{display_name}#{raw_idx}");
            used_names.insert(display_name.clone());
        }

        let offset = entry.segments.first().map(|s| s.archive_offset).unwrap_or(0);
        let dto_idx = entries.len();
        name_to_raw_index.insert(display_name.clone(), raw_idx);
        entries.push(EntryDto {
            index: dto_idx,
            name: display_name,
            entry_type: kind.clone(),
            size: entry.original_size,
            offset,
            extension: ext,
            kind,
        });
    }

    let cached = CachedXp3 {
        archive_path: archive_path.to_string(),
        archive,
        scheme_label,
        mode,
        entries,
        name_to_raw_index,
    };

    let mut guard = sessions().lock().map_err(|_| "session lock poisoned".to_string())?;
    guard.push_front(cached);
    while guard.len() > 4 {
        guard.pop_back();
    }
    Ok(())
}

fn decrypt_raw_entry(session: &mut CachedXp3, raw_idx: usize) -> Result<Vec<u8>, String> {
    let mut bytes = session
        .archive
        .reconstruct_entry(raw_idx)
        .or_else(|_| session.archive.reconstruct_entry_segments(raw_idx))
        .map_err(|e| format!("读取 XP3 条目失败: {e}"))?;
    let entry = session
        .archive
        .entries
        .get(raw_idx)
        .ok_or_else(|| "条目索引越界".to_string())?;
    apply_mode(&mut session.mode, entry, &mut bytes)?;
    Ok(bytes)
}

fn decode_text(bytes: &[u8]) -> (String, String) {
    if bytes.len() >= 5
        && bytes[0] == 0xFE
        && bytes[1] == 0xFE
        && bytes[2] <= 2
        && bytes[3] == 0xFF
        && bytes[4] == 0xFE
    {
        if let Some(decoded) = decode_kirikiri_text(bytes) {
            let (_, text) = decode_text(&decoded);
            return ("kirikiri-crypt-text".into(), text);
        }
    }
    if bytes.starts_with(&[0xEF, 0xBB, 0xBF]) {
        return ("utf-8".into(), String::from_utf8_lossy(&bytes[3..]).into_owned());
    }
    if bytes.starts_with(&[0xFF, 0xFE]) {
        let (cow, _, _) = encoding_rs::UTF_16LE.decode(&bytes[2..]);
        return ("utf-16le".into(), cow.into_owned());
    }
    if bytes.starts_with(&[0xFE, 0xFF]) {
        let (cow, _, _) = encoding_rs::UTF_16BE.decode(&bytes[2..]);
        return ("utf-16be".into(), cow.into_owned());
    }
    if let Ok(s) = std::str::from_utf8(bytes) {
        return ("utf-8".into(), s.to_string());
    }
    let (cow, _, had_errors) = encoding_rs::SHIFT_JIS.decode(bytes);
    if !had_errors {
        return ("shift_jis".into(), cow.into_owned());
    }
    let (cow, _, _) = encoding_rs::GBK.decode(bytes);
    ("gbk".into(), cow.into_owned())
}

fn sanitize_relative_path(output_dir: &Path, entry_name: &str) -> PathBuf {
    let mut out = output_dir.to_path_buf();
    for part in entry_name.split(['/', '\\']) {
        if part.is_empty() || part == "." || part == ".." {
            continue;
        }
        let cleaned: String = part
            .chars()
            .map(|c| {
                if matches!(c, '<' | '>' | ':' | '"' | '|' | '?' | '*') || c.is_control() {
                    '_'
                } else {
                    c
                }
            })
            .collect();
        if !cleaned.is_empty() {
            out.push(cleaned);
        }
    }
    out
}

#[derive(Serialize)]
#[serde(rename_all = "camelCase")]
struct OpenReply {
    ok: bool,
    archive_path: String,
    format_tag: String,
    description: String,
    scheme_used: Option<String>,
    needs_scheme: bool,
    notice: Option<String>,
    available_schemes: Vec<String>,
    entries: Vec<EntryDto>,
    error: Option<String>,
}

#[derive(Serialize)]
#[serde(rename_all = "camelCase")]
struct PreviewReply {
    ok: bool,
    entry_name: String,
    kind: String,
    mime_type: Option<String>,
    file_path: Option<String>,
    width: Option<u32>,
    height: Option<u32>,
    bpp: Option<u32>,
    format_tag: Option<String>,
    encoding: Option<String>,
    text: Option<String>,
    hex_preview: Option<String>,
    size: Option<u64>,
    error: Option<String>,
}

#[derive(Deserialize)]
#[serde(rename_all = "camelCase")]
struct ExtractRequest {
    archive_path: String,
    entry_names: Option<Vec<String>>,
    output_dir: String,
    convert_images: bool,
    rules_dir: Option<String>,
}

#[derive(Serialize)]
#[serde(rename_all = "camelCase")]
struct ExtractReply {
    ok: bool,
    extracted_count: usize,
    failed_count: usize,
    output_dir: String,
    errors: Vec<String>,
    psb_files: Vec<String>,
    error: Option<String>,
}

#[no_mangle]
pub extern "C" fn galtool_xp3_open(
    archive_path: *const c_char,
    rules_dir: *const c_char,
) -> *mut c_char {
    let Some(path) = cstr_to_string(archive_path) else {
        return to_c_json(&OpenReply {
            ok: false,
            archive_path: String::new(),
            format_tag: "XP3".into(),
            description: String::new(),
            scheme_used: None,
            needs_scheme: false,
            notice: None,
            available_schemes: vec![],
            entries: vec![],
            error: Some("archivePath is null".into()),
        });
    };
    let rules = cstr_to_string(rules_dir);
    if let Err(err) = open_or_get(&path, rules.as_deref()) {
        return to_c_json(&OpenReply {
            ok: false,
            archive_path: path,
            format_tag: "XP3".into(),
            description: String::new(),
            scheme_used: None,
            needs_scheme: false,
            notice: None,
            available_schemes: vec![],
            entries: vec![],
            error: Some(err),
        });
    }
    let guard = sessions().lock().unwrap();
    let s = guard.front().unwrap();
    to_c_json(&OpenReply {
        ok: true,
        archive_path: s.archive_path.clone(),
        format_tag: "XP3".into(),
        description: "KiriKiriZ XP3 (内置原生离线解密)".into(),
        scheme_used: Some(s.scheme_label.clone()),
        needs_scheme: false,
        notice: None,
        available_schemes: vec![],
        entries: s.entries.clone(),
        error: None,
    })
}

#[no_mangle]
pub extern "C" fn galtool_xp3_preview(
    archive_path: *const c_char,
    entry_name: *const c_char,
    temp_dir: *const c_char,
    rules_dir: *const c_char,
) -> *mut c_char {
    let (Some(path), Some(name), Some(tmp)) = (
        cstr_to_string(archive_path),
        cstr_to_string(entry_name),
        cstr_to_string(temp_dir),
    ) else {
        return to_c_json(&PreviewReply {
            ok: false,
            entry_name: String::new(),
            kind: "binary".into(),
            mime_type: None,
            file_path: None,
            width: None,
            height: None,
            bpp: None,
            format_tag: None,
            encoding: None,
            text: None,
            hex_preview: None,
            size: None,
            error: Some("Invalid preview arguments".into()),
        });
    };
    let rules = cstr_to_string(rules_dir);
    if let Err(err) = open_or_get(&path, rules.as_deref()) {
        return to_c_json(&PreviewReply {
            ok: false,
            entry_name: name,
            kind: "binary".into(),
            mime_type: None,
            file_path: None,
            width: None,
            height: None,
            bpp: None,
            format_tag: None,
            encoding: None,
            text: None,
            hex_preview: None,
            size: None,
            error: Some(err),
        });
    }

    let bytes = {
        let mut guard = sessions().lock().unwrap();
        let s = guard.front_mut().unwrap();
        let Some(&raw_idx) = s.name_to_raw_index.get(&name) else {
            return to_c_json(&PreviewReply {
                ok: false,
                entry_name: name,
                kind: "binary".into(),
                mime_type: None,
                file_path: None,
                width: None,
                height: None,
                bpp: None,
                format_tag: None,
                encoding: None,
                text: None,
                hex_preview: None,
                size: None,
                error: Some("找不到指定条目".into()),
            });
        };
        match decrypt_raw_entry(s, raw_idx) {
            Ok(b) => b,
            Err(err) => {
                return to_c_json(&PreviewReply {
                    ok: false,
                    entry_name: name,
                    kind: "binary".into(),
                    mime_type: None,
                    file_path: None,
                    width: None,
                    height: None,
                    bpp: None,
                    format_tag: None,
                    encoding: None,
                    text: None,
                    hex_preview: None,
                    size: None,
                    error: Some(err),
                });
            }
        }
    };

    let size = bytes.len() as u64;
    let mut ext = path_ext(&name);
    let mut kind = kind_from_ext(&ext);
    if let Some((sk, se)) = sniff_magic(&bytes) {
        kind = sk;
        if ext.is_empty() || sk == "psb" {
            ext = se.to_string();
        }
    }

    let _ = fs::create_dir_all(&tmp);
    let stem = Path::new(&tmp).join("entry");

    match kind {
        "psb" => {
            let out_path = stem.with_extension(if ext == ".psb" { "psb" } else { "pimg" });
            if let Err(e) = fs::write(&out_path, &bytes) {
                return to_c_json(&PreviewReply {
                    ok: false,
                    entry_name: name,
                    kind: "psb".into(),
                    mime_type: None,
                    file_path: None,
                    width: None,
                    height: None,
                    bpp: None,
                    format_tag: Some("PSB".into()),
                    encoding: None,
                    text: None,
                    hex_preview: None,
                    size: Some(size),
                    error: Some(e.to_string()),
                });
            }
            to_c_json(&PreviewReply {
                ok: true,
                entry_name: name,
                kind: "psb".into(),
                mime_type: None,
                file_path: Some(out_path.to_string_lossy().into_owned()),
                width: None,
                height: None,
                bpp: None,
                format_tag: Some("PSB".into()),
                encoding: None,
                text: None,
                hex_preview: None,
                size: Some(size),
                error: None,
            })
        }
        "image" => {
            if ext == ".tlg" || (bytes.len() >= 4 && &bytes[..3] == b"TLG") {
                match decode_tlg(&bytes) {
                    Ok(decoded) => {
                        let out_path = stem.with_extension("png");
                        let w = decoded.info.width;
                        let h = decoded.info.height;
                        let opts = TlgExportOptions {
                            format: TlgExportFormat::Png,
                            jpeg_quality: 95,
                        };
                        if let Err(e) = export_decoded_tlg(&decoded, &out_path, opts) {
                            return to_c_json(&PreviewReply {
                                ok: false,
                                entry_name: name,
                                kind: "image".into(),
                                mime_type: None,
                                file_path: None,
                                width: None,
                                height: None,
                                bpp: None,
                                format_tag: Some("TLG".into()),
                                encoding: None,
                                text: None,
                                hex_preview: None,
                                size: Some(size),
                                error: Some(e.to_string()),
                            });
                        }
                        return to_c_json(&PreviewReply {
                            ok: true,
                            entry_name: name,
                            kind: "image".into(),
                            mime_type: Some("image/png".into()),
                            file_path: Some(out_path.to_string_lossy().into_owned()),
                            width: Some(w),
                            height: Some(h),
                            bpp: Some(32),
                            format_tag: Some("TLG".into()),
                            encoding: None,
                            text: None,
                            hex_preview: None,
                            size: Some(size),
                            error: None,
                        });
                    }
                    Err(e) => {
                        return to_c_json(&PreviewReply {
                            ok: false,
                            entry_name: name,
                            kind: "image".into(),
                            mime_type: None,
                            file_path: None,
                            width: None,
                            height: None,
                            bpp: None,
                            format_tag: Some("TLG".into()),
                            encoding: None,
                            text: None,
                            hex_preview: None,
                            size: Some(size),
                            error: Some(format!("TLG 解码失败: {e}")),
                        });
                    }
                }
            }
            if ext == ".bmp" {
                if let Ok(dyn_img) = image::load_from_memory(&bytes) {
                    let out_path = stem.with_extension("png");
                    if dyn_img.save(&out_path).is_ok() {
                        return to_c_json(&PreviewReply {
                            ok: true,
                            entry_name: name,
                            kind: "image".into(),
                            mime_type: Some("image/png".into()),
                            file_path: Some(out_path.to_string_lossy().into_owned()),
                            width: Some(dyn_img.width()),
                            height: Some(dyn_img.height()),
                            bpp: Some(32),
                            format_tag: Some("BMP".into()),
                            encoding: None,
                            text: None,
                            hex_preview: None,
                            size: Some(size),
                            error: None,
                        });
                    }
                }
            }
            let (raw_ext, mime) = match ext.as_str() {
                ".jpg" | ".jpeg" => ("jpg", "image/jpeg"),
                ".webp" => ("webp", "image/webp"),
                ".gif" => ("gif", "image/gif"),
                _ => ("png", "image/png"),
            };
            let out_path = stem.with_extension(raw_ext);
            if let Err(e) = fs::write(&out_path, &bytes) {
                return to_c_json(&PreviewReply {
                    ok: false,
                    entry_name: name,
                    kind: "image".into(),
                    mime_type: None,
                    file_path: None,
                    width: None,
                    height: None,
                    bpp: None,
                    format_tag: None,
                    encoding: None,
                    text: None,
                    hex_preview: None,
                    size: Some(size),
                    error: Some(e.to_string()),
                });
            }
            let dims = image::image_dimensions(&out_path).ok();
            to_c_json(&PreviewReply {
                ok: true,
                entry_name: name,
                kind: "image".into(),
                mime_type: Some(mime.into()),
                file_path: Some(out_path.to_string_lossy().into_owned()),
                width: dims.map(|d| d.0),
                height: dims.map(|d| d.1),
                bpp: Some(32),
                format_tag: Some(raw_ext.to_ascii_uppercase()),
                encoding: None,
                text: None,
                hex_preview: None,
                size: Some(size),
                error: None,
            })
        }
        "audio" => {
            let (raw_ext, mime) = match ext.as_str() {
                ".wav" => ("wav", "audio/wav"),
                ".mp3" => ("mp3", "audio/mpeg"),
                ".flac" => ("flac", "audio/flac"),
                ".m4a" => ("m4a", "audio/mp4"),
                _ => ("ogg", "audio/ogg"),
            };
            let out_path = stem.with_extension(raw_ext);
            let _ = fs::write(&out_path, &bytes);
            to_c_json(&PreviewReply {
                ok: true,
                entry_name: name,
                kind: "audio".into(),
                mime_type: Some(mime.into()),
                file_path: Some(out_path.to_string_lossy().into_owned()),
                width: None,
                height: None,
                bpp: None,
                format_tag: Some(raw_ext.to_ascii_uppercase()),
                encoding: None,
                text: None,
                hex_preview: None,
                size: Some(size),
                error: None,
            })
        }
        "text" => {
            let slice = &bytes[..bytes.len().min(512 * 1024)];
            let (encoding, text) = decode_text(slice);
            to_c_json(&PreviewReply {
                ok: true,
                entry_name: name,
                kind: "text".into(),
                mime_type: None,
                file_path: None,
                width: None,
                height: None,
                bpp: None,
                format_tag: None,
                encoding: Some(encoding),
                text: Some(text),
                hex_preview: None,
                size: Some(size),
                error: None,
            })
        }
        _ => {
            let hex = bytes
                .iter()
                .take(512)
                .map(|b| format!("{b:02X}"))
                .collect::<Vec<_>>()
                .join(" ");
            to_c_json(&PreviewReply {
                ok: true,
                entry_name: name,
                kind: "binary".into(),
                mime_type: None,
                file_path: None,
                width: None,
                height: None,
                bpp: None,
                format_tag: None,
                encoding: None,
                text: None,
                hex_preview: Some(hex),
                size: Some(size),
                error: None,
            })
        }
    }
}

#[no_mangle]
pub extern "C" fn galtool_xp3_extract(request_json: *const c_char) -> *mut c_char {
    let Some(json) = cstr_to_string(request_json) else {
        return to_c_json(&ExtractReply {
            ok: false,
            extracted_count: 0,
            failed_count: 0,
            output_dir: String::new(),
            errors: vec!["null request".into()],
            psb_files: vec![],
            error: Some("null request".into()),
        });
    };
    let req: ExtractRequest = match serde_json::from_str(&json) {
        Ok(r) => r,
        Err(e) => {
            return to_c_json(&ExtractReply {
                ok: false,
                extracted_count: 0,
                failed_count: 0,
                output_dir: String::new(),
                errors: vec![e.to_string()],
                psb_files: vec![],
                error: Some(e.to_string()),
            });
        }
    };

    if let Err(err) = open_or_get(&req.archive_path, req.rules_dir.as_deref()) {
        return to_c_json(&ExtractReply {
            ok: false,
            extracted_count: 0,
            failed_count: 0,
            output_dir: req.output_dir,
            errors: vec![err.clone()],
            psb_files: vec![],
            error: Some(err),
        });
    }

    let out_dir = PathBuf::from(&req.output_dir);
    if let Err(e) = fs::create_dir_all(&out_dir) {
        return to_c_json(&ExtractReply {
            ok: false,
            extracted_count: 0,
            failed_count: 0,
            output_dir: req.output_dir,
            errors: vec![e.to_string()],
            psb_files: vec![],
            error: Some(e.to_string()),
        });
    }

    let filter_set: HashSet<String> = req
        .entry_names
        .unwrap_or_default()
        .into_iter()
        .collect();

    let mut extracted_count = 0usize;
    let mut failed_count = 0usize;
    let mut errors = Vec::new();
    let mut psb_files = Vec::new();

    let mut guard = sessions().lock().unwrap();
    let s = guard.front_mut().unwrap();
    let items: Vec<(String, usize)> = s
        .entries
        .iter()
        .filter(|e| filter_set.is_empty() || filter_set.contains(&e.name))
        .filter_map(|e| s.name_to_raw_index.get(&e.name).map(|&idx| (e.name.clone(), idx)))
        .collect();

    for (name, raw_idx) in items {
        match decrypt_raw_entry(s, raw_idx) {
            Ok(bytes) => {
                let mut ext = path_ext(&name);
                let mut kind = kind_from_ext(&ext);
                let mut export_name = name.clone();
                if let Some((sk, se)) = sniff_magic(&bytes) {
                    kind = sk;
                    if ext.is_empty() {
                        export_name.push_str(se);
                        ext = se.to_string();
                    }
                }
                let mut target = sanitize_relative_path(&out_dir, &export_name);
                if let Some(parent) = target.parent() {
                    let _ = fs::create_dir_all(parent);
                }

                let mut saved = false;
                if req.convert_images && (ext == ".tlg" || (bytes.len() >= 4 && &bytes[..3] == b"TLG")) {
                    if let Ok(decoded) = decode_tlg(&bytes) {
                        let png_target = target.with_extension("png");
                        let opts = TlgExportOptions {
                            format: TlgExportFormat::Png,
                            jpeg_quality: 95,
                        };
                        if export_decoded_tlg(&decoded, &png_target, opts).is_ok() {
                            target = png_target;
                            saved = true;
                        }
                    }
                }
                if !saved {
                    if let Err(e) = fs::write(&target, &bytes) {
                        failed_count += 1;
                        if errors.len() < 50 {
                            errors.push(format!("{name}: {e}"));
                        }
                        continue;
                    }
                }
                if kind == "psb" {
                    psb_files.push(target.to_string_lossy().into_owned());
                }
                extracted_count += 1;
            }
            Err(e) => {
                failed_count += 1;
                if errors.len() < 50 {
                    errors.push(format!("{name}: {e}"));
                }
            }
        }
    }

    to_c_json(&ExtractReply {
        ok: true,
        extracted_count,
        failed_count,
        output_dir: req.output_dir,
        errors,
        psb_files,
        error: None,
    })
}

#[derive(Serialize)]
#[serde(rename_all = "camelCase")]
struct RecoverNamesReply {
    ok: bool,
    rules_file: Option<String>,
    archives_scanned: usize,
    scripts_mined: usize,
    total_entries: usize,
    recovered_names: usize,
    recovered_paths: usize,
    unique_names_matched: usize,
    unique_paths_matched: usize,
    error: Option<String>,
}

fn hex_upper(bytes: &[u8]) -> String {
    let mut s = String::with_capacity(bytes.len() * 2);
    for b in bytes {
        use std::fmt::Write;
        let _ = write!(&mut s, "{b:02X}");
    }
    s
}

const COMMON_VN_EXTS: &[&str] = &[
    ".png", ".tlg", ".pimg", ".psb", ".jpg", ".jpeg", ".bmp", ".webp", ".ogg", ".wav", ".opus",
    ".sli", ".ks", ".tjs", ".scn", ".txt", ".csv", ".asd", ".pbd", ".json", ".wmv", ".mp4", ".mpg",
    ".amv", ".ttf", ".otf", ".ini", ".cfg", ".xml", ".dat", ".macro", ".func",
];

const SEED_NAMES: &[&str] = &[
    "/", "bgimage", "fgimage", "evimage", "stimage", "image", "img", "cg", "bg", "fg", "ev",
    "bgm", "sound", "se", "voice", "koe", "scenario", "script", "system", "sys", "rule", "video",
    "movie", "mov", "patch", "data", "font", "fonts", "thum", "thumb", "thumbnail", "ui", "gui",
    "emote", "motion", "effect", "ef", "stand", "tachie", "face", "eye", "mouth", "adult",
    "startup.tjs", "first.ks", "config.tjs", "override.tjs", "Initialize.tjs", "MainWindow.tjs",
    "KAGLayer.tjs", "AfterInit.tjs", "conductor.tjs", "system.tjs", "envinit.tjs", "cglist.csv",
    "bglist.csv", "bgmlist.csv", "charinit.tjs", "default.ks", "macro.ks", "title.ks",
    "scenario/first.ks", "system/Initialize.tjs", "system/Config.tjs", "system/MainWindow.tjs",
];

fn test_candidate_against_wanted(
    raw: &str,
    seen: &mut HashSet<String>,
    wanted_paths: &HashSet<String>,
    wanted_names: &HashSet<String>,
    matched: &mut Hxv4NameMap,
) {
    let canonical = raw.trim().trim_matches(|c| matches!(c, '"' | '\'' | '<' | '>' | '(' | ')' | '[' | ']')).replace('\\', "/");
    if canonical.is_empty() || canonical.len() > 220 {
        return;
    }
    if !seen.insert(canonical.clone()) {
        return;
    }

    let mut check_path = |p: &str| {
        if p.is_empty() {
            return;
        }
        let h = hex_upper(&hxv4_path_hash(p));
        if wanted_paths.contains(&h) {
            matched.paths.entry(h).or_insert_with(|| p.to_string());
        }
    };

    let mut check_name = |n: &str| {
        if n.is_empty() {
            return;
        }
        let h = hex_upper(&hxv4_filename_hash(n));
        if wanted_names.contains(&h) {
            matched.names.entry(h).or_insert_with(|| n.to_string());
        }
        let lower = n.to_ascii_lowercase();
        if lower != n {
            let hl = hex_upper(&hxv4_filename_hash(&lower));
            if wanted_names.contains(&hl) {
                matched.names.entry(hl).or_insert(lower);
            }
        }
    };

    if canonical == "/" {
        check_path("/");
        return;
    }

    check_path(&canonical);
    let trimmed = canonical.trim_matches('/');
    if !trimmed.is_empty() {
        check_path(trimmed);
        check_path(&format!("/{trimmed}"));
        check_path(&format!("{trimmed}/"));
        check_path(&format!("/{trimmed}/"));
    }

    let parts: Vec<&str> = canonical.split('/').filter(|p| !p.is_empty()).collect();
    if parts.is_empty() {
        return;
    }

    // Check directory prefixes
    let mut prefix = String::new();
    for (idx, part) in parts.iter().enumerate() {
        if idx > 0 {
            prefix.push('/');
        }
        prefix.push_str(part);
        check_path(&prefix);
        check_path(&format!("/{prefix}"));
        check_path(&format!("{prefix}/"));
        check_path(&format!("/{prefix}/"));
    }

    let basename = parts[parts.len() - 1];
    check_name(basename);

    // If basename has no extension (typical in KAG storage="..." references), test common VN extensions
    if !basename.contains('.') && basename.len() <= 72 {
        for ext in COMMON_VN_EXTS {
            let with_ext = format!("{basename}{ext}");
            check_name(&with_ext);
        }
    }
}

#[no_mangle]
pub extern "C" fn galtool_xp3_recover_names(
    game_dir: *const c_char,
    rules_dir: *const c_char,
) -> *mut c_char {
    let (Some(game_dir_str), Some(rules_dir_str)) =
        (cstr_to_string(game_dir), cstr_to_string(rules_dir))
    else {
        return to_c_json(&RecoverNamesReply {
            ok: false,
            rules_file: None,
            archives_scanned: 0,
            scripts_mined: 0,
            total_entries: 0,
            recovered_names: 0,
            recovered_paths: 0,
            unique_names_matched: 0,
            unique_paths_matched: 0,
            error: Some("参数无效".into()),
        });
    };

    let dir_path = Path::new(&game_dir_str);
    if !dir_path.is_dir() {
        return to_c_json(&RecoverNamesReply {
            ok: false,
            rules_file: None,
            archives_scanned: 0,
            scripts_mined: 0,
            total_entries: 0,
            recovered_names: 0,
            recovered_paths: 0,
            unique_names_matched: 0,
            unique_paths_matched: 0,
            error: Some("游戏目录不存在".into()),
        });
    }

    let mut xp3_files: Vec<PathBuf> = fs::read_dir(dir_path)
        .into_iter()
        .flatten()
        .flatten()
        .map(|e| e.path())
        .filter(|p| {
            p.is_file()
                && p.extension()
                    .and_then(|e| e.to_str())
                    .is_some_and(|e| e.eq_ignore_ascii_case("xp3"))
        })
        .collect();

    // Prioritize data.xp3 / patch.xp3 / steam.xp3 first
    xp3_files.sort_by_key(|p| {
        let name = p
            .file_name()
            .and_then(|n| n.to_str())
            .unwrap_or("")
            .to_ascii_lowercase();
        let prio = if name == "data.xp3" {
            0
        } else if name.contains("patch") || name.contains("update") || name.contains("steam") {
            1
        } else if name.contains("image") || name.contains("bg") || name.contains("fg") {
            2
        } else {
            3
        };
        (prio, name)
    });

    struct LoadedHxArchive {
        path: PathBuf,
        archive: Archive,
        filter: Hxv4NativeFilterManager,
        by_id: HashMap<u64, (u64, u16)>,
        index: xp3_brute::Hxv4Index,
    }

    let mut loaded: Vec<LoadedHxArchive> = Vec::new();
    let mut wanted_paths: HashSet<String> = HashSet::new();
    let mut wanted_names: HashSet<String> = HashSet::new();
    let mut exe_startup_tjs: Option<Vec<u8>> = None;

    for xp3_path in &xp3_files {
        let Ok(archive) = Archive::open(xp3_path) else {
            continue;
        };
        let (Some(desc), Some(special_blob)) =
            (&archive.hxv4, archive.hxv4_special_index_bytes())
        else {
            continue;
        };
        let Ok(Some(recovery)) = recover_hxv4_keys_auto(xp3_path, special_blob, desc.kind, None)
        else {
            continue;
        };
        if exe_startup_tjs.is_none() {
            if let Ok(analysis) = analyze_krkr_exe(&recovery.exe) {
                exe_startup_tjs = Some(analysis.startup_tjs);
            }
        }
        let mut by_id = HashMap::new();
        for item in recovery.index.by_id().values() {
            wanted_paths.insert(item.path_hash_hex());
            wanted_names.insert(item.name_hash_hex());
            by_id.insert(item.id, (item.entry_key, item.filter_flag));
        }
        loaded.push(LoadedHxArchive {
            path: xp3_path.clone(),
            archive,
            filter: recovery.native_filter,
            by_id,
            index: recovery.index,
        });
    }

    if loaded.is_empty() {
        return to_c_json(&RecoverNamesReply {
            ok: false,
            rules_file: None,
            archives_scanned: 0,
            scripts_mined: 0,
            total_entries: 0,
            recovered_names: 0,
            recovered_paths: 0,
            unique_names_matched: 0,
            unique_paths_matched: 0,
            error: Some("该目录下未发现可自动提取密钥的 HxV4 XP3 封包".into()),
        });
    }

    let mut seen: HashSet<String> = HashSet::new();
    let mut matched = Hxv4NameMap::default();

    // Pre-load existing rules that match wanted hashes
    let existing = load_rule_names(Some(&rules_dir_str));
    for (k, v) in existing.paths {
        if wanted_paths.contains(&k) {
            matched.paths.insert(k, v);
        }
    }
    for (k, v) in existing.names {
        if wanted_names.contains(&k) {
            matched.names.insert(k, v);
        }
    }

    // Seed built-in common directory & script names
    for seed in SEED_NAMES {
        test_candidate_against_wanted(seed, &mut seen, &wanted_paths, &wanted_names, &mut matched);
    }

    let mut scripts_mined = 0usize;

    // Helper closure to mine bytes from any script/text/TJS2/PSB blob
    let mut mine_blob = |bytes: &[u8]| {
        if bytes.starts_with(b"TJS2100\0") {
            if let Some(report) = analyze_script_names("script.tjs", bytes) {
                for cand in &report.candidates {
                    test_candidate_against_wanted(cand, &mut seen, &wanted_paths, &wanted_names, &mut matched);
                }
                if let Some(src) = &report.decompiled_tjs {
                    visit_name_candidates(src.as_bytes(), |c| {
                        test_candidate_against_wanted(c, &mut seen, &wanted_paths, &wanted_names, &mut matched);
                    });
                }
                if let Some(src) = &report.executable_tjs {
                    visit_name_candidates(src.as_bytes(), |c| {
                        test_candidate_against_wanted(c, &mut seen, &wanted_paths, &wanted_names, &mut matched);
                    });
                }
            }
            return;
        }

        if bytes.len() >= 5
            && bytes[0] == 0xFE
            && bytes[1] == 0xFE
            && bytes[2] <= 2
            && bytes[3] == 0xFF
            && bytes[4] == 0xFE
        {
            if let Some(decoded) = decode_kirikiri_text(bytes) {
                let (_, text) = decode_text(&decoded);
                visit_name_candidates(text.as_bytes(), |c| {
                    test_candidate_against_wanted(c, &mut seen, &wanted_paths, &wanted_names, &mut matched);
                });
                if let Some(report) = analyze_script_names("script.ks", text.as_bytes()) {
                    for cand in &report.candidates {
                        test_candidate_against_wanted(cand, &mut seen, &wanted_paths, &wanted_names, &mut matched);
                    }
                }
                if let Some(report) = analyze_script_names("script.tjs", text.as_bytes()) {
                    for cand in &report.candidates {
                        test_candidate_against_wanted(cand, &mut seen, &wanted_paths, &wanted_names, &mut matched);
                    }
                }
            }
            return;
        }

        if bytes.len() >= 4 && (&bytes[..4] == b"PSB\0" || &bytes[..4] == b"mdf\0") {
            if bytes.len() <= 1_500_000 {
                if let Ok(Some(decoded)) = decode_psb_with_key(bytes, None) {
                    visit_name_candidates(&decoded.normalized, |c| {
                        test_candidate_against_wanted(c, &mut seen, &wanted_paths, &wanted_names, &mut matched);
                    });
                }
            }
            return;
        }

        let (_, text) = decode_text(bytes);
        visit_name_candidates(text.as_bytes(), |c| {
            test_candidate_against_wanted(c, &mut seen, &wanted_paths, &wanted_names, &mut matched);
        });
        if let Some(report) = analyze_script_names("script.ks", text.as_bytes()) {
            for cand in &report.candidates {
                test_candidate_against_wanted(cand, &mut seen, &wanted_paths, &wanted_names, &mut matched);
            }
        }
    };

    if let Some(ref startup_bytes) = exe_startup_tjs {
        scripts_mined += 1;
        mine_blob(startup_bytes);
    }

    for arc in &loaded {
        let Ok(mut f) = File::open(&arc.path) else {
            continue;
        };
        for (raw_idx, entry) in arc.archive.entries.iter().enumerate() {
            if entry.is_protected_dummy()
                || entry.original_size == 0
                || entry.original_size > 2 * 1024 * 1024
            {
                continue;
            }
            // Fast 64-byte prefix check to skip images/audio/video without full decompression
            let Some(mut prefix) = read_prefix_from_file(&mut f, entry, 64) else {
                continue;
            };
            if let Some(hx_id) = entry.hxv4_id {
                if let Some(&(entry_key, filter_flag)) = arc.by_id.get(&hx_id) {
                    arc.filter.apply_entry(entry_key, filter_flag, 0, &mut prefix);
                }
            }
            let is_tjs2 = prefix.starts_with(b"TJS2100\0");
            let is_psb = prefix.len() >= 4 && (&prefix[..4] == b"PSB\0" || &prefix[..4] == b"mdf\0");
            let sniffed = sniff_magic(&prefix);
            let is_text = matches!(sniffed, Some(("text", _)));
            if !is_tjs2 && !is_text && !(is_psb && entry.original_size <= 1_500_000) {
                continue;
            }

            let Ok(mut bytes) = arc
                .archive
                .reconstruct_entry(raw_idx)
                .or_else(|_| arc.archive.reconstruct_entry_segments(raw_idx))
            else {
                continue;
            };
            if let Some(hx_id) = entry.hxv4_id {
                if let Some(&(entry_key, filter_flag)) = arc.by_id.get(&hx_id) {
                    arc.filter.apply_entry(entry_key, filter_flag, 0, &mut bytes);
                }
            }
            scripts_mined += 1;
            mine_blob(&bytes);
        }
    }

    // Pass 2: Sibling variant & numeric sequence expansion based on already-verified real names!
    // Every candidate is strictly verified against the exact 256-bit HxV4 filename hash (zero false positives).
    {
        let verified_names: Vec<String> = matched.names.values().cloned().collect();
        let mut group_max: HashMap<(String, usize, String), (u32, HashSet<String>)> = HashMap::new();
        let mut stem_exts: HashMap<String, HashSet<String>> = HashMap::new();

        for fname in &verified_names {
            let ext = path_ext(fname);
            if ext.is_empty() {
                continue;
            }
            let stem = &fname[..fname.len() - ext.len()];
            stem_exts.entry(stem.to_string()).or_default().insert(ext.clone());

            // Split stem into: <prefix><digits><trailing_suffix>
            // e.g. "ev022a" -> prefix="ev", digits="022" (width=3, val=22), suffix="a"
            let bytes = stem.as_bytes();
            if let Some(d_end) = bytes.iter().rposition(|b| b.is_ascii_digit()) {
                let mut d_start = d_end;
                while d_start > 0 && bytes[d_start - 1].is_ascii_digit() {
                    d_start -= 1;
                }
                let width = d_end - d_start + 1;
                if width <= 5 {
                    if let Ok(num) = stem[d_start..=d_end].parse::<u32>() {
                        let prefix = stem[..d_start].to_string();
                        let suffix = stem[d_end + 1..].to_string();
                        if suffix.len() <= 4 {
                            let entry = group_max
                                .entry((prefix, width, ext.clone()))
                                .or_insert_with(|| (0, HashSet::new()));
                            if num > entry.0 && num < 50000 {
                                entry.0 = num;
                            }
                            entry.1.insert(suffix);
                        }
                    }
                }
            }
        }

        let mut try_exact_name = |cand: &str| {
            let h = hex_upper(&hxv4_filename_hash(cand));
            if wanted_names.contains(&h) {
                matched.names.entry(h).or_insert_with(|| cand.to_string());
            }
        };

        // 2a: Sibling suffix variants for every matched <prefix><digits> (e.g. ev022a -> ev022b..z, ev022_a..z, ev022.asd)
        let mut checked_bases: HashSet<(String, String)> = HashSet::new();
        for fname in &verified_names {
            let ext = path_ext(fname);
            if ext.is_empty() {
                continue;
            }
            let stem = &fname[..fname.len() - ext.len()];
            let bytes = stem.as_bytes();
            if let Some(d_end) = bytes.iter().rposition(|b| b.is_ascii_digit()) {
                let base = &stem[..=d_end];
                if checked_bases.insert((base.to_string(), ext.clone())) {
                    try_exact_name(&format!("{base}{ext}"));
                    for ch in b'a'..=b'z' {
                        let c = ch as char;
                        try_exact_name(&format!("{base}{c}{ext}"));
                        try_exact_name(&format!("{base}_{c}{ext}"));
                    }
                    for suf in ["01", "02", "03", "04", "05", "06", "07", "08", "09", "10",
                                "ma", "mb", "mc", "md", "me", "sa", "sb", "sc", "la", "lb",
                                "a1", "a2", "a3", "b1", "b2", "b3", "c1", "c2",
                                "_s", "_m", "_l", "_n", "_e", "_d", "_y", "_thum", "_thumb", "_01", "_02", "_03"] {
                        try_exact_name(&format!("{base}{suf}{ext}"));
                    }
                }
                // Also try companion extensions for same stem (.png <-> .tlg <-> .asd <-> .pimg <-> .ogg <-> .sli)
                for alt_ext in [".png", ".tlg", ".asd", ".pimg", ".psb", ".ogg", ".sli", ".txt", ".json"] {
                    if alt_ext != ext {
                        try_exact_name(&format!("{stem}{alt_ext}"));
                    }
                }
            }
        }

        // 2b: Fill numeric gaps for image/script prefixes (skip huge voice opus/ogg tables; cap total hash probes for speed)
        let mut gap_probes = 0usize;
        const MAX_GAP_PROBES: usize = 150_000;
        for ((prefix, width, ext), (max_num, suffixes)) in &group_max {
            if gap_probes >= MAX_GAP_PROBES {
                break;
            }
            if *max_num == 0 || *max_num > 1500 {
                continue;
            }
            if matches!(ext.as_str(), ".ogg" | ".opus" | ".wav" | ".mp3" | ".m4a" | ".flac") {
                continue;
            }
            let limit = (*max_num + 10).min(1500);
            let mut test_suffixes: Vec<String> = suffixes.iter().cloned().collect();
            for s in ["", "a", "b", "c", "d", "e", "f", "g", "h", "_a", "_b", "_c", "01", "02"] {
                if !suffixes.contains(s) {
                    test_suffixes.push(s.to_string());
                }
            }
            for n in 0..=limit {
                if gap_probes >= MAX_GAP_PROBES {
                    break;
                }
                let base = format!("{prefix}{n:0width$}");
                for suf in &test_suffixes {
                    try_exact_name(&format!("{base}{suf}{ext}"));
                    gap_probes += 1;
                }
            }
        }
    }

    // Count how many total entries across all archives now have recovered names/paths
    let mut total_entries = 0usize;
    let mut recovered_names = 0usize;
    let mut recovered_paths = 0usize;
    for arc in &loaded {
        for item in arc.index.by_id().values() {
            total_entries += 1;
            if matched.names.contains_key(&item.name_hash_hex()) {
                recovered_names += 1;
            }
            if matched.paths.contains_key(&item.path_hash_hex()) {
                recovered_paths += 1;
            }
        }
    }

    let safe_game: String = dir_path
        .file_name()
        .and_then(|s| s.to_str())
        .unwrap_or("game")
        .chars()
        .map(|c| {
            if c.is_alphanumeric() || c == '_' || c == '-' {
                c
            } else {
                '_'
            }
        })
        .collect();
    let _ = fs::create_dir_all(&rules_dir_str);
    let out_lst = Path::new(&rules_dir_str).join(format!("HxNames_{safe_game}.lst"));
    if let Err(e) = matched.write(&out_lst) {
        return to_c_json(&RecoverNamesReply {
            ok: false,
            rules_file: None,
            archives_scanned: loaded.len(),
            scripts_mined,
            total_entries,
            recovered_names,
            recovered_paths,
            unique_names_matched: matched.names.len(),
            unique_paths_matched: matched.paths.len(),
            error: Some(format!("写入规则文件失败: {e}")),
        });
    }

    // Clear session cache so next open uses the newly written HxNames dictionary
    if let Ok(mut guard) = sessions().lock() {
        guard.clear();
    }

    to_c_json(&RecoverNamesReply {
        ok: true,
        rules_file: Some(out_lst.to_string_lossy().into_owned()),
        archives_scanned: loaded.len(),
        scripts_mined,
        total_entries,
        recovered_names,
        recovered_paths,
        unique_names_matched: matched.names.len(),
        unique_paths_matched: matched.paths.len(),
        error: None,
    })
}

#[no_mangle]
pub extern "C" fn galtool_xp3_close_all() {
    if let Ok(mut guard) = sessions().lock() {
        guard.clear();
    }
}

#[no_mangle]
pub extern "C" fn galtool_xp3_free(ptr: *mut c_char) {
    if !ptr.is_null() {
        unsafe {
            let _ = CString::from_raw(ptr);
        }
    }
}
