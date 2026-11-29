using System.Text;
using LCX.Dongnipp.SDK;

namespace Dongnipp.CLI;

internal static class Program
{
    internal static async Task<int> Main(string[] args)
    {
        try
        {
            // 仅在输出被重定向（管道/文件）时显式设为 UTF-8；
            // 交互式控制台交给 .NET 使用 WriteConsoleW，避免把 Windows 控制台代码页改成 65001。
            if (Console.IsOutputRedirected)
            {
                Console.OutputEncoding = Encoding.UTF8;
            }
        }
        catch
        {
            // 某些受限环境不允许修改编码，忽略即可，Console 仍能正常输出中文。
        }

        Commands.Errors.Attach();

        if (args.Length == 0)
        {
            // 双击 exe 时进入交互菜单，避免“打开即闪退”
            if (Console.IsInputRedirected)
            {
                Help.Print();
                return 0;
            }

            return await Interactive.RunAsync();
        }

        if (args[0] is "-h" or "--help" or "help")
        {
            Help.Print();
            return 0;
        }

        string command = args[0].ToLowerInvariant();

        OptionSet options;
        try
        {
            options = OptionSet.Parse(args, 1);
        }
        catch (CliUsageException ex)
        {
            Ui.Error(ex.Message);
            Ui.Info("运行 Dongnipp.exe help 查看用法。");
            return 2;
        }

        if (options.Has("no-color") || Environment.GetEnvironmentVariable("NO_COLOR") is not null)
        {
            Ui.ColorEnabled = false;
        }

        if (!string.IsNullOrWhiteSpace(options.Get("cache-dir")))
        {
            FetchCache.Configure(options.Get("cache-dir"));
        }

        if (options.Has("no-cache"))
        {
            FetchCache.Enabled = false;
        }

        FetchPacer.Configure(
            int.TryParse(options.Get("interval"), out int interval) ? interval : 900,
            int.TryParse(options.Get("retries"), out int retries) ? retries : 5);
        FetchPacer.Reset();

        if (options.Has("debug"))
        {
            DongnippSDK.SetDebug(true);
            DongnippSDK.CustomLogHandler = (message, eventType, isDebug) => Ui.Debug($"[{eventType}{(isDebug ? "/debug" : "")}] {message}");
        }

        try
        {
            switch (command)
            {
                case "help":
                    Help.Print();
                    return 0;

                case "about":
                case "version":
                    Help.PrintAbout();
                    return 0;

                case "login":
                    return await Commands.LoginAsync(options);

                case "whoami":
                    return await Commands.WhoAmIAsync(options);

                case "roles":
                    return await Commands.RolesAsync(options);

                case "use":
                    return await Commands.UseAsync(options);

                case "exams":
                    return await Commands.ExamsAsync(options);

                case "report":
                    return await Commands.ReportAsync(options);

                case "wrong":
                    return await WrongCommand.RunAsync(options);

                case "paper":
                    return await PaperCommand.RunAsync(options);

                case "cache":
                    return await CacheCommand.RunAsync(options);

                case "export":
                    return await Commands.ReportAsync(options, defaultFormat: "xlsx");

                case "logout":
                    return await Commands.LogoutAsync(options);

                default:
                    Ui.Error($"未知命令：{args[0]}");
                    Ui.Info("运行 Dongnipp.exe help 查看用法。");
                    return 2;
            }
        }
        catch (Exception ex)
        {
            Ui.Error("发生未处理的异常：" + ex.Message);
            if (options.Has("debug"))
            {
                Console.Error.WriteLine(ex);
            }
            else
            {
                Ui.Info("加 --debug 可输出完整堆栈与 SDK 日志。");
            }
            return 1;
        }
        finally
        {
            FetchCache.Flush();
        }
    }
}

/// <summary>
/// 极简命令行选项解析：支持 --key value、--key=value 以及无值布尔开关。
/// </summary>
internal sealed class OptionSet
{
    private static readonly HashSet<string> Known = new(StringComparer.OrdinalIgnoreCase)
    {
        "account", "password", "role", "all", "latest", "limit", "exam", "course", "stat",
        "format", "out", "detail", "json", "debug", "no-color", "fresh", "local-only", "verify",
        "bare-answers", "book", "no-cache", "interval", "retries", "cache-dir", "merge", "overwrite", "file"
    };

    private static readonly HashSet<string> ValuesRequired = new(StringComparer.OrdinalIgnoreCase)
    {
        "account", "password", "role", "latest", "limit", "exam", "course", "stat", "format", "out",
        "interval", "retries", "cache-dir", "file"
    };

    private readonly Dictionary<string, string> _values = new(StringComparer.OrdinalIgnoreCase);

    public List<string> Positionals { get; } = [];

    public static OptionSet Parse(string[] args, int start)
    {
        var set = new OptionSet();

        for (int i = start; i < args.Length; i++)
        {
            string arg = args[i];

            if (!arg.StartsWith("--", StringComparison.Ordinal))
            {
                set.Positionals.Add(arg);
                continue;
            }

            string key = arg[2..];
            string? value = null;

            int equalsIndex = key.IndexOf('=');
            if (equalsIndex >= 0)
            {
                value = key[(equalsIndex + 1)..];
                key = key[..equalsIndex];
            }

            if (!Known.Contains(key))
            {
                throw new CliUsageException($"未知选项：--{key}");
            }

            if (value is null)
            {
                if (ValuesRequired.Contains(key))
                {
                    if (i + 1 >= args.Length)
                    {
                        throw new CliUsageException($"选项 --{key} 缺少取值");
                    }
                    value = args[++i];
                }
                else
                {
                    value = "true";
                }
            }

            set._values[key] = value;
        }

        return set;
    }

    public void Set(string key, string value) => _values[key] = value;

    public bool Has(string key) => _values.ContainsKey(key);

    public string? Get(string key) => _values.TryGetValue(key, out string? value) ? value : null;

    public int? GetInt(string key, int min, int max)
    {
        string? raw = Get(key);
        if (raw is null) return null;
        if (!int.TryParse(raw, out int parsed))
        {
            throw new CliUsageException($"选项 --{key} 需要整数，实际为：{raw}");
        }
        if (parsed < min || parsed > max)
        {
            throw new CliUsageException($"选项 --{key} 超出范围（{min}–{max}）：{parsed}");
        }
        return parsed;
    }
}

internal sealed class CliUsageException(string message) : Exception(message);

/// <summary>
/// 收集 SDK 通过静态 ErrorOccurred 事件抛出的错误，避免其被静默吞掉。
/// </summary>
internal sealed class SdkErrorSink
{
    private readonly List<string> _messages = [];
    private bool _attached;

    public IReadOnlyList<string> Messages => _messages;

    public void Attach()
    {
        if (_attached) return;
        DongnippSDK.ErrorOccurred += OnError;
        _attached = true;
    }

    public void Clear() => _messages.Clear();

    private void OnError(object? sender, DongnippSDK.ErrorEventArgs e)
    {
        _messages.Add(e.Exception?.Message ?? e.Message);
    }
}
