using System.Globalization;
using DocumentFormat.OpenXml;
using DocumentFormat.OpenXml.Packaging;
using S = DocumentFormat.OpenXml.Spreadsheet;

namespace Dongnipp.CLI;

/// <summary>
/// 成绩单 XLSX：总分 → 分科 → 选择题/解答题分类得分 → 逐题明细（0 分标红）。
/// </summary>
internal static class ScoreWorkbookExporter
{
    private const uint StyleDefault = 0;
    private const uint StyleHeader = 1;
    private const uint StyleTitle = 2;
    private const uint StyleNumber = 3;
    private const uint StylePercent = 4;
    private const uint StyleZero = 5;
    private const uint StyleBold = 6;
    private const uint StyleBoldNumber = 7;
    private const uint StyleTotal = 8;
    private const uint StyleTitleCenter = 9;
    private const uint StyleZeroNumber = 10;
    private const uint StyleZeroPercent = 11;
    private const uint StyleCenter = 12;
    private const uint StyleZeroCenter = 13;

    public static void Export(ReportData report, List<ScoreQuestion> questions, string path)
    {
        using SpreadsheetDocument document = SpreadsheetDocument.Create(path, SpreadsheetDocumentType.Workbook);
        WorkbookPart workbookPart = document.AddWorkbookPart();
        workbookPart.Workbook = new S.Workbook();

        WorkbookStylesPart stylesPart = workbookPart.AddNewPart<WorkbookStylesPart>();
        stylesPart.Stylesheet = BuildStyles();

        S.Sheets sheets = new();

        AddSheet(workbookPart, sheets, "成绩总览", 1, BuildOverview(report), freezeHeaderRow: 0);

        if (!report.Absent)
        {
            AddSheet(workbookPart, sheets, "分类得分", 2, BuildCategorySheet(report, questions), freezeHeaderRow: 2);
            AddSheet(workbookPart, sheets, "逐题明细", 3, BuildDetailSheet(questions), freezeHeaderRow: 1);
        }

        workbookPart.Workbook.Append(sheets);
        workbookPart.Workbook.Save();
    }

    private static void AddSheet(WorkbookPart workbookPart, S.Sheets sheets, string name, uint id,
        S.Worksheet worksheet, int freezeHeaderRow)
    {
        WorksheetPart worksheetPart = workbookPart.AddNewPart<WorksheetPart>();
        worksheetPart.Worksheet = worksheet;
        worksheetPart.Worksheet.Save();

        sheets.Append(new S.Sheet
        {
            Id = workbookPart.GetIdOfPart(worksheetPart),
            SheetId = id,
            Name = name
        });
    }

    private static S.Worksheet BuildOverview(ReportData report)
    {
        S.Worksheet worksheet = new();

        List<(int Row, S.Cell[] Cells)> rows = new();
        int row = 1;

        rows.Add((row++, [Text("A1", "成绩单", StyleTitleCenter)]));
        rows.Add((row++, [Text("A2", "学生", StyleBold), Text("B2", report.Student), Text("D2", "考试", StyleBold), Text("E2", report.ExamName)]));
        rows.Add((row++, [Text("A3", "学校", StyleBold), Text("B3", report.School)]));
        rows.Add((row++, [Text("A4", "班级", StyleBold), Text("B4", $"{report.Grade}{report.Class}")]));
        rows.Add((row++, [Text("A5", "考试时间", StyleBold), Text("B5", report.ExamDate)]));
        rows.Add((row++, [
            Text("A6", "总分", StyleBold), Number("B6", ToNumber(report.TotalScore), StyleBoldNumber),
            Text("C6", "满分", StyleBold), Number("D6", ToNumber(report.TotalFullMark), StyleNumber)
        ]));

        if (report.Absent)
        {
            rows.Add((row++, [Text("A7", "状态", StyleBold), Text("B7", "缺考（无作答记录）", StyleZero)]));
            rows.Add((row++, [Text("A8", "说明", StyleBold), Text("B8", "平台未查询到该考试的作答记录，不展示分科与逐题得分。")]));
            return Finish(rows, [20, 10, 10, 10, 16, 16], 1, 6, 1);
        }

        rows.Add((row++, []));

        rows.Add((row, HeaderRow(row, ["科目", "满分", "得分", "得分率"])));
        row++;

        decimal sumFull = 0;
        decimal sumScore = 0;

        foreach (ReportCourse course in report.Courses)
        {
            decimal full = ToNumber(course.FullMark);
            if (full == 0) continue;

            decimal score = ToNumber(course.Score);
            sumFull += full;
            sumScore += score;

            int r = row++;
            rows.Add((r, [
                Text($"A{r}", course.Course),
                Number($"B{r}", full, StyleNumber),
                Number($"C{r}", score, StyleNumber),
                Percent($"D{r}", full > 0 ? score / full : 0)
            ]));
        }

        int rt = row++;
        rows.Add((rt, [
            Text($"A{rt}", "合计", StyleTotal),
            Number($"B{rt}", sumFull, StyleBoldNumber),
            Number($"C{rt}", sumScore, StyleBoldNumber),
            Percent($"D{rt}", sumFull > 0 ? sumScore / sumFull : 0),
            Text($"E{rt}", $"　班级排名 {report.TotalClassRank}", StyleBold),
            Text($"F{rt}", $"　年级排名 {report.TotalGradeRank}", StyleBold)
        ]));

        return Finish(rows, [20, 10, 10, 10, 16, 16], 9, 6, 8);
    }

    private static S.Worksheet BuildCategorySheet(ReportData report, List<ScoreQuestion> questions)
    {
        S.Worksheet worksheet = new();
        List<(int Row, S.Cell[] Cells)> rows = new();
        int row = 1;

        rows.Add((row++, [Text("A1", "选择题 / 解答题分类得分（按逐题得分汇总）", StyleTitleCenter)]));
        rows.Add((row, HeaderRow(row, ["科目", "选择题（得分/满分）", "选择题0分题数", "解答题（得分/满分）", "解答题0分题数", "报表总分"])));
        row++;

        decimal totalChoice = 0, totalChoiceFull = 0, totalAnswer = 0, totalAnswerFull = 0;

        foreach (ReportCourse course in report.Courses)
        {
            if (ToNumber(course.FullMark) == 0) continue;

            List<ScoreQuestion> items = questions.Where(q => q.CourseId == course.CourseId).ToList();
            if (items.Count == 0) continue;

            decimal choice = items.Where(q => q.IsChoice).Sum(q => q.Score);
            decimal choiceFull = items.Where(q => q.IsChoice).Sum(q => q.FullMark);
            int choiceZero = items.Count(q => q.IsChoice && q.IsZero);
            decimal answer = items.Where(q => !q.IsChoice).Sum(q => q.Score);
            decimal answerFull = items.Where(q => !q.IsChoice).Sum(q => q.FullMark);
            int answerZero = items.Count(q => !q.IsChoice && q.IsZero);

            totalChoice += choice;
            totalChoiceFull += choiceFull;
            totalAnswer += answer;
            totalAnswerFull += answerFull;

            int r = row++;
            rows.Add((r, [
                Text($"A{r}", course.Course),
                Text($"B{r}", Ratio(choice, choiceFull), StyleCenter),
                Number($"C{r}", choiceZero, StyleNumber),
                Text($"D{r}", Ratio(answer, answerFull), StyleCenter),
                Number($"E{r}", answerZero, StyleNumber),
                Number($"F{r}", ToNumber(course.Score), StyleNumber)
            ]));
        }

        int rc = row++;
        rows.Add((rc, [
            Text($"A{rc}", "合计", StyleTotal),
            Text($"B{rc}", Ratio(totalChoice, totalChoiceFull), StyleCenter),
            Number($"C{rc}", questions.Count(q => q.IsChoice && q.IsZero), StyleNumber),
            Text($"D{rc}", Ratio(totalAnswer, totalAnswerFull), StyleCenter),
            Number($"E{rc}", questions.Count(q => !q.IsChoice && q.IsZero), StyleNumber),
            Number($"F{rc}", ToNumber(report.TotalScore), StyleBoldNumber)
        ]));

        return Finish(rows, [16, 18, 12, 18, 12, 10], 2, 6, 2);
    }

    private static S.Worksheet BuildDetailSheet(List<ScoreQuestion> questions)
    {
        S.Worksheet worksheet = new();
        List<(int Row, S.Cell[] Cells)> rows = new();
        int row = 1;

        rows.Add((row, HeaderRow(row, ["科目", "题号", "题型", "类别", "满分", "得分", "得分率", "我的答案"])));
        row++;

        foreach (ScoreQuestion question in questions.OrderBy(q => q.CourseId).ThenBy(q => QuestionOrder(q.Number)))
        {
            uint rowStyle = question.IsZero ? StyleZero : StyleDefault;
            uint scoreStyle = question.IsZero ? StyleZeroNumber : StyleNumber;
            uint fullStyle = question.IsZero ? StyleZeroNumber : StyleNumber;
            uint percentStyle = question.IsZero ? StyleZeroPercent : StylePercent;

            int r = row++;
            rows.Add((r, [
                Text($"A{r}", question.Course, rowStyle),
                Text($"B{r}", question.Number, rowStyle),
                Text($"C{r}", question.TypeName, rowStyle),
                Text($"D{r}", question.IsChoice ? "选择题" : "解答题", rowStyle),
                Number($"E{r}", question.FullMark, fullStyle),
                Number($"F{r}", question.Score, scoreStyle),
                PercentZero($"G{r}", question.FullMark > 0 ? question.Score / question.FullMark : 0, percentStyle),
                Text($"H{r}", question.MyAnswer, question.IsZero ? StyleZeroCenter : StyleCenter)
            ]));
        }

        return Finish(rows, [10, 9, 13, 9, 8, 8, 10, 24], 1, 0, 1);
    }

    private static S.Worksheet Finish(List<(int Row, S.Cell[] Cells)> rows, int[] widths, int freezeRows, int mergeTitleColumns, int headerRow)
    {
        S.Worksheet worksheet = new();

        worksheet.Append(new S.SheetProperties(new S.PageSetupProperties { FitToPage = true }));

        worksheet.Append(new S.SheetViews(
            new S.SheetView(new S.Pane
            {
                VerticalSplit = (uint)freezeRows,
                TopLeftCell = $"A{freezeRows + 1}",
                ActivePane = S.PaneValues.BottomLeft,
                State = S.PaneStateValues.Frozen
            }) { WorkbookViewId = 0U }));

        S.Columns columns = new();
        for (int i = 0; i < widths.Length; i++)
        {
            columns.Append(new S.Column
            {
                Min = (uint)(i + 1),
                Max = (uint)(i + 1),
                Width = widths[i],
                CustomWidth = true
            });
        }
        worksheet.Append(columns);

        S.SheetData data = new();
        foreach ((int rowIndex, S.Cell[] cells) in rows)
        {
            S.Row sheetRow = new() { RowIndex = (uint)rowIndex };
            if (mergeTitleColumns > 0 && rowIndex == 1)
            {
                sheetRow.Height = 30;
                sheetRow.CustomHeight = true;
            }
            else if (rowIndex == headerRow)
            {
                sheetRow.Height = 22;
                sheetRow.CustomHeight = true;
            }
            foreach (S.Cell cell in cells)
            {
                sheetRow.Append(cell);
            }
            data.Append(sheetRow);
        }
        worksheet.Append(data);

        if (mergeTitleColumns > 0)
        {
            worksheet.Append(new S.MergeCells(new S.MergeCell { Reference = $"A1:{ColumnName(mergeTitleColumns)}1" }));
        }

        worksheet.Append(new S.PrintOptions { HorizontalCentered = true });

        worksheet.Append(new S.PageMargins
        {
            Left = 0.5, Right = 0.5, Top = 0.6, Bottom = 0.6, Header = 0.3, Footer = 0.3
        });
        worksheet.Append(new S.PageSetup
        {
            PaperSize = 9U,
            Orientation = S.OrientationValues.Landscape,
            FitToWidth = 1U,
            FitToHeight = 0U
        });

        return worksheet;
    }

    private static S.Cell Text(string reference, string value, uint style = StyleDefault) =>
        new()
        {
            CellReference = reference,
            DataType = S.CellValues.InlineString,
            StyleIndex = style,
            InlineString = new S.InlineString(new S.Text(value) { Space = SpaceProcessingModeValues.Preserve })
        };

    private static S.Cell Number(string reference, decimal value, uint style) =>
        new()
        {
            CellReference = reference,
            DataType = S.CellValues.Number,
            StyleIndex = style,
            CellValue = new S.CellValue(value.ToString("0.####", CultureInfo.InvariantCulture))
        };

    private static S.Cell Percent(string reference, decimal value) => PercentZero(reference, value, StylePercent);

    private static S.Cell PercentZero(string reference, decimal value, uint style) =>
        new()
        {
            CellReference = reference,
            DataType = S.CellValues.Number,
            StyleIndex = style,
            CellValue = new S.CellValue(value.ToString("0.####", CultureInfo.InvariantCulture))
        };

    private static string Ratio(decimal score, decimal full)
    {
        static string Trim(decimal v) => v == decimal.Truncate(v) ? v.ToString("0") : v.ToString("0.##");
        return $"{Trim(score)}/{Trim(full)}";
    }

    private static S.Cell[] HeaderRow(int rowIndex, string[] headers)
    {
        List<S.Cell> cells = [];
        for (int i = 0; i < headers.Length; i++)
        {
            cells.Add(new S.Cell
            {
                CellReference = ColumnName(i + 1) + rowIndex,
                DataType = S.CellValues.InlineString,
                StyleIndex = StyleHeader,
                InlineString = new S.InlineString(new S.Text(headers[i]) { Space = SpaceProcessingModeValues.Preserve })
            });
        }
        return cells.ToArray();
    }

    private static string ColumnName(int index)
    {
        string name = string.Empty;
        while (index > 0)
        {
            int remainder = (index - 1) % 26;
            name = (char)('A' + remainder) + name;
            index = (index - 1) / 26;
        }
        return name;
    }

    private static decimal QuestionOrder(string number)
    {
        int i = 0;
        while (i < number.Length && char.IsDigit(number[i])) i++;
        decimal main = decimal.TryParse(number[..i], NumberStyles.Integer, CultureInfo.InvariantCulture, out decimal parsed) ? parsed : 999m;

        int open = number.IndexOf('(');
        int close = number.IndexOf(')');
        if (open >= 0 && close > open
            && decimal.TryParse(number[(open + 1)..close], NumberStyles.Integer, CultureInfo.InvariantCulture, out decimal sub))
        {
            main += sub / 100m;
        }

        return main;
    }

    private static decimal ToNumber(string value)
    {
        string clean = value.Replace("%", string.Empty).Replace(",", string.Empty).Trim();
        return decimal.TryParse(clean, NumberStyles.Any, CultureInfo.InvariantCulture, out decimal parsed) ? parsed : 0m;
    }

    private static S.Stylesheet BuildStyles()
    {
        S.Fonts fonts = new(
            new S.Font(new S.FontName { Val = "宋体" }, new S.FontSize { Val = 11 }),
            new S.Font(new S.FontName { Val = "微软雅黑" }, new S.Bold(), new S.Color { Rgb = "FFFFFFFF" }, new S.FontSize { Val = 11 }),
            new S.Font(new S.FontName { Val = "微软雅黑" }, new S.Bold(), new S.FontSize { Val = 15 }),
            new S.Font(new S.FontName { Val = "宋体" }, new S.Bold(), new S.Color { Rgb = "FFC00000" }, new S.FontSize { Val = 11 }),
            new S.Font(new S.FontName { Val = "宋体" }, new S.Bold(), new S.FontSize { Val = 11 })
        );
        fonts.Count = 5U;

        S.Fills fills = new(
            new S.Fill(new S.PatternFill { PatternType = S.PatternValues.None }),
            new S.Fill(new S.PatternFill { PatternType = S.PatternValues.Gray125 }),
            new S.Fill(new S.PatternFill
            {
                PatternType = S.PatternValues.Solid,
                ForegroundColor = new S.ForegroundColor { Rgb = "FF24487A" },
                BackgroundColor = new S.BackgroundColor { Rgb = "FF24487A" }
            }),
            new S.Fill(new S.PatternFill
            {
                PatternType = S.PatternValues.Solid,
                ForegroundColor = new S.ForegroundColor { Rgb = "FFFDE8E7" },
                BackgroundColor = new S.BackgroundColor { Rgb = "FFFDE8E7" }
            }),
            new S.Fill(new S.PatternFill
            {
                PatternType = S.PatternValues.Solid,
                ForegroundColor = new S.ForegroundColor { Rgb = "FFF2F2F2" },
                BackgroundColor = new S.BackgroundColor { Rgb = "FFF2F2F2" }
            })
        );
        fills.Count = 5U;

        S.Borders borders = new(
            new S.Border(),
            new S.Border(
                new S.LeftBorder(new S.Color { Rgb = "FFD9D9D9" }),
                new S.RightBorder(new S.Color { Rgb = "FFD9D9D9" }),
                new S.TopBorder(new S.Color { Rgb = "FFD9D9D9" }),
                new S.BottomBorder(new S.Color { Rgb = "FFD9D9D9" }))
        );
        borders.Count = 2U;

        S.NumberingFormats numberFormats = new(
            new S.NumberingFormat { NumberFormatId = 164U, FormatCode = "0.##" },
            new S.NumberingFormat { NumberFormatId = 165U, FormatCode = "0.0%" }
        );
        numberFormats.Count = 2U;

        S.CellStyleFormats cellStyleFormats = new(
            new S.CellFormat { NumberFormatId = 0U, FontId = 0U, FillId = 0U, BorderId = 0U }
        );
        cellStyleFormats.Count = 1U;

        S.CellFormats formats = new(
            new S.CellFormat { NumberFormatId = 0U, FontId = 0U, FillId = 0U, BorderId = 0U, ApplyAlignment = true },
            new S.CellFormat { NumberFormatId = 0U, FontId = 1U, FillId = 2U, BorderId = 1U, ApplyFill = true, ApplyFont = true, ApplyBorder = true, ApplyAlignment = true, Alignment = new S.Alignment { Horizontal = S.HorizontalAlignmentValues.Center, Vertical = S.VerticalAlignmentValues.Center } },
            new S.CellFormat { NumberFormatId = 0U, FontId = 2U, FillId = 0U, BorderId = 0U, ApplyFont = true },
            new S.CellFormat { NumberFormatId = 164U, FontId = 0U, FillId = 0U, BorderId = 0U, ApplyNumberFormat = true },
            new S.CellFormat { NumberFormatId = 165U, FontId = 0U, FillId = 0U, BorderId = 0U, ApplyNumberFormat = true },
            new S.CellFormat { NumberFormatId = 164U, FontId = 3U, FillId = 3U, BorderId = 0U, ApplyNumberFormat = true, ApplyFont = true, ApplyFill = true },
            new S.CellFormat { NumberFormatId = 0U, FontId = 4U, FillId = 0U, BorderId = 0U, ApplyFont = true },
            new S.CellFormat { NumberFormatId = 164U, FontId = 4U, FillId = 0U, BorderId = 0U, ApplyNumberFormat = true, ApplyFont = true },
            new S.CellFormat { NumberFormatId = 0U, FontId = 4U, FillId = 0U, BorderId = 0U, ApplyFont = true, ApplyAlignment = true, Alignment = new S.Alignment { Horizontal = S.HorizontalAlignmentValues.Center } }
        );
        formats.Count = 9U;

        formats.Append(new S.CellFormat
        {
            NumberFormatId = 0U,
            FontId = 2U,
            FillId = 0U,
            BorderId = 0U,
            ApplyFont = true,
            ApplyAlignment = true,
            Alignment = new S.Alignment { Horizontal = S.HorizontalAlignmentValues.Center, Vertical = S.VerticalAlignmentValues.Center }
        });
        formats.Append(new S.CellFormat { NumberFormatId = 164U, FontId = 3U, FillId = 3U, BorderId = 0U, ApplyNumberFormat = true, ApplyFont = true, ApplyFill = true });
        formats.Append(new S.CellFormat { NumberFormatId = 165U, FontId = 3U, FillId = 3U, BorderId = 0U, ApplyNumberFormat = true, ApplyFont = true, ApplyFill = true });
        formats.Append(new S.CellFormat
        {
            NumberFormatId = 0U,
            FontId = 0U,
            FillId = 0U,
            BorderId = 0U,
            ApplyAlignment = true,
            Alignment = new S.Alignment { Horizontal = S.HorizontalAlignmentValues.Center }
        });
        formats.Append(new S.CellFormat
        {
            NumberFormatId = 0U,
            FontId = 3U,
            FillId = 3U,
            BorderId = 0U,
            ApplyFont = true,
            ApplyFill = true,
            ApplyAlignment = true,
            Alignment = new S.Alignment { Horizontal = S.HorizontalAlignmentValues.Center }
        });
        formats.Count = 14U;

        S.Stylesheet stylesheet = new();
        stylesheet.Append(numberFormats);
        stylesheet.Append(fonts);
        stylesheet.Append(fills);
        stylesheet.Append(borders);
        stylesheet.Append(cellStyleFormats);
        stylesheet.Append(formats);
        stylesheet.Append(new S.CellStyles(new S.CellStyle { Name = "Normal", FormatId = 0U, BuiltinId = 0U }));
        return stylesheet;
    }
}

internal sealed class ScoreQuestion
{
    public int CourseId { get; set; }
    public string Course { get; set; } = string.Empty;
    public string Number { get; set; } = string.Empty;
    public string TypeName { get; set; } = string.Empty;
    public decimal FullMark { get; set; }
    public decimal Score { get; set; }
    public string MyAnswer { get; set; } = string.Empty;
    public bool IsObjective { get; set; }
    public bool IsChoice => TypeName.Contains("选择", StringComparison.Ordinal) || TypeName.Contains("多选", StringComparison.Ordinal) || TypeName.Contains("判断", StringComparison.Ordinal);
    public bool IsZero => Score == 0m;
}
