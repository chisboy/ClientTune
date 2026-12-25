using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using ClientTune.App.Services;
using ClientTune.Core;
using ClientTune.Infrastructure;
using ClientTune.Infrastructure.Cli;

namespace ClientTune.App.ViewModels;

/// <summary>设置页「记录与排查」展示的一行本地日志；只读展示已脱换行的文本，不执行日志内容。</summary>
public sealed class LogRowViewModel
{
    public LogRowViewModel(OperationLogEntry entry)
    {
        TimeText = entry.Timestamp.ToString("MM-dd HH:mm:ss", CultureInfo.InvariantCulture);
        IsError = string.Equals(entry.Level, "ERROR", StringComparison.OrdinalIgnoreCase);
        LevelLabel = IsError ? "错误" : "信息";
        StageLabel = entry.Stage switch
        {
            "detect" => "目录识别", "scan" => "扫描", "execute" => "执行", "confirm" => "确认",
            "cancel" => "取消", "restore" => "还原", "quarantine" => "恢复中心", "settings" => "设置",
            "report" => "报告", "app" => "应用", "cli" => "命令行",
            "fullscreen-optimization" => "全屏优化", "lock-game-settings" => "设置锁定", "diagnostics" => "诊断",
            _ => entry.Stage,
        };
        Message = entry.Message;
        ItemText = entry.Item is "" or "-" ? string.Empty : "条目：" + entry.Item;
        CodeText = entry.Code is "" or "-" ? string.Empty : "错误码：" + entry.Code;
        HasMetadata = ItemText.Length > 0 || CodeText.Length > 0;
    }

    public string TimeText { get; }
    public bool IsError { get; }
    public string LevelLabel { get; }
    public string StageLabel { get; }
    public string Message { get; }
    public string ItemText { get; }
    public string CodeText { get; }
    public bool HasMetadata { get; }
}

/// <summary>设置页：保管位置、日志开关与本地记录视图。进入页面、保存和导出时自动刷新只读快照；「清除日志与记录缓存」仅删除本程序生成的日志与记录，保留设置和隔离备份。</summary>
public sealed class SettingsViewModel : ObservableObject
{
    private const int RecentRowsLimit = 24;
    private const int PreviewRowsLimit = 3;
    private readonly AppServices _s;
    private readonly IDialogService _dialogs;
    private readonly AppRecordCleaner _recordCleaner;
    private bool _loading = true;
    private string _lastRootText = string.Empty;
    private string _quarantineDirectory = string.Empty;
    private string _effectiveQuarantineText = string.Empty;
    private bool _loggingEnabled;
    private string _message = string.Empty;
    private string _logSummaryText = "正在读取本地记录…";
    private string _logLastText = string.Empty;
    private string _logTone = "neutral";
    private string _logEmptyText = string.Empty;
    private string _filterSummaryText = string.Empty;
    private bool _onlyProblems;
    private bool _diagnosticsExpanded;
    private OperationLogSnapshot _logSnapshot = new(AppPaths.LogFile, 0, 0, 0, 0, null, Array.Empty<OperationLogEntry>(), null);

    public RelayCommand SaveCommand { get; }
    public RelayCommand BrowseQuarantineCommand { get; }
    public RelayCommand OpenLogFolderCommand { get; }
    public RelayCommand ExportDiagnosticsCommand { get; }
    public RelayCommand ClearRecordsCommand { get; }
    public ObservableCollection<LogRowViewModel> RecentLogs { get; } = new();

    public SettingsViewModel(AppServices services, IDialogService dialogs)
    {
        _s = services;
        _dialogs = dialogs;
        SaveCommand = new RelayCommand(Save);
        BrowseQuarantineCommand = new RelayCommand(Browse);
        OpenLogFolderCommand = new RelayCommand(OpenLogFolder);
        ExportDiagnosticsCommand = new RelayCommand(ExportDiagnostics);
        ClearRecordsCommand = new RelayCommand(ClearRecords);
        _recordCleaner = new AppRecordCleaner(services.Log);
        Load();
    }

    /// <summary>当前整体概览文字，由主窗口提供，仅用于本机导出的诊断报告。</summary>
    public Func<string>? OverviewProvider { get; set; }

    public string LastRootText { get => _lastRootText; private set => SetField(ref _lastRootText, value); }
    public string QuarantineDirectory { get => _quarantineDirectory; set { if (SetField(ref _quarantineDirectory, value)) UpdateEffectivePreview(); } }
    public string EffectiveQuarantineText { get => _effectiveQuarantineText; private set => SetField(ref _effectiveQuarantineText, value); }
    public bool LoggingEnabled { get => _loggingEnabled; set => SetField(ref _loggingEnabled, value); }
    public string Message { get => _message; private set => SetField(ref _message, value); }
    public string AboutText => $"ClientTune v{ToolInfo.Version} · 英雄联盟客户端调优工具 · 支持 WeGame · 仅本地运行，不联网、不上传。";
    public string DataDirectory => _s.DataDirectory;
    public bool IsElevated => _s.Privilege.IsElevated;

    public string LogSummaryText { get => _logSummaryText; private set => SetField(ref _logSummaryText, value); }
    public string LogLastText { get => _logLastText; private set => SetField(ref _logLastText, value); }
    /// <summary>neutral / success / warning / danger，驱动记录卡片状态颜色。</summary>
    public string LogTone { get => _logTone; private set => SetField(ref _logTone, value); }
    public string LogEmptyText { get => _logEmptyText; private set => SetField(ref _logEmptyText, value); }
    public string FilterSummaryText { get => _filterSummaryText; private set => SetField(ref _filterSummaryText, value); }
    /// <summary>「记录与排查」默认折叠为摘要与最新动态，展开后显示完整管理区；展开状态仅保留在当前界面会话，不写入配置。</summary>
    public bool IsDiagnosticsExpanded
    {
        get => _diagnosticsExpanded;
        set { if (SetField(ref _diagnosticsExpanded, value)) OnPropertyChanged(nameof(DiagnosticsToggleText)); }
    }
    public string DiagnosticsToggleText => IsDiagnosticsExpanded ? "收起记录" : "展开记录";
    public bool HasRecentLogs => RecentLogs.Count > 0;
    public bool IsLogEmpty => RecentLogs.Count == 0;
    /// <summary>折叠态只展示最新几条动态，保持卡片有实质内容而不占满设置页。</summary>
    public IReadOnlyList<LogRowViewModel> RecentPreview => RecentLogs.Take(PreviewRowsLimit).ToList();
    public bool OnlyProblems
    {
        get => _onlyProblems;
        set { if (SetField(ref _onlyProblems, value)) ApplyLogFilter(); }
    }

    public void Load()
    {
        _loading = true;
        var s = _s.SettingsStore.Load();
        LastRootText = string.IsNullOrWhiteSpace(s.LastRootPath) ? "（尚未识别到安装目录）" : s.LastRootPath!;
        QuarantineDirectory = s.QuarantineDirectory ?? string.Empty;
        LoggingEnabled = s.LoggingEnabled;
        _loading = false;
        UpdateEffectivePreview();
        RefreshDiagnostics();
    }

    private void UpdateEffectivePreview()
    {
        try
        {
            var s = _s.SettingsStore.Load();
            s.QuarantineDirectory = string.IsNullOrWhiteSpace(QuarantineDirectory) ? null : QuarantineDirectory.Trim();
            string root = s.LastRootPath ?? string.Empty;
            EffectiveQuarantineText = string.IsNullOrWhiteSpace(root)
                ? "使用默认位置：ClientTune-Quarantine。程序目录不可写时改用本机应用数据目录。"
                : "当前生效位置：" + _s.Locator.ResolveForDisplay(root, s);
        }
        catch (Exception ex) when (ex is IOException or ArgumentException or UnauthorizedAccessException)
        {
            EffectiveQuarantineText = "当前设置无法解析：" + ex.Message;
        }
    }

    private void Browse()
    {
        string? picked = _dialogs.PickFolder(string.IsNullOrWhiteSpace(QuarantineDirectory) ? null : QuarantineDirectory, "选择保管位置（留空使用默认）");
        if (!string.IsNullOrEmpty(picked)) QuarantineDirectory = picked;
    }

    private void Save()
    {
        if (_loading) return;
        var s = _s.SettingsStore.Load();
        string? custom = string.IsNullOrWhiteSpace(QuarantineDirectory) ? null : QuarantineDirectory.Trim();
        if (custom != null)
        {
            try { custom = Path.GetFullPath(custom); }
            catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException) { Message = "未保存：保管位置不是有效路径。" + ex.Message; return; }
            if (custom.StartsWith(@"\\?\", StringComparison.Ordinal) || custom.StartsWith("\"", StringComparison.Ordinal) || custom.StartsWith(@"\\\\\.\", StringComparison.Ordinal))
            { Message = "未保存：请选择本机磁盘上的普通文件夹，不支持网络路径或设备路径。"; return; }
            if (custom.Length >= 3 && custom[1] == ':' && custom.EndsWith(":\\", StringComparison.Ordinal)) { Message = "未保存：请选择或新建专用文件夹，不要使用整个磁盘根目录。"; return; }
        }
        s.QuarantineDirectory = custom;
        s.LoggingEnabled = LoggingEnabled;
        try { _s.SettingsStore.Save(s); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Message = "保存失败，请检查文件夹权限后重试。" + ex.Message; return; }
        _s.Log.Enabled = LoggingEnabled;
        _s.Log.Info("settings", $"设置已保存：本地日志={(LoggingEnabled ? "开启" : "关闭")}；自定义保管位置={(custom != null ? "是" : "否")}");
        UpdateEffectivePreview();
        RefreshDiagnostics();
        Message = "已保存并生效。";
    }

    /// <summary>经确认后永久清除本程序生成的日志与记录缓存；清理本身不写日志，不触碰设置、隔离备份、自定义保管位置与游戏文件。</summary>
    private void ClearRecords()
    {
        const string title = "清除本机日志与缓存";
        const string confirmation = "将永久删除 ClientTune 在本机生成的：\n\n• 操作日志及上一份轮转日志\n• 本机导出的诊断报告\n• 最近一次清理的执行记录（last-report.json）\n• 旧版本遗留的操作历史（history.json）\n\n删除后无法恢复。需要排查时可重新导出诊断报告。\n\n不会删除：软件设置、恢复中心备份、自定义保管位置中的内容、游戏文件。\n\n确定清除？";
        if (!_dialogs.ConfirmPermanentDelete(title, confirmation)) return;
        try
        {
            AppRecordCleanupResult result = _recordCleaner.Clean(_s.DataDirectory, _s.LogFilePath, _s.DiagnosticsDirectory);
            if (result.HasFailures)
            {
                string details = string.Join("\n", result.Issues.Take(3).Select(i => "• " + i.Path + "（" + i.Message + "）"));
                if (result.Issues.Count > 3) details += "\n• 另有 " + (result.Issues.Count - 3) + " 项未删除";
                Message = (result.RemovedFiles > 0
                    ? $"已删除 {result.RemovedFiles} 个文件（{UiFormat.Size(result.RemovedBytes)}），但有 {result.Issues.Count} 项未删除，可能被其他程序占用。关闭占用程序后重试："
                    : $"无法清除日志与记录缓存，有 {result.Issues.Count} 项未删除，可能被其他程序占用。关闭占用程序后重试：") + "\n" + details;
            }
            else if (result.RemovedFiles > 0)
                Message = $"已清除 {result.RemovedFiles} 个文件，释放 {UiFormat.Size(result.RemovedBytes)}。设置、恢复中心和游戏文件未改动。";
            else
                Message = "没有可清除的日志或记录缓存；设置、恢复中心和游戏文件未改动。";
            RefreshDiagnostics();
            if (!result.HasFailures && OnlyProblems) OnlyProblems = false;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException or System.Security.SecurityException)
        {
            Message = "无法清除日志与记录缓存，请检查本机数据目录权限后重试。" + ex.Message;
            RefreshDiagnostics();
        }
    }

    /// <summary>重新读取本地日志（含上一份轮转文件），更新统计与最近记录；只读，不写文件。</summary>
    private void RefreshDiagnostics()
    {
        _logSnapshot = OperationLogDiagnostics.Read(_s.LogFilePath);
        if (!string.IsNullOrWhiteSpace(_logSnapshot.ReadError))
        {
            LogSummaryText = "无法读取本地记录：" + _logSnapshot.ReadError;
            LogTone = "danger"; LogLastText = string.Empty;
        }
        else if (!_logSnapshot.HasEntries)
        {
            LogSummaryText = LoggingEnabled ? "暂无记录" : "记录已暂停，暂无记录";
            LogTone = "neutral"; LogLastText = string.Empty;
        }
        else
        {
            LogSummaryText = $"共 {_logSnapshot.TotalEntries} 条 · 信息 {_logSnapshot.InfoCount} · 错误 {_logSnapshot.ErrorCount}";
            LogLastText = "最后记录：" + _logSnapshot.LastAt?.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture) + (LoggingEnabled ? "" : "（已暂停记录）");
            LogTone = _logSnapshot.ErrorCount > 0 ? "warning" : "success";
        }
        ApplyLogFilter();
    }

    private void ApplyLogFilter()
    {
        IEnumerable<OperationLogEntry> source = _logSnapshot.Recent;
        if (OnlyProblems) source = source.Where(e => string.Equals(e.Level, "ERROR", StringComparison.OrdinalIgnoreCase));
        var rows = source.Reverse().Take(RecentRowsLimit).ToList();
        RecentLogs.Clear();
        foreach (var e in rows) RecentLogs.Add(new LogRowViewModel(e));
        LogEmptyText = OnlyProblems ? "没有错误记录。" : "暂无记录。";
        FilterSummaryText = RecentLogs.Count == 0 ? string.Empty : (OnlyProblems ? $"错误 {RecentLogs.Count} 条" : $"最近 {RecentLogs.Count} 条");
        OnPropertyChanged(nameof(HasRecentLogs));
        OnPropertyChanged(nameof(IsLogEmpty));
        OnPropertyChanged(nameof(RecentPreview));
    }

    private void OpenLogFolder()
    {
        try
        {
            string dir = Path.GetDirectoryName(_s.LogFilePath)!;
            Directory.CreateDirectory(dir);
            string? file = File.Exists(_s.LogFilePath) ? _s.LogFilePath : (File.Exists(_s.LogFilePath + ".1") ? _s.LogFilePath + ".1" : null);
            string args = file != null ? "/select,\"" + file + "\"" : "\"" + dir + "\"";
            Process.Start(new ProcessStartInfo("explorer.exe", args) { UseShellExecute = true });
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            Message = "无法打开日志文件夹：" + ex.Message;
        }
    }

    private void ExportDiagnostics()
    {
        try
        {
            _s.Log.Info("diagnostics", "开始生成本地诊断报告");
            RefreshDiagnostics();
            var context = new DiagnosticReportContext(AppPaths.ProgramName, ToolInfo.Version, _s.Privilege.IsElevated, OverviewProvider?.Invoke(), _s.DataDirectory);
            string path = OperationLogDiagnostics.ExportReport(context, _logSnapshot, _s.DiagnosticsDirectory);
            Message = "诊断报告已导出：" + path;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            Message = "无法导出诊断报告，请检查本机数据目录的写入权限。" + ex.Message;
        }
    }
}
