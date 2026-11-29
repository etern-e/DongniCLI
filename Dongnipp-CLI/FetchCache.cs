using System.Text.Json;
using System.Text.Json.Serialization;

namespace Dongnipp.CLI;

/// <summary>
/// 题目缓存：每成功取到一道完整题目就落盘，后续运行只补缺失项，支持导出/导入备份。
/// 默认位置 ~/.config/dongnipp/cache/questions.json。
/// </summary>
internal static class FetchCache
{
    public const int Version = 1;

    private static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = false,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };

    private static string _dir = Path.Combine(SessionStore.DirectoryPath, "cache");

    private static readonly Dictionary<string, CacheEntry> Entries = new(StringComparer.Ordinal);
    private static bool _loaded;
    private static int _dirty;

    public static bool Enabled { get; set; } = true;

    public static string FilePath => Path.Combine(_dir, "questions.json");

    public static void Configure(string? directory)
    {
        if (!string.IsNullOrWhiteSpace(directory))
        {
            _dir = directory;
        }

        Entries.Clear();
        _loaded = false;
    }

    public static string Key(string examId, int courseId, string paperId, string number)
        => $"{examId}:{courseId}:{paperId}:{number}";

    public static bool TryGet(string key, out QuestionDetail detail)
    {
        EnsureLoaded();
        detail = new QuestionDetail();

        if (!Entries.TryGetValue(key, out CacheEntry? entry) || entry.Detail is null || !entry.Complete)
        {
            return false;
        }

        detail = entry.Detail;
        return !string.IsNullOrWhiteSpace(detail.StemHtml) || detail.SubQuestions.Count > 0;
    }

    /// <summary>题号对不上时按 questionId 兜底：同一份卷子里题号会因大题/小问重排而错位。</summary>
    /// <summary>同一段材料在缓存里可能被拆成“无选项”的残条，按题干文本挑选信息最全的一条。</summary>
    public static bool TryGetByStem(string examId, int courseId, string stemHtml, out QuestionDetail detail)
    {
        detail = new QuestionDetail();

        if (string.IsNullOrWhiteSpace(stemHtml))
        {
            return false;
        }

        EnsureLoaded();

        string target = System.Text.RegularExpressions.Regex.Replace(stemHtml, "<[^>]+>", string.Empty).Trim();
        CacheEntry? best = null;
        int bestScore = -1;

        foreach (CacheEntry entry in Entries.Values)
        {
            if (entry.Detail is null || !entry.Complete || entry.CourseId != courseId)
            {
                continue;
            }

            string candidate = System.Text.RegularExpressions.Regex.Replace(entry.Detail.StemHtml ?? string.Empty, "<[^>]+>", string.Empty).Trim();
            if (candidate.Length == 0 || candidate != target)
            {
                continue;
            }

            int score = entry.Detail.SubQuestions.Count * 10 + entry.Detail.SubQuestions.Sum(s => s.OptionsHtml.Count);
            if (score > bestScore)
            {
                best = entry;
                bestScore = score;
            }
        }

        if (best?.Detail is null)
        {
            return false;
        }

        detail = best.Detail;
        return true;
    }

    public static bool TryGetByQuestionId(string examId, int courseId, string questionId, out QuestionDetail detail)
    {
        detail = new QuestionDetail();

        if (string.IsNullOrWhiteSpace(questionId))
        {
            return false;
        }

        EnsureLoaded();

        CacheEntry? best = null;

        foreach (CacheEntry entry in Entries.Values)
        {
            if (entry.Detail is null || !entry.Complete || entry.CourseId != courseId ||
                !string.Equals(entry.QuestionId, questionId, StringComparison.Ordinal))
            {
                continue;
            }

            int score = entry.Detail.SubQuestions.Count * 10 + entry.Detail.SubQuestions.Sum(s => s.OptionsHtml.Count);
            int bestScore = best is null ? -1 : best.Detail!.SubQuestions.Count * 10 + best.Detail.SubQuestions.Sum(s => s.OptionsHtml.Count);
            if (score > bestScore)
            {
                best = entry;
            }
        }

        if (best?.Detail is null)
        {
            return false;
        }

        detail = best.Detail;
        return !string.IsNullOrWhiteSpace(detail.StemHtml) || detail.SubQuestions.Count > 0;
    }

    public static void Put(string key, string examId, int courseId, string paperId, string number,
        string questionId, QuestionDetail detail, string? examName = null, string? courseName = null)
    {
        if (!Enabled)
        {
            return;
        }

        EnsureLoaded();
        CacheEntry old = Entries.TryGetValue(key, out CacheEntry? existing) ? existing : new CacheEntry { Key = key };
        Entries[key] = new CacheEntry
        {
            Key = key,
            ExamId = examId,
            ExamName = string.IsNullOrWhiteSpace(examName) ? old.ExamName : examName,
            CourseId = courseId,
            CourseName = string.IsNullOrWhiteSpace(courseName) ? old.CourseName : courseName,
            PaperId = paperId,
            Number = number,
            QuestionId = questionId,
            FetchedAt = DateTimeOffset.Now.ToString("o"),
            Version = Version,
            Complete = true,
            Detail = detail
        };

        if (Interlocked.Increment(ref _dirty) % 5 == 0)
        {
            Save();
        }
    }

    public static void PutFailure(string key, string examId, int courseId, string paperId, string number,
        string questionId, string reason)
    {
        if (!Enabled)
        {
            return;
        }

        EnsureLoaded();
        CacheEntry entry = Entries.TryGetValue(key, out CacheEntry? old) ? old : new CacheEntry { Key = key };
        entry.ExamId = examId;
        entry.CourseId = courseId;
        entry.PaperId = paperId;
        entry.Number = number;
        entry.QuestionId = questionId;
        entry.Reason = reason;
        entry.FetchedAt = DateTimeOffset.Now.ToString("o");
        entry.Version = Version;
        if (entry.Detail is null)
        {
            entry.Complete = false;
        }

        Entries[key] = entry;
    }

    /// <summary>列出本地已有完整题目的考试，供联网失败时离线选择。</summary>
    public static List<CachedExamSummary> ListCachedExams()
    {
        EnsureLoaded();
        return Entries.Values
            .Where(e => e.Complete && e.Detail is not null)
            .GroupBy(e => e.ExamId, StringComparer.Ordinal)
            .Select(g => new CachedExamSummary
            {
                ExamId = g.Key,
                ExamName = g.Select(e => e.ExamName).FirstOrDefault(n => !string.IsNullOrWhiteSpace(n)) ?? g.Key,
                CourseNames = g.Where(e => !string.IsNullOrWhiteSpace(e.CourseName))
                    .Select(e => e.CourseName!)
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .ToList(),
                QuestionCount = g.Count()
            })
            .OrderBy(e => e.ExamName, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    /// <summary>从缓存重建错题行：缺少作答/得分数据，离线生成时仅保留题干、答案与解析。</summary>
    public static List<WrongRow> BuildOfflineRows(string examId)
    {
        EnsureLoaded();
        List<WrongRow> rows = [];

        foreach (CacheEntry entry in Entries.Values)
        {
            if (!entry.Complete || entry.Detail is null || entry.ExamId != examId)
            {
                continue;
            }

            rows.Add(new WrongRow
            {
                CourseId = entry.CourseId,
                Course = string.IsNullOrWhiteSpace(entry.CourseName) ? $"科目 {entry.CourseId}" : entry.CourseName,
                Number = entry.Number,
                StructureNumber = entry.Number,
                QuestionId = entry.QuestionId,
                PaperId = entry.PaperId,
                TypeName = string.Empty,
                MyAnswer = string.Empty,
                CorrectAnswer = entry.Detail.AnswerSummary,
                Score = 0,
                FullMark = 0,
                IsObjective = false,
                IsWrong = false,
                Stem = entry.Detail.StemText,
                Detail = entry.Detail
            });
        }

        return rows
            .OrderBy(r => r.CourseId)
            .ThenBy(r => r.Number, StringComparer.Ordinal)
            .ToList();
    }

    public static void Flush()
    {
        if (Enabled)
        {
            Save();
        }
    }

    public static CacheStatus Status(string? examId = null)
    {
        EnsureLoaded();
        IEnumerable<CacheEntry> items = Entries.Values;
        if (!string.IsNullOrWhiteSpace(examId))
        {
            items = items.Where(e => e.ExamId == examId);
        }

        List<CacheEntry> list = items.ToList();
        return new CacheStatus
        {
            Total = list.Count,
            Complete = list.Count(e => e.Complete),
            Failed = list.Count(e => !e.Complete),
            Bytes = File.Exists(FilePath) ? new FileInfo(FilePath).Length : 0,
            Path = FilePath,
            Failures = list.Where(e => !e.Complete && !string.IsNullOrWhiteSpace(e.Reason))
                .Select(e => $"{e.Number}：{e.Reason}")
                .Take(30)
                .ToList()
        };
    }

    public static void Clear()
    {
        Entries.Clear();
        _loaded = true;
        _dirty = 0;
        if (File.Exists(FilePath))
        {
            File.Delete(FilePath);
        }
    }

    public static string Export(string path)
    {
        EnsureLoaded();
        var payload = new CacheBackup
        {
            App = "Dongnipp",
            Version = Version,
            ExportedAt = DateTimeOffset.Now.ToString("o"),
            Entries = Entries.Values.OrderBy(e => e.Key, StringComparer.Ordinal).ToList()
        };

        File.WriteAllText(path, JsonSerializer.Serialize(payload, Json));
        return path;
    }

    /// <summary>导入备份：overwrite=true 时清空后覆盖，否则同名键以备份为准、其余保留。</summary>
    public static CacheStatus Import(string path, bool overwrite)
    {
        string text = File.ReadAllText(path);
        CacheBackup backup = JsonSerializer.Deserialize<CacheBackup>(text, Json)
            ?? throw new InvalidDataException("备份文件不是有效的 JSON。");

        if (backup.Entries is null || backup.Version != Version)
        {
            throw new InvalidDataException($"备份版本不匹配：文件为 {backup.Version}，当前为 {Version}。");
        }

        EnsureLoaded();
        if (overwrite)
        {
            Entries.Clear();
        }

        foreach (CacheEntry entry in backup.Entries)
        {
            if (!string.IsNullOrWhiteSpace(entry.Key))
            {
                Entries[entry.Key] = entry;
            }
        }

        Save();
        return Status();
    }

    /// <summary>旧版本在 Windows 上把缓存写到了用户目录下的 .config，新版本与会话文件同目录；首次启动自动迁移。</summary>
    private static void MigrateLegacyIfNeeded()
    {
        if (File.Exists(FilePath))
        {
            return;
        }

        string legacy = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
            ".config", "dongnipp", "cache", "questions.json");

        if (!File.Exists(legacy))
        {
            return;
        }

        Directory.CreateDirectory(_dir);
        File.Copy(legacy, FilePath, overwrite: false);
    }

    private static void EnsureLoaded()
    {
        if (_loaded)
        {
            return;
        }

        _loaded = true;
        Entries.Clear();

        MigrateLegacyIfNeeded();

        if (!File.Exists(FilePath))
        {
            return;
        }

        try
        {
            CacheBackup backup = JsonSerializer.Deserialize<CacheBackup>(File.ReadAllText(FilePath), Json)!;
            if (backup.Version == Version)
            {
                foreach (CacheEntry entry in backup.Entries ?? [])
                {
                    Entries[entry.Key] = entry;
                }
            }
        }
        catch
        {
            // 缓存损坏就当作空缓存，重新抓取即可。
            Entries.Clear();
        }
    }

    private static void Save()
    {
        try
        {
            Directory.CreateDirectory(_dir);
            string tmp = FilePath + ".tmp";
            var payload = new CacheBackup
            {
                App = "Dongnipp",
                Version = Version,
                ExportedAt = DateTimeOffset.Now.ToString("o"),
                Entries = Entries.Values.ToList()
            };

            File.WriteAllText(tmp, JsonSerializer.Serialize(payload, Json));
            File.Move(tmp, FilePath, true);
            Interlocked.Exchange(ref _dirty, 0);
        }
        catch (Exception ex)
        {
            Ui.Warn($"缓存写入失败：{ex.Message}");
        }
    }
}

internal sealed class CacheBackup
{
    public string App { get; set; } = "Dongnipp";
    public int Version { get; set; } = FetchCache.Version;
    public string ExportedAt { get; set; } = string.Empty;
    public List<CacheEntry>? Entries { get; set; } = [];
}

internal sealed class CachedExamSummary
{
    public string ExamId { get; set; } = string.Empty;
    public string ExamName { get; set; } = string.Empty;
    public List<string> CourseNames { get; set; } = [];
    public int QuestionCount { get; set; }
}

internal sealed class CacheEntry
{
    public string Key { get; set; } = string.Empty;
    public string ExamId { get; set; } = string.Empty;
    public string? ExamName { get; set; }
    public int CourseId { get; set; }
    public string? CourseName { get; set; }
    public string PaperId { get; set; } = string.Empty;
    public string Number { get; set; } = string.Empty;
    public string QuestionId { get; set; } = string.Empty;
    public int Version { get; set; } = FetchCache.Version;
    public string FetchedAt { get; set; } = string.Empty;
    public bool Complete { get; set; }
    public string? Reason { get; set; }
    public QuestionDetail? Detail { get; set; }
}

internal sealed class CacheStatus
{
    public int Total { get; set; }
    public int Complete { get; set; }
    public int Failed { get; set; }
    public long Bytes { get; set; }
    public string Path { get; set; } = string.Empty;
    public List<string> Failures { get; set; } = [];
}
