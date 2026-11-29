using System.Net;
using System.Text.RegularExpressions;
using LCX.Dongnipp.SDK;

namespace Dongnipp.CLI;

/// <summary>
/// 按学科导出「原卷」和「参考答案」，用于重新作答与巩固练习。
/// 题目来自学生端逐题分析接口与错题题库的完整题干，答案来自标准答案接口和题目详情。
/// </summary>
internal static class PaperCommand
{
    public static async Task<int> RunAsync(OptionSet options)
    {
        Session? session = SessionStore.Load();
        if (session is null)
        {
            Ui.Error("尚未登录。请先运行 Dongnipp.exe login");
            return 1;
        }

        DongnippSDK.DongniUser user = session.ToUser();
        Commands.Errors.Clear();

        DongnippSDK.DongniRole[] roles = await user.ListRole();
        if (roles.Length == 0)
        {
            Ui.Error("没有获取到角色。令牌可能已失效。");
            Commands.PrintErrors();
            return 1;
        }

        DongnippSDK.DongniRole role = Commands.PickRole(roles, options.Get("role") ?? session.SelectedRoleSort);

        DongnippSDK.DongniExam[] exams = await role.GetLatest();
        if (exams.Length == 0)
        {
            exams = await role.GetList();
        }

        if (exams.Length == 0)
        {
            Ui.Error("没有获取到考试记录。");
            Commands.PrintErrors();
            return 1;
        }

        DongnippSDK.DongniExam? selected = Commands.SelectExam(exams, options.Get("exam"));
        if (selected is null)
        {
            Ui.Error("没有找到匹配的考试。");
            return 1;
        }

        DongnippSDK.DongniExam exam = selected;
        List<DongnippSDK.DongniCourse> courses = (await role.GetCoursesList()).ToList();

        if (courses.Count == 0)
        {
            Ui.Error("没有获取到科目列表。");
            return 1;
        }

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
                Ui.Error($"没有匹配的科目：{courseSpec}（可用：{string.Join('、', courses.Select(c => c.CourseName))}）");
                return 1;
            }

            courses = picked;
        }

        StudentApi api = new(user, role);
        string? outOption = options.Get("out");
        bool single = courses.Count == 1;
        string target = ResolveDirectory(outOption, exam, single);
        string? explicitPaperPath = single && outOption?.EndsWith(".docx", StringComparison.OrdinalIgnoreCase) == true
            ? Path.GetFullPath(outOption)
            : null;
        Directory.CreateDirectory(target);

        bool bareAnswers = (options.Get("bare-answers") ?? string.Empty) is "true" or "1" or "yes";
        int exported = 0;
        List<string> warnings = [];

        foreach (DongnippSDK.DongniCourse course in courses)
        {
            try
            {
                List<QuestionItem> items = await api.GetQuestionAnalysisAsync(exam.ExamId, course.CourseId);
                if (items.Count == 0)
                {
                    warnings.Add($"{course.CourseName}：没有查到逐题数据，已跳过。");
                    continue;
                }

                items = items
                    .OrderBy(NumberKey)
                    .ThenBy(i => i.Number, StringComparer.Ordinal)
                    .ToList();

                string paperId = items.FirstOrDefault(i => !string.IsNullOrEmpty(i.PaperId))?.PaperId ?? string.Empty;
                Dictionary<string, string> answers = paperId.Length > 0
                    ? await api.GetStandardAnswersAsync(exam.ExamId, course.CourseId, paperId)
                    : [];

                List<WrongRow> rows = [];

                Ui.Detail($"正在抓取{course.CourseName}原题（共 {items.Count} 题，串行限速 {FetchPacer.IntervalMs}ms，失败自动重试）…");

                using SemaphoreSlim gate = new(4);
                await Task.WhenAll(items.Select(async item =>
                {
                    string correct = answers.TryGetValue(item.Number, out string? answer) ? answer : string.Empty;

                    WrongRow row = new()
                      {
                          CourseId = course.CourseId,
                          Course = course.CourseName,
                          Number = item.Number,
                          StructureNumber = item.StructureNumber,
                          QuestionId = item.QuestionId,
                          PaperId = item.PaperId.Length > 0 ? item.PaperId : paperId,
                          TypeName = item.TypeName,
                          MyAnswer = string.Empty,
                          CorrectAnswer = correct,
                          Score = item.Score,
                          FullMark = item.FullMark,
                          IsObjective = item.IsObjective,
                          IsWrong = false
                      };

                    await gate.WaitAsync();
                    try
                    {
                        QuestionDetail detail = await api.GetQuestionDetailAsync(exam.ExamId, course.CourseId, row.PaperId, new QuestionItem
                        {
                            Number = item.Number,
                            StructureNumber = item.StructureNumber,
                            QuestionId = item.QuestionId
                        });

                        await WrongCommand.InlineDetailImagesAsync(detail);
                        row.Detail = detail;
                        row.Stem = detail.StemText;

                        if (string.IsNullOrWhiteSpace(row.CorrectAnswer) || row.CorrectAnswer == "—")
                        {
                            row.CorrectAnswer = detail.AnswerSummary;
                        }
                    }
                    catch (Exception ex)
                    {
                        row.Stem = "（题干获取失败：" + Commands.Explain(ex.Message) + "）";
                        warnings.Add($"{course.CourseName} 第 {DisplayNumber(row)} 题：题干获取失败。");
                    }
                    finally
                    {
                        gate.Release();
                    }

                    lock (rows)
                    {
                        rows.Add(row);
                    }
                }));

                rows = rows
                    .OrderBy(NumberKey)
                    .ThenBy(r => r.Number, StringComparer.Ordinal)
                    .ToList();

                int contentCount = rows.Count(r => r.Detail is not null &&
                    (!string.IsNullOrWhiteSpace(r.Detail.StemHtml) || r.Detail.SubQuestions.Count > 0));

                if (contentCount == 0)
                {
                    warnings.Add($"{course.CourseName}：平台未向学生端开放该科题干（questionId 为空），已跳过。");
                    continue;
                }

                decimal fullMark = rows.Sum(r => r.FullMark);
                string baseName = Sanitize(course.CourseName);
                string paperPath = explicitPaperPath ?? Path.Combine(target, $"{baseName}-原卷.docx");
                string answerPath = explicitPaperPath is null
                    ? Path.Combine(target, $"{baseName}-答案.docx")
                    : Path.Combine(
                        Path.GetDirectoryName(explicitPaperPath) ?? target,
                        Path.GetFileNameWithoutExtension(explicitPaperPath) + "-答案.docx");

                WordExporter.ExportPaper(rows, role, exam, course.CourseName, fullMark, paperPath, withAnswers: false);
                WordExporter.ExportPaper(rows, role, exam, course.CourseName, fullMark, answerPath,
                    withAnswers: true, answersWithoutStem: bareAnswers);

                Ui.Detail(FetchPacer.Progress(rows.Count, rows.Count(r => r.Detail is not null)));
                Ui.Success($"{course.CourseName}：原卷 {paperPath}");
                Ui.Detail($"{course.CourseName}：答案 {answerPath}");
                exported += 2;
            }
            catch (Exception ex)
            {
                warnings.Add($"{course.CourseName}：{Commands.Explain(ex.Message)}");
            }
        }

        foreach (string warning in warnings)
        {
            Ui.Warn(warning);
        }

        if (exported == 0)
        {
            Ui.Error("没有导出任何文件。");
            return 1;
        }

        Ui.Success($"完成：共导出 {exported} 个 Word 文件。");
        return 0;
    }

    private static string ResolveDirectory(string? outOption, DongnippSDK.DongniExam exam, bool single)
    {
        if (!string.IsNullOrWhiteSpace(outOption))
        {
            string full = Path.GetFullPath(outOption);

            if (full.EndsWith(".docx", StringComparison.OrdinalIgnoreCase))
            {
                return Path.GetDirectoryName(full) ?? Directory.GetCurrentDirectory();
            }

            return full;
        }

        string name = Sanitize($"{exam.ExamName}-原卷与答案");
        return Path.GetFullPath(single ? Directory.GetCurrentDirectory() : Path.Combine(Directory.GetCurrentDirectory(), name));
    }

    private static string Sanitize(string name)
    {
        foreach (char c in Path.GetInvalidFileNameChars())
        {
            name = name.Replace(c, '-');
        }

        return name.Trim().TrimEnd('.');
    }

    private static string DisplayNumber(WrongRow row) =>
        string.IsNullOrWhiteSpace(row.StructureNumber) ? row.Number : row.StructureNumber;

    private static (int Parent, int Child) NumberKey(WrongRow row) =>
        NumberKey(row.StructureNumber, row.Number);

    private static (int Parent, int Child) NumberKey(QuestionItem item) =>
        NumberKey(item.StructureNumber, item.Number);

    private static (int Parent, int Child) NumberKey(string structureNumber, string number)
    {
        string display = string.IsNullOrWhiteSpace(structureNumber) ? number : structureNumber;
        Match match = Regex.Match(display, @"^(\d+)(?:\((\d+)\))?");
        if (!match.Success) return (int.MaxValue, 0);

        int parent = int.Parse(match.Groups[1].Value);
        int child = match.Groups[2].Success ? int.Parse(match.Groups[2].Value) : 0;
        return (parent, child);
    }
}
