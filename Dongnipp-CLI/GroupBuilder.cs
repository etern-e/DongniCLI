using System.Text.RegularExpressions;

namespace Dongnipp.CLI;

/// <summary>
/// 一道「大题」的聚合视图。
/// 平台对共享材料的大题，每个小问返回的都是整道大题（材料 + 全部小问），
/// 因此错题本与原卷必须按大题聚合渲染一次，否则同一份材料会重复出现多遍。
/// </summary>
internal sealed class QuestionGroup
{
    public List<WrongRow> Rows { get; } = [];
    public QuestionDetail? Detail { get; set; }
    public string Label { get; set; } = string.Empty;

    public decimal Score => Rows.Sum(r => r.Score);
    public decimal FullMark => Rows.Sum(r => r.FullMark);

    public string TypeLabel
    {
        get
        {
            List<string> names = Rows
                .Select(r => (r.TypeName ?? string.Empty).Trim().TrimEnd('.'))
                .Where(n => n.Length > 0)
                .Distinct()
                .ToList();

            return names.Count switch
            {
                0 => "试题",
                1 => names[0],
                _ when names.Count <= 2 => string.Join("／", names),
                _ => "综合题"
            };
        }
    }

    /// <summary>是否有可直接渲染的题干。</summary>
    public bool HasContent => Detail is not null &&
        (!string.IsNullOrWhiteSpace(Detail.StemHtml) || Detail.SubQuestions.Count > 0);
}

internal static class GroupBuilder
{
    private static readonly Regex LeadingNumber = new(@"^\s*(\d+)", RegexOptions.Compiled);

    /// <summary>把同一课程内的错题按大题聚合，保持原有题序。</summary>
    public static List<QuestionGroup> Build(IEnumerable<WrongRow> rows)
    {
        List<QuestionGroup> groups = [];
        Dictionary<string, QuestionGroup> index = [];

        foreach (WrongRow row in rows)
        {
            string key = KeyFor(row);

            if (!index.TryGetValue(key, out QuestionGroup? group))
            {
                group = new QuestionGroup();
                index[key] = group;
                groups.Add(group);
            }

            group.Rows.Add(row);

            if (row.Detail is not null && DetailScore(row.Detail) > DetailScore(group.Detail))
            {
                group.Detail = row.Detail;
            }
        }

        foreach (QuestionGroup group in groups)
        {
            group.Label = MakeLabel(group.Rows);
        }

        return groups;
    }

    /// <summary>小问越多越好，其次选项越全越好：题号错位时常命中一条无选项的同号记录。</summary>
    private static int DetailScore(QuestionDetail? detail)
        => detail is null ? -1 : detail.SubQuestions.Count * 10 + detail.SubQuestions.Sum(s => s.OptionsHtml.Count);

    private static string KeyFor(WrongRow row)
    {
        string material = Dedup.MaterialKey(row.Detail);

        // 材料相同 = 同一道大题（平台对大题的每个小问回同一份材料）。
        if (material.Length > 0)
        {
            return $"M:{row.CourseId}:{material}";
        }

        // 没有材料（题干未开放或单题独立）时，按大题号兜底。
        return $"N:{row.CourseId}:{BaseNumber(Number(row))}";
    }

    public static string Number(WrongRow row) =>
        string.IsNullOrWhiteSpace(row.StructureNumber) ? row.Number : row.StructureNumber;

    public static string BaseNumber(string number)
    {
        Match match = LeadingNumber.Match(number ?? string.Empty);
        return match.Success ? match.Groups[1].Value : (number ?? string.Empty).Trim();
    }

    /// <summary>大题标题，例如「第 12–14 题」「第 13 题（1）（2）」「第 17 题（共 8 处）」「第 36、38 题」。</summary>
    public static string MakeLabel(List<WrongRow> rows)
    {
        List<string> numbers = rows.Select(Number).Where(n => !string.IsNullOrWhiteSpace(n)).Distinct().ToList();
        if (numbers.Count == 0) return "试题";
        if (numbers.Count == 1) return $"第 {numbers[0]} 题";

        List<string> bases = numbers.Select(BaseNumber).Distinct().ToList();
        bool allNumeric = bases.Count > 0 && bases.All(b => b.All(char.IsDigit));

        if (allNumeric)
        {
            int min = bases.Min(b => int.Parse(b));
            int max = bases.Max(b => int.Parse(b));
            string note = numbers.Count > bases.Count ? $"（共 {numbers.Count} 处）" : string.Empty;

            if (min == max) return $"第 {min} 题{note}";
            if (max - min + 1 == bases.Count) return $"第 {min}–{max} 题{note}";
        }

        if (bases.Count == 1)
        {
            string extra = string.Concat(numbers
                .Select(n => n[BaseNumber(n).Length..].Trim())
                .Where(s => s.Length > 0));

            return extra.Length > 0 && extra.Length <= 24
                ? $"第 {bases[0]} 题{extra}"
                : $"第 {bases[0]} 题（共 {numbers.Count} 处）";
        }

        return numbers.Count <= 4
            ? $"第 {string.Join("、", numbers)} 题"
            : $"第 {numbers[0]}–{numbers[^1]} 题（共 {numbers.Count} 处）";
    }
}
