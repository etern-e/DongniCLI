using System.Globalization;
using System.Text;
using System.Text.Json;
using LCX.Dongnipp.SDK;

namespace Dongnipp.CLI;

internal static class Commands
{
    internal static readonly SdkErrorSink Errors = new();

    // ---------------------------------------------------------------- login

    public static async Task<int> LoginAsync(OptionSet options)
    {
        string? account = options.Get("account") ?? Environment.GetEnvironmentVariable("DONGNIPP_ACCOUNT");

        if (string.IsNullOrWhiteSpace(account))
        {
            Ui.Prompt("懂你平台账号（通常是手机号）");
            account = Console.ReadLine();
        }

        if (string.IsNullOrWhiteSpace(account))
        {
            Ui.Error("账号不能为空。");
            return 2;
        }

        account = account.Trim();

        string? password = options.Get("password") ?? Environment.GetEnvironmentVariable("DONGNIPP_PASSWORD");
        if (string.IsNullOrEmpty(password))
        {
            password = ReadSecret("密码");
        }

        if (string.IsNullOrEmpty(password))
        {
            Ui.Error("密码不能为空。");
            return 2;
        }

        Ui.Info($"正在登录 {MaskAccount(account)} …");
        Errors.Clear();

        DongnippSDK.DongniUser? user = await DongnippSDK.DongniUser.Login(account, password);

        if (user is null)
        {
            Ui.Error("登录失败。请检查账号密码，或稍后重试。");
            PrintErrors();
            return 1;
        }

        Session? previous = SessionStore.Load();
        Session session = new()
        {
            AccountName = user.AccountName,
            Token = user.Token,
            NickName = user.NickName,
            UserId = user.UserId,
            ApiEndpoint = user.ApiEndpoint,
            IsNiceZhuanye = user.IsNiceZhuanye,
            SelectedRoleSort = previous is not null && previous.AccountName == user.AccountName
                ? previous.SelectedRoleSort
                : "0"
        };

        try
        {
            SessionStore.Save(session);
        }
        catch (Exception ex)
        {
            Ui.Error($"登录成功，但保存会话失败：{ex.Message}");
            return 1;
        }

        Ui.Success($"登录成功：{user.NickName}（UserId {user.UserId}）");
        Ui.Detail($"会话已保存到 {SessionStore.FilePath}");

        if (user.IsNiceZhuanye)
        {
            Ui.Info("检测到学校已升级好专业平台，已自动切换到 nicezhuanye 接口节点。");
        }

        return 0;
    }

    // --------------------------------------------------------------- whoami

    public static async Task<int> WhoAmIAsync(OptionSet options)
    {
        Session? session = SessionStore.Load();
        if (session is null)
        {
            Ui.Error("尚未登录。请先运行 Dongnipp.exe login");
            return 1;
        }

        DongnippSDK.DongniUser user = session.ToUser();

        if (options.Has("json"))
        {
            Console.WriteLine(JsonSerializer.Serialize(new
            {
                user.AccountName,
                user.NickName,
                user.UserId,
                user.ApiEndpoint,
                user.IsNiceZhuanye,
                user.IsLogon,
                session.SavedAt
            }, JsonOutputOptions));
            return 0;
        }

        Ui.Success($"{user.NickName}（{MaskAccount(user.AccountName)}）");
        Ui.Table(
            ["项目", "值"],
            [
                ["UserId", user.UserId],
                ["API 节点", user.ApiEndpoint],
                ["好专业平台", user.IsNiceZhuanye ? "是" : "否"],
                ["登录时间", session.SavedAt.ToLocalTime().ToString("yyyy-MM-dd HH:mm")],
                ["本地会话", SessionStore.FilePath]
            ],
            [false, false]);

        if (options.Has("verify"))
        {
            Errors.Clear();
            DongnippSDK.DongniRole[] roles = await user.ListRole();
            if (roles.Length == 0)
            {
                Ui.Warn("令牌校验未通过，服务器没有返回任何角色。");
                PrintErrors();
                return 1;
            }

            Ui.Success($"令牌有效，账号下共有 {roles.Length} 个角色。");
        }

        return 0;
    }

    // ---------------------------------------------------------------- roles

    public static async Task<int> RolesAsync(OptionSet options)
    {
        Session? session = SessionStore.Load();
        if (session is null)
        {
            Ui.Error("尚未登录。请先运行 Dongnipp.exe login");
            return 1;
        }

        DongnippSDK.DongniUser user = session.ToUser();
        Errors.Clear();

        DongnippSDK.DongniRole[] roles = await user.ListRole();
        if (roles.Length == 0)
        {
            Ui.Error("没有获取到角色。令牌可能已失效。");
            PrintErrors();
            return 1;
        }

        if (options.Has("json"))
        {
            Console.WriteLine(JsonSerializer.Serialize(roles.Select(r => new
            {
                r.RoleSort,
                r.StudentName,
                r.UserType,
                r.SchoolName,
                r.GradeName,
                r.ClassName,
                r.StudentId
            }), JsonOutputOptions));
            return 0;
        }

        List<string[]> rows = [];
        for (int i = 0; i < roles.Length; i++)
        {
            DongnippSDK.DongniRole role = roles[i];
            rows.Add([
                (i + 1).ToString(),
                role.RoleSort,
                role.StudentName,
                role.UserType,
                role.SchoolName,
                $"{role.GradeName} {role.ClassName}".Trim(),
                role.RoleSort == session.SelectedRoleSort ? "← 默认" : string.Empty
            ]);
        }

        Ui.Table(["#", "RoleSort", "学生", "身份", "学校", "班级", "备注"], rows, [true, true, false, true, false, false, false]);
        Ui.Detail("用 Dongnipp.exe use <RoleSort> 切换默认角色。");

        return 0;
    }

    // ------------------------------------------------------------------ use

    public static async Task<int> UseAsync(OptionSet options)
    {
        string? sort = options.Positionals.FirstOrDefault() ?? options.Get("role");

        if (string.IsNullOrWhiteSpace(sort))
        {
            Ui.Error("用法：Dongnipp.exe use <RoleSort>");
            Ui.Detail("可先运行 Dongnipp.exe roles 查看每个角色对应的 RoleSort。");
            return 2;
        }

        Session? session = SessionStore.Load();
        if (session is null)
        {
            Ui.Error("尚未登录。请先运行 Dongnipp.exe login");
            return 1;
        }

        DongnippSDK.DongniUser user = session.ToUser();
        Errors.Clear();

        DongnippSDK.DongniRole[] roles = await user.ListRole();
        if (roles.Length == 0)
        {
            Ui.Error("没有获取到角色。令牌可能已失效。");
            PrintErrors();
            return 1;
        }

        DongnippSDK.DongniRole? target = roles.FirstOrDefault(r => r.RoleSort == sort);
        if (target is null)
        {
            Ui.Error($"没有 RoleSort = {sort} 的角色。");
            Ui.Detail("可用 RoleSort：" + string.Join("、", roles.Select(r => r.RoleSort)));
            return 1;
        }

        session.SelectedRoleSort = target.RoleSort;
        SessionStore.Save(session);

        Ui.Success($"默认角色已切换为 {target.StudentName}（RoleSort {target.RoleSort}）。");
        return 0;
    }

    // ---------------------------------------------------------------- exams

    public static async Task<int> ExamsAsync(OptionSet options)
    {
        Session? session = SessionStore.Load();
        if (session is null)
        {
            Ui.Error("尚未登录。请先运行 Dongnipp.exe login");
            return 1;
        }

        DongnippSDK.DongniUser user = session.ToUser();
        Errors.Clear();

        DongnippSDK.DongniRole[] roles = await user.ListRole();
        if (roles.Length == 0)
        {
            Ui.Error("没有获取到角色。令牌可能已失效。");
            PrintErrors();
            return 1;
        }

        DongnippSDK.DongniRole role = PickRole(roles, options.Get("role") ?? session.SelectedRoleSort);

        DongnippSDK.DongniExam[] exams = options.Has("all")
            ? await role.GetList()
            : await role.GetLatest();

        if (exams.Length == 0 && !options.Has("all"))
        {
            // “最近考试”接口偶尔会对家长角色返回 status != 0，
            // 完整考试列表用的是另一套参数，值得再试一次。
            Ui.Detail("最近考试接口没有返回数据，尝试完整考试列表…");
            exams = await role.GetList();

            if (exams.Length > 0)
            {
                Ui.Detail("已改用完整考试列表。");
            }
        }

        if (exams.Length == 0)
        {
            Ui.Error("没有获取到考试记录。");
            PrintErrors();
            Ui.Detail("可先运行 roles，确认当前角色是学生身份；家长角色请改用学生角色的 RoleSort。");
            return 1;
        }

        int? limit = options.GetInt("limit", 1, 500) ?? options.GetInt("latest", 1, 500);
        if (limit is not null && exams.Length > limit.Value)
        {
            exams = exams[..limit.Value];
        }

        if (options.Has("json"))
        {
            Console.WriteLine(JsonSerializer.Serialize(exams.Select(e => new
            {
                e.ExamId,
                e.ExamName,
                e.ExamType,
                StartDate = FormatTimestamp(e.StartDate),
                EndDate = FormatTimestamp(e.EndDate)
            }), JsonOutputOptions));
            return 0;
        }

        Ui.Info($"角色：{role.StudentName} / {role.SchoolName} {role.GradeName}{role.ClassName}");

        List<string[]> rows = [];
        for (int i = 0; i < exams.Length; i++)
        {
            DongnippSDK.DongniExam exam = exams[i];
            rows.Add([
                (i + 1).ToString(),
                exam.ExamId,
                exam.ExamName,
                exam.ExamType,
                FormatTimestamp(exam.StartDate),
                FormatTimestamp(exam.EndDate)
            ]);
        }

        Ui.Table(["#", "ExamId", "考试名称", "类型", "开始时间", "结束时间"], rows, [true, false, false, true, false, false]);
        Ui.Detail("用 Dongnipp.exe report --exam <序号或 ExamId> 查看某场考试的完整成绩。");

        return 0;
    }

    // --------------------------------------------------------------- report

    public static async Task<int> ReportAsync(OptionSet options, string? defaultFormat = null)
    {
        string format = (options.Get("format") ?? defaultFormat ?? "table").ToLowerInvariant();

        if (format is not ("table" or "md" or "json" or "xlsx"))
        {
            Ui.Error($"不支持的导出格式：{format}（可选 table、md、json、xlsx）");
            return 2;
        }

        Session? session = SessionStore.Load();
        if (session is null)
        {
            Ui.Error("尚未登录。请先运行 Dongnipp.exe login");
            return 1;
        }

        DongnippSDK.DongniUser user = session.ToUser();
        Errors.Clear();

        DongnippSDK.DongniRole[] roles = await user.ListRole();
        if (roles.Length == 0)
        {
            Ui.Error("没有获取到角色。令牌可能已失效，请重新登录。");
            PrintErrors();
            return 1;
        }

        DongnippSDK.DongniRole role = PickRole(roles, options.Get("role") ?? session.SelectedRoleSort);

        DongnippSDK.DongniExam[] exams = options.Has("all")
            ? await role.GetList()
            : await role.GetLatest();

        if (exams.Length == 0 && !options.Has("all"))
        {
            exams = await role.GetList();
        }

        if (exams.Length == 0)
        {
            Ui.Error("没有获取到考试记录。");
            PrintErrors();
            Ui.Detail("可先运行 roles，确认当前角色是学生身份；家长角色请改用学生角色的 RoleSort。");
            return 1;
        }

        DongnippSDK.DongniExam? selected = SelectExam(exams, options.Get("exam"));
        if (selected is null)
        {
            Ui.Error("没有找到匹配的考试。");
            Ui.Detail("可用序号：" + string.Join("、", exams.Select((e, i) => $"{i + 1}={e.ExamName}")));
            return 1;
        }

        DongnippSDK.DongniExam exam = selected;
        string? statId = string.IsNullOrWhiteSpace(options.Get("stat")) ? null : options.Get("stat");

        ReportData data = new()
        {
            Student = role.StudentName,
            School = role.SchoolName,
            Grade = role.GradeName,
            Class = role.ClassName,
            ExamId = exam.ExamId,
            ExamName = exam.ExamName,
            ExamDate = $"{FormatTimestamp(exam.StartDate)} ~ {FormatTimestamp(exam.EndDate)}",
            StatId = statId ?? "(默认)"
        };

        if (format == "table")
        {
            Ui.Info($"{data.Student} / {data.School} {data.Grade}{data.Class}");
            Ui.Info($"考试：{data.ExamName}（{data.ExamDate}）");
        }

        // 总分与总排名
        try
        {
            (string fullMark, string totalScore) = statId is null ? await exam.GetScore() : await exam.GetScore(statId);
            data.TotalFullMark = Clean(fullMark);
            data.TotalScore = Clean(totalScore);
        }
        catch (Exception ex)
        {
            data.Warnings.Add("总分：" + Explain(ex.Message));
        }

        try
        {
            data.TotalClassRank = Clean(statId is null ? await exam.GetClassRanking() : await exam.GetClassRanking(statId));
        }
        catch (Exception ex)
        {
            data.Warnings.Add("班级排名：" + Explain(ex.Message));
        }

        try
        {
            data.TotalGradeRank = Clean(statId is null ? await exam.GetExamRanking() : await exam.GetExamRanking(statId));
        }
        catch (Exception ex)
        {
            data.Warnings.Add("年级排名：" + Explain(ex.Message));
        }

        // 科目清单
        DongnippSDK.DongniCourse[] courses;
        try
        {
            courses = await role.GetCoursesList();
        }
        catch (Exception ex)
        {
            courses = [];
            data.Warnings.Add("科目列表：" + Explain(ex.Message));
        }

        string? courseSpec = options.Get("course");
        if (!string.IsNullOrWhiteSpace(courseSpec) && !courseSpec.Equals("all", StringComparison.OrdinalIgnoreCase))
        {
            courses = int.TryParse(courseSpec, out int courseId)
                ? courses.Where(c => c.CourseId == courseId).ToArray()
                : courses.Where(c => c.CourseName.Contains(courseSpec, StringComparison.OrdinalIgnoreCase)).ToArray();

            if (courses.Length == 0)
            {
                if (int.TryParse(courseSpec, out courseId) && courseId != 0)
                {
                    courses = [new DongnippSDK.DongniCourse(courseId, $"科目 {courseId}")];
                }
                else
                {
                    Ui.Error($"没有匹配的科目：{courseSpec}");
                    return 1;
                }
            }
        }

        if (courses.Length == 0 && !options.Has("all"))
        {
            data.Warnings.Add("未获取到科目列表，仅显示总分。");
        }

        foreach (DongnippSDK.DongniCourse course in courses)
        {
            ReportCourse row = new() { Course = course.CourseName, CourseId = course.CourseId };

            try
            {
                (string fullMark, string score) = statId is null
                    ? await exam.GetScore(course.CourseId)
                    : await exam.GetScore(statId, course.CourseId);

                row.FullMark = Clean(fullMark);
                row.Score = Clean(score);
            }
            catch (Exception ex)
            {
                row.Note = Explain(ex.Message);
            }

            try
            {
                row.ClassRank = Clean(statId is null
                    ? await exam.GetClassRanking(course.CourseId)
                    : await exam.GetClassRanking(statId, course.CourseId));
            }
            catch (Exception ex)
            {
                row.Note ??= Explain(ex.Message);
            }

            try
            {
                row.GradeRank = Clean(statId is null
                    ? await exam.GetExamRanking(course.CourseId)
                    : await exam.GetExamRanking(statId, course.CourseId));
            }
            catch (Exception ex)
            {
                row.Note ??= Explain(ex.Message);
            }

            data.Courses.Add(row);
        }

        if (data.Courses.Count == 0 && Errors.Messages.Count > 0)
        {
            data.Warnings.Add("部分查询失败：" + Explain(Errors.Messages[^1]));
        }

        bool anyScore = data.Courses.Any(c => c.Score != "—");
        decimal.TryParse(data.TotalScore, NumberStyles.Any, CultureInfo.InvariantCulture, out decimal parsedTotal);

        if (!anyScore && data.Courses.Count > 0 && parsedTotal == 0m)
        {
            data.Absent = true;
            Ui.Warn("缺考：该考试没有查询到你的作答记录。");
        }

        List<ScoreQuestion> questions = [];

        if (format == "xlsx")
        {
            StudentApi api = new(user, role);

            foreach (ReportCourse course in data.Courses)
            {
                if (course.CourseId == 0) continue;

                try
                {
                    List<QuestionItem> items = await api.GetQuestionAnalysisAsync(exam.ExamId, course.CourseId);
                    foreach (QuestionItem item in items)
                    {
                        questions.Add(new ScoreQuestion
                        {
                            CourseId = course.CourseId,
                            Course = course.Course,
                            Number = string.IsNullOrWhiteSpace(item.StructureNumber) ? item.Number : item.StructureNumber,
                            TypeName = item.TypeName,
                            FullMark = item.FullMark,
                            Score = item.Score,
                            MyAnswer = item.MyAnswer,
                            IsObjective = item.IsObjective
                        });
                    }
                }
                catch (Exception ex)
                {
                    data.Warnings.Add($"{course.Course} 逐题得分：" + Explain(ex.Message));
                }
            }
        }

        return Output(data, format, options.Get("out"), questions);
    }

    // --------------------------------------------------------------- logout

    public static async Task<int> LogoutAsync(OptionSet options)
    {
        Session? session = SessionStore.Load();

        if (session is not null && !options.Has("local-only"))
        {
            try
            {
                DongnippSDK.DongniUser user = session.ToUser();
                Errors.Clear();
                await user.Logout();

                if (user.IsLogon)
                {
                    Ui.Warn("服务器未确认注销，本地会话仍会被清除。");
                    PrintErrors();
                }
                else
                {
                    Ui.Success("已通知服务器注销当前令牌。");
                }
            }
            catch (Exception ex)
            {
                Ui.Warn("服务器注销失败：" + Explain(ex.Message));
            }
        }

        if (SessionStore.Delete())
        {
            Ui.Success("本地会话已清除。");
        }
        else
        {
            Ui.Info("本地没有已保存的会话。");
        }

        return 0;
    }

    // -------------------------------------------------------------- helpers

    private static readonly JsonSerializerOptions JsonOutputOptions = new()
    {
        WriteIndented = true,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    internal static DongnippSDK.DongniRole PickRole(DongnippSDK.DongniRole[] roles, string roleSort)
    {
        DongnippSDK.DongniRole? match = roles.FirstOrDefault(r => r.RoleSort == roleSort);
        if (match is not null)
        {
            return match;
        }

        if (roles.Length > 1)
        {
            Ui.Warn($"没有 RoleSort={roleSort} 的角色，已改用 {roles[0].RoleSort}（{roles[0].StudentName}）。");
        }

        return roles[0];
    }

    internal static DongnippSDK.DongniExam? SelectExam(DongnippSDK.DongniExam[] exams, string? spec)
    {
        if (string.IsNullOrWhiteSpace(spec))
        {
            return exams[0];
        }

        if (int.TryParse(spec, out int index) && index >= 1 && index <= exams.Length)
        {
            return exams[index - 1];
        }

        return exams.FirstOrDefault(e => e.ExamId == spec)
            ?? exams.FirstOrDefault(e => e.ExamName.Contains(spec, StringComparison.OrdinalIgnoreCase));
    }

    private static string Clean(string? value) => string.IsNullOrWhiteSpace(value) ? "—" : value.Trim();

    private static string FirstLine(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return "未知错误";
        return text.Split('\n', 2)[0].Trim();
    }

    internal static string FormatTimestamp(string raw)
    {
        if (long.TryParse(raw, out long milliseconds) && milliseconds > 0)
        {
            try
            {
                return DateTimeOffset.FromUnixTimeMilliseconds(milliseconds).ToLocalTime().ToString("yyyy-MM-dd HH:mm");
            }
            catch
            {
                // 超出范围的时间戳原样返回
            }
        }

        return string.IsNullOrWhiteSpace(raw) ? "—" : raw;
    }

    private static string MaskAccount(string account)
    {
        if (account.Length <= 4) return account;
        if (account.Length <= 7) return account[..3] + "****";
        return account[..3] + "****" + account[^4..];
    }

    internal static string? ReadSecret(string label)
    {
        Console.Write(label + "：");

        if (Console.IsInputRedirected)
        {
            return Console.ReadLine();
        }

        StringBuilder builder = new();

        while (true)
        {
            ConsoleKeyInfo key = Console.ReadKey(intercept: true);

            if (key.Key == ConsoleKey.Enter)
            {
                Console.WriteLine();
                break;
            }

            if (key.Key == ConsoleKey.Backspace)
            {
                if (builder.Length > 0)
                {
                    builder.Length--;
                    Console.Write("\b \b");
                }
                continue;
            }

            if (!char.IsControl(key.KeyChar))
            {
                builder.Append(key.KeyChar);
                Console.Write('*');
            }
        }

        return builder.ToString();
    }

    internal static void PrintErrors(int max = 3)
    {
        if (Errors.Messages.Count == 0)
        {
            Ui.Error("SDK 未返回具体错误信息，可加 --debug 重试。");
            return;
        }

        foreach (string message in Errors.Messages.TakeLast(max))
        {
            Ui.Error(Explain(message));
        }
    }

    /// <summary>
    /// 把 SDK 异常里夹带的服务器响应解析成人能直接看懂的一句话。
    /// 例如 {"status":10054,"message":"用户不存在或密码错误"} → “服务器返回：用户不存在或密码错误”。
    /// </summary>
    internal static string Explain(string? message)
    {
        if (string.IsNullOrWhiteSpace(message))
        {
            return "未知错误";
        }

        const string marker = "Remote server responded:";
        int index = message.IndexOf(marker, StringComparison.OrdinalIgnoreCase);

        if (index >= 0)
        {
            string body = message[(index + marker.Length)..].Trim();

            try
            {
                using JsonDocument document = JsonDocument.Parse(body);
                JsonElement root = document.RootElement;

                string? serverMessage = root.TryGetProperty("message", out JsonElement messageElement)
                    ? messageElement.ToString()
                    : null;

                string? code = root.TryGetProperty("error", out JsonElement errorElement)
                    ? errorElement.ToString()
                    : null;

                if (!string.IsNullOrWhiteSpace(serverMessage))
                {
                    return code is null
                        ? $"服务器返回：{serverMessage}"
                        : $"服务器返回：{serverMessage}（error {code}）";
                }
            }
            catch (JsonException)
            {
                // 响应不是 JSON，退化为首行文本
            }

            string firstBodyLine = body.Split('\n', 2)[0].Trim();
            return firstBodyLine.Length > 160 ? firstBodyLine[..160] + "…" : firstBodyLine;
        }

        string firstLine = message.Split('\n', 2)[0].Trim();
        if (firstLine.StartsWith("Coursed by:", StringComparison.OrdinalIgnoreCase))
        {
            string stripped = firstLine["Coursed by:".Length..].Trim();
            return stripped.Length > 0 ? stripped : firstLine;
        }

        return firstLine;
    }

    // --------------------------------------------------------------- output

    private static int Output(ReportData data, string format, string? outPath, List<ScoreQuestion> questions)
    {
        if (format == "table")
        {
            PrintReport(data);
            return 0;
        }

        if (format == "xlsx")
        {
            string xlsxPath = Path.GetFullPath(
                outPath ?? $"dongnipp-report-{data.ExamId}-{DateTime.Now:yyyyMMdd-HHmm}.xlsx");

            try
            {
                string? directory = Path.GetDirectoryName(xlsxPath);
                if (!string.IsNullOrEmpty(directory)) Directory.CreateDirectory(directory);

                ScoreWorkbookExporter.Export(data, questions, xlsxPath);
                Ui.Success($"已导出 XLSX：{xlsxPath}");
                return 0;
            }
            catch (Exception ex)
            {
                Ui.Error($"写入 XLSX 失败：{ex.Message}");
                return 1;
            }
        }

        string content;
        string extension;

        switch (format)
        {
            case "md":
                content = ToMarkdown(data);
                extension = "md";
                break;
            default:
                content = JsonSerializer.Serialize(ToJson(data), JsonOutputOptions);
                extension = "json";
                break;
        }

        string path = Path.GetFullPath(
            outPath ?? $"dongnipp-report-{data.ExamId}-{DateTime.Now:yyyyMMdd-HHmm}.{extension}");

        try
        {
            string? directory = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(directory))
            {
                Directory.CreateDirectory(directory);
            }

            File.WriteAllText(path, content, new UTF8Encoding(false));
            Ui.Success($"已导出 {format.ToUpperInvariant()}：{path}");
            return 0;
        }
        catch (Exception ex)
        {
            Ui.Error($"写入文件失败：{ex.Message}");
            return 1;
        }
    }

    private static void PrintReport(ReportData data)
    {
        Console.WriteLine();
        Ui.Table(
            ["项目", "值"],
            [
                ["学生", data.Student],
                ["学校", data.School],
                ["班级", $"{data.Grade}{data.Class}"],
                ["考试", data.ExamName],
                ["时间", data.ExamDate],
                ["状态", data.Absent ? "缺考（无作答记录）" : "已参加"]
            ],
            [false, false]);

        Console.WriteLine();
        Ui.Table(
            ["总分", "满分", "得分", "班级排名", "年级排名"],
            [[data.ExamName, data.TotalFullMark, data.TotalScore, data.TotalClassRank, data.TotalGradeRank]],
            [false, true, true, true, true]);

        if (data.Courses.Count > 0)
        {
            Console.WriteLine();
            Ui.Table(
                ["科目", "满分", "得分", "班级排名", "年级排名"],
                data.Courses.Select(c => new[] { c.Course, c.FullMark, c.Score, c.ClassRank, c.GradeRank }).ToList(),
                [false, true, true, true, true]);
        }

        foreach (string warning in data.Warnings)
        {
            Ui.Warn(warning);
        }

        if (data.TotalScore == "—" && data.Courses.Count == 0)
        {
            Ui.Warn("该考试可能尚未发布成绩，或账号无权查看。");
        }
    }

    private static string ToMarkdown(ReportData data)
    {
        StringBuilder builder = new();

        builder.AppendLine($"# {data.ExamName} · 成绩单");
        builder.AppendLine();
        builder.AppendLine($"- 学生：{data.Student}");
        builder.AppendLine($"- 学校：{data.School}");
        builder.AppendLine($"- 班级：{data.Grade}{data.Class}");
        builder.AppendLine($"- 考试时间：{data.ExamDate}");
        builder.AppendLine($"- 导出时间：{DateTime.Now:yyyy-MM-dd HH:mm}");
        builder.AppendLine();
        builder.AppendLine("## 总分");
        builder.AppendLine();
        builder.AppendLine("| 满分 | 得分 | 班级排名 | 年级排名 |");
        builder.AppendLine("| ---: | ---: | ---: | ---: |");
        builder.AppendLine($"| {data.TotalFullMark} | {data.TotalScore} | {data.TotalClassRank} | {data.TotalGradeRank} |");

        if (data.Courses.Count > 0)
        {
            builder.AppendLine();
            builder.AppendLine("## 各科成绩");
            builder.AppendLine();
            builder.AppendLine("| 科目 | 满分 | 得分 | 班级排名 | 年级排名 |");
            builder.AppendLine("| --- | ---: | ---: | ---: | ---: |");

            foreach (ReportCourse course in data.Courses)
            {
                builder.AppendLine($"| {Escape(course.Course)} | {course.FullMark} | {course.Score} | {course.ClassRank} | {course.GradeRank} |");
            }
        }

        if (data.Warnings.Count > 0)
        {
            builder.AppendLine();
            builder.AppendLine("## 查询提示");
            builder.AppendLine();
            foreach (string warning in data.Warnings)
            {
                builder.AppendLine($"- {warning}");
            }
        }

        builder.AppendLine();
        builder.AppendLine("> 由 Dongnipp CLI 生成，数据来自懂你教育平台接口。");
        return builder.ToString();

        static string Escape(string text) => text.Replace("|", "\\|");
    }

    private static object ToJson(ReportData data) => new
    {
        data.Student,
        data.School,
        grade = data.Grade,
        @class = data.Class,
        absent = data.Absent,
        exam = new
        {
            id = data.ExamId,
            name = data.ExamName,
            date = data.ExamDate,
            statId = data.StatId
        },
        totals = new
        {
            fullMark = data.TotalFullMark,
            score = data.TotalScore,
            classRank = data.TotalClassRank,
            gradeRank = data.TotalGradeRank
        },
        courses = data.Courses.Select(c => new
        {
            course = c.Course,
            fullMark = c.FullMark,
            score = c.Score,
            classRank = c.ClassRank,
            gradeRank = c.GradeRank,
            note = c.Note
        }),
        data.Warnings
    };
}

internal sealed class ReportData
{
    public string Student { get; set; } = "—";
    public string School { get; set; } = "—";
    public string Grade { get; set; } = string.Empty;
    public string Class { get; set; } = string.Empty;
    public string ExamId { get; set; } = string.Empty;
    public string ExamName { get; set; } = string.Empty;
    public string ExamDate { get; set; } = string.Empty;
    public string StatId { get; set; } = string.Empty;
    public string TotalFullMark { get; set; } = "—";
    public string TotalScore { get; set; } = "—";
    public string TotalClassRank { get; set; } = "—";
    public string TotalGradeRank { get; set; } = "—";
    public bool Absent { get; set; }
    public List<ReportCourse> Courses { get; } = [];
    public List<string> Warnings { get; } = [];
}

internal sealed class ReportCourse
{
    public int CourseId { get; set; }
    public string Course { get; set; } = string.Empty;
    public string FullMark { get; set; } = "—";
    public string Score { get; set; } = "—";
    public string ClassRank { get; set; } = "—";
    public string GradeRank { get; set; } = "—";
    public string? Note { get; set; }
}
