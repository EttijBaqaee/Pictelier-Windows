using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.RegularExpressions;

namespace Pictelier;

internal static class SetupRules
{
    internal sealed record Range(string Label, string Unit, int Min, int Max, bool Unlimited = false)
    {
        internal string Hint => $"{(Unlimited ? "0 或 " : "")}{Min}–{Max}";
        internal bool Accepts(string text, out int number) =>
            int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out number) &&
            text.All(char.IsAsciiDigit) && ((Unlimited && number == 0) || (number >= Min && number <= Max));
    }

    internal static readonly Dictionary<string, Range> Numbers = new()
    {
        ["APP_PORT"] = new("服务端口", "", 1, 65535),
        ["UPLOAD_MAX_FILE_MB"] = new("单个文件", "MiB", 1, 1024),
        ["UPLOAD_MAX_TOTAL_MB"] = new("单次上传总量", "MiB", 1, 2048),
        ["MEM_LIMIT_MB"] = new("内存上限", "MiB", 512, 65536, true),
        ["PIDS_LIMIT"] = new("进程数上限", "个", 8, 4096, true),
        ["HEALTH_INTERVAL_SEC"] = new("检查间隔", "秒", 5, 3600),
        ["HEALTH_TIMEOUT_SEC"] = new("单次超时", "秒", 1, 120),
        ["HEALTH_RETRIES"] = new("连续失败阈值", "次", 1, 20),
        ["HEALTH_START_PERIOD_SEC"] = new("启动宽限期", "秒", 0, 600),
        ["LOG_MAX_MB"] = new("单个日志上限", "MB", 1, 512),
        ["LOG_MAX_FILES"] = new("保留日志文件数", "个", 1, 30)
    };

    internal static readonly Dictionary<string, (string Label, string Suffix)> Paths = new()
    {
        ["APP_BASE_PATH"] = ("主页", ""),
        ["ASSETS_BASE_PATH"] = ("静态资源", "assets/"),
        ["API_BASE_PATH"] = ("接口", "api/"),
        ["MEDIA_BASE_PATH"] = ("媒体文件", "media/"),
        ["REFERENCE_BASE_PATH"] = ("公网参考图", "references/"),
        ["HEALTH_BASE_PATH"] = ("健康检查", "health"),
        ["SYNCSERVER_BASE_PATH"] = ("同步服务", "syncserver")
    };

    internal static string Preview(string key, string value, string home)
    {
        if (key == "ASSETS_BASE_PATH" && value.Length == 0) value = home;
        var prefix = string.Join('/', value.Split('/', StringSplitOptions.RemoveEmptyEntries));
        return (prefix.Length == 0 ? "/" : $"/{prefix}/") + Paths[key].Suffix;
    }

    internal static string? Overlap(JsonObject config)
    {
        string home = config.Str("APP_BASE_PATH");
        string page = Preview("APP_BASE_PATH", home, home);
        foreach (var (key, route) in Paths)
        {
            if (key == "APP_BASE_PATH") continue;
            string path = Preview(key, config.Str(key), home).TrimEnd('/') + "/";
            if (page.StartsWith(path, StringComparison.Ordinal))
                return $"主页前缀不能与{route.Label}路径 {path} 重叠。请调整其中一个前缀。";
        }
        return null;
    }

    private static bool Space(char c) => (char.IsWhiteSpace(c) && c != '\u0085') || c == '\uFEFF';

    internal static bool ValidSecret(string value) => value.Length <= 2048 &&
        value.EnumerateRunes().Count() is >= 8 and <= 1024 && !value.Any(c => c < ' ' || Space(c));

    internal static string? CheckText(string key, string text)
    {
        if (text.Length > 1024 || text.Any(c => c < ' ')) return "最多可填写 1024 个字符，不能含控制字符。";
        if (Paths.ContainsKey(key) && (text.Any(c => !char.IsAsciiLetterOrDigit(c) && c is not ('_' or '-' or '/')) ||
            text.Trim('/').Contains("//", StringComparison.Ordinal)))
            return "路径只能包含英文字母、数字、短横线、下划线和斜线，不能有空白或空路径段。";
        return key switch
        {
            "INSTANCE_NAME" when text.All(Space) || text.Length > 48 => "实例名称需为 1–48 个字符，不能全是空白。",
            "APP_DATA_DIR" => DirectoryHint(text),
            "TRUSTED_PROXIES" when text.Length != 0 && !text.Split(',').All(ValidNetwork) =>
                "请用英文逗号分隔 IP 或受限 CIDR。IPv4 前缀为 1–32，IPv6 为 1–128，不能信任所有来源。",
            "CORS_ORIGIN" when text != "*" && !ValidOrigin(text) =>
                "请填写 * 或单个完整的 HTTP(S) 来源，不能包含用户名、密码、路径、查询参数、片段或空白。",
            _ => null
        };
    }

    // Only check Windows path syntax here. The manager checks permissions, links and locks.
    private static string? DirectoryHint(string text)
    {
        if (text.Length == 0) return "请填写数据目录，或选择本机文件夹。";
        const string hint = @"请使用本机专用文件夹，例如 .\data 或 D:\PictelierData，不能使用网络路径或保留名称。";
        var drive = text.Length >= 2 && char.IsAsciiLetter(text[0]) && text[1] == ':';
        if (Space(text[0]) || Space(text[^1]) || text[0] is '/' or '\\' ||
            (drive && (text.Length < 3 || text[2] is not ('/' or '\\'))) ||
            text[(drive ? 2 : 0)..].IndexOfAny([':', '<', '>', '"', '|', '?', '*']) >= 0) return hint;
        foreach (var part in text.Split(['/', '\\'], StringSplitOptions.None))
        {
            if (part is "." or "..") continue;
            if (part.EndsWith('.') || part.EndsWith(' ') ||
                Regex.IsMatch(part, @"^(con|prn|aux|nul|com[0-9]|lpt[0-9])(\.|$)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant))
                return hint;
        }
        static bool Inside(string child, string parent)
        {
            string relative = Path.GetRelativePath(parent, child);
            return relative != ".." && !relative.StartsWith(@"..\", StringComparison.Ordinal) && !Path.IsPathRooted(relative);
        }
        var absolute = Path.GetFullPath(text, Service.Home);
        if (absolute == Path.GetPathRoot(absolute) || Inside(Service.Home, absolute) || Inside(absolute, Service.Core) ||
            Inside(absolute, Service.ConfigDir) || Inside(absolute, Path.Combine(Service.Home, "logs")))
            return "不能使用程序、配置、日志目录或磁盘根目录。请为数据选择专用文件夹。";
        return null;
    }

    private static bool ValidNetwork(string item)
    {
        var parts = item.Trim().Split('/');
        string address = parts[0];
        if (parts.Length > 2 || address.IndexOfAny(['%', '[', ']']) >= 0 || !IPAddress.TryParse(address, out var ip)) return false;
        bool ipv4 = ip.AddressFamily == AddressFamily.InterNetwork;
        if (ipv4 && ip.ToString() != address) return false; // Reject short, octal and hexadecimal IPv4.
        if (parts.Length == 1) return true;
        string bits = parts[1];
        return bits.Length is >= 1 and <= 3 && bits[0] != '0' && bits.All(char.IsAsciiDigit) &&
            int.Parse(bits, CultureInfo.InvariantCulture) <= (ipv4 ? 32 : 128);
    }

    private static bool ValidOrigin(string text) => !text.Any(Space) &&
        Uri.TryCreate(text, UriKind.Absolute, out var url) && url.Scheme is "http" or "https" &&
        url.Host.Length != 0 && url.UserInfo.Length == 0 && url.Query.Length == 0 && url.Fragment.Length == 0 && url.AbsolutePath == "/";

    internal static bool LocalApp(string address, int port) => Uri.TryCreate(address, UriKind.Absolute, out var url) &&
        url.Scheme == "http" && url.Host == "127.0.0.1" && url.Port == port &&
        url.UserInfo.Length == 0 && url.Query.Length == 0 && url.Fragment.Length == 0;

    internal static string? ErrorKey(string message, IEnumerable<string> keys)
    {
        if (Regex.IsMatch(message, "当前(?:管理员)?密码|currentPassword")) return "currentPassword";
        foreach (Match match in Regex.Matches(message, @"[A-Z][A-Z0-9_]+"))
        {
            var key = match.Value switch { "PORT" => "APP_PORT", "DATA_DIR" => "APP_DATA_DIR", _ => match.Value };
            if (keys.Contains(key)) return key;
        }
        (string Pattern, string Key)[] hints =
        [
            ("应用密钥|数据库密钥|原密钥", "APP_SECRET"), ("管理员密码", "ADMIN_PASSWORD"), ("实例名称", "INSTANCE_NAME"),
            ("数据目录|目录不可写", "APP_DATA_DIR"), ("端口", "APP_PORT"), ("上传总量|单次上传", "UPLOAD_MAX_TOTAL_MB"),
            ("单文件", "UPLOAD_MAX_FILE_MB"), ("跨域", "CORS_ORIGIN"), ("受信任的代理", "TRUSTED_PROXIES")
        ];
        foreach (var hint in hints) if (Regex.IsMatch(message, hint.Pattern)) return hint.Key;
        return null;
    }
}
