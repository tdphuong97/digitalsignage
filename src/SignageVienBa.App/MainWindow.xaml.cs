using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;
using SignageVienBa.Core;

namespace SignageVienBa.App;

public partial class MainWindow : Window, INotifyPropertyChanged
{
    private readonly AppSettings _settings;
    private readonly IReadOnlyList<string> _startupPaths;
    private readonly bool _justUpdated;
    private readonly Dictionary<int, IReadOnlyList<string>> _remoteKeys = [];   // what each TV plays now
    private readonly Dictionary<int, IReadOnlyList<string>> _allKeys = [];      // every file on each TV, also those waiting
    private readonly Dictionary<int, ScheduleInfo> _schedules = [];
    private bool? _windowsSupported;   // null until the server has been asked; false = a Worker from before v3
    private bool _tempOn;
    private TempWindow? _tempPick;   // the days chosen for the files waiting to go up
    private readonly Dictionary<int, string> _counts = new() { [1] = "Đang tải…", [2] = "Đang tải…" };
    private TvScreen _tv = new(1);
    private CancellationTokenSource? _run;
    private int _loadVersion;
    private bool _busy;
    private string _remoteMessage = "";
    private bool _remoteFailed;
    private string? _lastResult;

    public MainWindow(AppSettings settings, IReadOnlyList<string> startupPaths, bool justUpdated = false)
    {
        _settings = settings;
        _startupPaths = startupPaths;
        _justUpdated = justUpdated;
        InitializeComponent();
        DataContext = this;
        Queue.CollectionChanged += (_, e) =>
        {
            if (e.NewItems is not null)
                foreach (QueueItem q in e.NewItems) q.PropertyChanged += (_, _) => QueueChanged();
            QueueChanged();
        };
    }

    public event PropertyChangedEventHandler? PropertyChanged;
    private void Raise([CallerMemberName] string? name = null) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));

    // ---------- bound state ----------

    public UpdateBanner Update { get; } = new();
    public ObservableCollection<RemoteItem> RemoteItems { get; } = [];
    public ObservableCollection<QueueItem> Queue { get; } = [];

    public string Tv1Count => _counts[1];
    public string Tv2Count => _counts[2];

    public string RemoteTitle => _remoteKeys.TryGetValue(_tv.Number, out var keys)
        ? $"Đang chiếu trên {_tv.Label} · {keys.Count}"
        : $"Đang chiếu trên {_tv.Label}";

    public string RemoteMessage => _remoteMessage;
    public bool ShowRemoteMessage => _remoteMessage.Length > 0;
    public bool RemoteFailed => _remoteFailed;

    /// <summary>The "Chiếu tạm thời" block shows only on a server that knows temporary pictures (Worker v3).</summary>
    public bool TempAvailable => _windowsSupported == true;
    public bool TempUnavailableNote => _windowsSupported == false;

    // like the queue, these blocks appear once files are waiting (an empty window keeps its old, roomier layout)
    public bool TempBlockVisible => TempAvailable && QueueHasItems;
    public bool TempNoteVisible => TempUnavailableNote && QueueHasItems;

    public string TempSummary => _tempPick is not { } w
        ? "Chưa chọn ngày. Bấm Đổi ngày…"
        : $"{w.DaysText} · {(w.Mode == TempMode.Replace ? "thay các ảnh đang chiếu" : "chiếu thêm vào vòng chiếu")} · {(w.Purge ? "tự xóa sau đó" : "giữ lại")}";

    public bool TempOn
    {
        get => _tempOn;
        set
        {
            if (_tempOn == value) return;
            _tempOn = value;
            if (!value) _tempPick = null;
            Raise();
            Raise(nameof(TempSummary));
            Raise(nameof(StartText));
        }
    }

    private void SetWindowsSupport(bool supported)
    {
        if (_windowsSupported == supported) return;
        _windowsSupported = supported;
        if (!supported) TempOn = false;
        Raise(nameof(TempAvailable));
        Raise(nameof(TempUnavailableNote));
        Raise(nameof(TempBlockVisible));
        Raise(nameof(TempNoteVisible));
    }

    public bool IsBusy => _busy;
    public bool IsIdle => !_busy;
    public bool CanSwitchTv => !_busy;

    private int WaitingCount => Queue.Count(q => q.State == QueueState.Waiting);
    public bool QueueEmpty => Queue.Count == 0;
    public bool QueueHasItems => Queue.Count > 0;
    public double DropZoneHeight => QueueEmpty ? 180 : 0;
    public bool HasFinished => !_busy && Queue.Any(q => q.State is QueueState.Done or QueueState.Failed);
    public bool CanStart => !_busy && WaitingCount > 0;
    public string StartText => WaitingCount > 0
        ? $"Đưa lên {_tv.Label} ({WaitingCount} file{(TempOn ? ", tạm thời" : "")})"
        : $"Đưa lên {_tv.Label}";

    public string Summary
    {
        get
        {
            if (_busy)
            {
                var running = Queue.FirstOrDefault(q => q.State == QueueState.Running);
                var left = WaitingCount;
                return running is null
                    ? $"Đang đưa lên {_tv.Label}…"
                    : $"Đang đưa lên {_tv.Label} · còn {left} file chờ sau file này";
            }
            if (WaitingCount > 0) return $"{WaitingCount} file chờ đưa lên {_tv.Label}";
            return _lastResult ?? (QueueEmpty ? "Chưa có file nào trong danh sách" : "");
        }
    }

    private void QueueChanged()
    {
        Raise(nameof(QueueEmpty));
        Raise(nameof(QueueHasItems));
        Raise(nameof(TempBlockVisible));
        Raise(nameof(TempNoteVisible));
        Raise(nameof(DropZoneHeight));
        Raise(nameof(HasFinished));
        Raise(nameof(CanStart));
        Raise(nameof(StartText));
        Raise(nameof(Summary));
    }

    private void SetBusy(bool busy)
    {
        _busy = busy;
        Raise(nameof(IsBusy));
        Raise(nameof(IsIdle));
        Raise(nameof(CanSwitchTv));
        QueueChanged();
    }

    private void SetRemoteMessage(string message, bool failed)
    {
        _remoteMessage = message;
        _remoteFailed = failed;
        Raise(nameof(RemoteMessage));
        Raise(nameof(ShowRemoteMessage));
        Raise(nameof(RemoteFailed));
    }

    private void SetCount(int tv, string text)
    {
        _counts[tv] = text;
        Raise(tv == 1 ? nameof(Tv1Count) : nameof(Tv2Count));
    }

    private static string CountText(int playing, int waiting = 0) => (playing, waiting) switch
    {
        (0, 0) => "Chưa có nội dung",
        (0, _) => $"Không chiếu gì · {waiting} chờ ngày",
        (_, 0) => $"{playing} nội dung",
        _ => $"{playing} nội dung · {waiting} chờ ngày",
    };

    /// <summary>
    /// What a TV plays now and every file it holds. A server with windows says both in one answer; an older one only
    /// has the list, and then nothing is hidden and windows cannot be used.
    /// </summary>
    private async Task<(IReadOnlyList<string> Playing, IReadOnlyList<string> All, ScheduleInfo? Info)> FetchTvAsync(TvScreen tv)
    {
        var client = _settings.CreateClient();
        var info = await client.ScheduleAsync(tv, CancellationToken.None);
        if (info is not null) return (info.PlayingAt(info.ServerNow), info.Files, info);
        var keys = await client.ListAsync(tv, CancellationToken.None);
        return (keys, keys, null);
    }

    private void RememberTv(TvScreen tv, IReadOnlyList<string> playing, IReadOnlyList<string> all, ScheduleInfo? info)
    {
        _remoteKeys[tv.Number] = playing;
        _allKeys[tv.Number] = all;
        if (info is null) _schedules.Remove(tv.Number); else _schedules[tv.Number] = info;
        SetWindowsSupport(info is not null);
        SetCount(tv.Number, CountText(playing.Count, all.Count - playing.Count));
    }

    // ---------- start / close ----------

    private async void Window_ContentRendered(object? sender, EventArgs e)
    {
        if (!_settings.IsComplete) OpenSettings(firstRun: true);
        if (_startupPaths.Count > 0) AddPaths(_startupPaths);
        if (VideoTools.Locate() is null)
            MessageBox.Show(this, "Không tìm thấy bộ nén video (thư mục ffmpeg cạnh phần mềm). Ảnh vẫn đưa lên được, nhưng video thì không. Hãy cài lại phần mềm.",
                "Signage Viên Ba", MessageBoxButton.OK, MessageBoxImage.Warning);
        await Task.WhenAll(LoadRemoteAsync(), LoadCountAsync(new TvScreen(2)), RefreshLiveAsync());
        var liveTimer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMinutes(1) };
        liveTimer.Tick += async (_, _) => await RefreshLiveAsync();
        liveTimer.Start();

        if (_justUpdated) Update.ShowUpdated(CurrentVersion);
        else await CheckForUpdateAsync();
        // The PC may keep the window open for days: look again every few hours.
        var timer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromHours(6) };
        timer.Tick += async (_, _) => { if (Update.State == UpdateBanner.Mode.Hidden) await CheckForUpdateAsync(); };
        timer.Start();
    }

    // ---------- updates ----------

    public static string CurrentVersion => typeof(App).Assembly.GetName().Version?.ToString(3) ?? "0.0.0";

    /// <summary>Looks for a newer release; returns a sentence for the Settings window and whether there is one.</summary>
    public async Task<UpdateCheck> CheckForUpdateAsync()
    {
        try
        {
            var info = await new Updater(AppSettings.Http, Updater.Feed).CheckAsync(CurrentVersion, CancellationToken.None);
            if (info is null) return new($"Bạn đang dùng bản mới nhất ({CurrentVersion}).", false);
            Update.ShowAvailable(info);
            return new(AvailableText(info.Version), true);
        }
        catch (UpdateException e)
        {
            return new(e.Message, false, Failed: true);
        }
    }

    public static string AvailableText(string version) => $"Có bản mới {version}.";

    private async void UpdatePrimary_Click(object sender, RoutedEventArgs e) => await StartUpdateAsync();

    /// <summary>Downloads the update the banner offers, then hands over to its installer (or checks again if none).</summary>
    private async Task StartUpdateAsync()
    {
        if (Update.Info is null)
        {
            Update.Hide();
            await CheckForUpdateAsync();
            return;
        }
        if (_busy)
        {
            MessageBox.Show(this, "Đang đưa file lên TV. Đợi xong rồi bấm Cập nhật ngay.", "Signage Viên Ba",
                MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        var info = Update.Info;
        Update.ShowDownloading(0);
        string installer;
        try
        {
            installer = await new Updater(AppSettings.Http, Updater.Feed).DownloadAsync(info, Updater.DownloadFolder,
                new Progress<double>(f => { if (Update.State == UpdateBanner.Mode.Downloading) Update.ShowDownloading(f); }),
                CancellationToken.None);
        }
        catch (UpdateException ex)
        {
            Update.ShowFailed(ex.Message);
            return;
        }

        try
        {
            // The installer waits for this window to close, installs silently, then opens the new version.
            Process.Start(new ProcessStartInfo(installer, "/VERYSILENT /SUPPRESSMSGBOXES /NORESTART /UPDATE=1") { UseShellExecute = true });
        }
        catch (Win32Exception ex)
        {
            Update.ShowFailed("Không chạy được bộ cài bản mới: " + ex.Message);
            return;
        }
        Application.Current.Shutdown();
    }

    private void UpdateSecondary_Click(object sender, RoutedEventArgs e)
    {
        if (Update.State == UpdateBanner.Mode.Available && Update.Info?.Page is { } page)
        {
            try { Process.Start(new ProcessStartInfo(page) { UseShellExecute = true }); }
            catch (Win32Exception) { }
            return;
        }
        Update.Hide();
    }

    // The user guide (docs\, user pages only) is built into HuongDan.html next to the exe by build.ps1.
    internal static string GuidePath =>
        Environment.GetEnvironmentVariable("SIGNAGE_GUIDE") is { Length: > 0 } custom
            ? custom
            : Path.Combine(AppContext.BaseDirectory, "HuongDan.html");

    private void Guide_Click(object sender, RoutedEventArgs e) => OpenGuide();

    private void Diagnose_Click(object sender, RoutedEventArgs e) => DiagnosticsWindow.Open(this, _settings, CheckForUpdateAsync);

    private void Window_PreviewKeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (e.Key != System.Windows.Input.Key.F1) return;
        e.Handled = true;
        OpenGuide();
    }

    private void OpenGuide()
    {
        var path = GuidePath;
        if (!File.Exists(path))
        {
            MessageBox.Show(this, "Không tìm thấy file hướng dẫn. Hãy cài lại phần mềm bằng bộ cài mới nhất.",
                "Signage Viên Ba", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        GuideWindow.Open(this, path);
    }

    private void Window_Closing(object? sender, CancelEventArgs e)
    {
        if (!_busy) return;
        var answer = MessageBox.Show(this, "Đang đưa file lên TV. Thoát bây giờ sẽ dừng giữa chừng.\n\nVẫn thoát?",
            "Signage Viên Ba", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No);
        if (answer != MessageBoxResult.Yes) { e.Cancel = true; return; }
        _run?.Cancel();
    }

    // ---------- TV list ----------

    private async void Tv_Checked(object sender, RoutedEventArgs e)
    {
        if (!IsLoaded) return;
        _tv = new TvScreen(int.Parse((string)((FrameworkElement)sender).Tag));
        _lastResult = null;
        Raise(nameof(RemoteTitle));
        RaiseLive();
        QueueChanged();
        await LoadRemoteAsync();
    }

    private async void Refresh_Click(object sender, RoutedEventArgs e) => await Task.WhenAll(LoadRemoteAsync(), RefreshLiveAsync());

    private async Task LoadRemoteAsync(bool quiet = false)
    {
        var tv = _tv;
        var version = ++_loadVersion;
        if (!quiet)
        {
            RemoteItems.Clear();
            SetRemoteMessage("Đang tải danh sách…", failed: false);
        }
        if (!_settings.IsComplete)
        {
            SetRemoteMessage("Chưa nhập mã API. Bấm Cài đặt ở góc trên bên phải để bắt đầu.", failed: false);
            SetCount(tv.Number, "Chưa cài đặt");
            return;
        }
        try
        {
            var (keys, all, info) = await FetchTvAsync(tv);
            if (version != _loadVersion) return;
            RememberTv(tv, keys, all, info);
            RemoteItems.Clear();
            // what plays now first, in play order and numbered; then what waits for its days or has ended
            var shown = keys.Concat(all.Where(k => !keys.Contains(k))).ToList();
            for (var i = 0; i < shown.Count; i++)
                RemoteItems.Add(new RemoteItem(i < keys.Count ? i + 1 : 0, shown[i], NameRules.DisplayName(tv, shown[i]),
                    info?.WindowOf(shown[i]), info?.ServerNow, canSchedule: info is not null));
            SetRemoteMessage(all.Count == 0 ? $"{tv.Label} chưa có nội dung nào.\nThêm ảnh hoặc video ở khung bên phải." : "", failed: false);
            Raise(nameof(RemoteTitle));
            MarkReplacements();
        }
        catch (SignageException ex)
        {
            if (version != _loadVersion) return;
            RemoteItems.Clear();
            SetRemoteMessage(ex.Message, failed: true);
            SetCount(tv.Number, "Không tải được");
        }
    }

    private async Task LoadCountAsync(TvScreen tv)
    {
        if (!_settings.IsComplete) { SetCount(tv.Number, "Chưa cài đặt"); return; }
        try
        {
            var (keys, all, info) = await FetchTvAsync(tv);
            RememberTv(tv, keys, all, info);
        }
        catch (SignageException)
        {
            SetCount(tv.Number, "Không tải được");
        }
    }

    /// <summary>Tells waiting files whether they will replace one already on the chosen TV.</summary>
    private void MarkReplacements()
    {
        // a file that waits for its days is replaced by a new upload under the same name just the same
        var keys = _allKeys.TryGetValue(_tv.Number, out var k) ? k : [];
        foreach (var q in Queue.Where(q => q.State == QueueState.Waiting))
            q.Replaces = keys.Contains(NameRules.KeyFor(_tv, q.TargetName), StringComparer.OrdinalIgnoreCase);
    }

    private void View_Click(object sender, RoutedEventArgs e)
    {
        if (((FrameworkElement)sender).DataContext is not RemoteItem item) return;
        try
        {
            ViewerWindow.Open(this, item.DisplayName, _settings.CreateClient().FileUri(item.Key));
        }
        catch (SignageException ex)
        {
            MessageBox.Show(this, ex.Message, "Signage Viên Ba", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    // ---------- is each TV playing? (heartbeats the slideshow page sends to the server, Worker v2) ----------

    private static readonly System.Windows.Media.Brush PlayingDot = Frozen(0x16, 0xA3, 0x4A);
    private static readonly System.Windows.Media.Brush SilentDot = Frozen(0xD9, 0x77, 0x06);
    private static readonly System.Windows.Media.Brush OffDot = Frozen(0x94, 0xA3, 0xB8);
    private LiveStatus? _live;

    private static System.Windows.Media.Brush Frozen(byte r, byte g, byte b)
    {
        var brush = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(r, g, b));
        brush.Freeze();
        return brush;
    }

    private LiveState LiveOf(TvScreen tv) => _live is null ? LiveState.Unknown : Live.StateOf(_live.For(tv), _live, DateTime.Now);

    public System.Windows.Media.Brush? Tv1LiveBrush => DotFor(new TvScreen(1));
    public System.Windows.Media.Brush? Tv2LiveBrush => DotFor(new TvScreen(2));
    public string? Tv1LiveTip => _live is null ? null : Live.ShortText(_live.For(new TvScreen(1)), _live, DateTime.Now);
    public string? Tv2LiveTip => _live is null ? null : Live.ShortText(_live.For(new TvScreen(2)), _live, DateTime.Now);

    private System.Windows.Media.Brush? DotFor(TvScreen tv) => LiveOf(tv) switch
    {
        LiveState.Playing => PlayingDot,
        LiveState.Silent => SilentDot,
        LiveState.Off => OffDot,
        _ => null,
    };

    /// <summary>Under "Đang chiếu trên TV …": whether that TV is playing, once the server reports it.</summary>
    public string RemoteSubtitle => _live is null
        ? "Thứ tự chiếu như danh sách dưới đây"
        : Live.ShortText(_live.For(_tv), _live, DateTime.Now);

    public System.Windows.Media.Brush RemoteSubtitleBrush => LiveOf(_tv) == LiveState.Silent
        ? SilentDot
        : (System.Windows.Media.Brush)FindResource("MutedBrush");

    private async Task RefreshLiveAsync()
    {
        try { _live = await _settings.CreateClient().StatusAsync(CancellationToken.None); }
        catch (SignageException) { _live = null; }   // offline or no server yet: show nothing rather than guess
        RaiseLive();
    }

    private void RaiseLive()
    {
        Raise(nameof(Tv1LiveBrush));
        Raise(nameof(Tv2LiveBrush));
        Raise(nameof(Tv1LiveTip));
        Raise(nameof(Tv2LiveTip));
        Raise(nameof(RemoteSubtitle));
        Raise(nameof(RemoteSubtitleBrush));
    }

    // ---------- TV links (the slideshow page each TV opens) ----------

    public string Tv1Link => TvLink(new TvScreen(1));
    public string Tv2Link => TvLink(new TvScreen(2));

    private string TvLink(TvScreen tv)
    {
#if DEBUG
        // Screenshots for docs\ are taken against a local test Worker but should show the real links.
        if (Environment.GetEnvironmentVariable("SIGNAGE_DOCS_LINK_BASE") is { Length: > 0 } shown)
            return new SignageClient(AppSettings.Http, shown, "").PageUri(tv).AbsoluteUri;
#endif
        try { return _settings.CreateClient().PageUri(tv).AbsoluteUri; }
        catch (SignageException) { return "Chưa có địa chỉ máy chủ, vào Cài đặt"; }
    }

    private static TvScreen TvOf(object sender) => new(int.Parse((string)((Button)sender).CommandParameter));

    private void CopyTvLink_Click(object sender, RoutedEventArgs e)
    {
        try { LinkCopy.Copy((Button)sender, _settings.CreateClient().PageUri(TvOf(sender)).AbsoluteUri); }
        catch (SignageException ex)
        {
            MessageBox.Show(this, ex.Message, "Signage Viên Ba", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private void ViewTv_Click(object sender, RoutedEventArgs e)
    {
        var tv = TvOf(sender);
        try { ViewerWindow.Open(this, $"{tv.Label} đang chiếu", _settings.CreateClient().PageUri(tv)); }
        catch (SignageException ex)
        {
            MessageBox.Show(this, ex.Message, "Signage Viên Ba", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    /// <summary>Hẹn giờ on a file that is already on the TV: pick its days, change them, or take them off.</summary>
    /// <summary>Asks for the days the waiting files should play. False (nothing changed) when the person cancels.</summary>
    private bool PickTempDays()
    {
        var now = _schedules.TryGetValue(_tv.Number, out var info) ? info.ServerNow : DateTimeOffset.Now;
        var dialog = ScheduleWindow.ForNewFiles(_tv.Label, WaitingCount, _tempPick, now);
        dialog.Owner = this;
        if (dialog.ShowDialog() != true || dialog.Window is not { } picked) return false;
        _tempPick = picked;
        Raise(nameof(TempSummary));
        return true;
    }

    private void TempCheck_Click(object sender, RoutedEventArgs e)
    {
        // ticked with no days yet: ask right away; cancelled means the box goes back to unticked
        if (TempOn && _tempPick is null && !PickTempDays()) TempOn = false;
    }

    private void TempPick_Click(object sender, RoutedEventArgs e) => PickTempDays();

    private async void Schedule_Click(object sender, RoutedEventArgs e)
    {
        if (((FrameworkElement)sender).DataContext is not RemoteItem item) return;
        var tv = _tv;
        if (!_schedules.TryGetValue(tv.Number, out var info)) return;
        var dialog = new ScheduleWindow(item.DisplayName, item.Window, info.ServerNow) { Owner = this };
        if (dialog.ShowDialog() != true) return;
        try
        {
            var client = _settings.CreateClient();
            if (dialog.Result == ScheduleWindow.Outcome.Removed)
            {
                await client.ClearWindowAsync(item.Key, CancellationToken.None);
            }
            else if (dialog.Window is { } window)
            {
                if (!info.HasAlwaysPlayingFile(except: item.Key) &&
                    MessageBox.Show(this, $"{tv.Label} chưa có ảnh thường nào (chiếu mọi ngày). Ngoài các ngày này, TV sẽ không chiếu gì.\n\nVẫn lưu?",
                        "Hẹn giờ", MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes)
                    return;
                await client.SetWindowAsync(item.Key, window, CancellationToken.None);
            }
        }
        catch (SignageException ex)
        {
            MessageBox.Show(this, ex.Message, "Không hẹn giờ được", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        if (tv == _tv) await LoadRemoteAsync(quiet: true);
        else await LoadCountAsync(tv);
    }

    private async void Delete_Click(object sender, RoutedEventArgs e)
    {
        if (((FrameworkElement)sender).DataContext is not RemoteItem item) return;
        var tv = _tv;
        var answer = MessageBox.Show(this, $"Xóa “{item.DisplayName}” khỏi {tv.Label}?\n\nTV sẽ không chiếu nội dung này nữa.",
            "Xóa khỏi TV", MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No);
        if (answer != MessageBoxResult.Yes) return;
        var button = (Button)sender;
        button.IsEnabled = false;
        try
        {
            await _settings.CreateClient().DeleteAsync(item.Key, CancellationToken.None);
        }
        catch (SignageException ex)
        {
            MessageBox.Show(this, ex.Message, "Không xóa được", MessageBoxButton.OK, MessageBoxImage.Warning);
            button.IsEnabled = true;
            return;
        }
        if (tv == _tv) await LoadRemoteAsync(quiet: true);
    }

    // ---------- adding files ----------

    private void PickFiles_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog
        {
            Title = "Chọn ảnh hoặc video",
            Multiselect = true,
            Filter = "Ảnh và video|*.jpg;*.jpeg;*.png;*.mp4;*.mov;*.m4v;*.avi;*.mkv;*.wmv;*.webm;*.mpg;*.mpeg;*.3gp;*.flv;*.ts;*.mts;*.m2ts|Tất cả file|*.*",
        };
        if (dialog.ShowDialog(this) == true) AddPaths(dialog.FileNames);
    }

    private void PickFolder_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFolderDialog { Title = "Chọn thư mục chứa ảnh, video", Multiselect = true };
        if (dialog.ShowDialog(this) == true) AddPaths(dialog.FolderNames);
    }

    public void AddPaths(IEnumerable<string> paths)
    {
        var list = paths.ToList();
        var files = MediaTypes.Expand(list).ToList();
        var added = 0;
        foreach (var file in files)
        {
            if (Queue.Any(q => q.State == QueueState.Waiting && string.Equals(q.SourcePath, file, StringComparison.OrdinalIgnoreCase)))
                continue;
            var taken = Queue.Where(q => q.State != QueueState.Failed).Select(q => q.TargetName).ToList();
            Queue.Add(new QueueItem(file, NameRules.Unique(Uploader.TargetName(file), taken)));
            added++;
        }
        if (added == 0 && list.Count > 0)
            MessageBox.Show(this, "Không tìm thấy ảnh hoặc video nào trong những gì bạn chọn.", "Signage Viên Ba",
                MessageBoxButton.OK, MessageBoxImage.Information);
        _lastResult = null;
        MarkReplacements();
        QueueChanged();
    }

    private void RemoveQueued_Click(object sender, RoutedEventArgs e)
    {
        if (((FrameworkElement)sender).DataContext is QueueItem item && item.CanRemove) Queue.Remove(item);
    }

    private void ClearFinished_Click(object sender, RoutedEventArgs e)
    {
        foreach (var q in Queue.Where(q => q.State is QueueState.Done or QueueState.Failed).ToList()) Queue.Remove(q);
        _lastResult = null;
        QueueChanged();
    }

    // ---------- drag and drop ----------

    private void Window_DragEnter(object sender, DragEventArgs e)
    {
        Window_DragOver(sender, e);
        if (e.Effects != DragDropEffects.None) HighlightDrop(true);
    }

    private void Window_DragOver(object sender, DragEventArgs e)
    {
        e.Effects = e.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.Copy : DragDropEffects.None;
        e.Handled = true;
    }

    private void Window_DragLeave(object sender, DragEventArgs e) => HighlightDrop(false);

    private void Window_Drop(object sender, DragEventArgs e)
    {
        HighlightDrop(false);
        if (e.Data.GetData(DataFormats.FileDrop) is string[] paths) AddPaths(paths);
        e.Handled = true;
    }

    private void HighlightDrop(bool on)
    {
        DropRect.Stroke = (System.Windows.Media.Brush)FindResource(on ? "AccentBrush" : "LineStrongBrush");
        DropRect.Fill = on ? (System.Windows.Media.Brush)FindResource("AccentSoftBrush")
                           : new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(0xFA, 0xFB, 0xFD));
        DropText.Text = on ? "Thả vào để thêm vào danh sách" : "Kéo thả ảnh, video hoặc cả thư mục vào đây";
    }

    // ---------- upload ----------

    private async void Start_Click(object sender, RoutedEventArgs e)
    {
        if (_busy) return;
        if (!_settings.IsComplete && !OpenSettings(firstRun: true)) return;

        var tv = _tv;
        TempWindow? window = null;
        if (TempOn && TempAvailable)
        {
            window = _tempPick;
            if (window is null)
            {
                MessageBox.Show(this, "Chọn ngày chiếu tạm thời (nút Đổi ngày…) hoặc bỏ dấu tick.", "Chiếu tạm thời", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }
            // outside these days the TV plays what is left: warn when that is nothing
            var batch = Queue.Where(q => q.State == QueueState.Waiting).Select(q => NameRules.KeyFor(tv, q.TargetName))
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
            var hasNormalFile = _schedules.TryGetValue(tv.Number, out var known) &&
                known.Files.Any(k => !known.Windows.ContainsKey(k) && !batch.Contains(k));
            if (!hasNormalFile &&
                MessageBox.Show(this, $"{tv.Label} chưa có ảnh thường nào (chiếu mọi ngày). Ngoài các ngày {window.DaysText}, TV sẽ không chiếu gì.\n\nVẫn đưa lên?",
                    "Chiếu tạm thời", MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes)
                return;
        }
        var uploader = new Uploader(VideoTools.Locate(), _settings.CreateClient());
        int ok = 0, failed = 0;
        _run = new CancellationTokenSource();
        _lastResult = null;
        SetBusy(true);
        var stopped = false;
        try
        {
            while (Queue.FirstOrDefault(q => q.State == QueueState.Waiting) is { } item)
            {
                item.Start();
                Raise(nameof(Summary));
                try
                {
                    await uploader.RunAsync(item.SourcePath, item.TargetName, tv, new Progress<JobProgress>(item.Report), _run.Token, window);
                    item.Succeed(window is null ? tv.Label : $"{tv.Label}, chiếu {window.DaysText}");
                    ok++;
                    if (tv == _tv) _ = LoadRemoteAsync(quiet: true);
                }
                catch (OperationCanceledException)
                {
                    item.ResetToWaiting("đã dừng");
                    stopped = true;
                    break;
                }
                catch (SignageException ex)
                {
                    item.Fail(ex.Message);
                    failed++;
                }
                catch (Exception ex)
                {
                    item.Fail("Lỗi không mong muốn: " + ex.Message);
                    App.Log(ex);
                    failed++;
                }
            }
        }
        finally
        {
            _run.Dispose();
            _run = null;
            _lastResult = (ok, failed, stopped) switch
            {
                (_, _, true) => $"Đã dừng. {ok} file đã lên {tv.Label}.",
                (0, > 0, _) => $"Không đưa lên được {failed} file. Xem lỗi ở từng dòng.",
                (_, > 0, _) => $"Xong: {ok} file đã lên {tv.Label}, {failed} file lỗi.",
                _ => $"Xong: {ok} file đã lên {tv.Label}. TV sẽ chiếu từ vòng sau.",
            };
            SetBusy(false);
            // the days were meant for this batch: the next files go up as usual unless they are ticked again
            if (WaitingCount == 0) TempOn = false;
        }
        if (tv == _tv) await LoadRemoteAsync(quiet: true);
        else await LoadCountAsync(tv);
    }

    private void Stop_Click(object sender, RoutedEventArgs e) => _run?.Cancel();

    // ---------- settings ----------

    private async void Settings_Click(object sender, RoutedEventArgs e)
    {
        if (OpenSettings(firstRun: false))
            await Task.WhenAll(LoadRemoteAsync(), LoadCountAsync(new TvScreen(_tv.Number == 1 ? 2 : 1)));
    }

    private bool OpenSettings(bool firstRun)
    {
        var pending = Update.State == UpdateBanner.Mode.Available ? Update.Info?.Version : null;
        var window = new SettingsWindow(_settings, firstRun, CheckForUpdateAsync, pending) { Owner = this };
        var saved = window.ShowDialog() == true;
        if (saved)
        {
            Raise(nameof(Tv1Link));
            Raise(nameof(Tv2Link));
        }
        // Cập nhật ngay in Settings: same as the banner's button, progress shows in the banner.
        if (window.UpdateRequested) _ = StartUpdateAsync();
        return saved;
    }
}
