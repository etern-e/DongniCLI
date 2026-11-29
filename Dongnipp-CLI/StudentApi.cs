using System.Globalization;
using System.Net.Http;
using System.Net.Http.Json;
using System.Text.Json;
using LCX.Dongnipp.SDK;

namespace Dongnipp.CLI;

/// <summary>
/// 学生端“逐题数据”接口封装。
/// 这些接口 SDK 目前没有建模（属于成绩分析域），但学生账号可以直接访问。
/// </summary>
internal sealed class StudentApi
{
    private static readonly HttpClient Http = CreateClient();

    private readonly string _endpoint;
    private readonly string _token;
    private readonly string _userId;
    private readonly string _studentId;
    private readonly string _schoolId;
    private readonly string _classId;
    private readonly string _statId;

    public StudentApi(DongnippSDK.DongniUser user, DongnippSDK.DongniRole role)
    {
        _endpoint = user.ApiEndpoint;
        _token = user.Token;
        _userId = user.UserId;
        _studentId = role.StudentId;
        _schoolId = role.SchoolId;
        _classId = role.ClassId;
        _statId = "0";
    }

    private static HttpClient CreateClient()
    {
        var client = new HttpClient(new SocketsHttpHandler
        {
            PooledConnectionLifetime = TimeSpan.FromMinutes(5),
            AutomaticDecompression = System.Net.DecompressionMethods.All
        })
        {
            Timeout = TimeSpan.FromSeconds(30)
        };

        client.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent",
            "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/146.0.0.0 Safari/537.36 Edg/146.0.0.0");
        return client;
    }

    private async Task<JsonDocument?> GetAsync(string path, params (string Key, string? Value)[] extra)
    {
        string query = string.Join("&", new (string, string?)[]
        {
            ("clientType", "1"),
            ("userId", _userId),
            ("studentId", _studentId),
            ("schoolId", _schoolId),
            ("classId", _classId),
            ("statId", _statId)
        }.Concat(extra).Where(p => p.Item2 is not null).Select(p => $"{p.Item1}={Uri.EscapeDataString(p.Item2!)}"));

        string url = $"{_endpoint}{path}?{query}";

        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        request.Headers.TryAddWithoutValidation("Dongni-Login", _token);

        using HttpResponseMessage response = await Http.SendAsync(request);
        string body = await response.Content.ReadAsStringAsync();

        if (!response.IsSuccessStatusCode)
        {
            throw new DongnippSDK.APIException($"HTTP {(int)response.StatusCode}：{body[..Math.Min(120, body.Length)]}");
        }

        JsonDocument document = JsonDocument.Parse(body);
        JsonElement root = document.RootElement;

        string status = root.TryGetProperty("status", out JsonElement statusElement) ? statusElement.ToString() : "";

        if (status != "0")
        {
            string message = root.TryGetProperty("message", out JsonElement messageElement) ? messageElement.ToString() : body;
            document.Dispose();
            throw new DongnippSDK.APIException($"服务器返回：{message}");
        }

        return document;
    }

    private async Task<JsonDocument?> PostAsync(string path, object payload)
    {
        string query = string.Join("&", new (string, string?)[]
        {
            ("clientType", "1"),
            ("userId", _userId),
            ("studentId", _studentId),
            ("schoolId", _schoolId),
            ("classId", _classId),
            ("statId", _statId)
        }.Select(p => $"{p.Item1}={Uri.EscapeDataString(p.Item2!)}"));

        string url = $"{_endpoint}{path}?{query}";

        using var request = new HttpRequestMessage(HttpMethod.Post, url);
        request.Headers.TryAddWithoutValidation("Dongni-Login", _token);
        request.Content = JsonContent.Create(payload);

        using HttpResponseMessage response = await Http.SendAsync(request);
        string body = await response.Content.ReadAsStringAsync();

        if (!response.IsSuccessStatusCode)
        {
            throw new DongnippSDK.APIException($"HTTP {(int)response.StatusCode}：{body[..Math.Min(120, body.Length)]}");
        }

        JsonDocument document = JsonDocument.Parse(body);
        JsonElement root = document.RootElement;
        string status = root.TryGetProperty("status", out JsonElement statusElement) ? statusElement.ToString() : "";

        if (status != "0")
        {
            string message = root.TryGetProperty("message", out JsonElement messageElement) ? messageElement.ToString() : body;
            document.Dispose();
            throw new DongnippSDK.APIException($"服务器返回：{message}");
        }

        return document;
    }

    /// <summary>
    /// 某场考试、某个科目的逐题作答数据（题号、我的答案、得分、满分、题型）。
    /// </summary>
    public async Task<List<QuestionItem>> GetQuestionAnalysisAsync(string examId, int courseId)
    {
        using JsonDocument? document = await GetAsync(
            "/api/analysis/data/exam/student/weChat/result/question/analysis",
            ("examId", examId), ("courseId", courseId.ToString()));

        JsonElement data = document!.RootElement.GetProperty("data");
        List<QuestionItem> items = [];

        if (!data.TryGetProperty("question", out JsonElement questions) || questions.ValueKind != JsonValueKind.Array)
        {
            return items;
        }

        foreach (JsonElement question in questions.EnumerateArray())
        {
            items.Add(new QuestionItem
            {
                Number = question.TryGetProperty("questionNumber", out JsonElement number) ? number.ToString() : "?",
                StructureNumber = question.TryGetProperty("structureNumber", out JsonElement structure) ? structure.ToString() : "",
                TypeName = question.TryGetProperty("questionTypeName", out JsonElement type) ? type.ToString() : "",
                PaperId = question.TryGetProperty("paperId", out JsonElement paper) ? paper.ToString() : "",
                QuestionId = question.TryGetProperty("questionId", out JsonElement qid) ? qid.ToString() : "",
                MyAnswer = question.TryGetProperty("recognitionValue", out JsonElement mine) ? mine.ToString() : "",
                IsObjective = question.TryGetProperty("isObjective", out JsonElement objective) && objective.ValueKind == JsonValueKind.True,
                Score = ToDecimal(question, "finallyScore"),
                FullMark = ToDecimal(question, "scoreValue"),
                Difficulty = question.TryGetProperty("difficulty", out JsonElement difficulty) ? difficulty.ToString() : ""
            });
        }

        return items;
    }

    /// <summary>
    /// 某份试卷的标准答案（按题号索引）。
    /// </summary>
    public async Task<Dictionary<string, string>> GetStandardAnswersAsync(string examId, int courseId, string paperId)
    {
        using JsonDocument? document = await GetAsync(
            "/api/exam/paper/question/list",
            ("examId", examId), ("courseId", courseId.ToString()), ("paperId", paperId));

        if (Environment.GetEnvironmentVariable("DONGNIPP_DUMP_PAPER") == "1") Console.WriteLine("[PAPER] " + document!.RootElement.GetRawText());

        Dictionary<string, string> answers = [];

        JsonElement data = document!.RootElement.GetProperty("data");
        if (data.ValueKind != JsonValueKind.Array)
        {
            return answers;
        }

        foreach (JsonElement answer in data.EnumerateArray())
        {
            string number = answer.TryGetProperty("questionNumber", out JsonElement n) ? n.ToString() : "";
            string value = answer.TryGetProperty("answer", out JsonElement a) ? a.ToString() : "";
            if (!string.IsNullOrEmpty(number))
            {
                answers[number] = value;
            }
        }

        return answers;
    }

    /// <summary>
    /// 单题题干（富文本 HTML）。用于错题本里的原题展示。
    /// </summary>
    public async Task<string> GetQuestionStemHtmlAsync(string examId, int courseId, string paperId, QuestionItem item)
    {
        using JsonDocument? document = await GetAsync(
            "/api/exam/paper/objective/question/single",
            ("examId", examId),
            ("courseId", courseId.ToString()),
            ("paperId", paperId),
            ("questionNumber", item.Number),
            ("structureNumber", item.StructureNumber));

        JsonElement data = document!.RootElement.GetProperty("data");
        if (!data.TryGetProperty("question", out JsonElement question))
        {
            return string.Empty;
        }

        List<string> parts = [];

        if (question.TryGetProperty("stem", out JsonElement stem) && stem.ValueKind == JsonValueKind.String)
        {
            parts.Add(stem.GetString() ?? string.Empty);
        }

        // 阅读理解类题目：材料在 stem，小题在 questions 数组里。
        if (question.TryGetProperty("questions", out JsonElement subs) && subs.ValueKind == JsonValueKind.Array)
        {
            foreach (JsonElement sub in subs.EnumerateArray())
            {
                if (sub.TryGetProperty("stem", out JsonElement subStem) && subStem.ValueKind == JsonValueKind.String)
                {
                    string? text = subStem.GetString();
                    if (!string.IsNullOrWhiteSpace(text))
                    {
                        parts.Add(text);
                    }
                }
            }
        }

        return string.Join("\n", parts);
    }


    /// <summary>
    /// 单题完整内容：材料题干 + 各小题题干/选项/标准答案/解析。
    /// 这是「错题本」最有价值的数据：学生能看到原题、正确答案和讲解。
    /// </summary>
    public async Task<QuestionDetail> GetQuestionDetailAsync(string examId, int courseId, string paperId, QuestionItem item,
        string? examName = null, string? courseName = null)
    {
        string key = FetchCache.Key(examId, courseId, paperId, item.Number);

        if (FetchCache.TryGet(key, out QuestionDetail cached))
        {
            int options = cached.SubQuestions.Sum(s => s.OptionsHtml.Count);
            if (options > 0)
            {
                return cached;
            }

            if (FetchCache.TryGetByStem(examId, courseId, cached.StemHtml, out QuestionDetail richer) &&
                richer.SubQuestions.Sum(s => s.OptionsHtml.Count) > options)
            {
                FetchCache.Put(key, examId, courseId, paperId, item.Number, item.QuestionId, richer, examName, courseName);
                return richer;
            }

            return cached;
        }

        if (FetchCache.TryGetByQuestionId(examId, courseId, item.QuestionId, out QuestionDetail relocated))
        {
            FetchCache.Put(key, examId, courseId, paperId, item.Number, item.QuestionId, relocated, examName, courseName);
            return relocated;
        }

        QuestionDetail last = new();
        string reason = "空响应";

        for (int attempt = 0; attempt <= FetchPacer.Retries; attempt++)
        {
            using (await FetchPacer.LockAsync())
            {
                await FetchPacer.ThrottleAsync();
                try
                {
                    last = await FetchDetailOnceAsync(examId, courseId, paperId, item);
                    if (!string.IsNullOrWhiteSpace(last.StemHtml) || last.SubQuestions.Count > 0)
                    {
                        FetchCache.Put(key, examId, courseId, paperId, item.Number, item.QuestionId, last, examName, courseName);
                        FetchPacer.RecordSuccess();
                        return last;
                    }

                    reason = "空响应";
                }
                catch (Exception ex)
                {
                    reason = DescribeFetchError(ex);
                }
            }

            if (attempt < FetchPacer.Retries)
            {
                await FetchPacer.BackoffAsync(attempt, reason);
            }
        }

        FetchCache.PutFailure(key, examId, courseId, paperId, item.Number, item.QuestionId, reason);
        FetchPacer.RecordFailure();
        Ui.Warn($"第 {item.Number} 题暂时获取失败：{reason}（已记入失败队列，可稍后继续）");
        return last;
    }

    private static string DescribeFetchError(Exception ex)
    {
        string message = ex.Message ?? string.Empty;
        if (message.Contains("429") || message.Contains("频繁")) return "请求过快被限流";
        if (message.Contains("403")) return "访问被拒绝";
        if (message.Contains("timeout", StringComparison.OrdinalIgnoreCase) || ex is TaskCanceledException) return "请求超时";
        return ex.GetType().Name;
    }

    private async Task<QuestionDetail> FetchDetailOnceAsync(string examId, int courseId, string paperId, QuestionItem item)
    {
        QuestionDetail detail = new();

        try
        {
            using JsonDocument? document = await GetAsync(
                "/api/exam/paper/objective/question/single",
                ("examId", examId),
                ("courseId", courseId.ToString()),
                ("paperId", paperId),
                ("questionNumber", item.Number),
                ("structureNumber", item.StructureNumber));

            JsonElement data = document!.RootElement.GetProperty("data");
            if (data.TryGetProperty("question", out JsonElement question))
            {
                FillQuestion(detail, question);
            }
        }
        catch (DongnippSDK.APIException)
        {
            // 选择题接口对填空题/解答题常返回“试题在试卷中不存在”，继续走题库兜底。
        }

        if (!string.IsNullOrWhiteSpace(detail.StemHtml) && detail.SubQuestions.Count > 0)
        {
            return detail;
        }

        QuestionDetail? bank = await GetQuestionDetailFromBankAsync(examId, courseId, paperId, item);
        if (bank is not null && (!string.IsNullOrWhiteSpace(bank.StemHtml) || bank.SubQuestions.Count > 0))
        {
            return bank;
        }

        return detail;
    }

    /// <summary>
    /// 学生端“错题文档”题库接口：可按 questionId 取回选择/填空/解答等全部题型原题。
    /// </summary>
    private async Task<QuestionDetail?> GetQuestionDetailFromBankAsync(string examId, int courseId, string paperId, QuestionItem item)
    {
        if (string.IsNullOrWhiteSpace(item.QuestionId))
        {
            return null;
        }

        try
        {
            var payload = new
            {
                questions = new[]
                {
                    new
                    {
                        examId = long.TryParse(examId, out long exam) ? exam : 0,
                        courseId,
                        paperId = long.TryParse(paperId, out long paper) ? paper : 0,
                        questionNumber = item.Number,
                        structureNumber = item.StructureNumber,
                        questionId = item.QuestionId,
                        belongType = 1
                    }
                }
            };

            using JsonDocument? document = await PostAsync("/api/exam/wrong/document/pdf/render/question/details", payload);
            JsonElement data = document!.RootElement.GetProperty("data");

            if (data.ValueKind != JsonValueKind.Array || data.GetArrayLength() == 0)
            {
                return null;
            }

            QuestionDetail detail = new();
            FillQuestion(detail, data[0]);
            return detail;
        }
        catch (Exception)
        {
            return null;
        }
    }

    private static void FillQuestion(QuestionDetail detail, JsonElement question)
    {
        if (question.TryGetProperty("stem", out JsonElement stem) && stem.ValueKind == JsonValueKind.String)
        {
            detail.StemHtml = stem.GetString() ?? string.Empty;
            detail.StemText = HtmlToText(detail.StemHtml);
        }

        if (!question.TryGetProperty("questions", out JsonElement subs) || subs.ValueKind != JsonValueKind.Array)
        {
            return;
        }

        int index = 0;
        foreach (JsonElement sub in subs.EnumerateArray())
        {
            index++;
            SubQuestion part = new() { Index = index };

            if (sub.TryGetProperty("desc", out JsonElement desc) && desc.ValueKind == JsonValueKind.String)
            {
                part.DescHtml = desc.GetString() ?? string.Empty;
                part.Desc = HtmlToText(part.DescHtml);
            }

            if (sub.TryGetProperty("options", out JsonElement options) && options.ValueKind == JsonValueKind.Array)
            {
                int optionIndex = 0;
                foreach (JsonElement option in options.EnumerateArray())
                {
                    string html = option.GetString() ?? string.Empty;
                    string text = HtmlToText(html);
                    if (text.Length > 0 || html.Contains("<img", StringComparison.OrdinalIgnoreCase))
                    {
                        string letter = $"{"ABCDEFGH"[Math.Min(optionIndex, 7)]}. ";
                        part.Options.Add(letter + text);
                        part.OptionsHtml.Add(letter + html);
                    }
                    optionIndex++;
                }
            }

            if (sub.TryGetProperty("answer", out JsonElement answer))
            {
                part.AnswerHtml = answer.ToString();
                part.Answer = HtmlToText(part.AnswerHtml);
            }

            if (sub.TryGetProperty("explain", out JsonElement explain))
            {
                part.ExplainHtml = explain.ToString();
                part.Explain = HtmlToText(part.ExplainHtml);
            }

            if (sub.TryGetProperty("score", out JsonElement score) && score.ValueKind == JsonValueKind.Number)
            {
                part.Score = score.GetDecimal();
            }

            detail.SubQuestions.Add(part);
        }
    }

    private static string HtmlToText(string html)
    {
        if (string.IsNullOrWhiteSpace(html)) return string.Empty;

        string text = System.Text.RegularExpressions.Regex.Replace(
            html, @"<br\s*/?>|</p>|</div>|</li>", "\n", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
        text = System.Text.RegularExpressions.Regex.Replace(text, "<[^>]+>", string.Empty);
        text = System.Net.WebUtility.HtmlDecode(text);
        text = System.Text.RegularExpressions.Regex.Replace(text, @"[ \t\u00A0]+", " ");
        text = System.Text.RegularExpressions.Regex.Replace(text, @"\n{3,}", "\n\n");
        text = System.Text.RegularExpressions.Regex.Replace(text, @"\\(?=\n|$)", string.Empty);
        return text.Trim();
    }


    /// <summary>
    /// 某科的知识点掌握度（0~1），用于找出薄弱知识点。
    /// </summary>
    public async Task<List<KnowledgePoint>> GetKnowledgeGraspAsync(string examId, int courseId, string paperId)
    {
        using JsonDocument? document = await GetAsync(
            "/api/exam/question/knowledge/student/exam/grasp",
            ("examId", examId), ("courseId", courseId.ToString()), ("paperId", paperId));

        List<KnowledgePoint> points = [];
        JsonElement data = document!.RootElement.GetProperty("data");

        if (data.ValueKind != JsonValueKind.Array)
        {
            return points;
        }

        foreach (JsonElement point in data.EnumerateArray())
        {
            string name = point.TryGetProperty("knowledgeName", out JsonElement n) ? n.ToString() : "";
            if (string.IsNullOrWhiteSpace(name)) continue;

            points.Add(new KnowledgePoint
            {
                Name = name,
                Grasp = ToDecimal(point, "knowledgeGrasp"),
                TotalScore = ToDecimal(point, "questionTotalScore")
            });
        }

        return points;
    }

    /// <summary>
    /// 各科错题数量与得分汇总。
    /// </summary>
    public async Task<List<CourseWrongSummary>> GetWrongSummaryAsync(string examId)
    {
        using JsonDocument? document = await GetAsync(
            "/api/exam/download/wrong/student/single/summary",
            ("examId", examId));

        List<CourseWrongSummary> summaries = [];
        JsonElement data = document!.RootElement.GetProperty("data");

        if (!data.TryGetProperty("course", out JsonElement courses) || courses.ValueKind != JsonValueKind.Array)
        {
            return summaries;
        }

        foreach (JsonElement course in courses.EnumerateArray())
        {
            summaries.Add(new CourseWrongSummary
            {
                CourseId = course.TryGetProperty("courseId", out JsonElement id) ? id.GetInt32() : 0,
                QuestionCount = course.TryGetProperty("questionCount", out JsonElement qc) ? qc.GetInt32() : 0,
                WrongCount = course.TryGetProperty("wrongQuestionCount", out JsonElement wc) ? wc.GetInt32() : 0,
                Score = ToDecimal(course, "totalScore"),
                FullMark = course.TryGetProperty("fullMark", out JsonElement fm) ? fm.ToString() : ""
            });
        }

        return summaries;
    }

    private static decimal ToDecimal(JsonElement element, string property)
    {
        if (!element.TryGetProperty(property, out JsonElement value))
        {
            return 0m;
        }

        string raw = value.ValueKind == JsonValueKind.String ? value.GetString() ?? "0" : value.ToString();
        return decimal.TryParse(raw, NumberStyles.Any, CultureInfo.InvariantCulture, out decimal parsed) ? parsed : 0m;
    }
}

internal sealed class QuestionItem
{
    public string Number { get; set; } = "";
    public string StructureNumber { get; set; } = "";
    public string TypeName { get; set; } = "";
    public string PaperId { get; set; } = "";
    public string QuestionId { get; set; } = "";
    public string MyAnswer { get; set; } = "";
    public bool IsObjective { get; set; }
    public decimal Score { get; set; }
    public decimal FullMark { get; set; }
    public string Difficulty { get; set; } = "";

    public bool IsWrong => Score < FullMark;
}

internal sealed class CourseWrongSummary
{
    public int CourseId { get; set; }
    public int QuestionCount { get; set; }
    public int WrongCount { get; set; }
    public decimal Score { get; set; }
    public string FullMark { get; set; } = "";
}

/// <summary>一道大题的完整内容。</summary>
public sealed class QuestionDetail
{
    public string StemText { get; set; } = string.Empty;
    public string StemHtml { get; set; } = string.Empty;
    public List<SubQuestion> SubQuestions { get; set; } = [];

    /// <summary>各小题答案汇总，例如「1.B 2.C」。</summary>
    public string AnswerSummary
    {
        get
        {
            IEnumerable<string> parts = SubQuestions
                .Where(s => !string.IsNullOrWhiteSpace(s.Answer))
                .Select(s => $"{s.Index}.{s.Answer}");
            return string.Join(" ", parts);
        }
    }
}

/// <summary>一道小题（阅读/大题下的小问）。</summary>
public sealed class SubQuestion
{
    public int Index { get; set; }
    public string Desc { get; set; } = string.Empty;
    public string DescHtml { get; set; } = string.Empty;
    public List<string> Options { get; set; } = [];
    public List<string> OptionsHtml { get; set; } = [];
    public string Answer { get; set; } = string.Empty;
    public string AnswerHtml { get; set; } = string.Empty;
    public string Explain { get; set; } = string.Empty;
    public string ExplainHtml { get; set; } = string.Empty;
    public decimal Score { get; set; }
}

/// <summary>知识点掌握情况。</summary>
public sealed class KnowledgePoint
{
    public string Name { get; set; } = string.Empty;
    /// <summary>掌握度 0~1。</summary>
    public decimal Grasp { get; set; }
    public decimal TotalScore { get; set; }
}
