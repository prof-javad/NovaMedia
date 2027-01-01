// nova-torrent: local sidecar for Nova Media.
// Serves torrent streaming (HTTP Range on 127.0.0.1) and full downloads.
// Talks to the app over loopback HTTP with a per-run Bearer token.
// Prints one line `READY {"port":<port>}` on stdout after the listener is up.
// Exits when stdin closes (parent app closed) or on SIGTERM.

use std::collections::{HashMap, HashSet};
use std::num::NonZeroU32;
use std::path::PathBuf;
use std::sync::atomic::{AtomicBool, Ordering};
use std::sync::{Arc, Mutex};
use std::time::Duration;

use anyhow::{Context, Result};
use base64::Engine;
use librqbit::api::TorrentIdOrHash;
use librqbit::{
    AddTorrent, AddTorrentOptions, AddTorrentResponse, DhtSessionConfig, ManagedTorrent, Session,
    SessionOptions, SessionPersistenceConfig,
};
use serde::Deserialize;
use serde_json::{json, Value};
use tokio::io::{AsyncReadExt, AsyncSeekExt, AsyncWriteExt};
use tokio::net::{TcpListener, TcpStream};

struct Entry {
    id: usize,
    handle: Arc<ManagedTorrent>,
    mode: String,
    selected: Option<usize>,
    file_names: HashMap<usize, String>,
}

struct App {
    stream_session: Arc<Session>,
    download_session: Arc<Session>,
    stream_entries: Mutex<HashMap<String, Entry>>,
    download_entries: Mutex<HashMap<String, Entry>>,
    orphaned_incomplete: Mutex<HashSet<String>>,
    allow_seeding: AtomicBool,
    seed_only_while_downloading: AtomicBool,
    token: String,
    port: u16,
    cache_root: PathBuf,
    download_root: PathBuf,
}

#[derive(Deserialize, Default)]
struct LimitsRequest {
    download_kbps: Option<u32>,
    upload_kbps: Option<u32>,
    allow_seeding: Option<bool>,
    seed_only_while_downloading: Option<bool>,
}

#[derive(Deserialize, Default)]
struct TorrentRequest {
    source: Option<String>,
    torrent_base64: Option<String>,
    mode: Option<String>,
    file_index: Option<usize>,
    sub_dir: Option<String>,
    pause_after_metadata: Option<bool>,
    #[allow(dead_code)]
    title: Option<String>,
}

struct Request {
    method: String,
    path: String,
    query: HashMap<String, String>,
    headers: HashMap<String, String>,
    body: Vec<u8>,
}

struct Response {
    status: u16,
    content_type: String,
    body: Vec<u8>,
}

impl Response {
    fn json(status: u16, value: Value) -> Self {
        Self {
            status,
            content_type: "application/json".into(),
            body: value.to_string().into_bytes(),
        }
    }
    fn error(status: u16, message: impl Into<String>) -> Self {
        Self::json(status, json!({ "error": message.into() }))
    }
}

fn status_text(code: u16) -> &'static str {
    match code {
        200 => "OK",
        201 => "Created",
        206 => "Partial Content",
        400 => "Bad Request",
        401 => "Unauthorized",
        403 => "Forbidden",
        404 => "Not Found",
        408 => "Request Timeout",
        416 => "Range Not Satisfiable",
        500 => "Internal Server Error",
        _ => "OK",
    }
}

fn norm_ext(path: &str) -> String {
    path.rsplit('.').next().unwrap_or("").to_ascii_lowercase()
}

fn is_video(path: &str) -> bool {
    matches!(
        norm_ext(path).as_str(),
        "mp4" | "mkv" | "avi" | "mov" | "webm" | "m4v" | "ts" | "m2ts" | "wmv" | "flv" | "mpg" | "mpeg" | "ogv"
    )
}

fn mime_for(path: &str) -> &'static str {
    match norm_ext(path).as_str() {
        "mp4" | "m4v" | "mov" => "video/mp4",
        "mkv" => "video/x-matroska",
        "webm" => "video/webm",
        "avi" => "video/x-msvideo",
        "ts" | "m2ts" => "video/mp2t",
        "mp3" => "audio/mpeg",
        "flac" => "audio/flac",
        "srt" => "application/x-subrip",
        _ => "application/octet-stream",
    }
}

fn constant_time_eq(a: &str, b: &str) -> bool {
    let (a, b) = (a.as_bytes(), b.as_bytes());
    if a.len() != b.len() {
        return false;
    }
    let mut diff = 0u8;
    for i in 0..a.len() {
        diff |= a[i] ^ b[i];
    }
    diff == 0
}

#[tokio::main]
async fn main() -> Result<()> {
    tracing_subscriber::fmt()
        .with_writer(std::io::stderr)
        .with_env_filter(
            tracing_subscriber::EnvFilter::try_from_default_env()
                .unwrap_or_else(|_| tracing_subscriber::EnvFilter::new("error")),
        )
        .try_init()
        .ok();

    let token = std::env::var("NOVA_TORRENT_TOKEN").context("NOVA_TORRENT_TOKEN is required")?;
    if token.len() < 16 {
        anyhow::bail!("NOVA_TORRENT_TOKEN is too short");
    }
    let requested_port: u16 = std::env::var("NOVA_TORRENT_PORT")
        .ok()
        .and_then(|s| s.parse().ok())
        .unwrap_or(0);
    let cache_root = PathBuf::from(
        std::env::var("NOVA_TORRENT_CACHE").unwrap_or_else(|_| "torrent-cache".into()),
    );
    let download_root = PathBuf::from(
        std::env::var("NOVA_TORRENT_DOWNLOAD").unwrap_or_else(|_| "torrent-downloads".into()),
    );
    let session_dir = cache_root.join("session");
    let stream_session_dir = cache_root.join("stream-session");
    std::fs::create_dir_all(&session_dir)?;
    std::fs::create_dir_all(&stream_session_dir)?;
    std::fs::create_dir_all(&download_root)?;

    // Exit as soon as the parent closes our stdin pipe.
    std::thread::spawn(|| {
        let mut buf = [0u8; 64];
        let mut stdin = std::io::stdin();
        loop {
            match std::io::Read::read(&mut stdin, &mut buf) {
                Ok(0) | Err(_) => break,
                Ok(_) => {}
            }
        }
        std::process::exit(0);
    });

    // Keep downloads and streams in completely separate librqbit sessions so streaming
    // the same torrent never hijacks, overwrites, or falsely completes a real download.
    let download_session = Session::new_with_opts(
        download_root.clone(),
        SessionOptions {
            fastresume: true,
            persistence: Some(SessionPersistenceConfig::Json {
                folder: Some(session_dir.clone()),
            }),
            ..Default::default()
        },
    )
    .await
    .context("create download torrent session")?;

    let stream_session = Session::new_with_opts(
        cache_root.join("stream"),
        SessionOptions {
            fastresume: false,
            persistence: None,
            dht: Some(DhtSessionConfig {
                bootstrap_addrs: None,
                port: None,
                persistence: None,
            }),
            ..Default::default()
        },
    )
    .await
    .context("create stream torrent session")?;

    // Hydrate persisted downloads so Pause/Resume work immediately after an app restart.
    let stream_root_norm = norm_path(&cache_root.join("stream"));
    let initial_downloads: HashMap<String, Entry> = download_session.with_torrents(|iter| {
        let mut map = HashMap::new();
        for (id, handle) in iter {
            if norm_path(handle.output_folder()) == stream_root_norm {
                continue;
            }
            let info_hash = handle.info_hash().as_string().to_ascii_lowercase();
            let mut file_names = HashMap::new();
            let _ = handle.with_metadata(|m| {
                for (idx, f) in m.info.iter_file_details().enumerate() {
                    file_names.insert(idx, f.filename.to_string());
                }
            });
            map.insert(
                info_hash,
                Entry {
                    id,
                    handle: handle.clone(),
                    mode: "download".into(),
                    selected: None,
                    file_names,
                },
            );
        }
        map
    });

    let orphaned_incomplete = load_string_set(&session_dir.join("orphaned_incomplete.json"));
    let listener = TcpListener::bind(("127.0.0.1", requested_port)).await?;
    let port = listener.local_addr()?.port();

    let init_down_kbps: Option<u32> = std::env::var("NOVA_TORRENT_MAX_DOWN_KBPS")
        .ok()
        .and_then(|s| s.parse::<u32>().ok())
        .filter(|&v| v > 0);
    let init_up_kbps: Option<u32> = std::env::var("NOVA_TORRENT_MAX_UP_KBPS")
        .ok()
        .and_then(|s| s.parse::<u32>().ok())
        .filter(|&v| v > 0);
    let init_allow_seeding = std::env::var("NOVA_TORRENT_ALLOW_SEEDING")
        .ok()
        .map(|s| !matches!(s.trim().to_ascii_lowercase().as_str(), "false" | "0" | "no"))
        .unwrap_or(true);
    let init_seed_only_dl = std::env::var("NOVA_TORRENT_SEED_ONLY_DL")
        .ok()
        .map(|s| matches!(s.trim().to_ascii_lowercase().as_str(), "true" | "1" | "yes"))
        .unwrap_or(false);

    let app = Arc::new(App {
        stream_session,
        download_session,
        stream_entries: Mutex::new(HashMap::new()),
        download_entries: Mutex::new(initial_downloads),
        orphaned_incomplete: Mutex::new(orphaned_incomplete),
        allow_seeding: AtomicBool::new(init_allow_seeding),
        seed_only_while_downloading: AtomicBool::new(init_seed_only_dl),
        token,
        port,
        cache_root,
        download_root,
    });
    apply_limits(&app, init_down_kbps, init_up_kbps);
    sync_incomplete_files(&app);

    // Keep incomplete_files.json up to date and enforce stop-seeding policy when downloads complete.
    let bg_app = app.clone();
    tokio::spawn(async move {
        let mut tick = tokio::time::interval(Duration::from_secs(2));
        loop {
            tick.tick().await;
            sync_incomplete_files(&bg_app);
            enforce_seed_policy(&bg_app).await;
        }
    });

    println!("READY {}", json!({ "port": port }));
    // stdout must carry only the READY line; flush it now.
    {
        use std::io::Write;
        let _ = std::io::stdout().flush();
    }

    loop {
        let (sock, _) = listener.accept().await?;
        let app = app.clone();
        tokio::spawn(async move {
            if let Err(e) = serve_connection(sock, app).await {
                eprintln!("connection error: {e:#}");
            }
        });
    }
}

async fn serve_connection(mut sock: TcpStream, app: Arc<App>) -> Result<()> {
    let Some(req) = read_request(&mut sock).await? else {
        return Ok(());
    };

    // Only accept requests addressed to our exact loopback host (blocks DNS rebinding).
    let expected_host = format!("127.0.0.1:{}", app.port);
    match req.headers.get("host") {
        Some(h) if h.eq_ignore_ascii_case(&expected_host) => {}
        _ => {
            write_response(&mut sock, &Response::error(403, "bad host")).await?;
            return Ok(());
        }
    }

    // Stream route authenticates with ?t=TOKEN (players cannot always set headers).
    if req.path.starts_with("/v1/stream/") {
        let supplied = req.query.get("t").map(String::as_str).unwrap_or("");
        if !constant_time_eq(supplied, &app.token) {
            write_response(&mut sock, &Response::error(401, "unauthorized")).await?;
            return Ok(());
        }
        handle_stream(&mut sock, &app, &req).await?;
        return Ok(());
    }

    let auth_ok = req
        .headers
        .get("authorization")
        .and_then(|v| v.strip_prefix("Bearer "))
        .map(|t| constant_time_eq(t.trim(), &app.token))
        .unwrap_or(false);
    if !auth_ok {
        write_response(&mut sock, &Response::error(401, "unauthorized")).await?;
        return Ok(());
    }

    let response = route(&app, &req).await.unwrap_or_else(|e| {
        eprintln!("request {} {} failed: {e:#}", req.method, req.path);
        Response::error(500, format!("{e:#}"))
    });
    write_response(&mut sock, &response).await?;
    Ok(())
}

fn load_string_set(path: &std::path::Path) -> HashSet<String> {
    let Ok(text) = std::fs::read_to_string(path) else {
        return HashSet::new();
    };
    serde_json::from_str::<Vec<String>>(&text)
        .map(|v| v.into_iter().collect())
        .unwrap_or_default()
}

fn entry_file_paths(entry: &Entry) -> Vec<String> {
    let root = entry.handle.output_folder();
    let mut out = Vec::new();
    if entry.file_names.is_empty() {
        if let Some(name) = entry.handle.name() {
            if !name.is_empty() {
                out.push(root.join(name).to_string_lossy().into_owned());
            }
        }
    } else {
        for fname in entry.file_names.values() {
            if !fname.is_empty() {
                out.push(root.join(fname).to_string_lossy().into_owned());
            }
        }
    }
    out
}

fn is_entry_done(entry: &Entry) -> bool {
    let stats = entry.handle.stats();
    !matches!(stats.state, librqbit::TorrentStatsState::Error)
        && stats.total_bytes > 0
        && (stats.finished || stats.progress_bytes >= stats.total_bytes)
}

fn sync_incomplete_files(app: &Arc<App>) {
    let session_dir = app.cache_root.join("session");
    let mut active_incomplete: HashSet<String> = HashSet::new();
    let mut active_done_norm: HashSet<String> = HashSet::new();
    {
        let guard = app.download_entries.lock().unwrap();
        for entry in guard.values() {
            let paths = entry_file_paths(entry);
            if is_entry_done(entry) {
                for p in paths {
                    active_done_norm.insert(norm_path(std::path::Path::new(&p)));
                }
            } else {
                for p in paths {
                    active_incomplete.insert(p);
                }
            }
        }
    }

    let mut orphans_changed = false;
    let orphans_snapshot: Vec<String> = {
        let mut orphans = app.orphaned_incomplete.lock().unwrap();
        let before = orphans.len();
        orphans.retain(|p| {
            let path = std::path::Path::new(p);
            path.exists() && !active_done_norm.contains(&norm_path(path))
        });
        if orphans.len() != before {
            orphans_changed = true;
        }
        orphans.iter().cloned().collect()
    };

    if orphans_changed {
        let _ = std::fs::write(
            session_dir.join("orphaned_incomplete.json"),
            serde_json::to_string(&orphans_snapshot).unwrap_or_else(|_| "[]".into()),
        );
    }

    let mut merged: Vec<String> = active_incomplete.into_iter().collect();
    for p in orphans_snapshot {
        let np = norm_path(std::path::Path::new(&p));
        if !merged.iter().any(|x| norm_path(std::path::Path::new(x)) == np) {
            merged.push(p);
        }
    }
    merged.sort();
    let _ = std::fs::write(
        session_dir.join("incomplete_files.json"),
        serde_json::to_string(&merged).unwrap_or_else(|_| "[]".into()),
    );
}

// Minimum 16 KB/s floor when limiting so governor's per-second burst accepts 16 KB BT block requests cleanly.
const MIN_LIMIT_BPS: u32 = 16 * 1024;

fn kbps_to_bps(kbps: Option<u32>) -> Option<NonZeroU32> {
    let k = kbps.filter(|&v| v > 0)?;
    let bps = k.saturating_mul(1024).max(MIN_LIMIT_BPS);
    NonZeroU32::new(bps)
}

fn apply_limits(app: &Arc<App>, download_kbps: Option<u32>, upload_kbps: Option<u32>) {
    let down_bps = kbps_to_bps(download_kbps);
    let allow_seeding = app.allow_seeding.load(Ordering::Relaxed);
    let up_bps = if !allow_seeding {
        NonZeroU32::new(MIN_LIMIT_BPS)
    } else {
        kbps_to_bps(upload_kbps)
    };
    app.download_session.ratelimits.set_download_bps(down_bps);
    app.download_session.ratelimits.set_upload_bps(up_bps);
    app.stream_session.ratelimits.set_download_bps(down_bps);
    app.stream_session.ratelimits.set_upload_bps(up_bps);
}

async fn enforce_seed_policy(app: &Arc<App>) {
    let should_stop_after_done = !app.allow_seeding.load(Ordering::Relaxed)
        || app.seed_only_while_downloading.load(Ordering::Relaxed);
    if !should_stop_after_done {
        return;
    }
    let to_pause: Vec<Arc<ManagedTorrent>> = {
        let guard = app.download_entries.lock().unwrap();
        guard
            .values()
            .filter(|e| {
                is_entry_done(e) && matches!(e.handle.stats().state, librqbit::TorrentStatsState::Live)
            })
            .map(|e| e.handle.clone())
            .collect()
    };
    for handle in to_pause {
        let _ = app.download_session.pause(&handle).await;
    }
}

fn limits_json(app: &Arc<App>) -> Value {
    let cfg = app.download_session.ratelimits.get_config();
    json!({
        "download_bps": cfg.download_bps.map(|v| v.get()),
        "upload_bps": cfg.upload_bps.map(|v| v.get()),
        "allow_seeding": app.allow_seeding.load(Ordering::Relaxed),
        "seed_only_while_downloading": app.seed_only_while_downloading.load(Ordering::Relaxed),
    })
}

fn norm_path(p: &std::path::Path) -> String {
    p.to_string_lossy()
        .replace('/', "\\")
        .trim_end_matches('\\')
        .to_ascii_lowercase()
}

fn is_stream_mode(mode: Option<&str>) -> bool {
    matches!(mode, Some("stream"))
}

fn entries_for<'a>(app: &'a App, stream: bool) -> &'a Mutex<HashMap<String, Entry>> {
    if stream {
        &app.stream_entries
    } else {
        &app.download_entries
    }
}

fn session_for<'a>(app: &'a App, stream: bool) -> &'a Arc<Session> {
    if stream {
        &app.stream_session
    } else {
        &app.download_session
    }
}

async fn route(app: &Arc<App>, req: &Request) -> Result<Response> {
    let path = req.path.as_str();
    if req.method == "GET" && path == "/v1/health" {
        return Ok(Response::json(200, json!({ "ok": true, "version": env!("CARGO_PKG_VERSION") })));
    }

    if req.method == "GET" && path == "/v1/limits" {
        return Ok(Response::json(200, limits_json(app)));
    }

    if req.method == "POST" && path == "/v1/limits" {
        let parsed: LimitsRequest = match serde_json::from_slice(&req.body) {
            Ok(v) => v,
            Err(_) => return Ok(Response::error(400, "bad json")),
        };
        if let Some(v) = parsed.allow_seeding {
            app.allow_seeding.store(v, Ordering::Relaxed);
        }
        if let Some(v) = parsed.seed_only_while_downloading {
            app.seed_only_while_downloading.store(v, Ordering::Relaxed);
        }
        apply_limits(app, parsed.download_kbps, parsed.upload_kbps);
        enforce_seed_policy(app).await;
        return Ok(Response::json(200, limits_json(app)));
    }

    if req.method == "GET" && path == "/v1/torrents" {
        return list_torrents(app, req.query.get("mode").map(String::as_str));
    }

    if req.method == "POST" && path == "/v1/torrents" {
        return add_torrent(app, &req.body).await;
    }

    if let Some(rest) = path.strip_prefix("/v1/torrents/") {
        let rest = rest.trim_matches('/');
        if rest.is_empty() {
            return Ok(Response::error(404, "not found"));
        }
        let mut parts = rest.split('/');
        let id = parts.next().unwrap_or("");
        let action = parts.next();
        if id.is_empty() || parts.next().is_some() {
            return Ok(Response::error(404, "not found"));
        }
        let mode = req.query.get("mode").map(String::as_str);
        return match (req.method.as_str(), action) {
            ("GET", None) => torrent_status(app, id, mode),
            ("DELETE", None) => {
                let delete_files = req.query.get("delete").map(|v| v == "1").unwrap_or(false);
                remove_torrent(app, id, delete_files, mode).await
            }
            ("POST", Some("pause")) => pause_torrent(app, id, mode).await,
            ("POST", Some("resume")) => resume_torrent(app, id, mode).await,
            _ => Ok(Response::error(404, "not found")),
        };
    }

    Ok(Response::error(404, "not found"))
}

async fn add_torrent(app: &Arc<App>, body: &[u8]) -> Result<Response> {
    let parsed: TorrentRequest = match serde_json::from_slice(body) {
        Ok(v) => v,
        Err(_) => return Ok(Response::error(400, "bad json")),
    };
    let mode = match parsed.mode.as_deref() {
        Some("download") => "download",
        _ => "stream",
    };
    let is_stream = mode == "stream";
    let session = session_for(app, is_stream);

    let make_add = || -> Result<AddTorrent<'_>, Response> {
        if let Some(b64) = parsed.torrent_base64.as_deref() {
            let bytes = base64::engine::general_purpose::STANDARD
                .decode(b64)
                .map_err(|_| Response::error(400, "bad torrent_base64"))?;
            Ok(AddTorrent::TorrentFileBytes(bytes.into()))
        } else if let Some(src) = parsed.source.as_deref() {
            let src = src.trim();
            if !(src.starts_with("magnet:") || src.starts_with("http://") || src.starts_with("https://")) {
                return Err(Response::error(400, "source must be a magnet link or URL"));
            }
            Ok(AddTorrent::from_url(src))
        } else {
            Err(Response::error(400, "source or torrent_base64 is required"))
        }
    };

    let output_folder = if is_stream {
        app.cache_root.join("stream")
    } else if let Some(sub) = parsed.sub_dir.as_deref() {
        let mut target = app.download_root.clone();
        for seg in sub.split(|c| c == '/' || c == '\\') {
            let s = seg.trim().trim_end_matches('.');
            if s.is_empty() || s == "." || s == ".." || s.contains(':') {
                continue;
            }
            target.push(s);
        }
        target
    } else {
        app.download_root.clone()
    };
    std::fs::create_dir_all(&output_folder)?;

    let add = match make_add() {
        Ok(a) => a,
        Err(resp) => return Ok(resp),
    };
    let out_dir_str = output_folder.to_string_lossy().into_owned();
    let make_opts = || AddTorrentOptions {
        overwrite: true,
        output_folder: Some(out_dir_str.clone()),
        ..Default::default()
    };

    // Magnet metadata needs peers; give it up to 90 s.
    let response = match tokio::time::timeout(
        Duration::from_secs(90),
        session.add_torrent(add, Some(make_opts())),
    )
    .await
    {
        Ok(Ok(r)) => r,
        Ok(Err(e)) => return Ok(Response::error(400, format!("could not add torrent: {e:#}"))),
        Err(_) => {
            return Ok(Response::error(
                408,
                "no peers found for this magnet link in 90 seconds. Check the trackers or your connection.",
            ));
        }
    };

    let (mut torrent_id, mut handle) = match response {
        AddTorrentResponse::Added(id, h) => (id, h),
        AddTorrentResponse::AlreadyManaged(id, h) => (id, h),
        AddTorrentResponse::ListOnly(_) => return Ok(Response::error(500, "unexpected list-only response")),
    };

    // If a download already existed in a different output folder (e.g. user changed folders),
    // detach the old entry (keeping files) and re-add cleanly into the requested folder.
    if !is_stream && norm_path(handle.output_folder()) != norm_path(&output_folder) {
        let _ = session.delete(TorrentIdOrHash::Id(torrent_id), false).await;
        let add_retry = match make_add() {
            Ok(a) => a,
            Err(resp) => return Ok(resp),
        };
        let retry_resp = match tokio::time::timeout(
            Duration::from_secs(90),
            session.add_torrent(add_retry, Some(make_opts())),
        )
        .await
        {
            Ok(Ok(r)) => r,
            Ok(Err(e)) => return Ok(Response::error(400, format!("could not re-add torrent: {e:#}"))),
            Err(_) => {
                return Ok(Response::error(
                    408,
                    "no peers found for this magnet link in 90 seconds. Check the trackers or your connection.",
                ));
            }
        };
        match retry_resp {
            AddTorrentResponse::Added(id, h) | AddTorrentResponse::AlreadyManaged(id, h) => {
                torrent_id = id;
                handle = h;
            }
            AddTorrentResponse::ListOnly(_) => return Ok(Response::error(500, "unexpected list-only response")),
        }
    }

    // Re-adding an already-managed paused download should resume it cleanly.
    if !is_stream && handle.is_paused() {
        let _ = session.unpause(&handle).await;
    }

    handle.wait_until_initialized().await.context("wait for torrent")?;

    let mut paused_now = handle.is_paused();
    if !is_stream && parsed.pause_after_metadata.unwrap_or(false) && !paused_now {
        if let Ok(()) = session.pause(&handle).await {
            paused_now = true;
        } else {
            paused_now = handle.is_paused();
        }
    }

    let mut files: Vec<(usize, String, u64)> = Vec::new();
    handle.with_metadata(|m| {
        for (idx, f) in m.info.iter_file_details().enumerate() {
            files.push((idx, f.filename.to_string(), f.len));
        }
    })?;

    let selected: Option<usize> = if is_stream {
        let chosen = match parsed.file_index {
            Some(i) if files.iter().any(|f| f.0 == i) => Some(i),
            _ => {
                let pick = files
                    .iter()
                    .filter(|f| is_video(&f.1))
                    .max_by_key(|f| f.2)
                    .or_else(|| files.iter().max_by_key(|f| f.2));
                pick.map(|f| f.0)
            }
        };
        if let Some(idx) = chosen {
            let set: HashSet<usize> = HashSet::from([idx]);
            session.update_only_files(&handle, &set).await?;
        }
        chosen
    } else {
        None
    };

    let info_hash = handle.info_hash().as_string().to_ascii_lowercase();
    let name = handle.name().unwrap_or_default();
    let real_out_dir = handle.output_folder().to_string_lossy().into_owned();
    entries_for(app, is_stream).lock().unwrap().insert(
        info_hash.clone(),
        Entry {
            id: torrent_id,
            handle: handle.clone(),
            mode: mode.to_string(),
            selected,
            file_names: files.iter().map(|(i, n, _)| (*i, n.clone())).collect(),
        },
    );
    if !is_stream {
        sync_incomplete_files(app);
    }

    Ok(Response::json(
        200,
        json!({
            "id": info_hash,
            "name": name,
            "mode": mode,
            "selected": selected,
            "paused": paused_now,
            "output_folder": real_out_dir,
            "files": files.iter().map(|(i, n, l)| json!({ "index": i, "name": n, "length": l })).collect::<Vec<_>>(),
        }),
    ))
}

fn entry_status_json(id: &str, entry: &Entry) -> Value {
    let stats = entry.handle.stats();
    let down_speed = stats.live.as_ref().map(|l| l.download_speed.mbps).unwrap_or(0.0);
    let up_speed = stats.live.as_ref().map(|l| l.upload_speed.mbps).unwrap_or(0.0);
    let live_peers = stats.live.as_ref().map(|l| l.snapshot.peer_stats.live).unwrap_or(0);
    let live_seeders = stats.live.as_ref().map(|l| l.snapshot.peer_stats.live_seeders).unwrap_or(0);
    let done = !matches!(stats.state, librqbit::TorrentStatsState::Error)
        && stats.total_bytes > 0
        && (stats.finished || stats.progress_bytes >= stats.total_bytes);
    let (state, paused) = match stats.state {
        librqbit::TorrentStatsState::Error => ("error", false),
        librqbit::TorrentStatsState::Paused => (if done { "completed" } else { "paused" }, true),
        librqbit::TorrentStatsState::Initializing { paused } => {
            (if paused { "paused" } else { "initializing" }, paused)
        }
        librqbit::TorrentStatsState::Live => {
            if done {
                (if up_speed > 0.001 { "seeding" } else { "completed" }, false)
            } else {
                ("downloading", false)
            }
        }
    };
    json!({
        "id": id,
        "name": entry.handle.name().unwrap_or_default(),
        "mode": entry.mode,
        "selected": entry.selected,
        "progress_bytes": stats.progress_bytes,
        "total_bytes": stats.total_bytes,
        "download_mb_per_s": down_speed,
        "upload_mb_per_s": up_speed,
        "live_peers": live_peers,
        "live_seeders": live_seeders,
        "state": state,
        "paused": paused,
        "done": done,
        "error": stats.error,
        "output_folder": entry.handle.output_folder().to_string_lossy().into_owned(),
    })
}

fn list_torrents(app: &Arc<App>, mode: Option<&str>) -> Result<Response> {
    let mut items: Vec<Value> = Vec::new();
    match mode {
        Some("stream") => {
            let guard = app.stream_entries.lock().unwrap();
            items.extend(guard.iter().map(|(id, e)| entry_status_json(id, e)));
        }
        Some("all") => {
            let dl = app.download_entries.lock().unwrap();
            items.extend(dl.iter().map(|(id, e)| entry_status_json(id, e)));
            drop(dl);
            let st = app.stream_entries.lock().unwrap();
            items.extend(st.iter().map(|(id, e)| entry_status_json(id, e)));
        }
        _ => {
            // Default: real downloads only so stream cache never leaks into download UI.
            let guard = app.download_entries.lock().unwrap();
            items.extend(guard.iter().map(|(id, e)| entry_status_json(id, e)));
        }
    }
    Ok(Response::json(200, json!({ "torrents": items })))
}

fn torrent_status(app: &Arc<App>, id: &str, mode: Option<&str>) -> Result<Response> {
    if is_stream_mode(mode) {
        let guard = app.stream_entries.lock().unwrap();
        let Some(entry) = guard.get(id) else {
            return Ok(Response::error(404, "unknown torrent"));
        };
        return Ok(Response::json(200, entry_status_json(id, entry)));
    }
    {
        let guard = app.download_entries.lock().unwrap();
        if let Some(entry) = guard.get(id) {
            return Ok(Response::json(200, entry_status_json(id, entry)));
        }
    }
    if mode.is_none() {
        let guard = app.stream_entries.lock().unwrap();
        if let Some(entry) = guard.get(id) {
            return Ok(Response::json(200, entry_status_json(id, entry)));
        }
    }
    Ok(Response::error(404, "unknown torrent"))
}

async fn pause_torrent(app: &Arc<App>, id: &str, mode: Option<&str>) -> Result<Response> {
    let stream = is_stream_mode(mode);
    let handle = {
        let guard = entries_for(app, stream).lock().unwrap();
        let Some(entry) = guard.get(id) else {
            return Ok(Response::error(404, "unknown torrent"));
        };
        entry.handle.clone()
    };
    let stats = handle.stats();
    let already_paused = matches!(
        stats.state,
        librqbit::TorrentStatsState::Paused | librqbit::TorrentStatsState::Initializing { paused: true }
    );
    if !already_paused {
        if let Err(e) = session_for(app, stream).pause(&handle).await {
            let msg = format!("{e:#}");
            if !msg.to_ascii_lowercase().contains("already paused") {
                return Err(e.context("pause torrent"));
            }
        }
    }
    torrent_status(app, id, Some(if stream { "stream" } else { "download" }))
}

async fn resume_torrent(app: &Arc<App>, id: &str, mode: Option<&str>) -> Result<Response> {
    let stream = is_stream_mode(mode);
    let handle = {
        let guard = entries_for(app, stream).lock().unwrap();
        let Some(entry) = guard.get(id) else {
            return Ok(Response::error(404, "unknown torrent"));
        };
        entry.handle.clone()
    };
    let stats = handle.stats();
    let already_active = matches!(
        stats.state,
        librqbit::TorrentStatsState::Live | librqbit::TorrentStatsState::Initializing { paused: false }
    );
    if !already_active {
        if let Err(e) = session_for(app, stream).unpause(&handle).await {
            let msg = format!("{e:#}");
            if !msg.to_ascii_lowercase().contains("already live") {
                return Err(e.context("resume torrent"));
            }
        }
    }
    torrent_status(app, id, Some(if stream { "stream" } else { "download" }))
}

async fn remove_torrent(app: &Arc<App>, id: &str, delete_files: bool, mode: Option<&str>) -> Result<Response> {
    let stream = match mode {
        Some("stream") => true,
        Some("download") => false,
        _ => {
            let in_dl = app.download_entries.lock().unwrap().contains_key(id);
            let in_st = app.stream_entries.lock().unwrap().contains_key(id);
            in_st && !in_dl
        }
    };
    let entry = entries_for(app, stream).lock().unwrap().remove(id);
    let Some(entry) = entry else {
        return Ok(Response::error(404, "unknown torrent"));
    };
    // If removing an incomplete download while keeping its files on disk, remember those paths
    // so the Library scanner never imports the half-downloaded file.
    if !stream && !delete_files && !is_entry_done(&entry) {
        let paths = entry_file_paths(&entry);
        let mut orphans = app.orphaned_incomplete.lock().unwrap();
        for p in paths {
            if std::path::Path::new(&p).exists() {
                orphans.insert(p);
            }
        }
        let snapshot: Vec<String> = orphans.iter().cloned().collect();
        drop(orphans);
        let _ = std::fs::write(
            app.cache_root.join("session").join("orphaned_incomplete.json"),
            serde_json::to_string(&snapshot).unwrap_or_else(|_| "[]".into()),
        );
    }
    let _ = session_for(app, stream)
        .delete(TorrentIdOrHash::Id(entry.id), delete_files)
        .await;
    if !stream {
        sync_incomplete_files(app);
    }
    Ok(Response::json(200, json!({ "ok": true })))
}

async fn handle_stream(sock: &mut TcpStream, app: &Arc<App>, req: &Request) -> Result<()> {
    let rest = req.path.strip_prefix("/v1/stream/").unwrap_or("");
    let mut parts = rest.split('/');
    let id = parts.next().unwrap_or("");
    let file_idx: usize = match parts.next().and_then(|s| s.parse().ok()) {
        Some(i) => i,
        None => {
            write_response(sock, &Response::error(400, "bad stream path")).await?;
            return Ok(());
        }
    };

    let found = {
        let guard = app.stream_entries.lock().unwrap();
        guard.get(id).map(|e| {
            (
                e.handle.clone(),
                e.file_names.get(&file_idx).cloned().unwrap_or_default(),
            )
        })
    }.or_else(|| {
        let guard = app.download_entries.lock().unwrap();
        guard.get(id).map(|e| {
            (
                e.handle.clone(),
                e.file_names.get(&file_idx).cloned().unwrap_or_default(),
            )
        })
    });
    let Some((handle, file_name)) = found else {
        write_response(sock, &Response::error(404, "unknown torrent")).await?;
        return Ok(());
    };

    let mut range: Option<(u64, Option<u64>)> = None;
    if let Some(v) = req.headers.get("range").and_then(|v| v.strip_prefix("bytes=")) {
        if let Some((a, b)) = v.split_once('-') {
            if let Ok(start) = a.trim().parse::<u64>() {
                range = Some((start, b.trim().parse::<u64>().ok()));
            }
        }
    }

    let mut stream = handle.stream(file_idx).await?;
    let total = stream.len();
    if total == 0 {
        write_response(sock, &Response::error(416, "empty file")).await?;
        return Ok(());
    }
    let (start, end) = match range {
        Some((s, e)) => (
            s,
            e.unwrap_or(total - 1).min(total - 1),
        ),
        None => (0, total - 1),
    };
    if start > end || start >= total {
        let head = format!(
            "HTTP/1.1 416 Range Not Satisfiable\r\nContent-Range: bytes */{total}\r\nContent-Length: 0\r\nConnection: close\r\n\r\n"
        );
        sock.write_all(head.as_bytes()).await?;
        return Ok(());
    }
    let len = end.saturating_sub(start) + 1;
    if start > 0 {
        stream.seek(std::io::SeekFrom::Start(start)).await?;
    }
    let content_type = mime_for(&file_name);
    let status = if range.is_some() { 206 } else { 200 };
    let mut head = format!(
        "HTTP/1.1 {status} {}\r\nContent-Type: {content_type}\r\nAccept-Ranges: bytes\r\nContent-Length: {len}\r\nConnection: close\r\nCache-Control: no-store\r\n",
        status_text(status)
    );
    if range.is_some() {
        head.push_str(&format!("Content-Range: bytes {start}-{end}/{total}\r\n"));
    }
    head.push_str("\r\n");
    sock.write_all(head.as_bytes()).await?;

    if req.method == "HEAD" {
        return Ok(());
    }

    let mut remaining = len;
    let mut buf = vec![0u8; 256 * 1024];
    while remaining > 0 {
        let want = (buf.len() as u64).min(remaining) as usize;
        let n = match stream.read(&mut buf[..want]).await {
            Ok(0) => break,
            Ok(n) => n,
            Err(e) => {
                eprintln!("stream read error: {e}");
                break;
            }
        };
        if sock.write_all(&buf[..n]).await.is_err() {
            break; // player closed or sought elsewhere
        }
        remaining -= n as u64;
    }
    Ok(())
}

async fn read_request(sock: &mut TcpStream) -> Result<Option<Request>> {
    let mut buf: Vec<u8> = Vec::new();
    let mut tmp = [0u8; 4096];
    let header_end;
    loop {
        let n = sock.read(&mut tmp).await?;
        if n == 0 {
            return Ok(None);
        }
        buf.extend_from_slice(&tmp[..n]);
        if let Some(pos) = find_header_end(&buf) {
            header_end = pos;
            break;
        }
        if buf.len() > 32 * 1024 {
            return Ok(None);
        }
    }

    let head = String::from_utf8_lossy(&buf[..header_end]).to_string();
    let mut lines = head.split("\r\n");
    let req_line = lines.next().unwrap_or("");
    let mut parts = req_line.split_whitespace();
    let method = parts.next().unwrap_or("").to_string();
    let target = parts.next().unwrap_or("/");

    let (path, query_str) = match target.split_once('?') {
        Some((p, q)) => (p.to_string(), q),
        None => (target.to_string(), ""),
    };
    let mut query = HashMap::new();
    for pair in query_str.split('&') {
        if pair.is_empty() {
            continue;
        }
        let (k, v) = pair.split_once('=').unwrap_or((pair, ""));
        query.insert(k.to_string(), percent_decode(v));
    }

    let mut headers = HashMap::new();
    for line in lines {
        if let Some((k, v)) = line.split_once(':') {
            headers.insert(k.trim().to_ascii_lowercase(), v.trim().to_string());
        }
    }

    let content_length: usize = headers
        .get("content-length")
        .and_then(|v| v.parse().ok())
        .unwrap_or(0);
    if content_length > 16 * 1024 * 1024 {
        return Ok(None);
    }
    let mut body = buf[(header_end + 4).min(buf.len())..].to_vec();
    while body.len() < content_length {
        let n = sock.read(&mut tmp).await?;
        if n == 0 {
            break;
        }
        body.extend_from_slice(&tmp[..n]);
    }
    body.truncate(content_length);

    Ok(Some(Request {
        method,
        path,
        query,
        headers,
        body,
    }))
}

fn find_header_end(buf: &[u8]) -> Option<usize> {
    buf.windows(4).position(|w| w == b"\r\n\r\n")
}

fn percent_decode(s: &str) -> String {
    let bytes = s.as_bytes();
    let mut out = Vec::with_capacity(bytes.len());
    let mut i = 0;
    while i < bytes.len() {
        if bytes[i] == b'%' && i + 2 < bytes.len() {
            if let Ok(v) = u8::from_str_radix(&s[i + 1..i + 3], 16) {
                out.push(v);
                i += 3;
                continue;
            }
        }
        out.push(bytes[i]);
        i += 1;
    }
    String::from_utf8_lossy(&out).to_string()
}

async fn write_response(sock: &mut TcpStream, resp: &Response) -> Result<()> {
    let head = format!(
        "HTTP/1.1 {} {}\r\nContent-Type: {}\r\nContent-Length: {}\r\nConnection: close\r\nCache-Control: no-store\r\n\r\n",
        resp.status,
        status_text(resp.status),
        resp.content_type,
        resp.body.len()
    );
    sock.write_all(head.as_bytes()).await?;
    sock.write_all(&resp.body).await?;
    Ok(())
}
