using System.Collections.ObjectModel;
using System.IO;
using ClientTune.App.Services;
using ClientTune.Core;

namespace ClientTune.App.ViewModels;

public sealed class QuarantineEntryViewModel : ObservableObject
{
    public QuarantineEntrySummary Entry { get; }
    public QuarantineSessionViewModel Session { get; }
    public QuarantineEntryViewModel(QuarantineEntrySummary entry, QuarantineSessionViewModel session) { Entry = entry; Session = session; }
    public string EntryId => Entry.EntryId;
    public string DisplayName => string.IsNullOrWhiteSpace(Entry.DisplayName) ? Entry.ItemId : Entry.DisplayName;
    public string ItemId => Entry.ItemId;
    public string OriginalPath => Entry.OriginalPath;
    public string SizeText => Entry.Kind == "directory" ? "空文件夹" : UiFormat.Size(Entry.Bytes);
    public string TierLabel => $"Tier {Entry.Tier}";
    public bool IsRestored => Entry.RestoredAt != null;
    public bool CanRestore => Entry.Restorable && !IsRestored;
    public string StatusText => Entry.RestoredAt != null ? $"已还原 · {Entry.RestoredAt.Value.ToLocalTime():yyyy-MM-dd HH:mm:ss}" : Entry.Restorable ? "已保管 · 可还原" : "已保管 · 不可还原";
    public string HashShort => Entry.Sha256.Length >= 12 ? Entry.Sha256[..12] + "…" : Entry.Sha256;
}

public sealed class QuarantineSessionViewModel : ObservableObject
{
    public QuarantineSessionSummary Summary { get; }
    public string StoreRoot { get; }
    public ObservableCollection<QuarantineEntryViewModel> Entries { get; } = new();

    public QuarantineSessionViewModel(QuarantineSessionSummary summary, string storeRoot)
    {
        Summary = summary;
        StoreRoot = storeRoot;
        foreach (var e in summary.Entries) Entries.Add(new QuarantineEntryViewModel(e, this));
    }

    public string SessionId => Summary.SessionId;
    public string Header => $"{Summary.CreatedAt.ToLocalTime():yyyy-MM-dd HH:mm:ss} · 共 {Entries.Count} 项 · {Entries.Count(e => e.CanRestore)} 项可还原 · 占用 {UiFormat.Size(Summary.PendingBytes)}";
    public string GameRoot => Summary.GameRoot;
    public string ErrorText => Summary.Error == null ? string.Empty : "无法读取此记录：" + Summary.Error;
    public bool HasError => Summary.Error != null;
    public bool HasPending => Entries.Any(e => e.CanRestore);
}

public sealed class QuarantineViewModel : ObservableObject
{
    private readonly AppServices _s;
    private readonly IDialogService _dialogs;
    private bool _isBusy;
    private string _statusText = string.Empty;
    private string _summaryText = "";
    private bool _isEmpty = true;

    public ObservableCollection<QuarantineSessionViewModel> Sessions { get; } = new();
    public AsyncRelayCommand RefreshCommand { get; }
    public AsyncRelayCommand<QuarantineSessionViewModel> RestoreSessionCommand { get; }
    public AsyncRelayCommand<QuarantineEntryViewModel> RestoreEntryCommand { get; }
    public AsyncRelayCommand ClearAllCommand { get; }

    public QuarantineViewModel(AppServices services, IDialogService dialogs)
    {
        _s = services;
        _dialogs = dialogs;
        RefreshCommand = new AsyncRelayCommand(RefreshAsync, () => !IsBusy);
        RestoreSessionCommand = new AsyncRelayCommand<QuarantineSessionViewModel>(RestoreSessionAsync, s => !IsBusy && s != null);
        RestoreEntryCommand = new AsyncRelayCommand<QuarantineEntryViewModel>(RestoreEntryAsync, e => !IsBusy && e != null);
        ClearAllCommand = new AsyncRelayCommand(ClearAllAsync, () => !IsBusy && Sessions.Any(s => s.Entries.Count > 0));
    }

    public bool IsBusy { get => _isBusy; private set => SetField(ref _isBusy, value); }
    public string StatusText { get => _statusText; private set => SetField(ref _statusText, value); }
    public string SummaryText { get => _summaryText; private set => SetField(ref _summaryText, value); }
    public bool IsEmpty { get => _isEmpty; private set => SetField(ref _isEmpty, value); }

    public async Task RefreshAsync()
    {
        if (IsBusy) return;
        IsBusy = true;
        try
        {
            var settings = _s.SettingsStore.Load();
            var roots = _s.Locator.EnumerateKnownRoots(settings, settings.LastRootPath);
            var listed = await Task.Run(() =>
            {
                var all = new List<(string Root, QuarantineSessionSummary Summary)>();
                foreach (var r in roots)
                {
                    try
                    {
                        var store = _s.CreateStore(r);
                        foreach (var s in store.ListSessions()) all.Add((r, s));
                    }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or QuarantineFormatException) { _s.Log.Error("quarantine", "读取隔离区失败：" + r + " · " + ex.Message); }
                }
                return all.OrderByDescending(x => x.Summary.CreatedAt).ToList();
            });
            Sessions.Clear();
            foreach (var (r, s) in listed) Sessions.Add(new QuarantineSessionViewModel(s, r));
            IsEmpty = Sessions.Count == 0;
            int pending = Sessions.Sum(s => s.Entries.Count(e => e.CanRestore));
            long bytes = Sessions.Sum(s => s.Summary.PendingBytes);
            var errs = Sessions.Count(s => s.HasError);
            SummaryText = IsEmpty ? "清理过的文件会保存在这里，可随时还原。" : $"已保管 {Sessions.Sum(s => s.Entries.Count)} 项，其中 {pending} 项可还原（约 {UiFormat.Size(bytes)}）。" + (errs > 0 ? $" 另有 {errs} 份记录无法读取。" : string.Empty);
            RefreshCommand.RaiseCanExecuteChanged();
        }
        finally { IsBusy = false; }
    }

    private RestoreOptions Options(RestoreConflictPolicy policy) => new() { ConflictPolicy = policy, RootValidator = r => _s.RootDetector.ValidateRoot(r).Passed || _s.WeGameRootDetector.ValidateRoot(r).Passed };

    private async Task<QuarantineRestoreReport> RunRestoreAsync(string storeRoot, string sessionId, string? entryId, RestoreConflictPolicy policy)
    {
        var store = _s.CreateStore(storeRoot);
        var opt = Options(policy);
        return await Task.Run(() => entryId == null ? store.Restore(sessionId, opt) : store.RestoreEntry(sessionId, entryId, opt));
    }

    private string Describe(QuarantineRestoreReport rep)
    {
        var parts = new List<string> { $"已还原 {rep.RestoredCount} 项" };
        foreach (var g in rep.Results.GroupBy(r => r.Outcome))
        {
            if (g.Key is RestoreOutcome.Restored or RestoreOutcome.RestoredToAlternate) continue;
            parts.Add($"{OutcomeText(g.Key)} {g.Count()} 项");
        }
        if (rep.Cancelled) parts.Add("已取消");
        var details = rep.Results.Where(r => r.Outcome is not (RestoreOutcome.Restored or RestoreOutcome.RestoredToAlternate or RestoreOutcome.AlreadyRestored))
            .Take(20).Select(r => $"{OutcomeText(r.Outcome)}：{r.OriginalPath}（{r.Message}）");
        var alt = rep.Results.Where(r => r.Outcome == RestoreOutcome.RestoredToAlternate).Select(r => $"原位置有同名内容，已另存到：{r.RestoredPath}");
        return string.Join("；", parts) + string.Concat(details.Concat(alt).Select(x => "\n" + x));
    }

    private static string OutcomeText(RestoreOutcome o) => o switch
    {
        RestoreOutcome.Restored => "已还原",
        RestoreOutcome.RestoredToAlternate => "已另存到备用位置",
        RestoreOutcome.SkippedConflict => "已跳过：原位置有同名内容",
        RestoreOutcome.RefusedTampered => "未还原：校验不一致，文件可能已损坏",
        RestoreOutcome.RefusedInvalid => "未还原：记录无效或位置超出范围",
        RestoreOutcome.RefusedMissing => "未还原：找不到保管的文件",
        RestoreOutcome.Failed => "还原失败",
        RestoreOutcome.Cancelled => "已取消",
        RestoreOutcome.AlreadyRestored => "此前已还原",
        _ => o.ToString(),
    };

    private async Task HandleReportAsync(string storeRoot, string sessionId, string? entryId, QuarantineRestoreReport rep)
    {
        if (rep.HasConflicts)
        {
            bool alt = _dialogs.AskAlternate("原位置已有同名内容", "原位置已有同名文件或文件夹，此项未放回，以免覆盖现有内容。\n\n要另存一份吗？会在同一文件夹内，在原名后加 .restored-时间戳。");
            if (alt)
            {
                var retry = await RunRestoreAsync(storeRoot, sessionId, entryId, RestoreConflictPolicy.AlternatePath);
                if (retry.RestoredCount > 0 || retry.HasFailures) rep = retry;
            }
        }
        StatusText = Describe(rep);
        _s.Log.Info("restore", $"还原会话 {sessionId}：{StatusText.Split('\n')[0]}");
        await RefreshAsync();
    }

    private async Task RestoreSessionAsync(QuarantineSessionViewModel? session)
    {
        if (session == null || IsBusy) return;
        IsBusy = true;
        StatusText = "正在校验并还原…";
        try
        {
            var rep = await RunRestoreAsync(session.StoreRoot, session.SessionId, null, RestoreConflictPolicy.Skip);
            IsBusy = false;
            await HandleReportAsync(session.StoreRoot, session.SessionId, null, rep);
        }
        catch (Exception ex) when (ex is QuarantineFormatException or QuarantineBusyException or IOException or UnauthorizedAccessException)
        {
            StatusText = "还原失败：" + ex.Message;
            _s.Log.Error("restore", "还原异常：" + ex.Message);
        }
        finally { IsBusy = false; }
    }

    private async Task RestoreEntryAsync(QuarantineEntryViewModel? entry)
    {
        if (entry == null || IsBusy) return;
        IsBusy = true;
        StatusText = "正在校验并还原…";
        try
        {
            var session = entry.Session;
            var rep = await RunRestoreAsync(session.StoreRoot, session.SessionId, entry.EntryId, RestoreConflictPolicy.Skip);
            IsBusy = false;
            await HandleReportAsync(session.StoreRoot, session.SessionId, entry.EntryId, rep);
        }
        catch (Exception ex) when (ex is QuarantineFormatException or QuarantineBusyException or IOException or UnauthorizedAccessException)
        {
            StatusText = "还原失败：" + ex.Message;
            _s.Log.Error("restore", "还原异常：" + ex.Message);
        }
        finally { IsBusy = false; }
    }

    private async Task ClearAllAsync()
    {
        if (IsBusy) return;
        int entries = Sessions.Sum(s => s.Entries.Count);
        long bytes = Sessions.Sum(s => s.Summary.PendingBytes);
        if (entries == 0) return;
        if (!_dialogs.ConfirmPermanentDelete("永久清空恢复中心", $"还有 {entries} 项未还原（约 {UiFormat.Size(bytes)}）。清空后将永久删除，无法找回或撤销。\n\n不会删除设置、历史记录或游戏文件。\n\n确定永久清空？")) return;
        IsBusy = true;
        try
        {
            long deleted = 0; long freed = 0; int count = 0;
            var roots = Sessions.Select(s => s.StoreRoot).Distinct().ToList();
            await Task.Run(() =>
            {
                foreach (var r in roots)
                {
                    try { var rep = _s.CreateStore(r).ClearAll(); deleted += rep.DeletedEntries; freed += rep.DeletedBytes; count += rep.DeletedSessions; }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or QuarantineBusyException or QuarantineFormatException or ArgumentException) { _s.Log.Error("quarantine", "清空失败：" + r + " · " + ex.Message); }
                }
            });
            StatusText = $"已清空恢复中心，共移除 {deleted} 项内容，释放 {UiFormat.Size(freed)} 空间。";
            _s.Log.Info("quarantine", StatusText);
            IsBusy = false;
            await RefreshAsync();
        }
        finally { IsBusy = false; }
    }
}

/// <summary>带参数的异步命令，用于隔离区逐项/逐会话操作。</summary>
public sealed class AsyncRelayCommand<T> : System.Windows.Input.ICommand where T : class
{
    private readonly Func<T?, Task> _execute;
    private readonly Func<T?, bool>? _canExecute;
    private bool _running;
    public AsyncRelayCommand(Func<T?, Task> execute, Func<T?, bool>? canExecute = null) { _execute = execute; _canExecute = canExecute; }
    public event EventHandler? CanExecuteChanged { add => System.Windows.Input.CommandManager.RequerySuggested += value; remove => System.Windows.Input.CommandManager.RequerySuggested -= value; }
    public bool CanExecute(object? parameter) => !_running && parameter is T t && (_canExecute?.Invoke(t) ?? true);
    public async void Execute(object? parameter)
    {
        if (!CanExecute(parameter) || parameter is not T t) return;
        _running = true; System.Windows.Input.CommandManager.InvalidateRequerySuggested();
        try { await _execute(t); } finally { _running = false; System.Windows.Input.CommandManager.InvalidateRequerySuggested(); }
    }
    public void RaiseCanExecuteChanged() => System.Windows.Input.CommandManager.InvalidateRequerySuggested();
}

