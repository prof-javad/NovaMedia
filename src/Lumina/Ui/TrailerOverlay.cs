using System.Diagnostics;
using System.IO;
using System.Net;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;

namespace Lumina;

/// <summary>
/// Fullscreen online trailer theatre backed lazily by WebView2 (initialized only when a trailer is opened, and stopped cleanly on close).
/// Serves the player shell via SetVirtualHostNameToFolderMapping with strict-origin-when-cross-origin so YouTube embeds play natively without Error 153,
/// keeping the dark loading screen up until YouTube reports playerState === 1 (PLAYING).
/// </summary>
public sealed class TrailerOverlay : Grid, IDisposable
{
    WebView2? _web;
    Task? _initTask;
    string _siteDir = "";
    string _currentKey = "";
    string _currentTitle = "";
    bool _closed = true;
    bool _disposed;
    readonly TextBlock _fallbackLabel;
    readonly Grid _loadingView;
    readonly TextBlock _loadingTitle;

    public event Action? CloseRequested;
    public event Action? PlaybackStarted;
    public event Action<string>? LoadFailed;
    public event Action? PlayMovieRequested;
    public event Action? MoreInfoRequested;

    public TrailerOverlay()
    {
        Background = Brushes.Black;
        Focusable = true;
        FocusVisualStyle = null;

        _loadingView = new Grid { Background = Brushes.Black, IsHitTestVisible = true };
        var stack = new StackPanel { VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center };
        _loadingTitle = new TextBlock
        {
            Foreground = new SolidColorBrush(Color.FromRgb(0xF4, 0xF6, 0xFA)),
            FontSize = 24,
            FontWeight = FontWeights.SemiBold,
            HorizontalAlignment = HorizontalAlignment.Center,
            Margin = new Thickness(0, 0, 0, 12),
        };
        var bar = new ProgressBar
        {
            Width = 180,
            Height = 3,
            IsIndeterminate = true,
            Foreground = new SolidColorBrush(Color.FromRgb(0x5C, 0xE1, 0xC6)),
            Background = new SolidColorBrush(Color.FromArgb(0x33, 0xFF, 0xFF, 0xFF)),
            BorderThickness = new Thickness(0),
            Margin = new Thickness(0, 0, 0, 12),
        };
        _fallbackLabel = new TextBlock
        {
            Text = "Loading trailer...",
            Foreground = new SolidColorBrush(Color.FromRgb(0xA8, 0xB0, 0xBF)),
            FontSize = 14,
            HorizontalAlignment = HorizontalAlignment.Center,
        };
        var closeBtn = new Button
        {
            Content = "Close (Esc)",
            Margin = new Thickness(0, 22, 0, 0),
            Padding = new Thickness(18, 8, 18, 8),
            HorizontalAlignment = HorizontalAlignment.Center,
            Cursor = Cursors.Hand,
        };
        closeBtn.Click += (_, _) => CloseRequested?.Invoke();
        stack.Children.Add(_loadingTitle);
        stack.Children.Add(bar);
        stack.Children.Add(_fallbackLabel);
        stack.Children.Add(closeBtn);
        _loadingView.Children.Add(stack);
        Children.Add(_loadingView);

        PreviewKeyDown += OnOverlayKeyDown;
    }

    void OnOverlayKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key is Key.Escape or Key.Back or Key.BrowserBack)
        {
            e.Handled = true;
            CloseRequested?.Invoke();
        }
    }

    public async void Play(string title, string youtubeKey)
    {
        if (_disposed) return;
        _closed = false;
        _currentTitle = title;
        _currentKey = youtubeKey;
        _loadingTitle.Text = title;
        _fallbackLabel.Text = "Loading trailer...";
        _loadingView.Visibility = Visibility.Visible;

        if (Environment.GetEnvironmentVariable("LUMINA_TRAILER_NO_WEBVIEW") == "1")
        {
            _fallbackLabel.Text = $"Trailer ready ({youtubeKey})";
            _ = Dispatcher.BeginInvoke(async () =>
            {
                await Task.Delay(90);
                if (!_closed && !_disposed) PlaybackStarted?.Invoke();
            });
            return;
        }

        try
        {
            await EnsureWebAsync();
            if (_closed || _disposed || _web?.CoreWebView2 == null) return;

            File.WriteAllText(Path.Combine(_siteDir, "play.html"), BuildTheatreHtml(title, youtubeKey));
            _web.Visibility = Visibility.Visible;
            _web.CoreWebView2.Navigate($"https://trailers.nova.local/play.html?v={Guid.NewGuid():N}");
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            if (_closed || _disposed) return;
            Lumina.Diagnostics.Log.Error("Trailer WebView2 error", ex);
            LoadFailed?.Invoke("Could not start trailer player.");
        }
    }

    public void Stop()
    {
        _closed = true;
        if (_web != null)
        {
            _web.Visibility = Visibility.Collapsed;
            try
            {
                if (_web.CoreWebView2 != null)
                    _web.CoreWebView2.Navigate("about:blank");
            }
            catch (Exception) { }
        }
    }

    public void FocusPlayer()
    {
        if (_web != null && _web.IsVisible)
        {
            _web.Focus();
            _ = Dispatcher.BeginInvoke(() =>
            {
                if (_closed || _disposed || _web == null || !_web.IsVisible) return;
                _web.Focus();
                try { _ = _web.CoreWebView2?.ExecuteScriptAsync("window.__novaFocusDefault && window.__novaFocusDefault();"); } catch (Exception) { }
            }, System.Windows.Threading.DispatcherPriority.Input);
        }
        else Focus();
    }

    Task EnsureWebAsync()
    {
        if (_initTask != null) return _initTask;
        _initTask = InitCoreAsync();
        return _initTask;
    }

    async Task InitCoreAsync()
    {
        var web = new WebView2
        {
            DefaultBackgroundColor = System.Drawing.Color.Black,
            Visibility = Visibility.Collapsed,
        };
        Children.Insert(0, web);
        _web = web;

        var baseDir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "Lumina", "WebView2Trailer");
        _siteDir = Path.Combine(baseDir, "site");
        Directory.CreateDirectory(baseDir);
        Directory.CreateDirectory(_siteDir);

        var opts = new CoreWebView2EnvironmentOptions("--autoplay-policy=no-user-gesture-required");
        var env = await CoreWebView2Environment.CreateAsync(null, baseDir, opts);
        await web.EnsureCoreWebView2Async(env);
        if (_disposed) return;

        var core = web.CoreWebView2;
        core.Settings.AreDefaultContextMenusEnabled = false;
        core.Settings.AreDevToolsEnabled = false;
        core.Settings.IsStatusBarEnabled = false;
        core.Settings.IsZoomControlEnabled = false;

        core.SetVirtualHostNameToFolderMapping(
            "trailers.nova.local",
            _siteDir,
            CoreWebView2HostResourceAccessKind.Allow);

        core.NavigationCompleted += (_, args) =>
        {
            if (_closed || _disposed || _web?.CoreWebView2 == null) return;
            var uri = core.Source ?? "";
            if (!uri.StartsWith("https://trailers.nova.local/", StringComparison.OrdinalIgnoreCase)) return;

            if (!args.IsSuccess)
            {
                _fallbackLabel.Text = "Could not initialize trailer view.";
                _loadingView.Visibility = Visibility.Visible;
                return;
            }
            // Hand visual loading curtain seamlessly to #loading inside play.html until playerState === 1 (PLAYING).
            _loadingView.Visibility = Visibility.Collapsed;
        };

        core.WebMessageReceived += (_, args) =>
        {
            if (_closed || _disposed) return;
            var msg = args.TryGetWebMessageAsString();
            if (msg == "close")
            {
                Dispatcher.BeginInvoke(() => CloseRequested?.Invoke());
            }
            else if (msg == "playing")
            {
                Dispatcher.BeginInvoke(() => PlaybackStarted?.Invoke());
            }
            else if (msg == "failed")
            {
                Dispatcher.BeginInvoke(() => LoadFailed?.Invoke("This trailer cannot be played inline."));
            }
            else if (msg == "playMovie")
            {
                Dispatcher.BeginInvoke(() => PlayMovieRequested?.Invoke());
            }
            else if (msg == "moreInfo")
            {
                Dispatcher.BeginInvoke(() => MoreInfoRequested?.Invoke());
            }
            else if (msg == "openExternal" && !string.IsNullOrEmpty(_currentKey))
            {
                var k = Uri.EscapeDataString(_currentKey);
                try { Process.Start(new ProcessStartInfo($"https://www.youtube.com/watch?v={k}") { UseShellExecute = true }); }
                catch (Exception) { }
                Dispatcher.BeginInvoke(() => CloseRequested?.Invoke());
            }
        };

        web.PreviewKeyDown += (_, args) =>
        {
            if (args.Key is Key.Escape or Key.Back or Key.BrowserBack)
            {
                args.Handled = true;
                CloseRequested?.Invoke();
            }
        };
    }

    public Task<Stream?> CapturePreviewForTestAsync() =>
        _web?.CoreWebView2 == null
            ? Task.FromResult<Stream?>(null)
            : CaptureInternalAsync(_web.CoreWebView2);

    static async Task<Stream?> CaptureInternalAsync(CoreWebView2 core)
    {
        var ms = new MemoryStream();
        await core.CapturePreviewAsync(CoreWebView2CapturePreviewImageFormat.Png, ms);
        ms.Position = 0;
        return ms;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        Stop();
        try { _web?.Dispose(); } catch (Exception) { }
        _web = null;
    }

    static (string AccentCss, string AccentGradCss) CurrentAccentCss()
    {
        var app = Application.Current;
        var accent = app?.TryFindResource("Lumina.Color.Accent") is Color c
            ? $"#{c.R:X2}{c.G:X2}{c.B:X2}"
            : "#5ce1c6";
        var gradCss = accent;
        if (app?.TryFindResource("Lumina.Brush.AccentGradient") is LinearGradientBrush lg && lg.GradientStops.Count >= 2)
        {
            var stops = string.Join(", ", lg.GradientStops
                .OrderBy(s => s.Offset)
                .Select(s => $"#{s.Color.R:X2}{s.Color.G:X2}{s.Color.B:X2} {(int)Math.Round(s.Offset * 100)}%"));
            gradCss = $"linear-gradient(135deg, {stops})";
        }
        return (accent, gradCss);
    }

    static string BuildTheatreHtml(string title, string youtubeKey)
    {
        var safeTitle = WebUtility.HtmlEncode(title);
        var safeKey = Uri.EscapeDataString(youtubeKey);
        var keyJson = JsonSerializer.Serialize(youtubeKey);
        var (accentCss, accentGradCss) = CurrentAccentCss();
        return $$"""
<!DOCTYPE html>
<html lang="en">
<head>
<meta charset="utf-8">
<meta name="viewport" content="width=device-width,initial-scale=1">
<title>{{safeTitle}} - Trailer</title>
<style>
  :root { --nova-accent: {{accentCss}}; --nova-accent-grad: {{accentGradCss}}; }
  * { box-sizing: border-box; margin: 0; padding: 0; user-select: none; }
  html, body { width: 100vw; height: 100vh; overflow: hidden; background: #000; color: #f4f6fa; font-family: "Segoe UI", sans-serif; }
  .wrap { position: fixed; inset: 0; width: 100vw; height: 100vh; background: #000; }
  iframe { position: fixed; inset: 0; width: 100vw; height: 100vh; border: 0; pointer-events: none; }
  .shield { position: fixed; inset: 0; z-index: 2; cursor: pointer; background: transparent; }
  .shade-top { position: fixed; left: 0; right: 0; top: 0; height: 120px; z-index: 3; pointer-events: none;
               background: linear-gradient(180deg, rgba(0,0,0,.85) 0%, rgba(0,0,0,.4) 48%, rgba(0,0,0,0) 100%); transition: opacity .35s ease; }
  .shade-bot { position: fixed; left: 0; right: 0; bottom: 0; height: 200px; z-index: 3; pointer-events: none;
               background: linear-gradient(0deg, rgba(0,0,0,.88) 0%, rgba(0,0,0,.45) 45%, rgba(0,0,0,0) 100%); transition: opacity .35s ease; }
  .top { position: fixed; left: 48px; right: 48px; top: 24px; z-index: 4; display: flex; align-items: center; justify-content: space-between;
         will-change: opacity, transform; transform: translateZ(0); transition: opacity .35s ease, transform .35s ease; }
  .title { font-size: 20px; font-weight: 600; white-space: nowrap; overflow: hidden; text-overflow: ellipsis; text-shadow: 0 2px 10px rgba(0,0,0,.75); }
  .bot { position: fixed; left: 48px; right: 48px; bottom: 32px; z-index: 4; display: flex; flex-direction: column; gap: 18px;
         will-change: opacity, transform; transform: translateZ(0); transition: opacity .35s ease, transform .35s ease; }
  .controls { display: flex; align-items: center; gap: 11px; }
  .spacer { flex: 1; }
  .th-btn { position: relative; height: 46px; padding: 0 22px 0 18px; display: inline-flex; align-items: center; gap: 9px; border: 0; border-radius: 6px;
            background: rgba(109,109,110,.72); color: #fff; font-size: 16px; font-weight: 700; cursor: pointer; outline: none;
            transition: background-color .14s ease, transform .14s ease; }
  .th-btn::after { content: ""; position: absolute; inset: -3px; border-radius: 8px; padding: 2px; background: var(--nova-accent-grad); pointer-events: none;
                   opacity: 0; transition: opacity .14s ease;
                   -webkit-mask: linear-gradient(#000 0 0) content-box, linear-gradient(#000 0 0); -webkit-mask-composite: xor; }
  .th-btn:hover { background: rgba(109,109,110,.48); }
  .th-btn:active { transform: scale(.97); }
  .th-btn.is-primary { background: #fff; color: #000; }
  .th-btn.is-primary:hover { background: rgba(255,255,255,.84); }
  .th-btn svg { width: 20px; height: 20px; flex: none; }
  .th-icon { position: relative; width: 44px; height: 44px; display: inline-flex; align-items: center; justify-content: center; border: 0; border-radius: 50%;
             background: rgba(255,255,255,0); color: rgba(255,255,255,.9); cursor: pointer; outline: none;
             transition: color .14s ease, background-color .14s ease, transform .14s ease; }
  .th-icon::after { content: ""; position: absolute; inset: -2px; border-radius: 50%; padding: 2px; background: var(--nova-accent-grad); pointer-events: none;
                    opacity: 0; transition: opacity .14s ease;
                    -webkit-mask: linear-gradient(#000 0 0) content-box, linear-gradient(#000 0 0); -webkit-mask-composite: xor; }
  .th-icon:hover { color: #fff; background: rgba(255,255,255,.12); transform: scale(1.08); }
  .th-icon svg { width: 22px; height: 22px; }
  .kbd .th-btn.is-selected { transform: scale(1.04); }
  .kbd .th-btn.is-selected::after { opacity: 1; }
  .kbd .th-icon.is-selected { color: #fff; background: rgba(255,255,255,.16); transform: scale(1.08); }
  .kbd .th-icon.is-selected::after { opacity: 1; }
  .kbd .seek.is-selected .track { height: 6px; }
  .kbd .seek.is-selected .knob { transform: translate(-50%, -50%) scale(1); background: var(--nova-accent); }
  .seek { display: flex; align-items: center; gap: 16px; padding: 6px 0; cursor: pointer; outline: none; }
  .track { position: relative; flex: 1; height: 3px; border-radius: 3px; background: rgba(255,255,255,.24); transition: height .15s ease; }
  .seek:hover .track { height: 6px; }
  .fill { position: absolute; left: 0; top: 0; bottom: 0; width: 0%; background: #e50914; border-radius: inherit; }
  .knob { position: absolute; top: 50%; left: 0%; width: 13px; height: 13px; border-radius: 50%; background: #e50914;
          transform: translate(-50%, -50%) scale(0); transition: transform .15s ease; pointer-events: none; }
  .seek:hover .knob { transform: translate(-50%, -50%) scale(1); }
  .time { font-size: 13px; font-weight: 600; color: rgba(255,255,255,.85); min-width: 82px; text-align: right; font-variant-numeric: tabular-nums; }
  .idle .shade-top { opacity: 0; }
  .idle .shade-bot { opacity: .2; }
  .idle .top { opacity: 0; transform: translateY(-6px); pointer-events: none; }
  .idle .bot { opacity: 0; transform: translateY(6px); pointer-events: none; }
  .idle, .idle .shield { cursor: none; }
  .loading { position: fixed; inset: 0; z-index: 10; display: flex; flex-direction: column; align-items: center; justify-content: center;
             gap: 14px; background: #000; transition: opacity .15s ease; }
  .loading.hidden { opacity: 0; pointer-events: none; }
  .spinner { width: 34px; height: 34px; border-radius: 50%; border: 3px solid rgba(255,255,255,.18); border-top-color: var(--nova-accent);
             animation: spin .8s linear infinite; }
  .load-title { font-size: 22px; font-weight: 600; max-width: 72vw; text-align: center; }
  .load-sub { font-size: 13.5px; color: #a8b0bf; }
  @keyframes spin { to { transform: rotate(360deg); } }
</style>
</head>
<body>
<div class="wrap" id="wrap">
  <iframe id="yt"
    referrerpolicy="strict-origin-when-cross-origin"
    allow="autoplay; encrypted-media; fullscreen"
    src="https://www.youtube-nocookie.com/embed/{{safeKey}}?autoplay=1&mute=0&controls=0&disablekb=1&fs=0&iv_load_policy=3&cc_load_policy=0&modestbranding=1&playsinline=1&rel=0&enablejsapi=1&origin=https%3A%2F%2Ftrailers.nova.local">
  </iframe>
  <div class="shield" id="shield"></div>
  <div class="shade-top"></div>
  <div class="shade-bot"></div>
  <div class="top">
    <span class="title">{{safeTitle}}</span>
    <button class="th-icon" id="closeBtn" aria-label="Close">
      <svg viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2.2" stroke-linecap="round"><line x1="18" y1="6" x2="6" y2="18"/><line x1="6" y1="6" x2="18" y2="18"/></svg>
    </button>
  </div>
  <div class="bot">
    <div class="controls">
      <button class="th-btn is-primary" id="playMovieBtn">
        <svg viewBox="0 0 24 24" fill="currentColor"><path d="M8 5v14l11-7z"/></svg>
        <span>Play</span>
      </button>
      <button class="th-btn" id="moreInfoBtn">
        <svg viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round" stroke-linejoin="round"><circle cx="12" cy="12" r="10"/><line x1="12" y1="16" x2="12" y2="12"/><line x1="12" y1="8" x2="12.01" y2="8"/></svg>
        <span>More info</span>
      </button>
      <span class="spacer"></span>
      <button class="th-icon" id="playBtn" aria-label="Pause"></button>
      <button class="th-icon" id="muteBtn" aria-label="Mute"></button>
    </div>
    <div class="seek" id="seekBar" tabindex="0">
      <div class="track"><div class="fill" id="seekFill"></div><div class="knob" id="seekKnob"></div></div>
      <span class="time" id="timeLbl">0:00</span>
    </div>
  </div>
  <div class="loading" id="loading">
    <div class="load-title">{{safeTitle}}</div>
    <div class="spinner"></div>
    <div class="load-sub" id="loadSub">Loading trailer...</div>
    <button class="th-icon" id="loadCloseBtn" aria-label="Close" style="margin-top:8px;">
      <svg viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2.2" stroke-linecap="round"><line x1="18" y1="6" x2="6" y2="18"/><line x1="6" y1="6" x2="18" y2="18"/></svg>
    </button>
  </div>
</div>
<script>
  const ytKey = {{keyJson}};
  const wrap = document.getElementById('wrap');
  const frame = document.getElementById('yt');
  const loadingEl = document.getElementById('loading');
  const loadSub = document.getElementById('loadSub');
  const playBtn = document.getElementById('playBtn');
  const muteBtn = document.getElementById('muteBtn');
  const seekBar = document.getElementById('seekBar');
  const seekFill = document.getElementById('seekFill');
  const seekKnob = document.getElementById('seekKnob');
  const timeLbl = document.getElementById('timeLbl');
  const ICO_PLAY = '<svg viewBox="0 0 24 24" fill="currentColor"><path d="M8 5v14l11-7z"/></svg>';
  const ICO_PAUSE = '<svg viewBox="0 0 24 24" fill="currentColor"><rect x="6" y="4" width="4" height="16" rx="1"/><rect x="14" y="4" width="4" height="16" rx="1"/></svg>';
  const ICO_SOUND = '<svg viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round" stroke-linejoin="round"><polygon points="11 5 6 9 2 9 2 15 6 15 11 19 11 5" fill="currentColor"/><path d="M15.54 8.46a5 5 0 0 1 0 7.07"/><path d="M19.07 4.93a10 10 0 0 1 0 14.14"/></svg>';
  const ICO_MUTE = '<svg viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round" stroke-linejoin="round"><polygon points="11 5 6 9 2 9 2 15 6 15 11 19 11 5" fill="currentColor"/><line x1="23" y1="9" x2="17" y2="15"/><line x1="17" y1="9" x2="23" y2="15"/></svg>';
  playBtn.innerHTML = ICO_PAUSE;
  muteBtn.innerHTML = ICO_SOUND;
  let playing = false, muted = false, curTime = 0, dur = 0, idleTimer = null, started = false, pingTimer = null;

  function postHost(msg) { try { window.chrome.webview.postMessage(msg); } catch (_) {} }
  function cmd(func, args = []) {
    try { frame.contentWindow.postMessage(JSON.stringify({ event: 'command', func, args }), '*'); } catch (_) {}
  }
  function ping() {
    try { frame.contentWindow.postMessage(JSON.stringify({ event: 'listening', id: 1, channel: 'widget' }), '*'); } catch (_) {}
  }
  function fmt(sec) {
    sec = Math.max(0, Math.floor(sec || 0));
    const m = Math.floor(sec / 60), s = sec % 60;
    return m + ':' + (s < 10 ? '0' : '') + s;
  }
  function reveal() {
    if (started) return;
    started = true;
    clearInterval(pingTimer);
    loadingEl.classList.add('hidden');
    postHost('playing');
    // Default keyboard focus sits safely on bottom-right trailer Pause/Play toggle with its ring visible.
    focusKbd(playBtn);
  }
  window.__novaFocusDefault = function() {
    if (started) focusKbd(playBtn);
  };
  function wake() {
    wrap.classList.remove('idle');
    clearTimeout(idleTimer);
    if (playing) idleTimer = setTimeout(() => wrap.classList.add('idle'), 2600);
  }
  function togglePlay() {
    if (playing) { cmd('pauseVideo'); playing = false; }
    else { cmd('playVideo'); playing = true; }
    playBtn.innerHTML = playing ? ICO_PAUSE : ICO_PLAY;
    playBtn.setAttribute('aria-label', playing ? 'Pause' : 'Play');
    wake();
  }
  function toggleMute() {
    muted = !muted;
    cmd(muted ? 'mute' : 'unMute');
    muteBtn.innerHTML = muted ? ICO_MUTE : ICO_SOUND;
    muteBtn.setAttribute('aria-label', muted ? 'Unmute' : 'Mute');
    wake();
  }
  function closeTrailer() { postHost('close'); }

  const playMovieBtn = document.getElementById('playMovieBtn');
  const moreInfoBtn = document.getElementById('moreInfoBtn');
  const closeBtn = document.getElementById('closeBtn');
  const bottomRow = [playMovieBtn, moreInfoBtn, playBtn, muteBtn];
  const allTargets = [playMovieBtn, moreInfoBtn, playBtn, muteBtn, closeBtn, seekBar];
  let selectedEl = playBtn;
  function focusKbd(el) {
    wrap.classList.add('kbd');
    wake();
    for (const item of allTargets) item.classList.toggle('is-selected', item === el);
    selectedEl = el;
    el.focus({ preventScroll: true });
  }
  focusKbd(playBtn);

  closeBtn.addEventListener('click', (e) => { e.stopPropagation(); closeTrailer(); });
  document.getElementById('loadCloseBtn').addEventListener('click', (e) => { e.stopPropagation(); closeTrailer(); });
  playMovieBtn.addEventListener('click', (e) => { e.stopPropagation(); postHost('playMovie'); });
  moreInfoBtn.addEventListener('click', (e) => { e.stopPropagation(); postHost('moreInfo'); });
  playBtn.addEventListener('click', (e) => { e.stopPropagation(); togglePlay(); });
  muteBtn.addEventListener('click', (e) => { e.stopPropagation(); toggleMute(); });
  document.getElementById('shield').addEventListener('click', () => { if (started) togglePlay(); });
  seekBar.addEventListener('click', (e) => {
    e.stopPropagation();
    if (!dur) return;
    const rect = seekBar.querySelector('.track').getBoundingClientRect();
    const frac = Math.max(0, Math.min(1, (e.clientX - rect.left) / Math.max(1, rect.width)));
    cmd('seekTo', [frac * dur, true]);
    wake();
  });

  window.addEventListener('mousemove', () => {
    wrap.classList.remove('kbd');
    for (const item of allTargets) item.classList.remove('is-selected');
    wake();
  }, { passive: true });
  window.addEventListener('keydown', (e) => {
    if (e.key === 'Escape' || e.key === 'Backspace') { e.preventDefault(); closeTrailer(); return; }
    if (!started) return;
    const cur = allTargets.includes(document.activeElement) ? document.activeElement : selectedEl;
    const idx = bottomRow.indexOf(cur);
    if (e.key === 'ArrowRight') {
      e.preventDefault();
      if (cur === seekBar) { cmd('seekTo', [curTime + 5, true]); wake(); }
      else if (idx >= 0) focusKbd(bottomRow[Math.min(bottomRow.length - 1, idx + 1)]);
      else focusKbd(playBtn);
    } else if (e.key === 'ArrowLeft') {
      e.preventDefault();
      if (cur === seekBar) { cmd('seekTo', [Math.max(0, curTime - 5), true]); wake(); }
      else if (idx >= 0) focusKbd(bottomRow[Math.max(0, idx - 1)]);
      else focusKbd(playBtn);
    } else if (e.key === 'ArrowUp') {
      e.preventDefault();
      if (cur === seekBar) focusKbd(playBtn);
      else focusKbd(closeBtn);
    } else if (e.key === 'ArrowDown') {
      e.preventDefault();
      if (cur === closeBtn) focusKbd(playBtn);
      else focusKbd(seekBar);
    } else if (e.key === 'Tab') {
      wrap.classList.add('kbd');
      wake();
      setTimeout(() => {
        if (allTargets.includes(document.activeElement)) {
          for (const item of allTargets) item.classList.toggle('is-selected', item === document.activeElement);
          selectedEl = document.activeElement;
        }
      }, 0);
    } else if (e.key === ' ' || e.key.toLowerCase() === 'k') {
      e.preventDefault();
      wrap.classList.add('kbd');
      togglePlay();
    } else if (e.key === 'Enter') {
      if (cur === seekBar || cur === document.body) {
        e.preventDefault();
        focusKbd(playBtn);
        togglePlay();
      } else if (document.activeElement !== cur && cur && typeof cur.click === 'function') {
        e.preventDefault();
        cur.click();
      }
    } else if (e.key.toLowerCase() === 'm') {
      e.preventDefault();
      toggleMute();
    }
  }, true);

  frame.addEventListener('load', () => {
    ping();
    clearInterval(pingTimer);
    pingTimer = setInterval(ping, 250);
  });

  window.addEventListener('message', (e) => {
    if (e.source !== frame.contentWindow) return;
    let d;
    try { d = typeof e.data === 'string' ? JSON.parse(e.data) : e.data; } catch (_) { return; }
    if (d && d.event === 'onError') {
      clearInterval(pingTimer);
      postHost('failed');
      return;
    }
    if (d && d.info && typeof d.info === 'object') {
      if (typeof d.info.currentTime === 'number') curTime = d.info.currentTime;
      if (typeof d.info.duration === 'number') dur = d.info.duration;
      const st = d.info.playerState;
      if (st === 1) {
        reveal();
        playing = true;
        playBtn.innerHTML = ICO_PAUSE;
        wake();
      } else if (st === 2) {
        playing = false;
        playBtn.innerHTML = ICO_PLAY;
        wake();
      } else if (st === 0) {
        closeTrailer();
      }
      if (dur > 0) {
        const pct = Math.min(100, (curTime / dur) * 100).toFixed(2) + '%';
        seekFill.style.width = pct;
        seekKnob.style.left = pct;
        timeLbl.textContent = fmt(curTime) + ' / ' + fmt(dur);
      }
    }
  });

  setTimeout(() => {
    if (!started) postHost('failed');
  }, 12000);
</script>
</body>
</html>
""";
    }
}
