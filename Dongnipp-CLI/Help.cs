using LCX.Dongnipp.SDK;

namespace Dongnipp.CLI;

internal static class Help
{
    public static void Print()
    {
        Console.WriteLine("Dongnipp CLI 0.1.0 — 懂你教育平台成绩查询工具");
        Console.WriteLine();
        Console.WriteLine("用法：");
        Console.WriteLine("  Dongnipp.exe <命令> [选项]");
        Console.WriteLine();
        Console.WriteLine("命令：");
        Console.WriteLine("  login      登录并保存本地会话（下次免密码）");
        Console.WriteLine("  whoami     查看当前登录用户与令牌状态");
        Console.WriteLine("  roles      列出账号下的所有角色（学生/家长）");
        Console.WriteLine("  use        切换默认角色");
        Console.WriteLine("  exams      列出最近或全部考试");
        Console.WriteLine("  report     查看某场考试的总分、各科成绩与班级/年级排名");
        Console.WriteLine("  wrong      错题清单：我的答案 vs 标准答案，可导出可打印的错题本");
        Console.WriteLine("  paper      按学科导出原卷与参考答案（Word），用于重新作答（--bare-answers 答案卷只含答案与解析）");
        Console.WriteLine("  cache      题目缓存：status 查看 / clear 清空 / export 备份 / import 恢复（断点续传靠它）");
        Console.WriteLine("  export     同 report，默认导出 Excel 成绩工作簿");
        Console.WriteLine("  logout     注销服务器令牌并清除本地会话");
        Console.WriteLine("  about      版本与项目信息");
        Console.WriteLine("  help       显示本帮助");
        Console.WriteLine();
        Console.WriteLine("示例：");
        Console.WriteLine("  Dongnipp.exe login");
        Console.WriteLine("  Dongnipp.exe roles");
        Console.WriteLine("  Dongnipp.exe use 0");
        Console.WriteLine("  Dongnipp.exe exams --latest 5");
        Console.WriteLine("  Dongnipp.exe report --exam 1");
        Console.WriteLine("  Dongnipp.exe report --exam 1 --course 语文");
        Console.WriteLine("  Dongnipp.exe export --exam 1 --out 成绩单.xlsx");
        Console.WriteLine("  Dongnipp.exe report --exam 1 --format xlsx --out 成绩单.xlsx");
        Console.WriteLine("  Dongnipp.exe report --json");
        Console.WriteLine("  Dongnipp.exe wrong --exam 1");
        Console.WriteLine("  Dongnipp.exe wrong --exam 1 --course 语文 --detail");
        Console.WriteLine("  Dongnipp.exe wrong --exam 1 --detail --out 错题本.html");
        Console.WriteLine("  Dongnipp.exe wrong --exam 1 --out 错题本.docx");
        Console.WriteLine("  Dongnipp.exe paper --exam 1 --course 数学 --out 数学原卷.docx");
        Console.WriteLine("  Dongnipp.exe paper --exam 1 --course 数学,英语 --out 原卷答案 --bare-answers");
        Console.WriteLine("  Dongnipp.exe cache status --exam 1");
        Console.WriteLine("  Dongnipp.exe cache export backup.json");
        Console.WriteLine("  Dongnipp.exe cache import backup.json --overwrite");
        Console.WriteLine();
        Console.WriteLine("选项：");
        Console.WriteLine("  --account <账号>    登录账号（也可用环境变量 DONGNIPP_ACCOUNT）");
        Console.WriteLine("  --password <密码>   登录密码（也可用环境变量 DONGNIPP_PASSWORD）");
        Console.WriteLine("  --exam <序号|ID>    指定考试，默认最近一次");
        Console.WriteLine("  --course <ID|名称>  只查询指定科目，all 为全部（默认）");
        Console.WriteLine("  --stat <statId>     指定成绩统计口径，默认由服务器给出");
        Console.WriteLine("  --all               exams 时列出全部考试；wrong 时显示全部题，而不只是错题");
        Console.WriteLine("  --limit <n>         限制 exams 输出条数；wrong --detail 时限制抓取题数（默认全部）");
        Console.WriteLine("  --detail            抓取错题题干（wrong 专用，较慢）");
        Console.WriteLine("  --format <格式>     table、md、json、xlsx、docx（docx 仅 wrong 使用）");
        Console.WriteLine("  --out <路径>        导出文件或目录，缺省自动命名（paper 可用目录）");
        Console.WriteLine("  --interval <ms>     请求间隔（默认 900ms，另有 ±25% 随机抖动）");
        Console.WriteLine("  --retries <n>       单题失败最多重试次数（默认 5，指数退避）");
        Console.WriteLine("  --cache-dir <目录>  缓存目录（默认用户配置目录下的 dongnipp/cache）");
        Console.WriteLine("  --no-cache          不读不写缓存，强制重新抓取");
        Console.WriteLine("  --overwrite         cache import 时覆盖而非合并");
        Console.WriteLine("  --json              以 JSON 输出（whoami / roles / exams / report）");
        Console.WriteLine("  --verify            校验本地令牌是否仍然有效");
        Console.WriteLine("  --local-only        仅清除本地会话，不请求服务器");
        Console.WriteLine("  --debug             输出 SDK 日志与异常堆栈");
        Console.WriteLine("  --no-color          关闭彩色输出");
        Console.WriteLine();
        Console.WriteLine("提示：会话保存在用户目录，令牌等同于密码，请勿分享该文件。");
    }

    public static void PrintAbout()
    {
        Console.WriteLine($"Dongnipp CLI 0.1.0");
        Console.WriteLine($"SDK 版本：{DongnippSDK.Version}");
        Console.WriteLine("项目署名：LCX（刘晨翔）");
        Console.WriteLine("运行环境：.NET 10 / Windows x64 单文件发布");
        Console.WriteLine();
        Console.WriteLine("本工具仅用于查询本人（或已授权子女）的成绩数据，");
        Console.WriteLine("请遵守学校与懂你教育平台的使用条款，不要用于任何商业用途。");
        Console.WriteLine();
        Console.WriteLine("CLI 宿主与打包脚本：LCX（刘晨翔）");
    }
}
