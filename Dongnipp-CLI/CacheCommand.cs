namespace Dongnipp.CLI;

/// <summary>缓存管理：查看状态、清理、导出备份、导入备份。</summary>
internal static class CacheCommand
{
    public static Task<int> RunAsync(OptionSet options)
    {
        string action = options.Positionals.Count > 0 ? options.Positionals[0] : "status";
        string? exam = options.Get("exam");

        switch (action)
        {
            case "status":
            {
                CacheStatus status = FetchCache.Status(exam);
                Ui.Info($"缓存文件：{status.Path}");
                Ui.Info($"已完成 {status.Complete} 题　失败 {status.Failed} 题　共 {status.Total} 条　{status.Bytes / 1024.0:0.0} KB");
                foreach (string failure in status.Failures)
                {
                    Ui.Detail(failure);
                }

                return Task.FromResult(0);
            }

            case "clear":
            {
                FetchCache.Clear();
                Ui.Success("缓存已清空。");
                return Task.FromResult(0);
            }

            case "export":
            {
                string path = options.Positionals.Count > 1
                    ? options.Positionals[1]
                    : Path.Combine(Directory.GetCurrentDirectory(), "dongnipp-cache-backup.json");
                FetchCache.Export(path);
                Ui.Success($"已导出缓存备份：{path}");
                return Task.FromResult(0);
            }

            case "import":
            {
                if (options.Positionals.Count < 2)
                {
                    Ui.Error("用法：Dongnipp.exe cache import <备份.json> [--overwrite]");
                    return Task.FromResult(2);
                }

                CacheStatus status = FetchCache.Import(options.Positionals[1], options.Has("overwrite"));
                Ui.Success($"已导入备份：完成 {status.Complete} 题，失败 {status.Failed} 题。之后可继续运行 wrong/paper 断点续传。");
                return Task.FromResult(0);
            }

            default:
                Ui.Error("未知缓存操作。可用：status、clear、export <文件>、import <文件> [--overwrite]");
                return Task.FromResult(2);
        }
    }
}
