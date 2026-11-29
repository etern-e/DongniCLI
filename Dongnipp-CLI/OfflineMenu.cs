namespace Dongnipp.CLI;

/// <summary>
/// 联网失败后的本地缓存选择菜单：列出已有完整题目的考试，允许直接离线排版。
/// 署名：刘晨翔（LCX）
/// </summary>
internal static class OfflineMenu
{
    public static bool TrySelectCachedExam(string reason, out CachedExamSummary? exam)
    {
        exam = null;
        List<CachedExamSummary> exams = FetchCache.ListCachedExams();

        Console.WriteLine();
        Ui.Warn($"联网失败：{reason}");

        if (exams.Count == 0)
        {
            Ui.Info("本地没有可复用的题目缓存；请恢复网络或重新登录后再试。");
            return false;
        }

        Console.WriteLine("是否直接使用本地缓存数据？");
        for (int i = 0; i < exams.Count; i++)
        {
            CachedExamSummary candidate = exams[i];
            string courses = candidate.CourseNames.Count > 0 ? $"，{string.Join('、', candidate.CourseNames)}" : string.Empty;
            Console.WriteLine($"  {i + 1}) {candidate.ExamName}（{candidate.QuestionCount} 题{courses}）");
        }

        Console.WriteLine("  0) 取消并退出");
        Console.Write("请选择：");

        string? choice = Console.ReadLine()?.Trim();
        Console.WriteLine();

        if (!int.TryParse(choice, out int index) || index < 1 || index > exams.Count)
        {
            Ui.Warn("未选择离线缓存考试。");
            return false;
        }

        exam = exams[index - 1];
        Ui.Info($"已选择缓存考试：{exam.ExamName}");
        return true;
    }
}
