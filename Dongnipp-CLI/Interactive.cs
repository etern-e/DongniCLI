using LCX.Dongnipp.SDK;

namespace Dongnipp.CLI;

/// <summary>
/// 双击 exe（无命令行参数）时进入的交互模式。
/// 目的是避免“打开即闪退”，让不熟悉命令行的用户也能完成登录、查分与导出。
/// </summary>
internal static class Interactive
{
    public static async Task<int> RunAsync()
    {
        PrintBanner();

        while (true)
        {
            Session? session = SessionStore.Load();

            if (session is null)
            {
                Console.WriteLine();
                Ui.Warn("当前还没有登录。");
                Console.WriteLine("  1) 登录");
                Console.WriteLine("  0) 退出");
                Console.Write("请选择：");

                string? choice = Console.ReadLine()?.Trim();
                Console.WriteLine();

                switch (choice)
                {
                    case "1":
                        await LoginFlowAsync();
                        break;
                    case "0":
                    case "q":
                        return 0;
                    case "":
                    case null:
                        continue;
                    default:
                        Ui.Warn("请输入 1 或 0。");
                        break;
                }

                continue;
            }

            PrintMenu(session);
            string? command = Console.ReadLine()?.Trim().ToLowerInvariant();
            Console.WriteLine();

            switch (command)
            {
                case "1":
                    await RunAsync(BuildOptions(), Commands.WhoAmIAsync);
                    break;
                case "2":
                    await RunAsync(BuildOptions(), Commands.RolesAsync);
                    Console.WriteLine();
                    Console.Write("输入要切换的 RoleSort（直接回车 = 保持当前角色）：");
                    string? roleSort = Console.ReadLine()?.Trim();
                    if (string.IsNullOrEmpty(roleSort))
                    {
                        Ui.Info("已保持当前角色。");
                        break;
                    }
                    await RunAsync(BuildOptions("role", roleSort), Commands.UseAsync);
                    break;
                case "3":
                    await RunAsync(BuildOptions(), Commands.ExamsAsync);
                    break;
                case "4":
                    await ReportFlowAsync("table");
                    break;
                case "5":
                    await WrongFlowAsync("table");
                    break;
                case "6":
                    await WrongFlowAsync("html");
                    break;
                case "7":
                    await WrongFlowAsync("docx");
                    break;
                case "8":
                    await WrongFlowAsync("html", book: true);
                    break;
                case "9":
                    await ReportFlowAsync("xlsx");
                    break;
                case "10":
                    await PaperFlowAsync();
                    break;
                case "11":
                    await LoginFlowAsync();
                    break;
                case "12":
                    await CacheFlowAsync();
                    break;
                case "13":
                    await RunAsync(BuildOptions(), Commands.LogoutAsync);
                    return 0;
                case "0":
                case "q":
                case null:
                    Console.WriteLine("再见。");
                    return 0;
                case "":
                    continue;
                default:
                    Ui.Warn("没有这个选项。");
                    break;
            }

            Pause();
            Console.WriteLine();
        }
    }

    private static void PrintBanner()
    {
        Console.WriteLine("Dongnipp CLI 0.1.0 — 懂你教育平台成绩查询");
        Console.WriteLine($"SDK {DongnippSDK.Version} · 输入 0 可随时退出");
    }

    private static void PrintMenu(Session session)
    {
        Console.WriteLine();
        Console.WriteLine($"当前账号：{session.NickName}（{session.AccountName}）");
        Console.WriteLine($"默认角色：RoleSort {session.SelectedRoleSort}");
        Console.WriteLine();
        Console.WriteLine("  1) 账号信息");
        Console.WriteLine("  2) 角色列表与切换");
        Console.WriteLine("  3) 考试列表");
        Console.WriteLine("  4) 查看成绩报表");
        Console.WriteLine("  5) 错题清单（控制台，标出正确答案）");
        Console.WriteLine("  6) 导出错题本（HTML，可打印）");
        Console.WriteLine("  7) 导出错题本（Word，可继续编辑）");
        Console.WriteLine("  8) 导出习题集（HTML，收录全部题目）");
        Console.WriteLine("  9) 导出成绩单（Excel，含逐题分与选择/解答统计）");
        Console.WriteLine(" 10) 导出原卷与答案（Word，按学科）");
        Console.WriteLine(" 11) 重新登录");
        Console.WriteLine(" 12) 缓存管理（查看 / 备份导出 / 导入恢复 / 清空）");
        Console.WriteLine(" 13) 注销并退出");
        Console.WriteLine("  0) 退出");
        Console.Write("请选择：");
    }

    private static async Task CacheFlowAsync()
    {
        Console.WriteLine("  1) 查看缓存状态");
        Console.WriteLine("  2) 导出缓存备份（JSON 文件）");
        Console.WriteLine("  3) 导入缓存备份（断点续传）");
        Console.WriteLine("  4) 清空题目缓存");
        Console.Write("请选择：");
        string? choice = Console.ReadLine()?.Trim().ToLowerInvariant();

        OptionSet options = BuildOptions();

        switch (choice)
        {
            case "2":
                Console.Write("备份文件路径（直接回车 = 当前目录 dongnipp-cache-backup.json）：");
                string? exportPath = Console.ReadLine()?.Trim();
                options.Positionals.Add("export");
                if (!string.IsNullOrEmpty(exportPath))
                {
                    options.Positionals.Add(exportPath);
                }
                break;
            case "3":
                Console.Write("备份 JSON 文件路径：");
                string? importPath = Console.ReadLine()?.Trim();
                if (string.IsNullOrEmpty(importPath))
                {
                    Ui.Error("未输入备份文件路径。");
                    return;
                }

                Console.Write("是否覆盖已有同名题目？(y/N)：");
                string? overwrite = Console.ReadLine()?.Trim().ToLowerInvariant();
                options.Positionals.Add("import");
                options.Positionals.Add(importPath);
                if (overwrite is "y" or "yes")
                {
                    options.Set("overwrite", "true");
                }
                break;
            case "4":
                options.Positionals.Add("clear");
                break;
            default:
                options.Positionals.Add("status");
                break;
        }

        await RunAsync(options, CacheCommand.RunAsync);
    }

    private static async Task LoginFlowAsync()
    {
        Console.Write("账号（通常是手机号）：");
        string? account = Console.ReadLine()?.Trim();

        if (string.IsNullOrWhiteSpace(account))
        {
            Ui.Error("账号不能为空。");
            return;
        }

        string? password = Commands.ReadSecret("密码");
        if (string.IsNullOrEmpty(password))
        {
            Ui.Error("密码不能为空。");
            return;
        }

        OptionSet options = BuildOptions("account", account);
        options.Set("password", password);

        await RunAsync(options, Commands.LoginAsync);
    }

    private static async Task ReportFlowAsync(string format)
    {
        Console.Write("考试序号（直接回车 = 最近一次）：");
        string? examIndex = Console.ReadLine()?.Trim();

        OptionSet options = BuildOptions("format", format);

        if (!string.IsNullOrEmpty(examIndex))
        {
            options.Set("exam", examIndex);
        }

        if (format is "xlsx")
        {
            Console.Write("导出路径（直接回车 = 自动命名）：");
            string? outPath = Console.ReadLine()?.Trim();
            if (!string.IsNullOrEmpty(outPath))
            {
                options.Set("out", outPath);
            }
        }

        await RunAsync(options, o => Commands.ReportAsync(o));
    }

    private static async Task WrongFlowAsync(string format, bool book = false)
    {
        Console.Write("考试序号（直接回车 = 最近一次）：");
        string? examIndex = Console.ReadLine()?.Trim();

        OptionSet options = BuildOptions("format", format);
        if (book)
        {
            options.Set("all", "true");
            options.Set("book", "true");
        }

        if (!string.IsNullOrEmpty(examIndex))
        {
            options.Set("exam", examIndex);
        }

        Console.Write("只导出哪些科目（回车 = 全部；可用逗号分隔，如 数学,英语）：");
        string? courseSpec = Console.ReadLine()?.Trim();
        if (!string.IsNullOrEmpty(courseSpec))
        {
            options.Set("course", courseSpec);
        }

        Console.Write("是否抓取题干（较慢，会把题目原文写进错题本；Y/n）：");
        string? detail = Console.ReadLine()?.Trim().ToLowerInvariant();
        if (detail is not ("n" or "no"))
        {
            options.Set("detail", "true");
        }

        if (format is "html" or "docx")
        {
            Console.Write("导出路径（直接回车 = 自动命名）：");
            string? outPath = Console.ReadLine()?.Trim();
            if (!string.IsNullOrEmpty(outPath))
            {
                options.Set("out", outPath);
            }
        }

        await RunAsync(options, WrongCommand.RunAsync);
    }

    private static async Task PaperFlowAsync()
    {
        Console.Write("考试序号（直接回车 = 最近一次）：");
        string? examIndex = Console.ReadLine()?.Trim();

        OptionSet options = BuildOptions("format", "docx");
        if (!string.IsNullOrEmpty(examIndex))
        {
            options.Set("exam", examIndex);
        }

        Console.Write("学科（回车 = 全部；可用逗号分隔，如 数学,英语）：");
        string? courseSpec = Console.ReadLine()?.Trim();
        if (!string.IsNullOrEmpty(courseSpec))
        {
            options.Set("course", courseSpec);
        }

        Console.Write("导出目录（直接回车 = 当前目录）：");
        string? outPath = Console.ReadLine()?.Trim();
        if (!string.IsNullOrEmpty(outPath))
        {
            options.Set("out", outPath);
        }

        Console.Write("答案卷是否保留题干？（回车 = 保留完整题目；输入 n = 只输出答案与解析）：");
        string? bare = Console.ReadLine()?.Trim();
        if (bare is not null && bare.StartsWith("n", StringComparison.OrdinalIgnoreCase))
        {
            options.Set("bare-answers", "true");
        }

        await RunAsync(options, PaperCommand.RunAsync);
    }

    private static async Task RunAsync(OptionSet options, Func<OptionSet, Task<int>> command)
    {
        try
        {
            int code = await command(options);
            if (code != 0 && code != 1)
            {
                Ui.Detail($"退出码 {code}");
            }
        }
        catch (Exception ex)
        {
            Ui.Error("操作失败：" + ex.Message);
        }
    }

    private static OptionSet BuildOptions(string? key = null, string? value = null)
    {
        OptionSet options = new();
        if (key is not null && value is not null)
        {
            options.Set(key, value);
        }
        return options;
    }

    private static void Pause()
    {
        Console.Write("按回车继续…");
        Console.ReadLine();
    }
}
