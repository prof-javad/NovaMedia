using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Threading;
using Lumina.Settings;

namespace Lumina.Torrent;

/// <summary>Live, in-place-updated view model for a single torrent download shared by TDM and DiscoverDetailsView.</summary>
public sealed class TorrentDownloadItem : INotifyPropertyChanged
{
    string _name = "";
    string _magnet = "";
    string _state = "queued";
    long _progressBytes;
    long _totalBytes;
    double _downloadSpeedMBps;
    double _uploadSpeedMBps;
    int _livePeers;
    int _liveSeeders;
    string _saveFolder = "";
    string? _error;
    long _updatedAtUnix;

    public TorrentDownloadItem(string id) => Id = id;

    public string Id { get; }

    public string Name { get => _name; set { if (_name != value) { _name = value; OnChanged(); } } }
    public string Magnet { get => _magnet; set { if (_magnet != value) { _magnet = value; OnChanged(); } } }

    public string State
    {
        get => _state;
        set
        {
            if (_state == value) return;
            _state = value;
            OnChanged();
            OnChanged(nameof(StateLabel));
            OnChanged(nameof(IsActive));
            OnChanged(nameof(IsDownloading));
            OnChanged(nameof(IsPaused));
            OnChanged(nameof(IsCompleted));
            OnChanged(nameof(IsError));
            OnChanged(nameof(EtaText));
        }
    }

    public long ProgressBytes
    {
        get => _progressBytes;
        set
        {
            if (_progressBytes == value) return;
            _progressBytes = value;
            OnChanged();
            OnChanged(nameof(ProgressPct));
            OnChanged(nameof(ProgressText));
            OnChanged(nameof(BytesText));
            OnChanged(nameof(EtaText));
        }
    }

    public long TotalBytes
    {
        get => _totalBytes;
        set
        {
            if (_totalBytes == value) return;
            _totalBytes = value;
            OnChanged();
            OnChanged(nameof(ProgressPct));
            OnChanged(nameof(ProgressText));
            OnChanged(nameof(BytesText));
            OnChanged(nameof(EtaText));
        }
    }

    public double DownloadSpeedMBps
    {
        get => _downloadSpeedMBps;
        set
        {
            if (Math.Abs(_downloadSpeedMBps - value) < 0.005) return;
            _downloadSpeedMBps = value;
            OnChanged();
            OnChanged(nameof(DownloadSpeedText));
            OnChanged(nameof(EtaText));
        }
    }

    public double UploadSpeedMBps
    {
        get => _uploadSpeedMBps;
        set
        {
            if (Math.Abs(_uploadSpeedMBps - value) < 0.005) return;
            _uploadSpeedMBps = value;
            OnChanged();
            OnChanged(nameof(UploadSpeedText));
        }
    }

    public int LivePeers { get => _livePeers; set { if (_livePeers != value) { _livePeers = value; OnChanged(); OnChanged(nameof(PeersText)); } } }
    public int LiveSeeders { get => _liveSeeders; set { if (_liveSeeders != value) { _liveSeeders = value; OnChanged(); OnChanged(nameof(PeersText)); } } }
    public string SaveFolder { get => _saveFolder; set { if (_saveFolder != value) { _saveFolder = value; OnChanged(); } } }
    public string? Error { get => _error; set { if (_error != value) { _error = value; OnChanged(); } } }
    public long UpdatedAtUnix { get => _updatedAtUnix; set { if (_updatedAtUnix != value) { _updatedAtUnix = value; OnChanged(); } } }
    public int QueueOrder { get; set; }

    public int ProgressPct => _totalBytes > 0 ? (int)Math.Clamp(100.0 * _progressBytes / _totalBytes, 0, 100) : (_state is "completed" or "seeding" ? 100 : 0);
    public string ProgressText => $"{ProgressPct}%";
    public bool IsCompleted => _state is "completed" or "seeding";
    public bool IsSeeding => _state == "seeding";
    public bool IsQueued => _state == "queued";
    public bool IsPaused => _state == "paused";
    public bool IsError => _state == "error";
    public bool IsDownloading => _state is "downloading" or "initializing" or "live" or "queued";
    public bool IsActive => _state is "downloading" or "initializing" or "live";

    public string StateLabel => _state switch
    {
        "downloading" or "live" => "Downloading",
        "initializing" => "Starting",
        "queued" => "Queued",
        "paused" => "Paused",
        "seeding" => "Seeding",
        "completed" => "Completed",
        "error" => "Error",
        _ => "",
    };

    public string DownloadSpeedText => _downloadSpeedMBps >= 0.01 ? $"{_downloadSpeedMBps:0.0} MB/s" : "0.0 MB/s";
    public string UploadSpeedText => _uploadSpeedMBps >= 0.01 ? $"{_uploadSpeedMBps:0.0} MB/s" : "0.0 MB/s";
    public string BytesText => _totalBytes > 0 ? $"{TorrentDownloadManager.FormatBytes(_progressBytes)} / {TorrentDownloadManager.FormatBytes(_totalBytes)}" : TorrentDownloadManager.FormatBytes(_progressBytes);
    public string PeersText => $"{_liveSeeders} seeds · {_livePeers} peers";
    public string EtaText => IsDownloading && _totalBytes > _progressBytes
        ? TorrentDownloadManager.FormatEta(_totalBytes - _progressBytes, _downloadSpeedMBps)
        : "";

    public string? ResolvedFilePath
    {
        get
        {
            if (string.IsNullOrWhiteSpace(_saveFolder) || string.IsNullOrWhiteSpace(_name)) return null;
            try { return Path.GetFullPath(Path.Combine(_saveFolder, _name)); }
            catch { return null; }
        }
    }

    public TorrentDownloadRecord ToRecord() =>
        new(Id, Name, Magnet, State, ProgressBytes, TotalBytes, SaveFolder, UpdatedAtUnix);

    public event PropertyChangedEventHandler? PropertyChanged;
    void OnChanged([CallerMemberName] string? name = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}

public sealed record TorrentQueueSummary(
    int ActiveCount,
    int PausedCount,
    int CompletedCount,
    int ErrorCount,
    double TotalDownloadMBps,
    double TotalUploadMBps)
{
    public bool HasActive => ActiveCount > 0;
    public bool HasPaused => PausedCount > 0;
    public bool HasErrors => ErrorCount > 0;
}

/// <summary>
/// Single centralized, zero-idle-overhead manager for all torrent downloads.
/// Keeps one adaptive timer that stops completely when no downloads are active and the TDM page is closed.
/// Feeds the TDM tab, header badge, DiscoverDetailsView, Library auto-scan, and close confirmation.
/// </summary>
public sealed class TorrentDownloadManager : IDisposable
{
    public static TorrentDownloadManager Shared { get; } = new();

    static readonly TimeSpan VisibleInterval = TimeSpan.FromSeconds(1.0);
    static readonly TimeSpan BackgroundInterval = TimeSpan.FromSeconds(2.0);

    const string ClearedKvKey = "torrent:cleared";
    const string QueueOrderKvKey = "torrent:queueOrder";
    readonly object _gate = new();
    readonly Dictionary<string, TorrentDownloadItem> _byId = new(StringComparer.OrdinalIgnoreCase);
    readonly HashSet<string> _completedNotified = new(StringComparer.OrdinalIgnoreCase);
    readonly HashSet<string> _cancelledIds = new(StringComparer.OrdinalIgnoreCase);
    readonly HashSet<string> _pendingDetachIds = new(StringComparer.OrdinalIgnoreCase);
    readonly HashSet<string> _userPausedIds = new(StringComparer.OrdinalIgnoreCase);
    readonly HashSet<string> _queuePausedIds = new(StringComparer.OrdinalIgnoreCase);
    bool _enforcingQueue;
    DispatcherTimer? _timer;
    bool _hydrated;
    bool _tdmVisible;
    bool _disposed;
    bool _polling;
    bool _hasPolledLive;
    int _pollGen;
    TorrentQueueSummary _summary = new(0, 0, 0, 0, 0, 0);

    public ObservableCollection<TorrentDownloadItem> Items { get; } = new();

    public TorrentQueueSummary Summary => _summary;

    /// <summary>Raised on the UI thread whenever download items or summary counts/speeds change.</summary>
    public event Action? SnapshotChanged;

    /// <summary>Raised once per torrent when it transitions to completed (after persisting completed state).</summary>
    public event Action<TorrentDownloadItem>? DownloadCompleted;

    /// <summary>Raised on the UI thread for user-visible background notices (e.g. low-battery auto-pause).</summary>
    public event Action<string>? StatusNotice;

    bool _batteryPausedNotified;

    TorrentDownloadManager() { }

    static Dispatcher? UiDispatcher => Application.Current?.Dispatcher;

    static void RunOnUi(Action action)
    {
        var d = UiDispatcher;
        if (d == null || d.CheckAccess()) action();
        else d.BeginInvoke(action, DispatcherPriority.Normal);
    }

    public void EnsureHydrated()
    {
        bool loaded = false;
        lock (_gate)
        {
            if (_hydrated) return;
            _hydrated = true;
            loaded = true;
        }
        if (!loaded) return;

        var saved = TorrentDownloadStore.Load();
        var pendingDetach = LoadPendingDetach();
        var savedOrder = LoadQueueOrder();
        lock (_gate)
        {
            foreach (var id in pendingDetach) _pendingDetachIds.Add(id);
        }
        RunOnUi(() =>
        {
            var orderRank = savedOrder
                .Select((id, idx) => (id, idx))
                .GroupBy(t => t.id, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.First().idx, StringComparer.OrdinalIgnoreCase);
            var ordered = saved
                .OrderBy(r => orderRank.TryGetValue(r.Id, out var rank) ? rank : int.MaxValue)
                .ThenByDescending(r => r.UpdatedAtUnix);
            foreach (var rec in ordered)
            {
                if (_byId.ContainsKey(rec.Id)) continue;
                var normState = NormalizeStateKey(rec.State, rec.State is "completed" or "seeding");
                var item = new TorrentDownloadItem(rec.Id)
                {
                    Name = rec.Name,
                    Magnet = rec.Magnet,
                    State = normState,
                    ProgressBytes = rec.ProgressBytes,
                    TotalBytes = rec.TotalBytes,
                    SaveFolder = rec.SaveFolder,
                    UpdatedAtUnix = rec.UpdatedAtUnix,
                };
                if (item.IsCompleted) _completedNotified.Add(item.Id);
                if (item.IsPaused) { lock (_gate) _userPausedIds.Add(item.Id); }
                if (item.IsQueued) { lock (_gate) _queuePausedIds.Add(item.Id); }
                _byId[item.Id] = item;
                Items.Add(item);
            }
            ReindexQueueOrder();
            RecomputeSummary();
            SnapshotChanged?.Invoke();
            // Only start polling automatically if the sidecar is already alive.
            if (TorrentService.Shared.IsRunning || _tdmVisible)
                UpdateTimerState();
        });
    }

    public void SetTdmVisible(bool visible)
    {
        EnsureHydrated();
        _tdmVisible = visible;
        UpdateTimerState();
        if (visible && TorrentService.Shared.IsRunning)
            _ = PollOnceAsync();
    }

    public void NotifySidecarActive()
    {
        EnsureHydrated();
        UpdateTimerState();
        _ = PollOnceAsync();
    }

    public bool TryGetItem(string? idOrHash, out TorrentDownloadItem? item)
    {
        item = null;
        if (string.IsNullOrWhiteSpace(idOrHash)) return false;
        EnsureHydrated();
        return _byId.TryGetValue(idOrHash, out item);
    }

    public bool IsCancelled(string? idOrHash)
    {
        if (string.IsNullOrWhiteSpace(idOrHash)) return false;
        lock (_gate) return _cancelledIds.Contains(idOrHash);
    }

    public void ClearCancelled(string? idOrHash)
    {
        if (string.IsNullOrWhiteSpace(idOrHash)) return;
        bool saveDetach = false;
        lock (_gate)
        {
            _cancelledIds.Remove(idOrHash);
            saveDetach = _pendingDetachIds.Remove(idOrHash);
        }
        if (saveDetach) SavePendingDetach();
    }

    HashSet<string> LoadPendingDetach()
    {
        try
        {
            var raw = Lumina.Library.Db.KvGet(ClearedKvKey);
            if (string.IsNullOrWhiteSpace(raw)) return new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var arr = System.Text.Json.JsonSerializer.Deserialize<List<string>>(raw);
            return arr != null ? new HashSet<string>(arr, StringComparer.OrdinalIgnoreCase) : new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        }
        catch { return new HashSet<string>(StringComparer.OrdinalIgnoreCase); }
    }

    void SavePendingDetach()
    {
        List<string> snap;
        lock (_gate) snap = _pendingDetachIds.ToList();
        try { Lumina.Library.Db.KvSet(ClearedKvKey, System.Text.Json.JsonSerializer.Serialize(snap)); }
        catch { }
    }

    List<string> LoadQueueOrder()
    {
        try
        {
            var raw = Lumina.Library.Db.KvGet(QueueOrderKvKey);
            if (string.IsNullOrWhiteSpace(raw)) return new List<string>();
            return System.Text.Json.JsonSerializer.Deserialize<List<string>>(raw) ?? new List<string>();
        }
        catch { return new List<string>(); }
    }

    void SaveQueueOrder()
    {
        try
        {
            var ids = Items.Select(i => i.Id).ToList();
            Lumina.Library.Db.KvSet(QueueOrderKvKey, System.Text.Json.JsonSerializer.Serialize(ids));
        }
        catch { }
    }

    void ReindexQueueOrder()
    {
        for (int i = 0; i < Items.Count; i++) Items[i].QueueOrder = i;
    }

    /// <summary>Moves an item inside the queue order (top = highest priority), persists order, and re-applies queue limits.</summary>
    public void MoveItem(string id, int targetIndex)
    {
        EnsureHydrated();
        RunOnUi(() =>
        {
            if (!_byId.TryGetValue(id, out var item)) return;
            var curIdx = Items.IndexOf(item);
            if (curIdx < 0) return;
            targetIndex = Math.Clamp(targetIndex, 0, Items.Count - 1);
            if (curIdx == targetIndex) return;
            Items.Move(curIdx, targetIndex);
            ReindexQueueOrder();
            SaveQueueOrder();
            SnapshotChanged?.Invoke();
            _ = EnforceQueueAsync();
        });
    }

    /// <summary>Adds a new or re-added download honoring Top/Bottom queue preference and pause-after-metadata.</summary>
    public TorrentDownloadItem RegisterStarted(TorrentAddResult res, string? magnet, string saveDir)
    {
        EnsureHydrated();
        ClearCancelled(res.Id);
        var now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        var total = res.Files.Sum(f => f.Length);
        bool addTop = string.Equals(AppSettings.Get("torrent.newPosition").Trim(), "top", StringComparison.OrdinalIgnoreCase);
        TorrentDownloadItem item = null!;

        void Apply()
        {
            if (!_byId.TryGetValue(res.Id, out item!))
            {
                item = new TorrentDownloadItem(res.Id);
                _byId[res.Id] = item;
                if (addTop) Items.Insert(0, item);
                else Items.Add(item);
            }
            item.Name = string.IsNullOrWhiteSpace(res.Name) ? item.Name : res.Name;
            if (!string.IsNullOrWhiteSpace(magnet)) item.Magnet = magnet!;
            if (res.Paused)
            {
                item.State = "paused";
                lock (_gate) { _userPausedIds.Add(res.Id); _queuePausedIds.Remove(res.Id); }
            }
            else
            {
                item.State = "downloading";
                lock (_gate) { _userPausedIds.Remove(res.Id); _queuePausedIds.Remove(res.Id); }
            }
            if (total > 0 && item.TotalBytes == 0) item.TotalBytes = total;
            item.SaveFolder = saveDir;
            item.Error = null;
            item.UpdatedAtUnix = now;
            ReindexQueueOrder();
            SaveQueueOrder();
            TorrentDownloadStore.Upsert(item.ToRecord());
            RecomputeSummary();
            SnapshotChanged?.Invoke();
            UpdateTimerState();
        }

        var d = UiDispatcher;
        if (d == null || d.CheckAccess()) Apply();
        else d.Invoke(Apply);
        _ = EnforceQueueAsync();
        _ = PollOnceAsync();
        return item;
    }

    public async Task<TorrentStatus?> PauseAsync(string id, string? fallbackName = null)
    {
        EnsureHydrated();
        Interlocked.Increment(ref _pollGen);
        lock (_gate) { _userPausedIds.Add(id); _queuePausedIds.Remove(id); }
        var st = await TorrentService.Shared.PauseAsync(id, mode: "download").ConfigureAwait(false);
        RunOnUi(() =>
        {
            if (st != null && IsDownloadStatus(st))
            {
                var item = UpsertFromStatus(st, fallbackName, null);
                if (!item.IsCompleted) item.State = "paused";
                TorrentDownloadStore.Upsert(item.ToRecord());
            }
            else if (_byId.TryGetValue(id, out var existing))
            {
                existing.State = "paused";
                existing.DownloadSpeedMBps = 0;
                existing.UpdatedAtUnix = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
                TorrentDownloadStore.Upsert(existing.ToRecord());
            }
            RecomputeSummary();
            SnapshotChanged?.Invoke();
            UpdateTimerState();
        });
        _ = EnforceQueueAsync();
        return st;
    }

    public async Task<TorrentStatus?> ResumeAsync(string id, string? fallbackName = null)
    {
        EnsureHydrated();
        Interlocked.Increment(ref _pollGen);
        ClearCancelled(id);
        lock (_gate) { _userPausedIds.Remove(id); _queuePausedIds.Remove(id); }
        var st = await TorrentService.Shared.ResumeAsync(id, mode: "download").ConfigureAwait(false);
        RunOnUi(() =>
        {
            if (st != null && IsDownloadStatus(st))
            {
                var item = UpsertFromStatus(st, fallbackName, null);
                TorrentDownloadStore.Upsert(item.ToRecord());
                RecomputeSummary();
                SnapshotChanged?.Invoke();
                UpdateTimerState();
            }
        });
        _ = EnforceQueueAsync();
        return st;
    }

    public async Task RemoveAsync(string id, string? infoHash, bool deleteFiles)
    {
        EnsureHydrated();
        Interlocked.Increment(ref _pollGen);
        lock (_gate)
        {
            _cancelledIds.Add(id);
            if (!string.IsNullOrWhiteSpace(infoHash)) _cancelledIds.Add(infoHash!);
        }
        TorrentDownloadStore.Remove(id);
        if (!string.IsNullOrWhiteSpace(infoHash)) TorrentDownloadStore.Remove(infoHash!);

        RunOnUi(() =>
        {
            if (_byId.Remove(id, out var it)) Items.Remove(it);
            if (!string.IsNullOrWhiteSpace(infoHash) && _byId.Remove(infoHash!, out var it2)) Items.Remove(it2);
            RecomputeSummary();
            SnapshotChanged?.Invoke();
        });

        try { await TorrentService.Shared.RemoveAsync(id, deleteFiles, mode: "download").ConfigureAwait(false); }
        catch { /* sidecar may already be stopped */ }

        Interlocked.Increment(ref _pollGen);
        TorrentDownloadStore.Remove(id);
        if (!string.IsNullOrWhiteSpace(infoHash)) TorrentDownloadStore.Remove(infoHash!);
        RunOnUi(() =>
        {
            RecomputeSummary();
            SnapshotChanged?.Invoke();
            UpdateTimerState();
        });
    }

    public async Task PauseAllAsync()
    {
        EnsureHydrated();
        var activeIds = Items.Where(i => i.IsDownloading).Select(i => i.Id).ToList();
        await Task.WhenAll(activeIds.Select(id => PauseAsync(id))).ConfigureAwait(false);
    }

    public async Task ResumeAllAsync()
    {
        EnsureHydrated();
        var pausedIds = Items.Where(i => i.IsPaused).Select(i => i.Id).ToList();
        foreach (var id in pausedIds)
        {
            try
            {
                var st = await ResumeAsync(id).ConfigureAwait(false);
                if (st == null && _byId.TryGetValue(id, out var item) && !string.IsNullOrWhiteSpace(item.Magnet))
                {
                    var subDir = ComputeRelativeSubDir(item.SaveFolder);
                    var res = await TorrentService.Shared.AddAsync(item.Magnet, null, "download", null, default, subDir).ConfigureAwait(false);
                    RegisterStarted(res, item.Magnet, !string.IsNullOrWhiteSpace(res.OutputFolder) ? res.OutputFolder! : item.SaveFolder);
                }
            }
            catch { }
        }
    }

    public void ClearCompleted()
    {
        EnsureHydrated();
        RunOnUi(() =>
        {
            var done = Items.Where(i => i.IsCompleted).ToList();
            if (done.Count == 0) return;

            Interlocked.Increment(ref _pollGen);
            var ids = done.Select(d => d.Id).ToList();
            lock (_gate)
            {
                foreach (var id in ids)
                {
                    _cancelledIds.Add(id);
                    _pendingDetachIds.Add(id);
                }
            }
            SavePendingDetach();
            foreach (var item in done)
            {
                _byId.Remove(item.Id);
                Items.Remove(item);
                TorrentDownloadStore.Remove(item.Id);
            }
            RecomputeSummary();
            SnapshotChanged?.Invoke();

            // Also detach from nova-torrent (deleteFiles: false keeps the finished video files on disk & in Library).
            // If nova-torrent is not running right now, _pendingDetachIds ensures it gets detached on next start.
            if (TorrentService.Shared.IsRunning)
                _ = DetachPendingAsync(ids);
        });
    }

    async Task DetachPendingAsync(IReadOnlyCollection<string> ids)
    {
        var detached = new List<string>();
        foreach (var id in ids)
        {
            try
            {
                await TorrentService.Shared.RemoveAsync(id, deleteFiles: false, mode: "download").ConfigureAwait(false);
                detached.Add(id);
            }
            catch { /* sidecar may be stopped; retry on next poll */ }
        }
        if (detached.Count > 0)
        {
            lock (_gate)
            {
                foreach (var id in detached) _pendingDetachIds.Remove(id);
            }
            SavePendingDetach();
            Interlocked.Increment(ref _pollGen);
        }
    }

    public int CountActiveDownloads()
    {
        if (!TorrentService.Shared.IsRunning) return 0;
        if (_hasPolledLive) return _summary.ActiveCount;
        return TorrentService.Shared.CountActiveDownloads();
    }

    public void MarkActivePaused()
    {
        TorrentService.MarkIncompleteAsPaused();
        RunOnUi(() =>
        {
            foreach (var item in Items)
            {
                if (item.IsDownloading)
                {
                    item.State = "paused";
                    item.DownloadSpeedMBps = 0;
                }
            }
            RecomputeSummary();
            SnapshotChanged?.Invoke();
        });
    }

    void UpdateTimerState()
    {
        if (_disposed) return;
        RunOnUi(() =>
        {
            bool shouldPoll = TorrentService.Shared.IsRunning && (_tdmVisible || _summary.HasActive);
            if (!shouldPoll)
            {
                StopTimer();
                return;
            }
            var targetInterval = _tdmVisible ? VisibleInterval : BackgroundInterval;
            if (_timer == null)
            {
                _timer = new DispatcherTimer { Interval = targetInterval };
                _timer.Tick += async (_, _) => await PollOnceAsync();
                _timer.Start();
            }
            else if (_timer.Interval != targetInterval)
            {
                _timer.Interval = targetInterval;
            }
            else if (!_timer.IsEnabled)
            {
                _timer.Start();
            }
        });
    }

    void StopTimer()
    {
        if (_timer != null)
        {
            _timer.Stop();
            _timer = null;
        }
    }

    public async Task PollOnceAsync()
    {
        if (_disposed || _polling || !TorrentService.Shared.IsRunning) return;
        _polling = true;
        var gen = Volatile.Read(ref _pollGen);
        try
        {
            var all = await TorrentService.Shared.ListStatusesAsync().ConfigureAwait(false);
            if (_disposed || gen != Volatile.Read(ref _pollGen)) return;

            var presentIds = all.Select(s => s.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
            List<string> toDetach = new();
            List<TorrentStatus> filtered;
            lock (_gate)
            {
                if (_pendingDetachIds.Count > 0)
                {
                    toDetach = _pendingDetachIds.Where(pid => presentIds.Contains(pid)).ToList();
                    var gone = _pendingDetachIds.Where(pid => !presentIds.Contains(pid)).ToList();
                    foreach (var g in gone) _pendingDetachIds.Remove(g);
                }
                if (_cancelledIds.Count > 0)
                    _cancelledIds.RemoveWhere(cid => !presentIds.Contains(cid));
                filtered = all.Where(s => IsDownloadStatus(s) && !_cancelledIds.Contains(s.Id) && !_pendingDetachIds.Contains(s.Id)).ToList();
            }
            if (toDetach.Count > 0)
                _ = DetachPendingAsync(toDetach);

            _hasPolledLive = true;
            RunOnUi(() =>
            {
                var newlyCompleted = new List<TorrentDownloadItem>();
                foreach (var st in filtered)
                {
                    var hadBefore = _byId.TryGetValue(st.Id, out var prev);
                    var wasDone = hadBefore && prev!.IsCompleted;
                    var item = UpsertFromStatus(st, null, prev?.Magnet);
                    TorrentDownloadStore.Upsert(item.ToRecord());
                    if (st.Done && !wasDone && _completedNotified.Add(st.Id))
                        newlyCompleted.Add(item);
                }
                RecomputeSummary();
                SnapshotChanged?.Invoke();
                foreach (var doneItem in newlyCompleted)
                    DownloadCompleted?.Invoke(doneItem);
                UpdateTimerState();
                CheckLowBatteryPause();
                _ = EnforceQueueAsync();
            });
        }
        catch
        {
            if (!TorrentService.Shared.IsRunning)
                RunOnUi(StopTimer);
        }
        finally
        {
            _polling = false;
        }
    }

    TorrentDownloadItem UpsertFromStatus(TorrentStatus st, string? fallbackName, string? fallbackMagnet)
    {
        if (!_byId.TryGetValue(st.Id, out var item))
        {
            item = new TorrentDownloadItem(st.Id);
            _byId[st.Id] = item;
            Items.Insert(0, item);
        }
        var name = !string.IsNullOrWhiteSpace(st.Name) ? st.Name : !string.IsNullOrWhiteSpace(fallbackName) ? fallbackName! : item.Name;
        if (!string.IsNullOrWhiteSpace(name)) item.Name = name;
        if (!string.IsNullOrWhiteSpace(fallbackMagnet) && string.IsNullOrWhiteSpace(item.Magnet)) item.Magnet = fallbackMagnet!;
        item.ProgressBytes = st.ProgressBytes;
        item.TotalBytes = st.TotalBytes;
        item.DownloadSpeedMBps = st.Paused || st.Done ? 0 : st.DownloadSpeedMBps;
        item.UploadSpeedMBps = st.Paused ? 0 : st.UploadSpeedMBps;
        item.LivePeers = st.Paused ? 0 : st.LivePeers;
        item.LiveSeeders = st.Paused ? 0 : st.LiveSeeders;
        item.Error = st.Error;
        if (!string.IsNullOrWhiteSpace(st.OutputFolder)) item.SaveFolder = st.OutputFolder!;
        var newState = st.Done ? (st.UploadSpeedMBps > 0.001 ? "seeding" : "completed")
            : st.Paused ? (IsQueuePaused(st.Id) ? "queued" : "paused")
            : NormalizeStateKey(st.State, false);
        bool stateChanged = item.State != newState;
        item.State = newState;
        if (st.Done || (!st.Paused && !IsQueuePaused(st.Id)))
        {
            lock (_gate)
            {
                _queuePausedIds.Remove(st.Id);
                if (st.Done) _userPausedIds.Remove(st.Id);
            }
        }
        if (item.UpdatedAtUnix == 0 || stateChanged)
            item.UpdatedAtUnix = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        return item;
    }

    bool IsQueuePaused(string id)
    {
        lock (_gate) return _queuePausedIds.Contains(id);
    }

    /// <summary>Pure planner enforcing Max active Downloads, Uploads, and Total Torrents in top-to-bottom queue order.</summary>
    public static (List<string> ToPauseAsQueued, List<string> ToResume) PlanQueueActions(
        IReadOnlyList<TorrentDownloadItem> orderedItems,
        IReadOnlySet<string> userPausedIds,
        IReadOnlySet<string> queuePausedIds,
        int? maxDownloads,
        int? maxUploads,
        int? maxTorrents,
        bool allowPostDownloadSeed)
    {
        var toPause = new List<string>();
        var toResume = new List<string>();
        int activeDl = 0, activeUp = 0, activeTotal = 0;

        foreach (var item in orderedItems)
        {
            if (item.IsError || userPausedIds.Contains(item.Id)) continue;

            if (!item.IsCompleted)
            {
                if (item.IsPaused && !queuePausedIds.Contains(item.Id)) continue;
                bool canRun = (!maxDownloads.HasValue || activeDl < maxDownloads.Value)
                           && (!maxTorrents.HasValue || activeTotal < maxTorrents.Value);
                if (canRun)
                {
                    activeDl++;
                    activeTotal++;
                    if (queuePausedIds.Contains(item.Id) || item.IsQueued)
                        toResume.Add(item.Id);
                }
                else
                {
                    if (!queuePausedIds.Contains(item.Id) || item.IsActive)
                        toPause.Add(item.Id);
                }
            }
            else if (allowPostDownloadSeed)
            {
                bool isSeedingOrQueuedSeed = item.IsSeeding || queuePausedIds.Contains(item.Id);
                if (!isSeedingOrQueuedSeed) continue;
                bool canSeed = (!maxUploads.HasValue || activeUp < maxUploads.Value)
                            && (!maxTorrents.HasValue || activeTotal < maxTorrents.Value);
                if (canSeed)
                {
                    activeUp++;
                    activeTotal++;
                    if (queuePausedIds.Contains(item.Id))
                        toResume.Add(item.Id);
                }
                else if (item.IsSeeding)
                {
                    toPause.Add(item.Id);
                }
            }
        }
        return (toPause, toResume);
    }

    /// <summary>Applies configured Queue concurrency limits immediately against the running sidecar.</summary>
    public async Task EnforceQueueAsync()
    {
        if (_disposed || _enforcingQueue || !TorrentService.Shared.IsRunning) return;
        var maxDl = TorrentService.ParseLimitKbps(AppSettings.Get("torrent.maxActiveDownloads"));
        var maxUp = TorrentService.ParseLimitKbps(AppSettings.Get("torrent.maxActiveUploads"));
        var maxTotal = TorrentService.ParseLimitKbps(AppSettings.Get("torrent.maxActiveTorrents"));
        bool allowPostSeed = TorrentService.AllowSeeding && !TorrentService.SeedOnlyWhileDownloading;

        List<string> toPause;
        List<string> toResume;
        lock (_gate)
        {
            var snap = Items.ToList();
            (toPause, toResume) = PlanQueueActions(snap, _userPausedIds, _queuePausedIds, maxDl, maxUp, maxTotal, allowPostSeed);
        }
        if (toPause.Count == 0 && toResume.Count == 0) return;

        _enforcingQueue = true;
        try
        {
            foreach (var id in toPause)
            {
                lock (_gate) _queuePausedIds.Add(id);
                try { await TorrentService.Shared.PauseAsync(id, mode: "download").ConfigureAwait(false); } catch { }
                RunOnUi(() =>
                {
                    if (_byId.TryGetValue(id, out var it) && !it.IsCompleted)
                    {
                        it.State = "queued";
                        it.DownloadSpeedMBps = 0;
                        TorrentDownloadStore.Upsert(it.ToRecord());
                    }
                });
            }
            foreach (var id in toResume)
            {
                lock (_gate) _queuePausedIds.Remove(id);
                try { await TorrentService.Shared.ResumeAsync(id, mode: "download").ConfigureAwait(false); } catch { }
                RunOnUi(() =>
                {
                    if (_byId.TryGetValue(id, out var it) && !it.IsCompleted)
                    {
                        it.State = "downloading";
                        TorrentDownloadStore.Upsert(it.ToRecord());
                    }
                });
            }
            RunOnUi(() =>
            {
                RecomputeSummary();
                SnapshotChanged?.Invoke();
            });
        }
        finally
        {
            _enforcingQueue = false;
        }
    }

    void RecomputeSummary() => _summary = ComputeSummary(Items);

    public static TorrentQueueSummary ComputeSummary(IEnumerable<TorrentDownloadItem> items)
    {
        int active = 0, paused = 0, completed = 0, error = 0;
        double down = 0, up = 0;
        foreach (var it in items)
        {
            if (it.IsCompleted) { completed++; up += it.UploadSpeedMBps; }
            else if (it.IsPaused) paused++;
            else if (it.IsError) error++;
            else if (it.IsDownloading) { active++; down += it.DownloadSpeedMBps; up += it.UploadSpeedMBps; }
        }
        return new TorrentQueueSummary(active, paused, completed, error, down, up);
    }

    public static bool IsDownloadStatus(TorrentStatus st) =>
        string.Equals(st.Mode, "download", StringComparison.OrdinalIgnoreCase);

    public static string NormalizeStateKey(string? state, bool done) => state?.ToLowerInvariant() switch
    {
        "paused" => done ? "completed" : "paused",
        "seeding" => "seeding",
        "completed" => "completed",
        "error" => "error",
        "queued" => "queued",
        "initializing" => "initializing",
        "downloading" or "live" => done ? "completed" : "downloading",
        _ => done ? "completed" : "queued",
    };

    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
    struct SystemPowerStatus
    {
        public byte ACLineStatus;
        public byte BatteryFlag;
        public byte BatteryLifePercent;
        public byte SystemStatusFlag;
        public uint BatteryLifeTime;
        public uint BatteryFullLifeTime;
    }

    [System.Runtime.InteropServices.DllImport("kernel32.dll")]
    static extern bool GetSystemPowerStatus(out SystemPowerStatus status);

    public static bool ShouldPauseForBattery(bool enabled, bool hasBattery, bool onBattery, int batteryPercent, int thresholdPercent) =>
        enabled && hasBattery && onBattery && batteryPercent >= 0 && batteryPercent <= 100 && batteryPercent <= thresholdPercent;

    void CheckLowBatteryPause()
    {
        bool enabled = AppSettings.Bool("torrent.pauseOnLowBattery");
        if (!enabled || !_summary.HasActive) return;
        if (!GetSystemPowerStatus(out var ps)) return;

        bool hasBattery = (ps.BatteryFlag & 128) == 0 && ps.BatteryLifePercent <= 100;
        bool onBattery = ps.ACLineStatus == 0;
        int pct = ps.BatteryLifePercent;
        int threshold = Math.Clamp((int)Math.Round(AppSettings.Num("torrent.lowBatteryPercent")), 5, 95);

        if (!onBattery || pct > threshold + 3)
        {
            _batteryPausedNotified = false;
            return;
        }

        if (ShouldPauseForBattery(enabled, hasBattery, onBattery, pct, threshold) && !_batteryPausedNotified)
        {
            _batteryPausedNotified = true;
            _ = PauseAllAsync();
            StatusNotice?.Invoke($"Battery is at {pct}% — downloads paused automatically.");
        }
    }

    public static string FormatBytes(long n)
    {
        if (n >= 1L << 30) return $"{n / (double)(1L << 30):0.00} GB";
        if (n >= 1L << 20) return $"{n / (double)(1L << 20):0.0} MB";
        if (n >= 1L << 10) return $"{n / 1024.0:0} KB";
        return n + " B";
    }

    public static string FormatEta(long remainingBytes, double speedMBps)
    {
        if (remainingBytes <= 0 || speedMBps <= 0.01) return "";
        var bytesPerSec = speedMBps * (1024.0 * 1024.0);
        var secs = remainingBytes / bytesPerSec;
        if (secs < 1) return "1s";
        if (secs < 60) return $"{Math.Ceiling(secs):0}s";
        var mins = (int)(secs / 60);
        var remSecs = (int)(secs % 60);
        if (mins < 60) return remSecs > 0 ? $"{mins}m {remSecs:00}s" : $"{mins}m";
        var hrs = mins / 60;
        var remMins = mins % 60;
        return remMins > 0 ? $"{hrs}h {remMins:00}m" : $"{hrs}h";
    }

    static string? ComputeRelativeSubDir(string? saveFolder)
    {
        if (string.IsNullOrWhiteSpace(saveFolder)) return null;
        try
        {
            var root = Path.GetFullPath(TorrentService.Shared.DownloadFolder).TrimEnd(Path.DirectorySeparatorChar);
            var full = Path.GetFullPath(saveFolder).TrimEnd(Path.DirectorySeparatorChar);
            if (full.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
                return full[(root.Length + 1)..].Replace(Path.DirectorySeparatorChar, '/');
        }
        catch { }
        return null;
    }

    public void Dispose()
    {
        _disposed = true;
        RunOnUi(StopTimer);
    }
}
