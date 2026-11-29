using System.Collections.Concurrent;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.RegularExpressions;
using LCX.Dongnipp.SDK;

namespace Dongnipp.CLI;

/// <summary>
/// 错题清单：逐题比对「我的答案」与「标准答案」，并可按需抓取题干，导出可打印的错题本。
/// </summary>
internal static class WrongCommand
{
    public static async Task<int> RunAsync(OptionSet options)
    {
        string format = (options.Get("format") ?? InferFormat(options.Get("out")) ?? "table").ToLowerInvariant();

        if (format is not ("table" or "html" or "csv" or "docx"))
        {
            Ui.Error($"不支持的格式：{format}（可选 table、html、csv、docx）");
            return 2;
        }

        Session? session = SessionStore.Load();
        if (session is null)
        {
            Ui.Error("尚未登录。请先运行 Dongnipp.exe login");
            return 1;
        }

        DongnippSDK.DongniUser user = session.ToUser();
        Commands.Errors.Clear();

        DongnippSDK.DongniRole role;
        DongnippSDK.DongniExam exam;
        List<DongnippSDK.DongniCourse> courses;
        List<WrongRow> rows;
        bool offline = false;
        List<string> warnings = [];
        bool book = options.Has("book");
        bool showAll = options.Has("all") || book;

        try
        {
            DongnippSDK.DongniRole[] roles = await user.ListRole();
            if (roles.Length == 0)
            {
                throw new DongnippSDK.APIException("没有获取到角色。令牌可能已失效。");
            }

            role = Commands.PickRole(roles, options.Get("role") ?? session.SelectedRoleSort);

            DongnippSDK.DongniExam[] exams = await role.GetLatest();
            if (exams.Length == 0)
            {
                exams = await role.GetList();
            }

            if (exams.Length == 0)
            {
                throw new DongnippSDK.APIException("没有获取到考试记录。");
            }

            DongnippSDK.DongniExam? selected = Commands.SelectExam(exams, options.Get("exam"));
            if (selected is null)
            {
                throw new DongnippSDK.APIException("没有找到匹配的考试。");
            }

            exam = selected;
            courses = (await role.GetCoursesList()).ToList();
            string? courseSpec = options.Get("course");

            if (!string.IsNullOrWhiteSpace(courseSpec) && !courseSpec.Equals("all", StringComparison.OrdinalIgnoreCase))
            {
                List<string> specs = courseSpec
                    .Split([',', '，', '、'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                    .ToList();

                List<DongnippSDK.DongniCourse> picked = [];

                foreach (string spec in specs)
                {
                    IEnumerable<DongnippSDK.DongniCourse> matches = int.TryParse(spec, out int courseId)
                        ? courses.Where(c => c.CourseId == courseId)
                        : courses.Where(c => c.CourseName.Contains(spec, StringComparison.OrdinalIgnoreCase));

                    foreach (DongnippSDK.DongniCourse course in matches)
                    {
                        if (!picked.Any(c => c.CourseId == course.CourseId))
                        {
                            picked.Add(course);
                        }
                    }
                }

                if (picked.Count == 0)
                {
                    throw new DongnippSDK.APIException($"没有匹配的科目：{courseSpec}（可用：{string.Join('、', courses.Select(c => c.CourseName))}）");
                }

                courses = picked;
            }

            rows = [];
        }
        catch (Exception ex)
        {
            if (!OfflineMenu.TrySelectCachedExam(Commands.Explain(ex.Message), out CachedExamSummary? cached) || cached is null)
            {
                Ui.Error($"联网失败：{Commands.Explain(ex.Message)}");
                Commands.PrintErrors();
                return 1;
            }

            offline = true;
            role = new DongnippSDK.DongniRole(
                null!, session.SelectedRoleSort, "", "", "", "", session.UserId, "", "", "", session.NickName, "1");
            exam = new DongnippSDK.DongniExam(role, cached.ExamId, cached.ExamName, "", "", "");
            courses = [];
            rows = FetchCache.BuildOfflineRows(cached.ExamId);
            warnings.Add("离线模式：作答、得分与知识点接口不可用，以下内容仅复用本地缓存的题干、答案与解析。");
        }

        StudentApi api = new(user, role);

        if (!offline)
        {
            foreach (DongnippSDK.DongniCourse course in courses)
            {
                try
                {
                    List<QuestionItem> items = await api.GetQuestionAnalysisAsync(exam.ExamId, course.CourseId);
                    if (items.Count == 0) continue;

                    string paperId = items.FirstOrDefault(i => !string.IsNullOrEmpty(i.PaperId))?.PaperId ?? string.Empty;
                    Dictionary<string, string> answers = paperId.Length > 0
                        ? await api.GetStandardAnswersAsync(exam.ExamId, course.CourseId, paperId)
                        : [];

                    foreach (QuestionItem item in items)
                    {
                        string correct = answers.TryGetValue(item.Number, out string? answer) ? answer : string.Empty;
                        bool wrong = item.Score < item.FullMark;

                        if (item.IsObjective && correct.Length > 0)
                        {
                            wrong |= Normalize(item.MyAnswer) != Normalize(correct);
                        }

                        if (!showAll && !wrong) continue;

                        rows.Add(new WrongRow
                        {
                            CourseId = course.CourseId,
                            Course = course.CourseName,
                            Number = item.Number,
                            StructureNumber = item.StructureNumber,
                            QuestionId = item.QuestionId,
                            PaperId = paperId,
                            TypeName = item.TypeName,
                            MyAnswer = item.MyAnswer,
                            CorrectAnswer = correct,
                            Score = item.Score,
                            FullMark = item.FullMark,
                            IsObjective = item.IsObjective,
                            IsWrong = wrong
                        });
                    }
                }
                catch (Exception ex)
                {
                    warnings.Add($"{course.CourseName}：{Commands.Explain(ex.Message)}");
                }
            }
        }

        Dictionary<int, int> courseOrder = courses
            .Select((course, index) => (course.CourseId, index))
            .ToDictionary(pair => pair.CourseId, pair => pair.index);

        rows = rows
            .OrderBy(r => courseOrder.TryGetValue(r.CourseId, out int index) ? index : int.MaxValue)
            .ThenBy(NumberKey)
            .ToList();

        if (rows.Count == 0)
        {
            Ui.Info("没有查到错题：可能该考试尚未发布逐题数据，或所选科目全部正确。");
            foreach (string warning in warnings)
            {
                Ui.Warn(warning);
            }
            return 0;
        }

        List<WeakPoint> weakPoints = [];

        foreach (IGrouping<int, WrongRow> group in rows.GroupBy(r => r.CourseId))
        {
            if (offline) continue;

            string paperId = group.First().PaperId;
            if (string.IsNullOrEmpty(paperId)) continue;

            try
            {
                List<KnowledgePoint> points = await api.GetKnowledgeGraspAsync(exam.ExamId, group.Key, paperId);
                foreach (KnowledgePoint point in points)
                {
                    decimal grasp = point.Grasp > 1 ? point.Grasp / 100 : point.Grasp;
                    if (grasp > 0 && grasp < 0.6m)
                    {
                        weakPoints.Add(new WeakPoint { Course = group.First().Course, Name = point.Name, Grasp = grasp });
                    }
                }
            }
            catch (Exception ex)
            {
                warnings.Add($"{group.First().Course} 知识点：{Commands.Explain(ex.Message)}");
            }
        }

        if (!offline && (options.Has("detail") || format is "docx" or "html"))
        {
            int budget = options.GetInt("limit", 1, 1000) ?? int.MaxValue;
            // 习题集需要收录全部题目；错题本只抓错题的题干。
            List<WrongRow> targets = (book ? rows : rows.Where(r => r.IsWrong)).Take(budget).ToList();

            Ui.Detail($"正在抓取题干（共 {targets.Count} 题，串行限速 {FetchPacer.IntervalMs}ms，失败自动重试）…");

            using SemaphoreSlim gate = new(4);
            await Task.WhenAll(targets.Select(async row =>
            {
                await gate.WaitAsync();
                try
                {
                    QuestionDetail detail = await api.GetQuestionDetailAsync(exam.ExamId, row.CourseId, row.PaperId, new QuestionItem
                    {
                        Number = row.Number,
                        StructureNumber = row.StructureNumber,
                        QuestionId = row.QuestionId
                    }, exam.ExamName, row.Course);

                    await InlineDetailImagesAsync(detail);

                    row.Detail = detail;
                    row.Stem = detail.StemText;

                    if ((string.IsNullOrWhiteSpace(row.CorrectAnswer) || row.CorrectAnswer == "—") && !string.IsNullOrWhiteSpace(detail.AnswerSummary))
                    {
                        row.CorrectAnswer = detail.AnswerSummary;
                    }
                }
                catch (Exception ex)
                {
                    row.Stem = Commands.Explain(ex.Message).Contains("不存在")
                        ? "（该题为非选择题，平台未向学生开放原题，请翻阅试卷对照。）"
                        : "（题干获取失败：" + Commands.Explain(ex.Message) + "）";
                }
                finally
                {
                    gate.Release();
                }
            }));
        }

        int wrongCount = rows.Count(r => r.IsWrong);

        if (format == "table")
        {
            Console.WriteLine();
            Ui.Info($"{role.StudentName} / {role.SchoolName} {role.GradeName}{role.ClassName}");
            Ui.Info($"考试：{exam.ExamName}（{Commands.FormatTimestamp(exam.StartDate)}）");

            Ui.Table(
                ["科目", "题号", "题型", "我的答案", "正确答案", "得分/满分"],
                rows.Select(r => new[]
                {
                    r.Course,
                    DisplayNumber(r),
                    r.TypeName,
                    r.MyAnswer.Length == 0 && !r.IsObjective ? "见试卷" : DisplayAnswer(r.MyAnswer, 14),
                    DisplayAnswer(r.CorrectAnswer, 14),
                    $"{Trim(r.Score)}/{Trim(r.FullMark)}"
                }).ToList(),
                [false, true, false, false, false, true]);

            Ui.Success(showAll
                ? $"共 {rows.Count} 题，其中错题 {wrongCount} 道。"
                : $"共 {wrongCount} 道错题。");

            if (options.Has("detail"))
            {
                Console.WriteLine();
                foreach (WrongRow row in rows.Where(r => r.IsWrong))
                {
                    string explain = row.Detail?.SubQuestions.FirstOrDefault(s => s.Explain.Length > 0)?.Explain ?? string.Empty;
                    Ui.Detail($"{row.Course} 第 {DisplayNumber(row)} 题 · 答案 {DisplayAnswer(row.CorrectAnswer, 24)}");
                    if (!string.IsNullOrWhiteSpace(explain))
                    {
                        Ui.Detail($"    解析：{Excerpt(explain, 110)}");
                    }
                }
            }

            if (weakPoints.Count > 0)
            {
                Console.WriteLine();
                Ui.Info("薄弱知识点（掌握度低于 60%，优先复习）：");
                foreach (WeakPoint point in weakPoints.OrderBy(p => p.Grasp).Take(8))
                {
                    Ui.Detail($"{point.Course} · {point.Name}：{point.Grasp:P0}");
                }
            }

            foreach (string warning in warnings)
            {
                Ui.Warn(warning);
            }

            Ui.Detail("导出可打印错题本：Dongnipp.exe wrong --exam 1 --detail --out 错题本.html");
            return 0;
        }

        string path = Path.GetFullPath(
            options.Get("out") ?? $"错题本-{exam.ExamId}-{DateTime.Now:yyyyMMdd-HHmm}.{format}");

        try
        {
            string? directory = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(directory)) Directory.CreateDirectory(directory);

            if (format == "docx")
            {
                WordExporter.Export(rows, weakPoints, role, exam, path, wrongCount);
            }
            else
            {
                string content = format == "html"
                    ? ToHtml(rows, weakPoints, role, exam, wrongCount, book)
                    : ToCsv(rows);

                File.WriteAllText(path, content, new UTF8Encoding(format == "csv"));
            }

            Ui.Success($"已生成{(book ? "习题集" : "错题本")}（{format.ToUpperInvariant()}）：{path}");
            return 0;
        }
        catch (Exception ex)
        {
            Ui.Error($"写入文件失败：{ex.Message}");
            return 1;
        }
    }

    /// <summary>
    /// 平台返回的 questionNumber 是内部编码（如 1301），structureNumber 才是卷面题号（如 13(1)）。
    /// </summary>
    private static string DisplayNumber(WrongRow row) =>
        string.IsNullOrWhiteSpace(row.StructureNumber) ? row.Number : row.StructureNumber;
    private static string ScoreCell(WrongRow row)
    {
        decimal full = row.FullMark;
        decimal score = row.Score;
        double ratio = full > 0 ? Math.Clamp((double)(score / full), 0, 1) : 0;

        string bg;
        string border;
        string fore;

        if (full > 0 && score <= 0)
        {
            bg = "#8b1e1e";
            border = "#6d1212";
            fore = "#fff5f5";
        }
        else if (ratio >= 0.999)
        {
            bg = "#e7f8ed";
            border = "#34c759";
            fore = "#0d6b2c";
        }
        else
        {
            int hue = (int)Math.Round(140 * ratio);
            int light = 86 - (int)Math.Round(12 * (1 - ratio));
            bg = $"hsl({hue} 72% {light}%)";
            border = $"hsl({hue} 60% 42%)";
            fore = $"hsl({hue} 72% 22%)";
        }

        string number = Escape(DisplayNumber(row));
        string value = $"{Trim(score)}/{Trim(full)}";
        string title = $"{number} 题 · {value} 分";

        return $"<div class=\"ov-cell\" style=\"--bg:{bg};--bd:{border};--fg:{fore}\" title=\"{Escape(title)}\"><span class=\"n\">{number}</span><span class=\"v\">{value}</span></div>";
    }


    private static (int Parent, int Child) NumberKey(WrongRow row)
    {
        Match match = Regex.Match(DisplayNumber(row), @"^(\d+)(?:\((\d+)\))?");
        if (!match.Success) return (int.MaxValue, 0);

        int parent = int.Parse(match.Groups[1].Value);
        int child = match.Groups[2].Success ? int.Parse(match.Groups[2].Value) : 0;
        return (parent, child);
    }

    private static string? InferFormat(string? outPath)
    {
        if (string.IsNullOrWhiteSpace(outPath)) return null;

        string extension = Path.GetExtension(outPath).TrimStart('.').ToLowerInvariant();
        return extension switch
        {
            "html" or "htm" => "html",
            "csv" => "csv",
            "docx" => "docx",
            _ => null
        };
    }

    private static string Trim(decimal value) =>
        value == decimal.Truncate(value) ? value.ToString("0") : value.ToString("0.##");

    private static string DisplayAnswer(string value, int max)
    {
        if (string.IsNullOrWhiteSpace(value)) return "—";

        string text = Regex.Replace(value.Trim(), @"\s+", " ");
        return text.Length <= max ? text : text[..max] + "…";
    }

    private static string Normalize(string value)
    {
        if (string.IsNullOrWhiteSpace(value)) return string.Empty;

        char[] chars = value.Where(char.IsAsciiLetterOrDigit)
                            .Select(char.ToUpperInvariant)
                            .OrderBy(c => c)
                            .ToArray();
        return new string(chars);
    }

    private static string Excerpt(string text, int max)
    {
        string clean = Regex.Replace(text, @"\s+", " ").Trim();
        return clean.Length <= max ? clean : clean[..max] + "…";
    }

    private static string HtmlToText(string html)
    {
        if (string.IsNullOrWhiteSpace(html)) return string.Empty;

        string text = Regex.Replace(html, @"<br\s*/?>|</p>|</div>|</li>", "\n", RegexOptions.IgnoreCase);
        text = Regex.Replace(text, "<[^>]+>", string.Empty);
        text = WebUtility.HtmlDecode(text);
        text = Regex.Replace(text, @"[ \t\u00A0]+", " ");
        text = Regex.Replace(text, @"\n{3,}", "\n\n");
        return text.Trim();
    }

    private static string Escape(string text) => WebUtility.HtmlEncode(text);

    private static readonly HttpClient ImageHttp = new() { Timeout = TimeSpan.FromSeconds(20) };
    private static readonly ConcurrentDictionary<string, string?> ImageCache = new();

    internal static async Task InlineDetailImagesAsync(QuestionDetail detail)
    {
        detail.StemHtml = await InlineImagesAsync(detail.StemHtml);

        foreach (SubQuestion sub in detail.SubQuestions)
        {
            sub.DescHtml = await InlineImagesAsync(sub.DescHtml);
            sub.AnswerHtml = await InlineImagesAsync(sub.AnswerHtml);
            sub.ExplainHtml = await InlineImagesAsync(sub.ExplainHtml);

            for (int i = 0; i < sub.OptionsHtml.Count; i++)
            {
                sub.OptionsHtml[i] = await InlineImagesAsync(sub.OptionsHtml[i]);
            }
        }
    }

    /// <summary>
    /// 把题干里的图片下载下来，转成 data URI 内嵌，保证错题本单文件离线可用。
    /// </summary>
    private static async Task<string> InlineImagesAsync(string html)
    {
        if (string.IsNullOrWhiteSpace(html) || !html.Contains("<img", StringComparison.OrdinalIgnoreCase))
        {
            return html;
        }

        MatchCollection matches = Regex.Matches(html, @"<img\b[^>]*>", RegexOptions.IgnoreCase);
        StringBuilder builder = new();
        int cursor = 0;

        foreach (Match match in matches)
        {
            builder.Append(html, cursor, match.Index - cursor);
            cursor = match.Index + match.Length;

            Match source = Regex.Match(match.Value, @"(?:data-src|data-original|src)\s*=\s*[""']([^""']+)[""']", RegexOptions.IgnoreCase);
            if (!source.Success || string.IsNullOrWhiteSpace(source.Groups[1].Value) ||
                source.Groups[1].Value.StartsWith("data:", StringComparison.OrdinalIgnoreCase))
            {
                // 平台偶尔给出空 src 或懒加载占位：保留占位提示，并把文字保留下来，避免整段丢失。
                if (!match.Value.Contains("data:", StringComparison.OrdinalIgnoreCase))
                {
                    builder.Append("<span class=\"img-missing\">［图片未能加载：缺少地址］</span>");
                }
                else
                {
                    builder.Append(match.Value);
                }

                continue;
            }

            string url = AbsoluteImageUrl(source.Groups[1].Value);
            string? data = ImageCache.TryGetValue(url, out string? cached) ? cached : await DownloadImageAsync(url);

            if (data is null)
            {
                builder.Append("<span class=\"img-missing\">［图片未能加载］</span>");
            }
            else
            {
                ImageCache[url] = data;
                builder.Append($"<img src=\"{data}\" alt=\"题目配图\" loading=\"lazy\">");
            }
        }

        builder.Append(html, cursor, html.Length - cursor);
        return builder.ToString();
    }

    private static string AbsoluteImageUrl(string source)
    {
        if (source.StartsWith("//", StringComparison.Ordinal)) return "https:" + source;
        if (source.StartsWith("/", StringComparison.Ordinal)) return "https://cdn.dongni100.com" + source;
        return source;
    }

    private static async Task<string?> DownloadImageAsync(string url)
    {
        if (ImageCache.TryGetValue(url, out string? cached))
        {
            return cached;
        }

        string? data = null;

        for (int attempt = 0; attempt < 3 && data is null; attempt++)
        {
        try
        {
            using HttpResponseMessage response = await ImageHttp.GetAsync(url);
            if (response.IsSuccessStatusCode)
            {
                byte[] bytes = await response.Content.ReadAsByteArrayAsync();
                if (bytes.Length is > 0 and < 12_000_000)
                {
                    string mime = response.Content.Headers.ContentType?.MediaType ?? string.Empty;
                    if (bytes[0] == 0x89 && bytes.Length > 3 && bytes[1] == 0x50) mime = "image/png";
                    else if (bytes[0] == 0xFF && bytes[1] == 0xD8) mime = "image/jpeg";
                    else if (bytes[0] == 0x47 && bytes[1] == 0x49) mime = "image/gif";
                    if (mime.Length == 0 || mime == "application/octet-stream")
                    {
                        mime = Path.GetExtension(url).ToLowerInvariant() switch
                        {
                            ".jpg" or ".jpeg" => "image/jpeg",
                            ".gif" => "image/gif",
                            ".webp" => "image/webp",
                            _ => "image/png"
                        };
                    }

                    data = $"data:{mime};base64,{Convert.ToBase64String(bytes)}";
                }
            }
        }
        catch (Exception)
        {
            data = null;
        }

        if (data is null && attempt < 2)
        {
            await Task.Delay(400 * (attempt + 1));
        }
        }

        ImageCache[url] = data;
        return data;
    }

    private static void AppendDetail(StringBuilder builder, QuestionDetail detail)
    {
        if (!string.IsNullOrWhiteSpace(detail.StemHtml))
        {
            builder.AppendLine($"<div class=\"rich stem\">{Sanitize(detail.StemHtml)}</div>");
        }
        else if (detail.SubQuestions.Count == 0)
        {
            builder.AppendLine("<div class=\"rich stem missing\">（该题题干平台未向学生端开放，请翻阅原卷。）</div>");
        }

        string stemNorm = Dedup.NormalizeHtml(detail.StemHtml);
        HashSet<string> seenOptions = new(StringComparer.Ordinal);

        foreach (SubQuestion sub in detail.SubQuestions)
        {
            builder.AppendLine("<div class=\"sub\">");

            bool descRepeatsStem = stemNorm.Length > 0 &&
                Dedup.NormalizeHtml(sub.DescHtml) == stemNorm;

            if (!string.IsNullOrWhiteSpace(sub.DescHtml) && !descRepeatsStem)
            {
                builder.AppendLine($"<div class=\"rich sub-desc\"><span class=\"sub-no\">（{sub.Index}）</span>{Sanitize(sub.DescHtml)}</div>");
            }

            // 同一道大题内（七选五、完形等）每个小问都带整套相同选项，只展示一次。
            string optionSignature = Dedup.OptionSignature(sub);
            bool optionsRepeated = optionSignature.Length > 0 && !seenOptions.Add(optionSignature);

            if (!optionsRepeated && sub.OptionsHtml.Count > 0)
            {
                builder.AppendLine("<div class=\"options\">");
                foreach (string option in sub.OptionsHtml)
                {
                    builder.AppendLine($"<div class=\"rich option\">{Sanitize(option)}</div>");
                }
                builder.AppendLine("</div>");
            }

            string answerText = HtmlToText(sub.AnswerHtml).Trim();
            string explainHtml = Dedup.StripLeadingAnswerHtml(answerText, sub.ExplainHtml);
            string explainText = HtmlToText(explainHtml).Trim();
            bool duplicate = answerText.Length > 0 && explainText.Length > 0 &&
                Dedup.IsAnswerExplainDuplicate(answerText, explainText);

            if (duplicate)
            {
                builder.AppendLine($"<div class=\"key\"><span class=\"tag\">答案与解析</span><div class=\"rich\">{Sanitize(explainHtml)}</div></div>");
            }
            else
            {
                if (!string.IsNullOrWhiteSpace(sub.AnswerHtml))
                {
                    builder.AppendLine($"<div class=\"key\"><span class=\"tag\">答案</span><div class=\"rich\">{Sanitize(sub.AnswerHtml)}</div></div>");
                }

                if (!string.IsNullOrWhiteSpace(explainText))
                {
                    builder.AppendLine($"<div class=\"note\"><span class=\"tag\">解析</span><div class=\"rich\">{Sanitize(explainHtml)}</div></div>");
                }
            }

            builder.AppendLine("</div>");
        }
    }

    private static string ToCsv(List<WrongRow> rows)
    {
        StringBuilder builder = new();
        builder.AppendLine("科目,题号,题型,我的答案,正确答案,得分,满分");

        foreach (WrongRow row in rows)
        {
            builder.AppendLine(string.Join(',', new[]
            {
                Csv(row.Course), Csv(DisplayNumber(row)), Csv(row.TypeName),
                Csv(row.MyAnswer), Csv(row.CorrectAnswer), Trim(row.Score), Trim(row.FullMark)
            }));
        }

        return builder.ToString();

        static string Csv(string value) => $"\"{(value ?? string.Empty).Replace("\"", "\"\"")}\"";
    }

    private static string ToHtml(List<WrongRow> rows, List<WeakPoint> weakPoints, DongnippSDK.DongniRole role, DongnippSDK.DongniExam exam, int wrongCount, bool book = false)
    {
        StringBuilder builder = new();

        builder.AppendLine("<!doctype html><html lang=\"zh-CN\"><head><meta charset=\"utf-8\">");
        builder.AppendLine("<meta name=\"viewport\" content=\"width=device-width,initial-scale=1,viewport-fit=cover\">");
        builder.AppendLine("<meta name=\"color-scheme\" content=\"light\">");
        builder.AppendLine($"<title>错题本 · {Escape(exam.ExamName)}</title>");
        builder.AppendLine("<script>window.MathJax={tex:{inlineMath:[[\"\\\\(\",\"\\\\)\"]]},options:{skipHtmlTags:[\"script\",\"noscript\",\"style\",\"textarea\",\"pre\"]}};</script>");
        builder.AppendLine("<script defer src=\"https://fastly.jsdelivr.net/npm/mathjax@3/es5/tex-chtml.js\"></script>");
        builder.AppendLine("<style>");
        builder.AppendLine("""
:root{--bg:#f5f5f7;--card:#ffffff;--ink:#1d1d1f;--muted:#6e6e73;--faint:#86868b;--line:rgba(0,0,0,.08);--accent:#0071e3;--accent-soft:#e8f2ff;--bad:#d70015;--good:#1d7a3a;--radius:18px}
*{box-sizing:border-box}
html{scroll-behavior:smooth}
body{margin:0;background:var(--bg);color:var(--ink);font-family:-apple-system,BlinkMacSystemFont,"SF Pro Text","SF Pro Display","PingFang SC","Helvetica Neue","Microsoft YaHei",sans-serif;font-size:16px;line-height:1.72;-webkit-font-smoothing:antialiased;text-rendering:optimizeLegibility}
.progress{position:fixed;top:0;left:0;height:3px;width:0;background:var(--accent);z-index:80;transition:width .1s linear}
.shell{display:grid;grid-template-columns:minmax(0,1fr) 228px;gap:72px;max-width:1080px;margin:0 auto;padding:56px 32px 88px;align-items:start}
.content{grid-column:1;min-width:0;max-width:720px}
.rail{grid-column:2;position:sticky;top:28px;max-height:calc(100vh - 56px);overflow:auto;padding:4px 0 12px}
.rail-head{display:flex;align-items:center;gap:10px;margin-bottom:6px}
.dot{width:10px;height:10px;border-radius:50%;background:var(--accent);box-shadow:0 0 0 5px rgba(0,113,227,.12);flex:none}
.rail-head strong{display:block;font-size:15px;font-weight:600;letter-spacing:-.01em}
.rail-head small{display:block;color:var(--faint);font-size:11px;letter-spacing:.08em}
.rail-meta{color:var(--muted);font-size:12px;line-height:1.6;margin:10px 0 22px;padding-bottom:18px;border-bottom:1px solid var(--line)}
.rail-nav{display:flex;flex-direction:column;gap:2px}
.rail-nav a{display:flex;align-items:center;justify-content:space-between;gap:8px;padding:9px 12px;margin:0 -12px;border-radius:10px;color:var(--muted);text-decoration:none;font-size:13.5px;transition:background .18s,color .18s}
.rail-nav a:hover{background:rgba(0,0,0,.04);color:var(--ink)}
.rail-nav a.active{background:var(--accent-soft);color:var(--accent);font-weight:600}
.rail-nav a span{font-size:11.5px;color:var(--faint);font-variant-numeric:tabular-nums}
.rail-nav a.active span{color:var(--accent)}
.rail-foot{margin-top:26px;padding-top:18px;border-top:1px solid var(--line);color:var(--faint);font-size:11.5px;line-height:1.7}
.cover{padding:4px 0 34px;border-bottom:1px solid var(--line);scroll-margin-top:24px}
.eyebrow{color:var(--faint);font-size:12px;letter-spacing:.14em;font-weight:600}
.cover h1{font-size:40px;line-height:1.18;font-weight:600;letter-spacing:-.025em;margin:14px 0 10px}
.cover .subtitle{color:var(--muted);font-size:14px;margin:0}
.stats{display:grid;grid-template-columns:repeat(4,minmax(0,1fr));gap:14px;margin-top:28px}
.stat{background:var(--card);border:1px solid var(--line);border-radius:16px;padding:15px 16px 13px;box-shadow:0 1px 2px rgba(0,0,0,.03)}
.stat b{display:block;font-size:27px;line-height:1.15;font-weight:600;letter-spacing:-.02em;font-variant-numeric:tabular-nums}
.stat span{display:block;color:var(--muted);font-size:11.5px;margin-top:3px}
.overview{background:var(--card);border:1px solid var(--line);border-radius:var(--radius);padding:22px 24px 24px;margin:34px 0 8px;scroll-margin-top:24px;box-shadow:0 1px 2px rgba(0,0,0,.03)}
.ov-head{display:flex;align-items:center;justify-content:space-between;gap:14px;margin-bottom:16px;flex-wrap:wrap}
.ov-head h2{margin:0;font-size:17px;font-weight:600;letter-spacing:-.01em}
.ov-legend{display:flex;align-items:center;gap:10px;color:var(--muted);font-size:11px}
.ov-legend i{width:13px;height:13px;border-radius:4px;display:inline-block;margin-right:4px;vertical-align:-2px;border:1px solid rgba(0,0,0,.06)}
.ov-toggle{border:0;background:#f2f2f7;color:var(--accent);font:inherit;font-size:12px;font-weight:500;padding:5px 11px;border-radius:8px;cursor:pointer}
.overview.collapsed .ov-groups{display:none}
.ov-group{margin-top:14px}
.ov-group:first-child{margin-top:0}
.ov-group h3{font-size:13px;font-weight:500;color:var(--muted);margin:0 0 8px;display:flex;justify-content:space-between;gap:12px}
.ov-group h3 b{font-weight:600;color:var(--ink)}
.ov-grid{display:grid;grid-template-columns:repeat(auto-fill,minmax(38px,1fr));gap:6px}
.ov-cell{border:1px solid var(--bd);background:var(--bg);color:var(--fg);border-radius:8px;padding:5px 2px 4px;text-align:center;display:flex;flex-direction:column;justify-content:center;min-height:40px;line-height:1.18;font-variant-numeric:tabular-nums}
.ov-cell .n{font-size:11.5px;font-weight:600;letter-spacing:-.01em}
.ov-cell .v{font-size:9px;opacity:.9;margin-top:2px;white-space:nowrap}
.weak{background:var(--card);border:1px solid var(--line);border-radius:var(--radius);padding:22px 24px;margin:40px 0 44px;scroll-margin-top:24px;box-shadow:0 1px 2px rgba(0,0,0,.03)}
.weak h2{margin:0 0 14px;font-size:17px;font-weight:600;letter-spacing:-.01em}
.weak ul{margin:0;padding:0;list-style:none;display:grid;grid-template-columns:repeat(2,minmax(0,1fr));gap:8px 28px}
.weak li{font-size:13px;color:var(--muted);display:flex;justify-content:space-between;gap:12px;padding:6px 0;border-bottom:1px solid rgba(0,0,0,.04)}
.weak li b{font-weight:500;color:var(--ink);overflow:hidden;text-overflow:ellipsis;white-space:nowrap}
.weak li em{font-style:normal;color:var(--bad);font-variant-numeric:tabular-nums}
.course{margin:0 0 52px;scroll-margin-top:24px}
.course h2{font-size:26px;font-weight:600;letter-spacing:-.02em;margin:0 0 16px;display:flex;align-items:baseline;gap:10px}
.course h2 span{font-size:12.5px;color:var(--faint);font-weight:400;letter-spacing:0}
.q{background:var(--card);border:1px solid var(--line);border-radius:var(--radius);padding:22px 24px;margin:14px 0;box-shadow:0 1px 2px rgba(0,0,0,.03)}
.q-head{display:flex;align-items:center;gap:8px;margin-bottom:12px;flex-wrap:wrap}
.q-no{font-weight:600;font-size:13px;color:var(--accent);background:var(--accent-soft);border-radius:8px;padding:2px 9px;min-width:32px;text-align:center;font-variant-numeric:tabular-nums}
.q-type{font-size:11.5px;color:var(--muted);background:#f5f5f7;padding:2px 8px;border-radius:7px}
.q-score{margin-left:auto;font-size:13px;color:var(--bad);font-variant-numeric:tabular-nums}
.q-score i{font-style:normal;color:var(--faint)}
.q-ans{display:flex;flex-wrap:wrap;gap:8px;font-size:13px;margin-bottom:14px}
.q-ans span{padding:4px 10px;border-radius:9px}
.q-ans .mine{background:#fff1f0;color:var(--bad)}
.q-ans .right{background:#effaf1;color:var(--good)}
.q-ans b{font-weight:600}
.q-lines{display:flex;flex-direction:column;gap:5px;margin:0 0 14px;padding:10px 12px;background:#f7f7f8;border-radius:11px}
.q-lines div{display:flex;flex-wrap:wrap;align-items:baseline;gap:4px 12px;font-size:12.5px;color:var(--muted)}
.q-lines b{color:var(--ink);font-weight:600;font-size:13px}
.q-lines em{font-style:normal;color:var(--faint);font-variant-numeric:tabular-nums}
.q-lines span{color:var(--bad)}
.rich{font-size:15.5px;line-height:1.95;color:var(--ink)}
.rich p{margin:.45em 0;text-indent:2em}
.rich p:first-child{margin-top:0}
.rich img{max-width:100%;max-height:52mm;width:auto;height:auto;display:block;margin:12px auto;border-radius:10px}
.rich table{border-collapse:collapse;max-width:100%;font-size:14px;margin:10px 0;border-radius:10px;overflow:hidden}
.rich td,.rich th{border:1px solid var(--line);padding:6px 10px}
.stem{margin:4px 0 12px}
.sub{border-top:1px solid var(--line);padding-top:14px;margin-top:14px}
.sub-no{color:var(--faint);margin-right:4px}
.options{margin:8px 0 10px}
.option{margin:5px 0}
.option p{text-indent:0}
.key,.note{display:flex;gap:8px;align-items:flex-start;margin:9px 0;font-size:14px}
.tag{flex:none;font-size:11px;padding:2px 7px;border-radius:6px;margin-top:4px}
.key .tag{background:#effaf1;color:var(--good)}
.note .tag{background:#f2f2f7;color:#55555a}
.key .rich,.note .rich{flex:1;color:#3a3a3c}
.note .rich p{text-indent:0}
.notice{font-size:13px;color:var(--muted);background:#fafafa;border-radius:10px;padding:10px 14px;margin:8px 0}
.foot{color:var(--faint);font-size:12px;margin-top:56px;padding-top:20px;border-top:1px solid var(--line);display:flex;justify-content:space-between;gap:16px;flex-wrap:wrap}
.rail-toggle,.scrim{display:none}
@media(max-width:900px){
  .shell{display:block;padding:24px 15px 96px}
  .content{max-width:none}
  .cover h1{font-size:30px}
  .stats{grid-template-columns:repeat(2,minmax(0,1fr));gap:10px}
  .overview{padding:18px 16px}
  .ov-grid{grid-template-columns:repeat(auto-fill,minmax(40px,1fr));gap:6px}
  .weak ul{grid-template-columns:1fr}
  .rail{position:fixed;z-index:60;top:0;right:0;bottom:0;width:min(82vw,320px);max-height:none;margin:0;padding:26px 22px;background:rgba(255,255,255,.94);-webkit-backdrop-filter:saturate(180%) blur(20px);backdrop-filter:saturate(180%) blur(20px);box-shadow:-18px 0 50px rgba(0,0,0,.12);transform:translateX(102%);transition:transform .28s cubic-bezier(.32,.72,0,1);overflow:auto}
  .rail.open{transform:none}
  .rail-toggle{display:flex;position:fixed;right:16px;bottom:18px;z-index:70;align-items:center;gap:7px;border:0;border-radius:999px;background:rgba(29,29,31,.9);color:#fff;font-size:13px;padding:11px 17px;box-shadow:0 8px 24px rgba(0,0,0,.18);-webkit-backdrop-filter:blur(12px);backdrop-filter:blur(12px)}
  .scrim{position:fixed;inset:0;background:rgba(0,0,0,.25);z-index:55;opacity:0;pointer-events:none;transition:opacity .25s}
  .scrim.show{display:block;opacity:1;pointer-events:auto}
  .q{padding:18px 16px;border-radius:16px}
  .course h2{font-size:22px}
  .foot{display:block}
}
""");
        builder.AppendLine("""
/* ===== 亮暗主题（跟随系统，可手动切换） ===== */
:root{--chip:#f5f5f7;--ink-soft:#3a3a3c;--basket:rgba(255,255,255,.86)}
@media (prefers-color-scheme: dark){
  html:not([data-theme="light"]){
    --bg:#000;--card:#1c1c1e;--ink:#f5f5f7;--muted:#a1a1a6;--faint:#8e8e93;
    --line:rgba(255,255,255,.14);--accent:#0a84ff;--accent-soft:#0b2a4a;
    --bad:#ff453a;--good:#32d74b;--chip:#2c2c2e;--ink-soft:#d1d1d6;--basket:rgba(28,28,30,.88);
  }
}
html[data-theme="dark"]{
  --bg:#000;--card:#1c1c1e;--ink:#f5f5f7;--muted:#a1a1a6;--faint:#8e8e93;
  --line:rgba(255,255,255,.14);--accent:#0a84ff;--accent-soft:#0b2a4a;
  --bad:#ff453a;--good:#32d74b;--chip:#2c2c2e;--ink-soft:#d1d1d6;--basket:rgba(28,28,30,.88);
}
html:not([data-theme="light"]) .q-type,html[data-theme="dark"] .q-type{background:var(--chip)}
html:not([data-theme="light"]) .q-lines,html[data-theme="dark"] .q-lines{background:var(--chip)}
html:not([data-theme="light"]) .notice,html[data-theme="dark"] .notice{background:var(--chip)}
html:not([data-theme="light"]) .note .tag,html[data-theme="dark"] .note .tag{background:var(--chip);color:var(--ink-soft)}
html:not([data-theme="light"]) .key .rich,html[data-theme="dark"] .key .rich,
html:not([data-theme="light"]) .note .rich,html[data-theme="dark"] .note .rich{color:var(--ink-soft)}
@media (max-width:900px){
  html:not([data-theme="light"]) .rail,html[data-theme="dark"] .rail{background:rgba(28,28,30,.94);box-shadow:-18px 0 50px rgba(0,0,0,.5)}
}
.theme-toggle{border:1px solid var(--line);background:transparent;color:var(--muted);border-radius:999px;font-size:12px;padding:5px 12px;margin-top:10px;cursor:pointer;font-family:inherit}
.theme-toggle:hover{color:var(--ink);border-color:var(--accent)}

/* ===== 习题集 ===== */
.q-flag{font-size:11px;font-weight:600;color:#fff;background:var(--bad);border-radius:6px;padding:1px 7px;line-height:1.6}
.toolbar{position:sticky;top:0;z-index:40;display:flex;flex-wrap:wrap;align-items:center;gap:10px;margin:0 0 18px;padding:10px 12px;border-radius:14px;border:1px solid var(--line);background:var(--basket);-webkit-backdrop-filter:blur(14px);backdrop-filter:blur(14px)}
.toolbar input[type=search]{flex:1 1 200px;min-width:0;border:1px solid var(--line);background:var(--card);color:var(--ink);border-radius:10px;padding:8px 12px;font-size:14px;font-family:inherit;outline:none}
.toolbar input[type=search]:focus{border-color:var(--accent)}
.tool-toggle{display:inline-flex;align-items:center;gap:6px;font-size:13px;color:var(--muted);cursor:pointer}
.tool-toggle input{appearance:none;width:16px;height:16px;border:1.5px solid var(--line);border-radius:5px;background:var(--card);position:relative;cursor:pointer}
.tool-toggle input:checked{background:var(--bad);border-color:var(--bad)}
.tool-toggle input:checked::after{content:"";position:absolute;left:4px;top:1px;width:4px;height:9px;border:2px solid #fff;border-top:0;border-left:0;transform:rotate(42deg)}
.tool-count{font-size:12px;color:var(--faint);font-variant-numeric:tabular-nums}
@media print{
  @page{size:A4;margin:16mm 14mm}
  html,body{background:#fff!important}
  .progress,.rail,.rail-toggle,.scrim,.basket,.toolbar,.q-pick,.theme-toggle{display:none!important}
  .shell{display:block;padding:0;gap:0}
  .content{max-width:none}
  .cover{page-break-after:always}
  .q{border:0;box-shadow:none;padding:2mm 0;margin:0 0 4mm;border-radius:0;page-break-inside:avoid}
  body,.rich{font-family:serif}
  .rich img{max-height:46mm;width:auto}
  .options.o4{display:grid;grid-template-columns:repeat(4,1fr);gap:0 4mm}
  .options.o4 .option{margin:0}
  .ov-toggle{display:none}
}

/* ===== 试题篮 ===== */
.q{position:relative}
.q-head{padding-right:30px}
.q-pick{position:absolute;top:14px;right:16px;display:inline-flex;align-items:center;cursor:pointer;z-index:2}
.q-pick input,.course-pick input,.rail-check{appearance:none;width:18px;height:18px;border:1.5px solid var(--line);border-radius:6px;background:var(--card);cursor:pointer;margin:0;position:relative;transition:.16s}
.q-pick input:checked,.course-pick input:checked,.rail-check:checked{background:var(--accent);border-color:var(--accent)}
.q-pick input:checked::after,.course-pick input:checked::after,.rail-check:checked::after{content:"";position:absolute;left:5px;top:1px;width:5px;height:10px;border:2px solid #fff;border-top:0;border-left:0;transform:rotate(42deg)}
.q-pick input:focus-visible,.course-pick input:focus-visible,.rail-check:focus-visible{outline:2px solid var(--accent);outline-offset:2px}
.q.selected{box-shadow:0 0 0 2px var(--accent) inset,0 1px 2px rgba(0,0,0,.03)}
.course h2{position:relative}
.course-pick{display:inline-flex;align-items:center;gap:6px;font-size:12px;color:var(--faint);font-weight:400;margin-left:auto;cursor:pointer;letter-spacing:0}
.rail-nav a{position:relative}
.rail-nav a .rail-name{margin-right:auto;color:inherit;font-size:13.5px}
.rail-check{width:15px;height:15px;margin-right:6px;vertical-align:-3px;flex:none}
.basket{position:fixed;left:50%;bottom:20px;transform:translateX(-50%);z-index:75;display:flex;align-items:center;gap:10px;padding:10px 14px;border-radius:16px;border:1px solid var(--line);background:var(--basket);-webkit-backdrop-filter:saturate(180%) blur(18px);backdrop-filter:saturate(180%) blur(18px);box-shadow:0 10px 34px rgba(0,0,0,.16);font-size:13px;color:var(--ink)}
.basket[hidden]{display:none}
.a4dlg{position:fixed;inset:0;z-index:90;display:flex;align-items:center;justify-content:center;background:rgba(0,0,0,.35)}
.a4dlg[hidden]{display:none}
.a4dlg-card{width:min(340px,86vw);background:var(--card);color:var(--ink);border-radius:18px;padding:18px 20px;box-shadow:0 20px 60px rgba(0,0,0,.28);font-family:-apple-system,"PingFang SC",sans-serif}
.a4dlg-card h3{margin:0 0 12px;font-size:16px}
.a4dlg-row{display:flex;align-items:center;justify-content:space-between;gap:12px;margin:0 0 12px;font-size:13px;color:var(--muted)}
.a4dlg-row select{font:inherit;padding:6px 8px;border-radius:9px;border:1px solid var(--line);background:var(--chip);color:var(--ink)}
.a4dlg-actions{display:flex;justify-content:flex-end;gap:10px;margin-top:6px}
.basket b{font-variant-numeric:tabular-nums;color:var(--accent)}
.basket button{border:0;border-radius:10px;font-size:13px;padding:7px 13px;cursor:pointer;font-family:inherit}
.basket .b-primary{background:var(--accent);color:#fff;font-weight:600}
.basket .b-ghost{background:transparent;color:var(--muted);border:1px solid var(--line)}
@media (max-width:900px){
  .basket{left:12px;right:12px;bottom:14px;transform:none;justify-content:space-between;gap:8px}
  .basket button{padding:8px 10px}
  .basket .b-label{font-size:12px}
}
""");
        builder.AppendLine("</style></head><body>");
        builder.AppendLine("<div class=\"progress\" id=\"progress\"></div>");
        builder.AppendLine("<div class=\"shell\">");
        builder.AppendLine("<main class=\"content\">");

        builder.AppendLine("<header class=\"cover\" id=\"top\">");
        builder.AppendLine($"<div class=\"eyebrow\">{(book ? "QUESTION BANK · 习题集" : "WRONG ANSWERS · 错题本")} · {DateTime.Now:yyyy.MM.dd}</div>");
        builder.AppendLine($"<h1>{Escape(exam.ExamName)}</h1>");
        builder.AppendLine($"<p class=\"subtitle\">{Escape(role.StudentName)} · {Escape(role.SchoolName)} · {Escape(role.GradeName)}{Escape(role.ClassName)}</p>");
        builder.AppendLine("<div class=\"stats\">");
        builder.AppendLine(book
            ? $"<div class=\"stat\"><b>{rows.Count}</b><span>道题目</span></div>"
            : $"<div class=\"stat\"><b>{wrongCount}</b><span>道错题</span></div>");
        builder.AppendLine($"<div class=\"stat\"><b>{rows.Select(r => r.Course).Distinct().Count()}</b><span>个科目</span></div>");
        builder.AppendLine($"<div class=\"stat\"><b>{weakPoints.Count}</b><span>个薄弱知识点</span></div>");
        builder.AppendLine($"<div class=\"stat\"><b>{Escape(Commands.FormatTimestamp(exam.StartDate).Split(' ')[0])}</b><span>考试日期</span></div>");
        builder.AppendLine("</div></header>");

        List<IGrouping<string, WrongRow>> groups = rows.GroupBy(r => r.Course).ToList();

        if (rows.Count > 0)
        {
            builder.AppendLine("<section class=\"overview\" id=\"overview\">");
            builder.AppendLine("<div class=\"ov-head\"><h2>作答概览</h2>");
            builder.AppendLine("<div class=\"ov-legend\"><span><i style=\"background:#e7f8ed;border-color:#34c759\"></i>满分</span><span><i style=\"background:#f2c14e;border-color:#d99b1f\"></i>有失分</span><span><i style=\"background:#8b1e1e;border-color:#6d1212\"></i>零分</span><button class=\"ov-toggle\" id=\"ovToggle\" type=\"button\">收起</button></div></div>");
            builder.AppendLine("<div class=\"ov-groups\">");
            foreach (IGrouping<string, WrongRow> group in groups)
            {
                decimal groupScore = group.Sum(r => r.Score);
                decimal groupFull = group.Sum(r => r.FullMark);
                builder.AppendLine("<div class=\"ov-group\">");
                builder.AppendLine($"<h3><span><b>{Escape(group.Key)}</b> · {group.Count()} 题</span><span>{Trim(groupScore)} / {Trim(groupFull)}</span></h3>");
                builder.AppendLine("<div class=\"ov-grid\">");
                foreach (WrongRow row in group)
                {
                    builder.AppendLine(ScoreCell(row));
                }
                builder.AppendLine("</div></div>");
            }
            builder.AppendLine("</div></section>");
        }

        if (weakPoints.Count > 0)
        {
            builder.AppendLine("<section class=\"weak\" id=\"weak\"><h2>优先复习 · 薄弱知识点</h2><ul>");
            foreach (WeakPoint point in weakPoints.OrderBy(p => p.Grasp).Take(12))
            {
                builder.AppendLine($"<li><b>{Escape(point.Course)} · {Escape(point.Name)}</b><em>{point.Grasp:P0}</em></li>");
            }
            builder.AppendLine("</ul></section>");
        }

        if (book)
        {
            builder.AppendLine("<div class=\"toolbar\" id=\"toolbar\"><input id=\"qsearch\" type=\"search\" placeholder=\"搜索题干、答案或解析…\" autocomplete=\"off\"><label class=\"tool-toggle\"><input type=\"checkbox\" id=\"onlyWrong\">只看错题</label><span class=\"tool-count\" id=\"toolCount\">共 " + rows.Count + " 题</span></div>");
        }

        for (int i = 0; i < groups.Count; i++)
        {
            IGrouping<string, WrongRow> group = groups[i];
            int groupWrong = group.Count(r => r.IsWrong);
            builder.AppendLine($"<section class=\"course\" id=\"course-{i + 1}\">");
            builder.AppendLine($"<h2>{Escape(group.Key)}<span>{(book ? $"共 {group.Count()} 题 · 错 {groupWrong}" : $"错 {groupWrong} 题")}</span>" +
                $"<label class=\"course-pick\"><input type=\"checkbox\" class=\"course-check\" data-course=\"{Escape(group.Key)}\">本科全选</label></h2>");

            foreach (QuestionGroup item in GroupBuilder.Build(group))
            {
                builder.AppendLine($"<article class=\"q\" data-course=\"{Escape(group.Key)}\">");
                builder.AppendLine("<div class=\"q-head\">");
                builder.AppendLine($"<span class=\"q-no\">{Escape(item.Label)}</span>");
                builder.AppendLine($"<span class=\"q-type\">{Escape(item.TypeLabel)}</span>");
                builder.AppendLine($"<span class=\"q-score\">{Trim(item.Score)}<i> / {Trim(item.FullMark)}</i></span>");
                if (book && item.Rows.Any(r => r.IsWrong))
                {
                    builder.AppendLine("<span class=\"q-flag\">错</span>");
                }
                builder.AppendLine("</div>");
                builder.AppendLine($"<label class=\"q-pick\" title=\"加入试题篮\"><input type=\"checkbox\" class=\"q-check\" data-course=\"{Escape(group.Key)}\" data-type=\"{Escape(item.TypeLabel)}\" aria-label=\"选择 {Escape(item.Label)}\"></label>");

                builder.AppendLine("<div class=\"q-lines\">");
                foreach (WrongRow row in item.Rows)
                {
                    string mine = row.MyAnswer.Length == 0 && !row.IsObjective
                        ? "（主观题，答案在原卷）"
                        : DisplayAnswer(row.MyAnswer, 22);
                    builder.AppendLine(
                        $"<div><b>第 {Escape(GroupBuilder.Number(row))} 题</b>" +
                        $"<em>{Escape(row.TypeName)}　{Trim(row.Score)}/{Trim(row.FullMark)}</em>" +
                        $"<span>我的答案 {Escape(mine)}</span></div>");
                }
                builder.AppendLine("</div>");

                if (item.Detail is not null && item.HasContent)
                {
                    AppendDetail(builder, item.Detail);
                }
                else if (item.Rows[0].Detail is null)
                {
                    builder.AppendLine($"<p class=\"notice\">{Escape(item.Rows[0].Stem ?? "该题原题未向学生端开放，请翻阅试卷对照。")}</p>");
                }
                else
                {
                    builder.AppendLine("<div class=\"rich stem missing\">（该题题干平台未向学生端开放，请翻阅原卷。）</div>");
                }

                builder.AppendLine("</article>");
            }

            builder.AppendLine("</section>");
        }

        builder.AppendLine($"<footer class=\"foot\"><span>共 {rows.Count} 道 · {groups.Count} 个科目 · 仅供个人复习</span><span>整理 · 刘晨翔（LCX）</span></footer>");
        builder.AppendLine("</main>");

        builder.AppendLine("<aside class=\"rail\" id=\"rail\">");
        builder.AppendLine($"<div class=\"rail-head\"><span class=\"dot\"></span><div><strong>{(book ? "习题集" : "错题本")}</strong><small>CONTENTS</small></div></div>");
        builder.AppendLine($"<div class=\"rail-meta\">{Escape(role.StudentName)}<br>{Escape(Commands.FormatTimestamp(exam.StartDate).Split(' ')[0])} · {rows.Count} 道题目</div>");
        builder.AppendLine("<nav class=\"rail-nav\" aria-label=\"目录\">");
        builder.AppendLine("<a href=\"#top\" class=\"active\">概览</a>");
        if (rows.Count > 0)
        {
            builder.AppendLine($"<a href=\"#overview\">作答概览 <span>{rows.Count}</span></a>");
        }
        if (weakPoints.Count > 0)
        {
            builder.AppendLine($"<a href=\"#weak\">薄弱知识点 <span>{weakPoints.Count}</span></a>");
        }

        for (int i = 0; i < groups.Count; i++)
        {
            int count = book ? groups[i].Count() : groups[i].Count(r => r.IsWrong);
            builder.AppendLine($"<a href=\"#course-{i + 1}\"><input type=\"checkbox\" class=\"rail-check\" data-course=\"{Escape(groups[i].Key)}\" aria-label=\"选中华语 {Escape(groups[i].Key)}\"><span class=\"rail-name\">{Escape(groups[i].Key)}</span><span>{count}</span></a>");
        }

        builder.AppendLine("</nav>");
        builder.AppendLine($"<div class=\"rail-foot\">点按科目快速跳转<br>整理 · 刘晨翔（LCX）<br><button class=\"theme-toggle\" id=\"themeToggle\" type=\"button\">主题 · 跟随系统</button></div>");
        builder.AppendLine("</aside>");
        builder.AppendLine("</div>");

        builder.AppendLine("<button class=\"rail-toggle\" id=\"railToggle\" aria-controls=\"rail\" aria-expanded=\"false\">目录</button>");
        builder.AppendLine("<div class=\"scrim\" id=\"scrim\"></div>");
        builder.AppendLine("<div class=\"a4dlg\" id=\"a4dlg\" hidden><div class=\"a4dlg-card\"><h3>生成 A4 文档</h3><label class=\"a4dlg-row\">版式<select id=\"a4cols\"><option value=\"1\">单栏（通栏）</option><option value=\"2\">双栏（省纸）</option></select></label><label class=\"a4dlg-row\">卷型<select id=\"a4kind\"><option value=\"practice\">练习卷（无答案）</option><option value=\"answer\">答案与解析卷</option></select></label><label class=\"a4dlg-row\">打印字体<select id=\"a4font\"><option value=\"serif\">宋体 / 衬线</option><option value=\"hei\">黑体 / 无衬线</option><option value=\"kai\">楷体</option><option value=\"fang\">仿宋</option><option value=\"yahei\">微软雅黑</option></select></label><label class=\"a4dlg-row\">打印字号<select id=\"a4size\"><option value=\"9\">9 pt（紧凑）</option><option value=\"10\" selected>10 pt（默认）</option><option value=\"11\">11 pt（清晰）</option><option value=\"12\">12 pt（宽松）</option></select></label><div class=\"a4dlg-actions\"><button class=\"b-ghost\" id=\"a4cancel\" type=\"button\">取消</button><button class=\"b-primary\" id=\"a4ok\" type=\"button\">生成</button></div></div></div>");
        builder.AppendLine("<div class=\"basket\" id=\"basket\" hidden><span class=\"b-label\"><b id=\"basketCount\">0</b> 题已选</span><button class=\"b-primary\" id=\"basketBuild\" type=\"button\">生成 A4 卷</button><button class=\"b-ghost\" id=\"basketClear\" type=\"button\">清空</button></div>");

        builder.AppendLine("""
<script>
(() => {
  const rail = document.getElementById('rail');
  const scrim = document.getElementById('scrim');
  const toggle = document.getElementById('railToggle');
  const setOpen = (open) => {
    rail.classList.toggle('open', open);
    scrim.classList.toggle('show', open);
    toggle.setAttribute('aria-expanded', open ? 'true' : 'false');
    toggle.textContent = open ? '收起' : '目录';
  };
  toggle.addEventListener('click', () => setOpen(!rail.classList.contains('open')));
  scrim.addEventListener('click', () => setOpen(false));
  document.addEventListener('keydown', (e) => { if (e.key === 'Escape') setOpen(false); });
  rail.querySelectorAll('a').forEach((a) => a.addEventListener('click', () => { if (innerWidth <= 900) setOpen(false); }));

  const overview = document.getElementById('overview');
  const ovToggle = document.getElementById('ovToggle');
  if (overview && ovToggle) {
    const sync = () => {
      const open = !overview.classList.contains('collapsed');
      ovToggle.textContent = open ? '收起' : '展开';
    };
    if (matchMedia('(max-width: 900px)').matches) overview.classList.add('collapsed');
    sync();
    ovToggle.addEventListener('click', () => { overview.classList.toggle('collapsed'); sync(); });
  }

  const links = [...rail.querySelectorAll('.rail-nav a')];
  const sections = links.map((a) => document.querySelector(a.getAttribute('href'))).filter(Boolean);
  const mark = (id) => links.forEach((a) => a.classList.toggle('active', a.getAttribute('href') === '#' + id));
  if ('IntersectionObserver' in window) {
    const observer = new IntersectionObserver((entries) => {
      entries.forEach((entry) => { if (entry.isIntersecting) mark(entry.target.id); });
    }, { rootMargin: '-18% 0px -68% 0px', threshold: 0 });
    sections.forEach((s) => observer.observe(s));
  }

  const progress = document.getElementById('progress');
  const onScroll = () => {
    const max = document.documentElement.scrollHeight - innerHeight;
    progress.style.width = (max > 0 ? Math.min(100, scrollY / max * 100) : 0) + '%';
  };
  addEventListener('scroll', onScroll, { passive: true });
  onScroll();
})();
</script>
""");
        builder.AppendLine("""
<script>
(() => {
  const root = document.documentElement;
  const saved = localStorage.getItem('nipp-theme');
  if (saved === 'light' || saved === 'dark') root.dataset.theme = saved;

  const themeBtn = document.getElementById('themeToggle');
  const themeLabel = () => {
    const t = root.dataset.theme || 'auto';
    themeBtn.textContent = t === 'auto' ? '主题 · 跟随系统' : (t === 'dark' ? '主题 · 深色' : '主题 · 浅色');
  };
  if (themeBtn) {
    themeLabel();
    themeBtn.addEventListener('click', () => {
      const order = ['auto', 'light', 'dark'];
      const next = order[(order.indexOf(root.dataset.theme || 'auto') + 1) % 3];
      if (next === 'auto') { delete root.dataset.theme; localStorage.removeItem('nipp-theme'); }
      else { root.dataset.theme = next; localStorage.setItem('nipp-theme', next); }
      themeLabel();
    });
  }

  const checks = [...document.querySelectorAll('.q-check')];
  const courseChecks = [...document.querySelectorAll('.course-check')];
  const railChecks = [...document.querySelectorAll('.rail-check')];
  const bar = document.getElementById('basket');
  const countEl = document.getElementById('basketCount');

  const sync = () => {
    const n = checks.filter(c => c.checked).length;
    if (countEl) countEl.textContent = n;
    if (bar) bar.hidden = n === 0;

    const per = new Map();
    checks.forEach(c => {
      const k = c.dataset.course;
      const o = per.get(k) || { all: 0, sel: 0 };
      o.all += 1;
      if (c.checked) o.sel += 1;
      per.set(k, o);
    });

    [...courseChecks, ...railChecks].forEach(c => {
      const o = per.get(c.dataset.course);
      if (!o) return;
      c.checked = o.sel === o.all && o.all > 0;
      c.indeterminate = o.sel > 0 && o.sel < o.all;
    });

    checks.forEach(c => c.closest('.q')?.classList.toggle('selected', c.checked));
  };

  checks.forEach(c => c.addEventListener('change', sync));

  courseChecks.forEach(c => c.addEventListener('change', () => {
    checks.filter(x => x.dataset.course === c.dataset.course).forEach(x => { x.checked = c.checked; });
    sync();
  }));

  railChecks.forEach(c => {
    c.addEventListener('click', e => e.stopPropagation());
    c.addEventListener('change', () => {
      checks.filter(x => x.dataset.course === c.dataset.course).forEach(x => { x.checked = c.checked; });
      sync();
    });
  });

  document.getElementById('basketClear')?.addEventListener('click', () => {
    checks.forEach(c => { c.checked = false; });
    sync();
  });

  const esc = (s) => String(s).replace(/[&<>"]/g, (c) => ({'&':'&amp;','<':'&lt;','>':'&gt;','"':'&quot;'}[c]));

  const paperCss = `
@page{size:A4;margin:14mm 12mm}
body{font-family:var(--pf,serif);font-size:var(--ps,10pt);line-height:1.7;color:#111;margin:0}
.bar{position:sticky;top:0;display:flex;justify-content:space-between;align-items:center;gap:10px;background:#f5f5f7;padding:8px 14px;font-family:-apple-system,"PingFang SC",sans-serif;font-size:12px;border-bottom:1px solid #ddd}
.bar button{background:#0071e3;color:#fff;border:0;border-radius:8px;padding:6px 14px;font-size:13px;cursor:pointer}
.page{padding:0 4mm}
.paper-head{text-align:center;margin:6mm 0 5mm}
.paper-head h1{font-size:15pt;margin:0 0 6px;font-weight:600}
.paper-head p{margin:3px 0;font-size:9.5pt}
.fill{margin-top:8px;letter-spacing:.04em}
.paper-course{font-size:12pt;font-weight:600;margin:7mm 0 3mm;border-left:4px solid #333;padding-left:8px}
.paper-q{margin:0 0 3.5mm}
.pq-head,.o4{break-inside:avoid}
.cols2{column-count:2;column-gap:8mm;column-rule:1px solid #ddd}
.cols2 .paper-course{column-span:all}
.options.o4{display:grid;grid-template-columns:repeat(4,1fr);gap:0 3mm;align-items:start}
.options.o4 .option{margin:0;min-width:0}
.options.o4 .option p{display:inline}
.pq-head{display:flex;gap:8px;font-size:10.5pt}
.pq-no{font-weight:600;min-width:1.6em}
.pq-score{color:#333}
.pq-body .rich{font-size:calc(var(--ps,10pt) * 1.05);line-height:1.9}
.pq-body .rich p{text-indent:0;margin:.2em 0}
.pq-body .rich img{max-width:100%;max-height:48mm;width:auto;height:auto;display:block;margin:3px auto}
@media print{.pq-body .rich img{max-height:44mm}.cols2 .pq-body .rich img{max-height:36mm}}
.pq-body .options{margin:2px 0}
.pq-body .option{margin:1px 0}
.pq-body .option p{display:inline;text-indent:0;margin:0}
.pq-space{height:24mm;border-bottom:1px dashed #c7c7c7;margin:2mm 0 0}
.paper-foot{margin-top:8mm;padding-top:4mm;border-top:1px solid #ddd;font-size:8.5pt;color:#666;text-align:center}
@media print{.noprint{display:none}.page{padding:0}body{font-family:var(--pf,serif)}}
`;

  // 直接复用主页面已排版好的公式（mjx-container）与 MathJax 样式，打印时不依赖网络。
  const mathCss = () => {
    let css = '';
    document.querySelectorAll('style').forEach((st) => {
      const id = st.id || '';
      const txt = st.textContent || '';
      if (id.indexOf('MJX') === 0 || txt.indexOf('mjx-container') >= 0) css += txt;
    });
    return css;
  };

  const fontCss = (key) => ({
    serif: 'serif',
    hei: '"SimHei","Heiti SC","Microsoft YaHei",sans-serif',
    kai: '"KaiTi","STKaiti",serif',
    fang: '"FangSong","STFangsong",serif',
    yahei: '"Microsoft YaHei","PingFang SC",sans-serif'
  })[key] || 'serif';

  const markShort = (root) => {
    root.querySelectorAll('.options').forEach((opts) => {
      const items = [...opts.querySelectorAll('.option')];
      if (items.length !== 4) return;
      const w = (t) => [...t].reduce((n, ch) => n + (/[\u2E80-\uFFFF]/.test(ch) ? 2 : 1), 0);
      if (items.every((o) => w(o.textContent.trim()) <= 15)) opts.classList.add('o4');
    });
  };

  const build = (columns, answers, fontKey, sizePt) => {
    const picked = checks.filter(c => c.checked)
      .map(c => ({ el: c.closest('.q'), course: c.dataset.course, type: c.dataset.type || '' }))
      .filter(x => x.el);
    if (!picked.length) return;

    const order = [];
    const groups = new Map();
    picked.forEach(p => {
      if (!groups.has(p.course)) { groups.set(p.course, []); order.push(p.course); }
      groups.get(p.course).push(p);
    });

    const cn = ['一','二','三','四','五','六','七','八','九','十','十一','十二'];
    let no = 0;
    let body = '';
    order.forEach((course, gi) => {
      body += '<h2 class="paper-course">' + (cn[gi] || String(gi + 1)) + '、' + esc(course) + '</h2>';
      groups.get(course).forEach(p => {
        no += 1;
        const clone = p.el.cloneNode(true);
        clone.querySelectorAll('.q-lines,.notice,.q-pick,.q-score,.q-head' + (answers ? '' : ',.key,.note')).forEach(n => n.remove());
        markShort(clone);
        clone.querySelectorAll('*').forEach((n) => {
          if (!n.querySelector('img') && /^[（(]\s*[）)]$/.test((n.textContent || '').trim())) n.remove();
        });
        clone.querySelectorAll('img').forEach((img) => {
          img.removeAttribute('width');
          img.removeAttribute('height');
          img.style.width = '';
          img.style.height = '';
          img.style.maxWidth = '100%';
          img.style.height = 'auto';
        });
        const inner = clone.innerHTML;
        const subjective = /解答|计算|证明|简答|作文|主观|实验/.test(p.type || '');
        body += '<section class="paper-q"><div class="pq-head"><span class="pq-no">' + no + '.</span><span class="pq-score">' + esc(p.type) + '</span></div><div class="pq-body">' + inner + '</div>' + (subjective ? '<div class="pq-space"></div>' : '') + '</section>';
      });
    });

    const title = (document.querySelector('.cover h1')?.textContent || '巩固练习').trim();
    const sub = '';
    const head = '<div class="paper-head"><h1>' + esc(title) + (answers ? '　答案与解析卷' : '') + '</h1><p>' + esc(sub) + '</p>' + (answers ? '' : '<p class="fill">姓名：______________　班级：______________　得分：____________</p>') + '</div>';
    const content = columns === 2 ? '<div class="cols2">' + body + '</div>' : body;

    const paperCssFix = columns === 2 ? '.cols2{column-count:2}' : '';
    const html = '<!doctype html><html lang="zh-CN"><head><meta charset="utf-8"><title>' + esc(title) + (answers ? ' · 答案与解析卷' : ' · A4 练习卷') + '</title>' +
      '<meta name="viewport" content="width=device-width,initial-scale=1">' +
      '<style>:root{--pf:' + fontCss(fontKey) + ';--ps:' + sizePt + 'pt}</style>' +
      '<style>' + paperCss + mathCss() + paperCssFix + '</style>' +
      '</head><body>' +
      '<div class="bar noprint"><span>共 ' + no + ' 题 · ' + (answers ? '答案与解析卷' : 'A4 练习卷') + ' · ' + (columns === 2 ? '双栏' : '单栏') + '</span><button onclick="window.print()">打印 / 导出 PDF</button></div>' +
      '<div class="page">' + head + content +
      '<div class="paper-foot">Dongnipp CLI · 试题篮生成 · 整理 刘晨翔（LCX）</div></div>' +
      '</body></html>';

    const w = window.open('', '_blank');
    if (!w) { alert('浏览器拦截了新窗口，请允许弹窗后重试。'); return; }
    w.document.open();
    w.document.write(html);
    w.document.close();
  };

  document.getElementById('basketBuild')?.addEventListener('click', () => {
    const dlg = document.getElementById('a4dlg');
    if (dlg) dlg.hidden = false;
  });
  document.getElementById('a4cancel')?.addEventListener('click', () => {
    const dlg = document.getElementById('a4dlg');
    if (dlg) dlg.hidden = true;
  });
  document.getElementById('a4ok')?.addEventListener('click', () => {
    const dlg = document.getElementById('a4dlg');
    if (dlg) dlg.hidden = true;
    build(Number(document.getElementById('a4cols')?.value || 1),
      (document.getElementById('a4kind')?.value || 'practice') === 'answer',
      document.getElementById('a4font')?.value || 'serif',
      document.getElementById('a4size')?.value || '10');
  });
  markShort(document);
  sync();

  // 习题集：关键词搜索 + 只看错题
  const search = document.getElementById('qsearch');
  const onlyWrong = document.getElementById('onlyWrong');
  const toolCount = document.getElementById('toolCount');
  if (search && onlyWrong) {
    const cards = [...document.querySelectorAll('.q')];
    const total = cards.length;
    const apply = () => {
      const q = search.value.trim().toLowerCase();
      let shown = 0;
      cards.forEach((card) => {
        const hitText = q === '' || card.textContent.toLowerCase().indexOf(q) >= 0;
        const hitWrong = !onlyWrong.checked || card.querySelector('.q-flag') !== null;
        const show = hitText && hitWrong;
        card.style.display = show ? '' : 'none';
        if (show) shown += 1;
      });
      if (toolCount) toolCount.textContent = '共 ' + shown + ' / ' + total + ' 题';
    };
    search.addEventListener('input', apply);
    onlyWrong.addEventListener('change', apply);
    apply();
  }
})();
</script>
""");
        builder.AppendLine("</body></html>");
        return builder.ToString();
    }

    private static string Sanitize(string html)
    {
        if (string.IsNullOrWhiteSpace(html)) return string.Empty;

        string clean = Regex.Replace(html, @"<script[\s\S]*?</script>", string.Empty, RegexOptions.IgnoreCase);
        clean = Regex.Replace(clean, @"\son\w+\s*=\s*(""[\s\S]*?""|'[\s\S]*?')", string.Empty, RegexOptions.IgnoreCase);
        return clean;
    }
}

internal sealed class WeakPoint
{
    public string Course { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public decimal Grasp { get; set; }
}

internal sealed class WrongRow
{
    public int CourseId { get; set; }
    public string Course { get; set; } = string.Empty;
    public string Number { get; set; } = string.Empty;
    public string StructureNumber { get; set; } = string.Empty;
    public string QuestionId { get; set; } = string.Empty;
    public string PaperId { get; set; } = string.Empty;
    public string TypeName { get; set; } = string.Empty;
    public string MyAnswer { get; set; } = string.Empty;
    public string CorrectAnswer { get; set; } = string.Empty;
    public decimal Score { get; set; }
    public decimal FullMark { get; set; }
    public bool IsObjective { get; set; }
    public bool IsWrong { get; set; }
    public string? Stem { get; set; }
    public QuestionDetail? Detail { get; set; }
}
