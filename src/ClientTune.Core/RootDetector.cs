namespace ClientTune.Core;

/// <summary>四重硬特征识别 + 多来源候选统一校验（INV-01）。仅通过四重硬特征校验的目录才会成为候选。</summary>
public sealed class RootDetector : IRootDetector
{
    public const string FeatureLeagueClient = @"LeagueClient\LeagueClient.exe";
    public const string FeatureGameExe = @"Game\League of Legends.exe";
    public const string FeatureFinalDir = @"Game\DATA\FINAL";
    public const string FeatureLauncherTcls = @"TCLS\client.exe";
    public const string FeatureLauncherRiot = @"Riot Client\Riot Client.exe";

    private readonly IPathPolicy _policy;
    private readonly IReadOnlyList<IRootCandidateSource> _sources;

    public RootDetector(IPathPolicy policy, IEnumerable<IRootCandidateSource> sources)
    {
        _policy = policy;
        _sources = sources.ToList();
    }

    public RootEvidence ValidateRoot(string candidate)
    {
        return ValidateCore(candidate, out _);
    }

    private RootEvidence ValidateCore(string candidate, out string? normalized)
    {
        normalized = null;
        var failures = new List<string>();
        string? norm = _policy.NormalizeRoot(candidate);
        if (norm == null)
        {
            failures.Add("路径形态无效：为空、UNC、盘符根、包含 .. 或设备路径");
            return new RootEvidence(false, false, false, false, failures.ToArray());
        }
        if (_policy.IsReparsePoint(norm))
        {
            failures.Add("根目录是重解析点（链接/junction），拒绝使用");
            return new RootEvidence(false, false, false, false, failures.ToArray());
        }
        if (!Directory.Exists(norm))
        {
            failures.Add("目录不存在");
            return new RootEvidence(false, false, false, false, failures.ToArray());
        }
        bool hasLc = File.Exists(Path.Combine(norm, "LeagueClient", "LeagueClient.exe"));
        bool hasGame = File.Exists(Path.Combine(norm, "Game", "League of Legends.exe"));
        bool hasFinal = Directory.Exists(Path.Combine(norm, "Game", "DATA", "FINAL"));
        bool hasTcls = File.Exists(Path.Combine(norm, "TCLS", "client.exe"));
        bool hasRiot = File.Exists(Path.Combine(norm, "Riot Client", "Riot Client.exe"));
        bool hasLauncher = hasTcls || hasRiot;
        if (!hasLc) failures.Add($"缺少特征：{FeatureLeagueClient}");
        if (!hasGame) failures.Add($"缺少特征：{FeatureGameExe}");
        if (!hasFinal) failures.Add($"缺少特征目录：{FeatureFinalDir}");
        if (!hasLauncher) failures.Add($"缺少启动入口：{FeatureLauncherTcls} 或 {FeatureLauncherRiot}");
        var evidence = new RootEvidence(hasLc, hasGame, hasFinal, hasLauncher, failures.ToArray())
        {
            LauncherEntryKind = hasTcls ? "TCLS" : hasRiot ? "Riot" : "",
            Platform = "lol",
        };
        if (evidence.Passed) normalized = norm;
        return evidence;
    }

    public DetectedRoot? TryResolve(string candidate, string source, out RootEvidence evidence)
    {
        string trimmed = (candidate ?? string.Empty).Trim().Trim('"').Trim();
        if (Path.HasExtension(trimmed) && File.Exists(trimmed)) trimmed = Path.GetDirectoryName(trimmed) ?? trimmed;
        evidence = ValidateCore(trimmed, out string? norm);
        if (evidence.Passed && norm != null) return new DetectedRoot(norm, evidence, source);

        // 误选子目录时自动上溯（最多 8 层），找到第一个通过四重校验的父目录。
        string? cur = null;
        var orig = _policy.NormalizeRoot(trimmed);
        if (orig != null)
        {
            try { cur = Path.GetDirectoryName(orig); } catch { cur = null; }
        }
        for (int depth = 0; depth < 8 && !string.IsNullOrEmpty(cur); depth++)
        {
            var parentEvidence = ValidateCore(cur, out string? parentNorm);
            if (parentEvidence.Passed && parentNorm != null)
            {
                evidence = parentEvidence;
                return new DetectedRoot(parentNorm, parentEvidence, source + "（子目录上溯）");
            }
            try { cur = Path.GetDirectoryName(cur); } catch { cur = null; }
        }
        return null;
    }

    public RootDetectionResult Detect()
    {
        var raw = new List<RootCandidate>();
        foreach (var src in _sources)
        {
            try { raw.AddRange(src.GetCandidates()); }
            catch (Exception) { /* 单个来源失败不影响其他来源 */ }
        }
        var found = new List<DetectedRoot>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var cand in raw)
        {
            if (string.IsNullOrWhiteSpace(cand.Path)) continue;
            var resolved = TryResolve(cand.Path, cand.Source, out _);
            if (resolved == null) continue;
            if (!seen.Add(resolved.Path)) continue;
            found.Add(resolved);
        }
        // 所有通过四重硬特征校验的目录同等有效：按路径稳定排列；存在多个不同目录时全部保留，由调用方交用户确认。
        var ordered = found.OrderBy(c => c.Path, StringComparer.OrdinalIgnoreCase).ToList();
        bool ambiguous = ordered.Count > 1;
        return new RootDetectionResult(ordered, ordered.Count > 0 ? ordered[0] : null, ambiguous);
    }
}
