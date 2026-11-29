using System.Text.Json;
using LCX.Dongnipp.SDK;

namespace Dongnipp.CLI;

/// <summary>
/// 本地登录会话。保存令牌以便免去每次输入密码。
/// 注意：令牌以明文保存在用户目录，且仅对当前系统用户可读（Unix 下权限 0600）。
/// </summary>
internal sealed class Session
{
    public string AccountName { get; set; } = string.Empty;
    public string Token { get; set; } = string.Empty;
    public string NickName { get; set; } = string.Empty;
    public string UserId { get; set; } = string.Empty;
    public string ApiEndpoint { get; set; } = "https://www.dongni100.com";
    public bool IsNiceZhuanye { get; set; }
    public string SelectedRoleSort { get; set; } = "0";
    public DateTimeOffset SavedAt { get; set; } = DateTimeOffset.Now;

    public DongnippSDK.DongniUser ToUser() =>
        DongnippSDK.DongniUser.Restore(AccountName, Token, NickName, UserId, ApiEndpoint, IsNiceZhuanye);
}

internal static class SessionStore
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true
    };

    public static string DirectoryPath
    {
        get
        {
            string? custom = Environment.GetEnvironmentVariable("DONGNIPP_HOME");
            if (!string.IsNullOrWhiteSpace(custom))
            {
                return custom;
            }

            if (OperatingSystem.IsWindows())
            {
                return Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    "Dongnipp");
            }

            string? xdg = Environment.GetEnvironmentVariable("XDG_CONFIG_HOME");
            string baseDirectory = string.IsNullOrWhiteSpace(xdg)
                ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".config")
                : xdg;

            return Path.Combine(baseDirectory, "dongnipp");
        }
    }

    public static string FilePath => Path.Combine(DirectoryPath, "session.json");

    public static Session? Load()
    {
        try
        {
            if (!File.Exists(FilePath))
            {
                return null;
            }

            string raw = File.ReadAllText(FilePath);
            Session? session = JsonSerializer.Deserialize<Session>(raw, JsonOptions);

            return string.IsNullOrWhiteSpace(session?.Token) ? null : session;
        }
        catch (Exception ex)
        {
            Ui.Warn($"读取本地会话失败，将忽略：{ex.Message}");
            return null;
        }
    }

    public static void Save(Session session)
    {
        Directory.CreateDirectory(DirectoryPath);
        session.SavedAt = DateTimeOffset.Now;

        string tempPath = FilePath + ".tmp";
        File.WriteAllText(tempPath, JsonSerializer.Serialize(session, JsonOptions));
        File.Move(tempPath, FilePath, overwrite: true);

        if (!OperatingSystem.IsWindows())
        {
            // 令牌等同于账号密码，限制为仅当前用户可读写。
            File.SetUnixFileMode(FilePath, UnixFileMode.UserRead | UnixFileMode.UserWrite);
        }
    }

    public static bool Delete()
    {
        if (!File.Exists(FilePath)) return false;

        try
        {
            File.Delete(FilePath);
            return true;
        }
        catch (Exception ex)
        {
            Ui.Warn($"删除本地会话失败：{ex.Message}");
            return false;
        }
    }
}
