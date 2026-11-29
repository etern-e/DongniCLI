using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace Dongnipp.CLI;

/// <summary>
/// 题干材料、选项与答案/解析的重复判定辅助。
/// </summary>
internal static class Dedup
{
    private static readonly Regex TagPattern = new("<[^>]+>", RegexOptions.Compiled);
    private static readonly Regex AnswerLeadPattern = new(
        @"^\s*(?<letters>[A-H]{1,2})\s*[.．、,，:：“”‘’）)\-]?\s*",
        RegexOptions.Compiled);

    /// <summary>把 HTML 规范化为可比较的纯文本：去标签、解码、压缩空白与常见标点。</summary>
    public static string NormalizeHtml(string? html)
    {
        if (string.IsNullOrWhiteSpace(html)) return string.Empty;

        string text = TagPattern.Replace(html, string.Empty);
        text = WebUtility.HtmlDecode(text);
        text = Regex.Replace(text, @"\s+", string.Empty);
        text = text.Replace("：", ":").Replace("，", ",").Replace("。", ".")
                   .Replace("、", ",").Replace("（", "(").Replace("）", ")");
        return text.ToLowerInvariant();
    }

    /// <summary>同一道大题材料的稳定标识；空材料返回空串。</summary>
    public static string MaterialKey(QuestionDetail? detail)
    {
        if (detail is null) return string.Empty;

        string text = NormalizeHtml(detail.StemText.Length > 0 ? detail.StemText : detail.StemHtml);
        if (text.Length == 0) return string.Empty;

        if (text.Length > 200) text = text[..200];
        return Convert.ToHexString(MD5.HashData(Encoding.UTF8.GetBytes(text)));
    }

    /// <summary>整套选项的稳定标识；选项为空返回空串。</summary>
    public static string OptionSignature(SubQuestion sub)
    {
        if (sub.OptionsHtml.Count == 0) return string.Empty;

        StringBuilder builder = new();
        bool hasContent = false;

        foreach (string option in sub.OptionsHtml)
        {
            string text = NormalizeHtml(option);
            string content = Regex.Replace(text, @"^[a-h][.．、]?", string.Empty);
            if (content.Length > 0) hasContent = true;
            builder.Append(text).Append('|');
        }

        return hasContent ? builder.ToString() : string.Empty;
    }

    /// <summary>
    /// 若解析正文以「答案字母 + 标点」开头，剥离开头重复的答案字母；
    /// 例如答案 C、解析 C.“……”错，剥离后保留正文。
    /// </summary>
    public static string StripLeadingAnswer(string answer, string explain)
    {
        if (string.IsNullOrWhiteSpace(answer) || string.IsNullOrWhiteSpace(explain))
        {
            return explain;
        }

        string letters = Regex.Replace(answer.Trim(), @"[^A-Ha-h]", string.Empty).ToUpperInvariant();
        if (letters.Length == 0 || letters.Length > 2) return explain;

        Match match = AnswerLeadPattern.Match(explain);
        if (!match.Success) return explain;

        string lead = match.Groups["letters"].Value.ToUpperInvariant();
        if (lead != letters) return explain;

        string remainder = explain[match.Length..];
        return string.IsNullOrWhiteSpace(remainder) ? explain : remainder;
    }

    /// <summary>对解析 HTML 剥离开头重复的答案字母（兼容纯文本与简单内联标签）。</summary>
    public static string StripLeadingAnswerHtml(string answer, string explainHtml)
    {
        if (string.IsNullOrWhiteSpace(answer) || string.IsNullOrWhiteSpace(explainHtml))
        {
            return explainHtml;
        }

        string letters = Regex.Replace(answer.Trim(), @"[^A-Ha-h]", string.Empty).ToUpperInvariant();
        if (letters.Length == 0 || letters.Length > 2) return explainHtml;

        Match match = Regex.Match(explainHtml,
            $@"^\s*(<[^>]+>\s*)*{letters}\s*(<[^>]+>\s*)*[.．、,，:：“”‘’）)\-]?\s*",
            RegexOptions.IgnoreCase);

        return match.Success && match.Length < explainHtml.Length
            ? explainHtml[match.Length..]
            : explainHtml;
    }

    /// <summary>判断解析与答案是否实质重复。</summary>
    public static bool IsAnswerExplainDuplicate(string answer, string explain)
    {
        string a = NormalizeHtml(answer);
        string e = NormalizeHtml(explain);

        if (a.Length == 0 || e.Length == 0) return false;
        if (e == a) return true;

        // 解析只是在答案后补了很短的说明（标点/语气词），按重复处理。
        return e.StartsWith(a, StringComparison.Ordinal) && e.Length <= a.Length + 8;
    }
}
