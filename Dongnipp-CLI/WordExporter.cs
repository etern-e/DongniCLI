using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using LCX.Dongnipp.SDK;
using DocumentFormat.OpenXml;
using DocumentFormat.OpenXml.Packaging;
using A = DocumentFormat.OpenXml.Drawing;
using DW = DocumentFormat.OpenXml.Drawing.Wordprocessing;
using PIC = DocumentFormat.OpenXml.Drawing.Pictures;
using W = DocumentFormat.OpenXml.Wordprocessing;

namespace Dongnipp.CLI;

/// <summary>
/// 把错题清单导出成 Word（.docx）：可直接打印、也可继续编辑。
/// 版式按中文试卷讲评习惯：宋体五号正文、首行缩进两字符、题目图片居中。
/// </summary>
internal static class WordExporter
{
    private const long MaxImageWidth = 3_600_000;  // 约 10 cm
    private const long MaxImageHeight = 2_700_000; // 约 7.5 cm

    /// <summary>当前导出试卷的栏数：双栏时图片按栏宽限宽，避免出框。</summary>
    private static int _columns = 1;

    public static string Export(List<WrongRow> rows, List<WeakPoint> weakPoints, DongnippSDK.DongniRole role,
        DongnippSDK.DongniExam exam, string path, int wrongCount)
    {
        using WordprocessingDocument document = WordprocessingDocument.Create(path, WordprocessingDocumentType.Document);
        MainDocumentPart main = document.AddMainDocumentPart();
        main.Document = new W.Document(new W.Body());

        W.Body body = main.Document.Body!;

        DocumentSettingsPart settings = main.AddNewPart<DocumentSettingsPart>();
        settings.Settings = new W.Settings(new W.UpdateFieldsOnOpen { Val = true });

        body.Append(Centered("错题本", 44, bold: true, font: "黑体"));
        body.Append(Centered(exam.ExamName, 26, font: "宋体"));
        body.Append(Centered($"{role.StudentName}　{role.SchoolName}　{role.GradeName}{role.ClassName}", 21));
        body.Append(Centered($"{Commands.FormatTimestamp(exam.StartDate)}　共 {wrongCount} 道错题", 18, color: "666666"));
        body.Append(Spacer());

        body.Append(Centered("目　录", 30, bold: true, font: "黑体"));

        foreach (W.Paragraph paragraph in TocField(rows, weakPoints.Count > 0))
        {
            body.Append(paragraph);
        }

        if (weakPoints.Count > 0)
        {
            W.Paragraph weakHeading = Heading("优先复习 · 薄弱知识点", 30, 1);
            weakHeading.ParagraphProperties!.Append(new W.PageBreakBefore());
            body.Append(weakHeading);

            foreach (WeakPoint point in weakPoints.OrderBy(p => p.Grasp).Take(12))
            {
                body.Append(Bullet($"{point.Course} · {point.Name}（掌握度 {point.Grasp:P0}）"));
            }
        }

        bool firstCourse = true;

        foreach (IGrouping<string, WrongRow> group in rows.GroupBy(r => r.Course))
        {
            W.Paragraph heading = Heading($"{group.Key}　错 {group.Count(r => r.IsWrong)} 题", 32, 1);
            if (!firstCourse || weakPoints.Count == 0)
            {
                heading.ParagraphProperties ??= new W.ParagraphProperties();
                heading.ParagraphProperties.Append(new W.PageBreakBefore());
            }

            firstCourse = false;
            body.Append(heading);

            foreach (QuestionGroup item in GroupBuilder.Build(group))
            {
                body.Append(GroupHead(item));

                foreach (WrongRow row in item.Rows)
                {
                    string mine = row.MyAnswer.Length == 0 && !row.IsObjective
                        ? "（主观题，答案在原卷）"
                        : Display(row.MyAnswer);
                    string line = $"{GroupBuilder.Number(row)}　{row.TypeName.TrimEnd('.')}　{Trim(row.Score)}/{Trim(row.FullMark)}　我的答案：{mine}";

                    if (!item.HasContent)
                    {
                        line += $"　正确答案：{Display(row.CorrectAnswer)}";
                    }

                    body.Append(Bullet(line));
                }

                if (item.Detail is null)
                {
                    body.Append(Paragraph(item.Rows[0].Stem ?? "该题原题未向学生端开放，请翻阅试卷对照。", 21, color: "595959"));
                    continue;
                }

                if (!item.HasContent)
                {
                    body.Append(Paragraph("（该题题干平台未向学生端开放，请翻阅原卷。）", 21, color: "595959"));
                    continue;
                }

                AppendMaterial(body, main, item.Detail);
            }
        }

        body.Append(Spacer());
        body.Append(Centered("Dongnipp CLI · 数据来自懂你教育平台 · 仅供个人复习使用", 18, color: "808080"));

        body.Append(new W.SectionProperties(
            new W.PageSize { Width = 11906U, Height = 16838U },
            new W.PageMargin { Top = 1134, Bottom = 1134, Left = 1134, Right = 1134 }));

        main.Document.Save();
        return path;
    }

    /// <summary>
    /// 导出某一学科的原卷或参考答案：原卷只有题干与选项，答案卷附答案与解析。
    /// </summary>
    public static string ExportPaper(List<WrongRow> rows, DongnippSDK.DongniRole role, DongnippSDK.DongniExam exam,
        string course, decimal fullMark, string path, bool withAnswers, bool answersWithoutStem = false, int columns = 1)
    {
        _columns = columns == 2 ? 2 : 1;
        using WordprocessingDocument document = WordprocessingDocument.Create(path, WordprocessingDocumentType.Document);
        MainDocumentPart main = document.AddMainDocumentPart();
        main.Document = new W.Document(new W.Body());

        W.Body body = main.Document.Body!;

        body.Append(Centered(withAnswers ? "参考答案" : "原卷", 44, bold: true, font: "黑体"));
        body.Append(Centered(exam.ExamName, 26));
        body.Append(Centered($"{course}　满分 {Trim(fullMark)} 分　共 {rows.Count} 题", 21));
        body.Append(Spacer());
        body.Append(Paragraph(answersWithoutStem
            ? "说明：本卷题序来自平台逐题数据，仅列答案与解析，题面请对照原卷；图片已内嵌。"
            : "说明：本卷按平台逐题数据还原题序、题干与选项，版式与原卷可能略有差异；图片已内嵌。", 18, color: "595959"));
        body.Append(Spacer());

        if (withAnswers && answersWithoutStem)
        {
            body.Append(Paragraph("说明：本卷只列答案与解析，不重复题干。解析文字已用灰色底纹和下划线标出；答案与解析重复时只保留一处。", 18, color: "595959"));
            body.Append(Spacer());
        }
        else if (withAnswers)
        {
            body.Append(Paragraph("说明：先独立完成原卷，再对照本答案卷。解析文字已用灰色底纹和下划线标出；答案与解析重复时只保留一处。", 18, color: "595959"));
            body.Append(Spacer());
        }

        if (_columns == 2)
        {
            body.Append(ColumnBreakParagraph());
        }

        HashSet<string> seenMaterials = new(StringComparer.Ordinal);
        HashSet<string> seenOptionSignatures = new(StringComparer.Ordinal);

        List<QuestionGroup> all = GroupBuilder.Build(rows).ToList();
        List<PaperSection> sections = PaperSection.Split(all);
        int questionNo = 0;

        for (int si = 0; si < sections.Count; si++)
        {
            PaperSection part = sections[si];
            body.Append(PaperSectionHeader(si, part));

            foreach (QuestionGroup item in part.Items)
            {
                questionNo += 1;
                string prefix = $"{questionNo}.　";

                if (withAnswers && answersWithoutStem)
                {
                    body.Append(KvLine(prefix.Trim(), string.Empty));
                    AppendBareAnswers(body, item);
                    body.Append(Spacer());
                    continue;
                }

                if (item.Detail is null)
                {
                    body.Append(Paragraph(prefix + (item.Rows[0].Stem ?? "该题原题未向学生端开放，请翻阅试卷对照。"), 21, color: "595959", hanging: true));
                }
                else if (!item.HasContent)
                {
                    body.Append(Paragraph(prefix + "（该题题干平台未向学生端开放，请翻阅原卷。）", 21, color: "595959", hanging: true));
                }
                else
                {
                    AppendMaterial(body, main, item.Detail, withAnswers, prefix);

                    if (!withAnswers && NeedsAnswerSpace(item))
                    {
                        AppendAnswerLines(body, item);
                    }

                    if (withAnswers && item.Detail.SubQuestions.All(s =>
                            string.IsNullOrWhiteSpace(s.AnswerHtml) && string.IsNullOrWhiteSpace(s.ExplainHtml)))
                    {
                        foreach (WrongRow row in item.Rows)
                        {
                            if (!string.IsNullOrWhiteSpace(row.CorrectAnswer))
                            {
                                body.Append(KvLine($"答案（{GroupBuilder.Number(row)}）", Display(row.CorrectAnswer)));
                            }
                        }
                    }
                }

                if (!withAnswers)
                {
                    body.Append(Spacer());
                }
            }
        }

        body.Append(Spacer());
        body.Append(Centered("Dongnipp CLI · 数据来自懂你教育平台 · 仅供个人练习使用", 18, color: "808080"));
        body.Append(Centered("整理：刘晨翔（LCX）", 18, color: "808080"));

        W.SectionProperties section = new(
            new W.PageSize { Width = 11906U, Height = 16838U },
            new W.PageMargin { Top = 1134, Bottom = 1134, Left = 1134, Right = 1134 });

        if (_columns == 2)
        {
            section.Append(new W.Columns { ColumnCount = 2, Space = "425", EqualWidth = true });
        }

        body.Append(section);

        main.Document.Save();
        _columns = 1;
        return path;
    }

    private sealed class PaperSection
    {
        public string Title { get; init; } = string.Empty;
        public List<QuestionGroup> Items { get; } = [];

        public static List<PaperSection> Split(IEnumerable<QuestionGroup> groups)
        {
            List<PaperSection> sections = [];

            foreach (QuestionGroup group in groups)
            {
                string title = Category(group.TypeLabel);
                PaperSection? section = sections.FirstOrDefault(s => s.Title == title);
                if (section is null)
                {
                    section = new PaperSection { Title = title };
                    sections.Add(section);
                }

                section.Items.Add(group);
            }

            string[] order = { "选择题", "填空题", "阅读理解", "完形填空", "语法填空", "解答题", "作文题" };
            return sections
                .OrderBy(s => Array.IndexOf(order, s.Title) is int i && i >= 0 ? i : order.Length)
                .ToList();
        }

        private static string Category(string type)
        {
            if (type.Contains("选择", StringComparison.Ordinal)) return "选择题";
            if (type.Contains("完形", StringComparison.Ordinal)) return "完形填空";
            if (type.Contains("阅读", StringComparison.Ordinal)) return "阅读理解";
            if (type.Contains("语法", StringComparison.Ordinal)) return "语法填空";
            if (type.Contains("作文", StringComparison.Ordinal) || type.Contains("写作", StringComparison.Ordinal)) return "作文题";
            if (type.Contains("填空", StringComparison.Ordinal)) return "填空题";
            return "解答题";
        }
    }

    private static W.Paragraph PaperSectionHeader(int index, PaperSection section)
    {
        string[] cn = { "一", "二", "三", "四", "五", "六" };
        string numeral = index < cn.Length ? cn[index] : (index + 1).ToString();
        int count = section.Items.Sum(g => g.Rows.Count);
        decimal total = section.Items.SelectMany(g => g.Rows).Sum(r => r.FullMark);

        W.Paragraph paragraph = new();
        paragraph.ParagraphProperties = new W.ParagraphProperties(
            new W.KeepNext(),
            new W.SpacingBetweenLines { Before = "280", After = "80" });

        paragraph.Append(Run($"{numeral}、{section.Title}", 24, bold: true, font: "黑体"));
        paragraph.Append(Run($"（本大题共 {count} 小题，{Distribution(section)}，共 {Trim(total)} 分。{Hint(section.Title)}）", 21));
        return paragraph;
    }

    private static string Hint(string title) => title switch
    {
        "选择题" => "每小题给出的四个选项中，只有一项是符合题目要求的",
        "填空题" => "请把答案填写在题中横线上",
        "阅读理解" => "阅读下列材料，按要求作答",
        "完形填空" => "从每题所给选项中选出最佳选项",
        "语法填空" => "在空白处填入适当的内容",
        "作文题" => "根据要求写作",
        _ => "解答应写出文字说明、证明过程或演算步骤"
    };

    /// <summary>按实际分值生成“1–20 题每题 2 分，21–25 题每题 4 分”这类说明。</summary>
    private static string Distribution(PaperSection section)
    {
        List<WrongRow> rows = section.Items.SelectMany(g => g.Rows).ToList();
        if (rows.Count == 0)
        {
            return "每小题分值见题";
        }

        List<(int Start, int End, decimal Score)> runs = [];
        int start = 1;

        for (int i = 0; i < rows.Count; i++)
        {
            decimal score = rows[i].FullMark;
            bool last = i == rows.Count - 1;
            if (last || rows[i + 1].FullMark != score)
            {
                runs.Add((start, i + 1, score));
                start = i + 2;
            }
        }

        if (runs.Count == 1)
        {
            return $"每小题 {Trim(runs[0].Score)} 分";
        }

        return string.Join("，", runs.Select(r =>
            r.Start == r.End ? $"第 {r.Start} 题 {Trim(r.Score)} 分" : $"第 {r.Start}–{r.End} 题每题 {Trim(r.Score)} 分"));
    }

    /// <summary>大题标题：题号范围 + 题型 + 得分（原卷显示满分）。</summary>
    private static W.Paragraph GroupHead(QuestionGroup group, bool paper = false)
    {
        W.Paragraph paragraph = new();
        paragraph.ParagraphProperties = new W.ParagraphProperties(
            new W.ParagraphStyleId { Val = "Heading2" },
            new W.KeepNext(),
            new W.SpacingBetweenLines { Before = "240", After = "40" },
            new W.OutlineLevel { Val = 1 });

        paragraph.Append(Run(group.Label, 24, bold: true, font: "黑体"));

        string right = paper
            ? $"　{group.TypeLabel}　满分 {Trim(group.FullMark)} 分"
            : $"　{group.TypeLabel}　{Trim(group.Score)}/{Trim(group.FullMark)} 分";
        paragraph.Append(Run(right, 18, color: "8A6D3B"));
        return paragraph;
    }

    /// <summary>主观题在原卷上要留出书写区：解答题画横线，填空题留一格。</summary>
    private static bool NeedsAnswerSpace(QuestionGroup group)
    {
        string type = group.TypeLabel;
        if (type.Contains("选择", StringComparison.Ordinal) || type.Contains("多选", StringComparison.Ordinal))
        {
            return false;
        }

        return type.Contains("解答", StringComparison.Ordinal)
            || type.Contains("主观", StringComparison.Ordinal)
            || type.Contains("计算", StringComparison.Ordinal)
            || type.Contains("证明", StringComparison.Ordinal)
            || type.Contains("作文", StringComparison.Ordinal)
            || type.Contains("简答", StringComparison.Ordinal);
    }

    /// <summary>用段落底边框画出答题横线，打印时不会像下划线字符那样断行错位。</summary>
    private static void AppendAnswerLines(W.Body body, QuestionGroup group)
    {
        int lines = group.TypeLabel.Contains("填空", StringComparison.Ordinal) ? 2
            : group.TypeLabel.Contains("作文", StringComparison.Ordinal) ? 8
            : 4;

        for (int i = 0; i < lines; i++)
        {
            W.Paragraph line = new();
            line.ParagraphProperties = new W.ParagraphProperties(
                new W.Tabs(
                    new W.TabStop
                    {
                        Val = W.TabStopValues.Right,
                        Position = 8300,
                        Leader = W.TabStopLeaderCharValues.Underscore
                    }),
                new W.SpacingBetweenLines { Before = "120", After = "0", Line = "360", LineRule = W.LineSpacingRuleValues.Auto });
            line.Append(new W.Run(new W.Text("\t") { Space = SpaceProcessingModeValues.Preserve }));
            body.Append(line);
        }
    }

    /// <summary>答案卷精简模式：只输出小问答案与解析，不重复题干、材料与选项。</summary>
    private static void AppendBareAnswers(W.Body body, QuestionGroup group)
    {
        bool any = false;

        if (group.Detail is not null)
        {
            bool multi = group.Detail.SubQuestions.Count > 1;

            foreach (SubQuestion sub in group.Detail.SubQuestions)
            {
                if (string.IsNullOrWhiteSpace(sub.AnswerHtml) && string.IsNullOrWhiteSpace(sub.ExplainHtml))
                {
                    continue;
                }

                any = true;
                AppendSubAnswer(body, sub, multi ? $"（{sub.Index}）" : string.Empty);
            }
        }

        if (any)
        {
            return;
        }

        foreach (WrongRow row in group.Rows)
        {
            string answer = Display(row.CorrectAnswer ?? string.Empty).Trim();
            if (answer.Length == 0 || answer == "—")
            {
                continue;
            }

            body.Append(KvLine($"答案（{GroupBuilder.Number(row)}）", answer));
            any = true;
        }

        if (!any)
        {
            body.Append(Paragraph("（该题平台未提供答案。）", 18, color: "8A6D3B"));
        }
    }

    /// <summary>整道大题只渲染一次：材料、各小问题干与选项、答案与解析。</summary>
    private static void AppendMaterial(W.Body body, MainDocumentPart main, QuestionDetail detail, bool withAnswers = true, string? numberPrefix = null)
    {
        bool numbered = false;

        if (!string.IsNullOrWhiteSpace(detail.StemHtml))
        {
            foreach (Block block in Blocks(detail.StemHtml))
            {
                if (block.Image is null)
                {
                    if (block.Text.Trim().Length == 0)
                    {
                        continue;
                    }

                    string text = numberPrefix is not null && !numbered ? numberPrefix + block.Text : block.Text;
                    body.Append(BodyText(text, hanging: numberPrefix is not null && !numbered));
                    numbered = true;
                }
                else
                {
                    body.Append(ImageParagraph(main, block.Image, block.ImageName));
                }
            }
        }

        string stemNorm = Dedup.NormalizeHtml(detail.StemHtml);
        HashSet<string> seenOptions = new(StringComparer.Ordinal);

        foreach (SubQuestion sub in detail.SubQuestions)
        {
            string label = $"（{sub.Index}）";
            bool showLabel = detail.SubQuestions.Count > 1;
            bool descRepeatsStem = stemNorm.Length > 0 &&
                Dedup.NormalizeHtml(sub.DescHtml) == stemNorm;

            string signature = Dedup.OptionSignature(sub);
            bool optionsRepeated = signature.Length > 0 && !seenOptions.Add(signature);

            List<Block> descBlocks = descRepeatsStem ? new List<Block>() : Blocks(sub.DescHtml).ToList();
            bool descShort = descBlocks.Count == 1 && descBlocks[0].Image is null &&
                descBlocks[0].Text.Trim().Length <= 12 &&
                !optionsRepeated && sub.OptionsHtml.Count > 0 && _columns == 1;

            if (descShort)
            {
                // 小问只有“（ ）”这类占位时，与选项排在同一行，避免题号与选项各占一行。
            }
            else if (!descRepeatsStem)
            {
                // 小问的“（5）”只在首段出现一次；平台常把题干、补充说明、选项拆成多段。
                bool labelled = false;

                foreach (Block block in Blocks(sub.DescHtml))
                {
                    if (block.Image is null)
                    {
                        string bare = Regex.Replace(block.Text ?? string.Empty, @"[\s_＿\u00a0]", string.Empty);
                        if (bare.Length == 0 || bare == "（）" || bare == "()")
                        {
                            continue;
                        }
                    }

                    if (block.Image is not null)
                    {
                        if (!labelled && showLabel)
                        {
                            body.Append(BodyText(label));
                            labelled = true;
                        }

                        body.Append(ImageParagraph(main, block.Image, block.ImageName));
                        continue;
                    }

                    if (!labelled && block.Text.Trim().Length > 0)
                    {
                        string text = showLabel ? label + block.Text : block.Text;
                        if (numberPrefix is not null && !numbered)
                        {
                            text = numberPrefix + text;
                            numbered = true;
                            body.Append(BodyText(text, hanging: true));
                        }
                        else
                        {
                            body.Append(BodyText(text));
                        }

                        labelled = true;
                        continue;
                    }

                    body.Append(BodyText(block.Text));
                }
            }

            if (!optionsRepeated && sub.OptionsHtml.Count > 0)
            {
                if (TryTabOptions(sub, out List<string> cells))
                {
                    string? prefix = descShort && showLabel ? label + descBlocks[0].Text.Trim() : null;
                    body.Append(OptionRow(cells, prefix));
                }
                else
                {
                    // “（ ）”这类占位不再单独占一行，直接接选项。
                    foreach (string option in sub.OptionsHtml)
                    {
                        AppendOption(body, main, option);
                    }
                }
            }

            if (withAnswers && (!string.IsNullOrWhiteSpace(sub.AnswerHtml) || !string.IsNullOrWhiteSpace(sub.ExplainHtml)))
            {
                AppendSubAnswer(body, sub);
            }
        }
    }

    private static void AppendLabelled(W.Body body, string label, string html, bool highlight = false)
    {
        List<Block> blocks = Blocks(html).ToList();

        if (blocks.Count == 0)
        {
            return;
        }

        if (blocks.All(b => b.Image is null))
        {
            string text = string.Join("\n", blocks.Select(b => b.Text)).Trim();
            W.Paragraph line = KvLine(label, text);
            if (highlight) DecorateExplain(line);
            body.Append(line);
            return;
        }

        W.Paragraph labelLine = KvLine(label, string.Empty);
        if (highlight) DecorateExplain(labelLine);
        body.Append(labelLine);

        foreach (Block block in blocks)
        {
            W.Paragraph paragraph = block.Image is null
                ? BodyText(block.Text)
                : ImageParagraphForBody(block);

            if (highlight) DecorateExplain(paragraph);
            body.Append(paragraph);
        }
    }

    private static W.Paragraph ImageParagraphForBody(Block block)
    {
        // answer/explain 里的图片极少，直接按文本占位提示。
        return BodyText("［图片］");
    }

    private static void AppendSubAnswer(W.Body body, SubQuestion sub, string prefix = "")
    {
        string answer = HtmlToText(sub.AnswerHtml).Trim();
        string explain = HtmlToText(sub.ExplainHtml).Trim();
        string explainHtml = Dedup.StripLeadingAnswerHtml(answer, sub.ExplainHtml);
        string explainClean = HtmlToText(explainHtml).Trim();

        if (answer.Length > 0 && explainClean.Length > 0 && Dedup.IsAnswerExplainDuplicate(answer, explainClean))
        {
            AppendLabelled(body, prefix + "答案与解析", explainHtml, highlight: true);
            return;
        }

        if (answer.Length > 0)
        {
            AppendLabelled(body, prefix + "答案", sub.AnswerHtml);
        }

        if (explainClean.Length > 0 && !IsPlaceholder(explainClean))
        {
            AppendLabelled(body, prefix + "解析", explainHtml, highlight: true);
        }
    }

    private static bool IsPlaceholder(string text)
    {
        string value = text.Trim().TrimEnd('。', '.', '；', ';', ' ');
        return value is "略" or "无" or "见解析" or "略解";
    }

    private static string NormalizeText(string text)
    {
        return Regex.Replace(text, @"\s+", string.Empty)
            .Replace("：", ":")
            .Replace("，", ",")
            .Replace("。", ".")
            .Trim();
    }

    /// <summary>
    /// 目录域：域结果里先写入章节索引，保证任何阅读器都能看到目录；
    /// Word 打开时因 updateFieldsOnOpen 会自动刷新为带页码的标准目录。
    /// </summary>
    private static List<W.Paragraph> TocField(List<WrongRow> rows, bool hasWeakPoints)
    {
        List<W.Paragraph> entries = [];

        W.Paragraph first = TocEntryParagraph(0);
        first.Append(new W.Run(new W.FieldChar { FieldCharType = W.FieldCharValues.Begin, Dirty = true }));
        first.Append(new W.Run(new W.FieldCode { Text = " TOC \\o \"1-3\" \\h \\z \\u " }));
        first.Append(new W.Run(new W.FieldChar { FieldCharType = W.FieldCharValues.Separate }));
        first.Append(Run("打开 Word 后会自动补齐页码；以下为章节索引。", 17, color: "808080"));
        entries.Add(first);

        if (hasWeakPoints)
        {
            entries.Add(TocText("优先复习 · 薄弱知识点", 1));
        }

        foreach (IGrouping<string, WrongRow> group in rows.GroupBy(r => r.Course))
        {
            entries.Add(TocText($"{group.Key}　错 {group.Count(r => r.IsWrong)} 题", 1));

            foreach (QuestionGroup item in GroupBuilder.Build(group))
            {
                entries.Add(TocText(
                    $"{item.Label}　{item.TypeLabel}　{Trim(item.Score)}/{Trim(item.FullMark)} 分", 2));
            }
        }

        // 目录只是索引：把域结束符并进最后一条，避免多出一个空段落被顶到下一页形成空白页。
        W.Paragraph last = entries[^1];
        last.Append(new W.Run(new W.FieldChar { FieldCharType = W.FieldCharValues.End }));
        return entries;
    }

    private static W.Paragraph TocText(string text, int level)
    {
        W.Paragraph paragraph = TocEntryParagraph(level);
        paragraph.Append(Run(text, level == 1 ? 20 : 17, bold: level == 1, font: level == 1 ? "黑体" : "宋体",
            color: level == 1 ? "1F2937" : "4B5563"));
        return paragraph;
    }

    private static W.Paragraph TocEntryParagraph(int level)
    {
        W.Paragraph paragraph = new();
        paragraph.ParagraphProperties = new W.ParagraphProperties(
            new W.SpacingBetweenLines { Before = level == 1 ? "100" : "0", After = "10" },
            new W.Indentation { Left = level == 2 ? "420" : "0" });
        return paragraph;
    }

    private static W.Paragraph PageBreak()
    {
        W.Paragraph paragraph = new();
        paragraph.Append(new W.Run(new W.Break { Type = W.BreakValues.Page }));
        return paragraph;
    }

    private static W.Paragraph Heading(string text, int size, int level = 1)
    {
        W.Paragraph paragraph = new();
        paragraph.ParagraphProperties = new W.ParagraphProperties(
            new W.ParagraphStyleId { Val = $"Heading{level}" },
            new W.KeepNext(),
            new W.SpacingBetweenLines { Before = "240", After = "120" },
            new W.OutlineLevel { Val = level - 1 });

        paragraph.Append(Run(text, size, bold: true, font: "黑体"));
        return paragraph;
    }

    private static readonly Regex MathPattern = new(
        @"\\\(([\s\S]*?)\\\)|\\\[([\s\S]*?)\\\]|\$([^$\n]+)\$",
        RegexOptions.Compiled);

    /// <summary>
    /// 把一行文字按 LaTeX 公式切开：普通文字走 Run，公式走 Word 原生 OMML。
    /// </summary>
    private static void AppendRich(W.Paragraph paragraph, string text, int size, bool bold = false, string? color = null)
    {
        if (string.IsNullOrEmpty(text))
        {
            return;
        }

        int cursor = 0;

        foreach (Match match in MathPattern.Matches(text))
        {
            AppendPlain(paragraph, text[cursor..match.Index], size, bold, color);

            string latex = match.Groups[1].Success ? match.Groups[1].Value
                : match.Groups[2].Success ? match.Groups[2].Value
                : match.Groups[3].Value;

            try
            {
                if (LatexOmml.TryPlain(latex, out string plain))
                {
                    paragraph.Append(Run(plain, size, bold: bold, color: color));
                }
                else
                {
                    paragraph.Append(LatexOmml.Build(latex, size));
                }
            }
            catch
            {
                paragraph.Append(Run(latex, size, bold: bold, color: color));
            }

            cursor = match.Index + match.Length;
        }

        AppendPlain(paragraph, text[cursor..], size, bold, color);
    }

    private static void AppendPlain(W.Paragraph paragraph, string text, int size, bool bold, string? color = null)
    {
        if (string.IsNullOrEmpty(text))
        {
            return;
        }

        string clean = ToDisplayMath(text);
        string[] lines = clean.Split('\n');

        for (int i = 0; i < lines.Length; i++)
        {
            if (i > 0)
            {
                paragraph.Append(new W.Break());
            }

            if (lines[i].Length > 0)
            {
                AppendMathLine(paragraph, lines[i], size, bold, color);
            }
        }
    }

    private static W.Paragraph BodyText(string text, bool indent = true, bool bold = false, bool hanging = false)
    {
        W.Paragraph paragraph = new();
        paragraph.ParagraphProperties = new W.ParagraphProperties(
            new W.SpacingBetweenLines { Line = "360", LineRule = W.LineSpacingRuleValues.Auto, After = "40" });

        if (hanging)
        {
            paragraph.ParagraphProperties.Append(new W.Indentation { Left = "630", Hanging = "630" });
        }
        else if (indent)
        {
            paragraph.ParagraphProperties.Append(new W.Indentation { FirstLine = "420" });
        }

        AppendRich(paragraph, text, 21, bold);
        return paragraph;
    }

    private static W.Paragraph OptionText(string text)
    {
        W.Paragraph paragraph = new();
        paragraph.ParagraphProperties = new W.ParagraphProperties(
            new W.SpacingBetweenLines { Line = "340", LineRule = W.LineSpacingRuleValues.Auto, After = "20" },
            new W.Indentation { Left = "420", Hanging = "210" });

        AppendRich(paragraph, text, 20);
        return paragraph;
    }

    private static W.Paragraph KvLine(string label, string text, string? contentColor = null)
    {
        W.Paragraph paragraph = new();
        paragraph.ParagraphProperties = new W.ParagraphProperties(
            new W.SpacingBetweenLines { Line = "340", LineRule = W.LineSpacingRuleValues.Auto, Before = "40", After = "20" });

        paragraph.Append(Run($"{label}：", 19, bold: true, color: "374151"));
        AppendRich(paragraph, text, 19, color: contentColor);
        return paragraph;
    }

    /// <summary>解析统一加下划线与浅灰底纹，和正文区分。</summary>
    private static void DecorateExplain(W.Paragraph paragraph)
    {
        W.ParagraphProperties properties = paragraph.ParagraphProperties ??= new W.ParagraphProperties();
        if (!properties.Elements<W.Shading>().Any())
        {
            properties.PrependChild(new W.Shading
            {
                Val = W.ShadingPatternValues.Clear,
                Color = "auto",
                Fill = "EDEDED"
            });
        }

        foreach (W.Run run in paragraph.Descendants<W.Run>())
        {
            run.RunProperties ??= new W.RunProperties();
            run.RunProperties.Append(new W.Underline { Val = W.UnderlineValues.Single });
            run.RunProperties.Append(new W.Shading
            {
                Val = W.ShadingPatternValues.Clear,
                Color = "auto",
                Fill = "EDEDED"
            });
        }
    }

    private static W.Paragraph Bullet(string text)
    {
        W.Paragraph paragraph = new();
        paragraph.ParagraphProperties = new W.ParagraphProperties(
            new W.SpacingBetweenLines { After = "20" },
            new W.Indentation { Left = "420" });

        paragraph.Append(Run("· " + text, 20));
        return paragraph;
    }

    private static W.Paragraph Centered(string text, int size, bool bold = false, string font = "宋体", string? color = null)
    {
        W.Paragraph paragraph = new();
        paragraph.ParagraphProperties = new W.ParagraphProperties(
            new W.Justification { Val = W.JustificationValues.Center },
            new W.SpacingBetweenLines { After = size >= 40 ? "120" : "40" });

        paragraph.Append(Run(text, size, bold, font, color));
        return paragraph;
    }

    private static W.Paragraph Spacer() =>
        new(new W.ParagraphProperties(new W.SpacingBetweenLines { After = "120" }));

    private static W.Paragraph Paragraph(string text, int size, string? color = null, bool hanging = false)
    {
        W.Paragraph paragraph = new();
        if (hanging)
        {
            paragraph.ParagraphProperties = new W.ParagraphProperties(
                new W.Indentation { Left = "630", Hanging = "630" },
                new W.SpacingBetweenLines { After = "40" });
        }

        AppendRich(paragraph, text, size, color: color);
        return paragraph;
    }

    private static W.Run Run(string text, int size, bool bold = false, string font = "宋体", string? color = null, bool italic = false)
    {
        W.RunProperties properties = new()
        {
            RunFonts = new W.RunFonts { Ascii = "Times New Roman", HighAnsi = "Times New Roman", EastAsia = font },
            FontSize = new W.FontSize { Val = size.ToString() },
            FontSizeComplexScript = new W.FontSizeComplexScript { Val = size.ToString() }
        };

        if (bold)
        {
            properties.Append(new W.Bold());
        }

        if (italic)
        {
            properties.Append(new W.Italic());
        }

        if (color is not null)
        {
            properties.Append(new W.Color { Val = color });
        }

        W.Text runText = new(text) { Space = SpaceProcessingModeValues.Preserve };
        return new W.Run(properties, runText);
    }


    private static readonly Regex MathTokenPattern = new(
        @"[A-Za-z0-9α-ωΑ-Ω₀-₉+\-=×÷()（）_^.,:;]+",
        RegexOptions.Compiled);

    private static readonly Regex MathContextPattern = new(
        @"[0-9+\-=×÷()（）_^.,:;₀-₉]",
        RegexOptions.Compiled);

    private static readonly Regex VariablePattern = new(
        @"(?<![A-Za-z])([a-zα-ω])(?![A-Za-z])",
        RegexOptions.Compiled);

    /// <summary>
    /// 普通文字里只把数学上下文（含数字、运算符、括号、下标）中的独立字母按变量斜体；
    /// 数字、运算符、括号保持正体，英文单词与冠词不做斜体。
    /// </summary>
    private static void AppendMathLine(W.Paragraph paragraph, string line, int size, bool bold, string? color)
    {
        int cursor = 0;

        foreach (Match token in MathTokenPattern.Matches(line))
        {
            if (token.Index > cursor)
            {
                paragraph.Append(Run(line[cursor..token.Index], size, bold: bold, color: color));
            }

            string value = token.Value;

            if (!MathContextPattern.IsMatch(value))
            {
                paragraph.Append(Run(value, size, bold: bold, color: color));
            }
            else
            {
                int vc = 0;

                foreach (Match variable in VariablePattern.Matches(value))
                {
                    if (variable.Index > vc)
                    {
                        paragraph.Append(Run(value[vc..variable.Index], size, bold: bold, color: color));
                    }

                    paragraph.Append(Run(variable.Value, size, bold: bold, color: color, italic: true));
                    vc = variable.Index + variable.Length;
                }

                if (vc < value.Length)
                {
                    paragraph.Append(Run(value[vc..], size, bold: bold, color: color));
                }
            }

            cursor = token.Index + value.Length;
        }

        if (cursor < line.Length)
        {
            paragraph.Append(Run(line[cursor..], size, bold: bold, color: color));
        }
    }

    /// <summary>完形、阅读等小题选项多为单词：四个选项用制表位排成一行，省一半版面。</summary>
    private static bool TryTabOptions(SubQuestion sub, out List<string> cells)
    {
        cells = sub.OptionsHtml
            .Select(option => HtmlToText(option).Trim())
            .Where(text => text.Length > 0)
            .ToList();

        if (cells.Count != 4)
        {
            return false;
        }

        // 按显示宽度判断（中文按 2 计）：超过一列宽度就会互相压字，退回逐行排版。
        int limit = _columns == 2 ? 8 : 15;
        return cells.All(cell => DisplayWidth(cell) <= limit);
    }

    private static int DisplayWidth(string text)
    {
        int width = 0;

        foreach (char c in text)
        {
            width += c > 0x2E7F ? 2 : 1;
        }

        return width;
    }

    private static W.Paragraph OptionRow(List<string> cells, string? prefix = null)
    {
        int[] stops = prefix is null
            ? (_columns == 2 ? new[] { 1100, 2200, 3300 } : new[] { 2075, 4150, 6225 })
            : new[] { 2100, 4000, 5900, 7800 };

        W.Paragraph paragraph = new();
        paragraph.ParagraphProperties = new W.ParagraphProperties(
            new W.Tabs(stops.Select(pos => new W.TabStop { Val = W.TabStopValues.Left, Position = pos }).ToArray()),
            new W.SpacingBetweenLines { Before = "40", After = "10" },
            new W.Indentation { Left = prefix is null ? "420" : "0" });

        if (prefix is not null)
        {
            AppendRich(paragraph, prefix, 18);
        }

        for (int i = 0; i < cells.Count; i++)
        {
            if (i > 0)
            {
                paragraph.Append(new W.Run(new W.TabChar()));
            }

            AppendRich(paragraph, cells[i], 20);
        }

        return paragraph;
    }

    private static void AppendOption(W.Body body, MainDocumentPart main, string html)
    {
        W.Paragraph? label = null;

        foreach (Block block in Blocks(html))
        {
            if (block.Image is null)
            {
                if (label is null)
                {
                    label = new W.Paragraph();
                    label.ParagraphProperties = new W.ParagraphProperties(
                        new W.SpacingBetweenLines { Before = "40", After = "10" },
                        new W.Indentation { Left = "420", Hanging = "210" });
                    body.Append(label);
                }

                AppendRich(label, block.Text, 20);
            }
            else
            {
                body.Append(ImageParagraph(main, block.Image, block.ImageName, compact: true));
            }
        }
    }

    /// <summary>连续分节：让标题、说明保持通栏，正文从下一节开始分栏。</summary>
    private static W.Paragraph ColumnBreakParagraph()
    {
        W.Paragraph paragraph = new();
        paragraph.ParagraphProperties = new W.ParagraphProperties(
            new W.SectionProperties(
                new W.PageSize { Width = 11906U, Height = 16838U },
                new W.PageMargin { Top = 1134, Bottom = 1134, Left = 1134, Right = 1134 },
                new W.Columns { ColumnCount = 1, Space = "425" },
                new W.SectionType { Val = W.SectionMarkValues.Continuous }));
        return paragraph;
    }

    private static W.Paragraph ImageParagraph(MainDocumentPart main, byte[] bytes, string name, bool compact = false)
    {
        W.Paragraph paragraph = new();
        paragraph.ParagraphProperties = new W.ParagraphProperties(
            new W.Justification { Val = W.JustificationValues.Center },
            new W.SpacingBetweenLines { Before = compact ? "10" : "80", After = compact ? "40" : "80" });

        paragraph.Append(ImageRun(main, bytes, name));
        return paragraph;
    }

    private static W.Run ImageRun(MainDocumentPart main, byte[] bytes, string name)
    {
        long width;
        long height;

        if (bytes.Length > 24 && bytes[0] == 0x89 && bytes[1] == 0x50)
        {
            width = ((long)bytes[16] << 24 | (long)bytes[17] << 16 | (long)bytes[18] << 8 | bytes[19]) * 9525;
            height = ((long)bytes[20] << 24 | (long)bytes[21] << 16 | (long)bytes[22] << 8 | bytes[23]) * 9525;
        }
        else
        {
            width = 3_600_000;
            height = 2_400_000;
        }

        long maxWidth = _columns == 2 ? 2_600_000 : MaxImageWidth;   // 双栏约 7.2 cm

        if (width > maxWidth)
        {
            height = height * maxWidth / width;
            width = maxWidth;
        }

        if (height > MaxImageHeight)
        {
            width = width * MaxImageHeight / height;
            height = MaxImageHeight;
        }

        PartTypeInfo type = bytes.Length > 3 && bytes[0] == 0x89 && bytes[1] == 0x50 ? ImagePartType.Png
            : bytes.Length > 2 && bytes[0] == 0xFF && bytes[1] == 0xD8 ? ImagePartType.Jpeg
            : bytes.Length > 2 && bytes[0] == 0x47 && bytes[1] == 0x49 ? ImagePartType.Gif
            : ImagePartType.Png;
        ImagePart imagePart = main.AddImagePart(type);
        using MemoryStream stream = new(bytes);
        imagePart.FeedData(stream);

        string relationshipId = main.GetIdOfPart(imagePart);
        uint id = (uint)(main.ImageParts.Count() + 1);

        return new W.Run(new W.Drawing(
            new DW.Inline(
                new DW.Extent { Cx = width, Cy = height },
                new DW.EffectExtent { LeftEdge = 0, TopEdge = 0, RightEdge = 0, BottomEdge = 0 },
                new DW.DocProperties { Id = id, Name = $"Picture {id}" },
                new DW.NonVisualGraphicFrameDrawingProperties(new A.GraphicFrameLocks { NoChangeAspect = true }),
                new A.Graphic(
                    new A.GraphicData(
                        new PIC.Picture(
                            new PIC.NonVisualPictureProperties(
                                new PIC.NonVisualDrawingProperties { Id = 0U, Name = name },
                                new PIC.NonVisualPictureDrawingProperties()),
                            new PIC.BlipFill(
                                new A.Blip { Embed = relationshipId },
                                new A.Stretch(new A.FillRectangle())),
                            new PIC.ShapeProperties(
                                new A.Transform2D(
                                    new A.Offset { X = 0, Y = 0 },
                                    new A.Extents { Cx = width, Cy = height }),
                                new A.PresetGeometry(new A.AdjustValueList()) { Preset = A.ShapeTypeValues.Rectangle }))
                        )
                        { Uri = "http://schemas.openxmlformats.org/drawingml/2006/picture" })
            )
            { DistanceFromTop = 0U, DistanceFromBottom = 0U, DistanceFromLeft = 0U, DistanceFromRight = 0U }));
    }

    private sealed class Block
    {
        public string Text { get; init; } = string.Empty;
        public byte[]? Image { get; init; }
        public string ImageName { get; init; } = "image.png";
    }

    /// <summary>
    /// 把题目 HTML 拆成文字段落与 data URI 图片。
    /// </summary>
    /// <summary>平台用“带下划线的空格”表示填空，转文本时必须还原成横线，否则空会消失。</summary>
    private static string RestoreBlanks(string html)
    {
        if (string.IsNullOrWhiteSpace(html))
        {
            return html;
        }

        html = Regex.Replace(html, @"<(u|ins)\b[^>]*>([\s\S]*?)</\1>", match =>
        {
            string inner = WebUtility.HtmlDecode(Regex.Replace(match.Groups[2].Value, "<[^>]+>", string.Empty))
                .Replace('\u00A0', ' ').Replace('\u200B', ' ').Trim();
            return inner.Length == 0 ? "______" : inner;
        }, RegexOptions.IgnoreCase);

        return Regex.Replace(html,
            @"<span\b[^>]*text-decoration[^>]*underline[^>]*>([\s\S]*?)</span>",
            match =>
            {
                string inner = WebUtility.HtmlDecode(Regex.Replace(match.Groups[1].Value, "<[^>]+>", string.Empty))
                    .Replace('\u00A0', ' ').Replace('\u200B', ' ').Trim();
                return inner.Length == 0 ? "______" : inner;
            },
            RegexOptions.IgnoreCase);
    }

    private static IEnumerable<Block> Blocks(string html)
    {
        if (string.IsNullOrWhiteSpace(html))
        {
            yield break;
        }

        html = RestoreBlanks(html);
        html = Regex.Replace(html, @"^(\s*<p[^>]*text-align\s*:\s*center[^>]*>\s*(?:<[^>]+>)*\s*[A-DＡ-Ｄ]\s*(?:</[^>]+>)*\s*</p>)+", string.Empty, RegexOptions.IgnoreCase);
        html = Regex.Replace(html, @"<script[\s\S]*?</script>", string.Empty, RegexOptions.IgnoreCase);

        MatchCollection images = Regex.Matches(html, @"<img\b[^>]*>", RegexOptions.IgnoreCase);
        int cursor = 0;

        foreach (Match image in images)
        {
            string text = HtmlToText(html[cursor..image.Index]);
            foreach (string line in text.Split('\n'))
            {
                if (!string.IsNullOrWhiteSpace(line))
                {
                    yield return new Block { Text = line.Trim() };
                }
            }

            Match source = Regex.Match(image.Value, @"src\s*=\s*[""']([^""']+)[""']", RegexOptions.IgnoreCase);
            if (source.Success && source.Groups[1].Value.StartsWith("data:", StringComparison.Ordinal))
            {
                string data = source.Groups[1].Value;
                int comma = data.IndexOf(',');
                if (comma > 0 && data[..comma].Contains("base64"))
                {
                    byte[]? bytes = null;

                    try
                    {
                        bytes = Convert.FromBase64String(data[(comma + 1)..]);
                    }
                    catch (FormatException)
                    {
                        bytes = null;
                    }

                    if (bytes is not null)
                    {
                        yield return new Block { Image = bytes, ImageName = $"image{image.Index}.png" };
                    }
                }
            }

            cursor = image.Index + image.Length;
        }

        string tail = HtmlToText(html[cursor..]);
        foreach (string line in tail.Split('\n'))
        {
            if (!string.IsNullOrWhiteSpace(line))
            {
                yield return new Block { Text = line.Trim() };
            }
        }
    }

    private static string HtmlToText(string html)
    {
        html = RestoreBlanks(html);
        string text = Regex.Replace(html, @"<br\s*/?>|</p>|</div>|</li>", "\n", RegexOptions.IgnoreCase);
        text = Regex.Replace(text, "<[^>]+>", string.Empty);
        text = WebUtility.HtmlDecode(text);
        text = text.Replace('\u00A0', ' ');
        text = Regex.Replace(text, @"[ \t]+", " ");
        text = Regex.Replace(text, @"\n{2,}", "\n");
        text = Regex.Replace(text, @"\\(?=\r?\n|$)", string.Empty);
        return text.Trim();
    }

    /// <summary>
    /// Word 里保留公式的最简做法：去掉 \( \) 包裹，把常见 LaTeX 记号转成 Unicode。
    /// </summary>
    private static string ToDisplayMath(string text)
    {
        string value = text.Replace(@"\(", string.Empty).Replace(@"\)", string.Empty)
                           .Replace(@"\[", string.Empty).Replace(@"\]", string.Empty);

        value = value.Replace(@"\times", "×").Replace(@"\cdot", "·")
                     .Replace(@"\le", "≤").Replace(@"\leq", "≤")
                     .Replace(@"\ge", "≥").Replace(@"\geq", "≥")
                     .Replace(@"\pi", "π").Replace(@"\alpha", "α")
                     .Replace(@"\beta", "β").Replace(@"\theta", "θ")
                     .Replace(@"\sqrt", "√").Replace(@"\infty", "∞")
                     .Replace(@"\mathbf{R}", "R").Replace(@"\mathrm{R}", "R");

        value = Regex.Replace(value, @"\\[a-zA-Z]+", string.Empty);
        value = value.Replace("{", string.Empty).Replace("}", string.Empty);
        return value;
    }

    private static string Display(string value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return "—";
        }

        string text = Regex.Replace(value.Trim(), @"\s+", " ");
        text = Regex.Replace(text, @"\\+$", string.Empty).TrimEnd();
        if (text.Length <= 200)
        {
            return text;
        }

        int cut = 200;
        int open = text.LastIndexOf("\\(", StringComparison.Ordinal);
        int close = text.LastIndexOf("\\)", StringComparison.Ordinal);
        if (open > close && open > 0 && open <= cut)
        {
            cut = open;
        }

        string head = text[..cut].TrimEnd().TrimEnd('\\');
        return head + "…";
    }

    private static string Trim(decimal value) =>
        value == decimal.Truncate(value) ? value.ToString("0") : value.ToString("0.##");
}
