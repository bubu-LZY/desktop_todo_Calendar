using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Xml;
using System.Xml.Linq;

namespace MicaAgenda.App.Services;

/// <summary>WebDAV 上的一个备份文件（只保留展示与下载所需的字段）。</summary>
public sealed record WebDavBackupEntry(
    string Name,
    DateTimeOffset? ModifiedAt,
    long Size)
{
    /// <summary>给下拉框 / 日志用的可读描述。</summary>
    public string DisplayText
    {
        get
        {
            var time = ModifiedAt is null ? "时间未知" : ModifiedAt.Value.ToLocalTime().ToString("yyyy-MM-dd HH:mm");
            var size = Size > 0 ? $" · {FormatSize(Size)}" : string.Empty;
            return $"{time} · {Name}{size}";
        }
    }

    private static string FormatSize(long bytes)
    {
        if (bytes < 1024)
        {
            return $"{bytes} B";
        }

        if (bytes < 1024 * 1024)
        {
            return $"{bytes / 1024.0:0.#} KB";
        }

        return $"{bytes / (1024.0 * 1024.0):0.##} MB";
    }
}

/// <summary>WebDAV 连接测试结果。</summary>
public sealed record WebDavTestResult(bool Ok, string Message);

/// <summary>
/// 极简 WebDAV 客户端（只依赖 BCL HttpClient，无第三方库）：
/// 支持 MKCOL 建目录、PUT 上传、PROPFIND 列目录、GET 下载。
/// 兼容坚果云 / Nextcloud / OwnCloud / Alist / 群晖 / Apache mod_dav 等常见实现：
/// 鉴权只用 Basic Auth，XML 解析不依赖命名空间前缀（不同服务端前缀五花八门）。
/// </summary>
public sealed class WebDavClient : IDisposable
{
    private readonly HttpClient _http;

    public WebDavClient()
    {
        _http = new HttpClient { Timeout = TimeSpan.FromSeconds(30) };
    }

    // ===== URL 拼接 =====

    /// <summary>规范化 WebDAV 根地址：去空白、去尾部斜杠。空串原样返回。</summary>
    public static string NormalizeBaseUrl(string? url)
        => (url ?? string.Empty).Trim().TrimEnd('/');

    /// <summary>
    /// 把「根地址 + 远端目录 + 文件名」拼成合法 URL：每一段单独做百分号编码，
    /// 中文目录名 / 带空格的目录名都不会拼坏；空目录段自动跳过。
    /// </summary>
    public static string BuildUrl(string baseUrl, string? directory, string? fileName = null)
    {
        var root = NormalizeBaseUrl(baseUrl);
        if (root.Length == 0)
        {
            return string.Empty;
        }

        var sb = new StringBuilder(root);
        foreach (var segment in SplitSegments(directory))
        {
            sb.Append('/').Append(Uri.EscapeDataString(segment));
        }

        if (!string.IsNullOrWhiteSpace(fileName))
        {
            sb.Append('/').Append(Uri.EscapeDataString(fileName.Trim()));
        }

        return sb.ToString();
    }

    private static IEnumerable<string> SplitSegments(string? directory)
        => (directory ?? string.Empty)
            .Replace('\\', '/')
            .Split('/', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    // ===== 连接测试 =====

    /// <summary>
    /// 测试 WebDAV 配置：先尝试创建远端目录（已存在不算错），再 PROPFIND 读一次目录属性。
    /// 返回可读结果，不抛异常（网络错误也翻译成一句能照着排查的话）。
    /// </summary>
    public async Task<WebDavTestResult> TestAsync(
        string baseUrl, string? userName, string? password, string? directory, CancellationToken ct = default)
    {
        var root = NormalizeBaseUrl(baseUrl);
        if (root.Length == 0)
        {
            return new WebDavTestResult(false, "未填写 WebDAV 地址。");
        }

        if (!Uri.TryCreate(root, UriKind.Absolute, out var uri)
            || (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
        {
            return new WebDavTestResult(false, "WebDAV 地址需要以 http:// 或 https:// 开头。");
        }

        try
        {
            var segments = SplitSegments(directory).ToList();
            if (segments.Count > 0)
            {
                var mkcol = await EnsureDirectoryAsync(root, userName, password, directory, ct);
                if (!mkcol.Ok)
                {
                    return mkcol;
                }
            }

            var target = segments.Count > 0 ? BuildUrl(root, directory) + "/" : root + "/";
            var request = CreateRequest(new HttpMethod("PROPFIND"), target, userName, password);
            request.Headers.TryAddWithoutValidation("Depth", "0");
            request.Content = new StringContent(PropfindBody, Encoding.UTF8, "application/xml");

            using var response = await _http.SendAsync(request, ct);
            if (response.StatusCode is HttpStatusCode.Unauthorized)
            {
                return new WebDavTestResult(false, "连接失败：账号或密码不正确（401）。");
            }

            if ((int)response.StatusCode == 207 || response.IsSuccessStatusCode)
            {
                return new WebDavTestResult(true, $"连接成功 ✓（目录：{string.Join("/", segments.DefaultIfEmpty("（根目录）"))}）");
            }

            var body = await response.Content.ReadAsStringAsync(ct);
            return new WebDavTestResult(false, $"连接失败：HTTP {(int)response.StatusCode} {Truncate(body, 160)}");
        }
        catch (Exception ex)
        {
            return new WebDavTestResult(false, "连接失败：" + ex.Message);
        }
    }

    // ===== 上传 =====

    /// <summary>
    /// 上传一个文本文件到远端目录（目录不存在时自动 MKCOL 创建）。
    /// 失败抛 <see cref="InvalidOperationException"/>，消息可直接展示给用户。
    /// </summary>
    public async Task UploadAsync(
        string baseUrl, string? userName, string? password, string? directory,
        string fileName, string content, CancellationToken ct = default)
    {
        var root = RequireValidBaseUrl(baseUrl);
        if (string.IsNullOrWhiteSpace(fileName))
        {
            throw new ArgumentException("fileName is required", nameof(fileName));
        }

        var segments = SplitSegments(directory).ToList();
        if (segments.Count > 0)
        {
            var mkcol = await EnsureDirectoryAsync(root, userName, password, directory, ct);
            if (!mkcol.Ok)
            {
                throw new InvalidOperationException(mkcol.Message);
            }
        }

        var target = BuildUrl(root, directory, fileName);
        using var request = CreateRequest(HttpMethod.Put, target, userName, password);
        request.Content = new StringContent(content, Encoding.UTF8, "application/json");

        using var response = await _http.SendAsync(request, ct);
        if (!response.IsSuccessStatusCode)
        {
            var body = await response.Content.ReadAsStringAsync(ct);
            throw new InvalidOperationException(
                DescribeStatus(response.StatusCode, body, "上传"));
        }
    }

    // ===== 列出备份 =====

    /// <summary>
    /// 列出远端目录下的备份文件（只保留 <c>micaagenda-backup-*.json</c>），
    /// 按修改时间倒序（最新在前）；目录不存在或为空时返回空列表。
    /// </summary>
    public async Task<List<WebDavBackupEntry>> ListBackupsAsync(
        string baseUrl, string? userName, string? password, string? directory, CancellationToken ct = default)
    {
        var root = RequireValidBaseUrl(baseUrl);
        var target = BuildUrl(root, directory) + "/";
        using var request = CreateRequest(new HttpMethod("PROPFIND"), target, userName, password);
        request.Headers.TryAddWithoutValidation("Depth", "1");
        request.Content = new StringContent(PropfindBody, Encoding.UTF8, "application/xml");

        using var response = await _http.SendAsync(request, ct);
        var body = await response.Content.ReadAsStringAsync(ct);

        if (response.StatusCode == HttpStatusCode.NotFound)
        {
            return [];
        }

        if (!response.IsSuccessStatusCode && (int)response.StatusCode != 207)
        {
            throw new InvalidOperationException(DescribeStatus(response.StatusCode, body, "读取备份列表"));
        }

        return ParsePropfind(body);
    }

    /// <summary>
    /// 解析 PROPFIND 的 207 Multi-Status 响应。只按元素 LocalName 匹配，
    /// 不关心服务端用 d: / D: / lp1: 哪个前缀。
    /// </summary>
    internal static List<WebDavBackupEntry> ParsePropfind(string xml)
    {
        var result = new List<WebDavBackupEntry>();
        if (string.IsNullOrWhiteSpace(xml))
        {
            return result;
        }

        XDocument doc;
        try
        {
            var settings = new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null };
            using var stringReader = new StringReader(xml);
            using var reader = XmlReader.Create(stringReader, settings);
            doc = XDocument.Load(reader);
        }
        catch
        {
            return result;
        }

        foreach (var response in doc.Descendants().Where(e => e.Name.LocalName == "response"))
        {
            var href = response.Elements().FirstOrDefault(e => e.Name.LocalName == "href")?.Value;
            if (string.IsNullOrWhiteSpace(href))
            {
                continue;
            }

            // 目录自身的 href 以 / 结尾，不是备份文件
            var trimmedHref = href.Trim();
            if (trimmedHref.EndsWith('/'))
            {
                continue;
            }

            var lastSegment = trimmedHref[(trimmedHref.LastIndexOf('/') + 1)..];
            string name;
            try
            {
                name = Uri.UnescapeDataString(lastSegment);
            }
            catch
            {
                name = lastSegment;
            }

            if (!IsBackupFileName(name))
            {
                continue;
            }

            DateTimeOffset? modified = null;
            long size = 0;

            foreach (var propstat in response.Elements().Where(e => e.Name.LocalName == "propstat"))
            {
                // 只采信 200 OK 的 propstat（部分服务端会把不存在的属性放在 404 段里）
                var status = propstat.Elements().FirstOrDefault(e => e.Name.LocalName == "status")?.Value ?? string.Empty;
                if (status.Length > 0 && !status.Contains(" 200 ", StringComparison.Ordinal))
                {
                    continue;
                }

                var prop = propstat.Elements().FirstOrDefault(e => e.Name.LocalName == "prop");
                if (prop is null)
                {
                    continue;
                }

                var modifiedText = prop.Elements().FirstOrDefault(e => e.Name.LocalName == "getlastmodified")?.Value;
                if (!string.IsNullOrWhiteSpace(modifiedText)
                    && DateTimeOffset.TryParse(modifiedText, System.Globalization.CultureInfo.InvariantCulture,
                        System.Globalization.DateTimeStyles.AssumeUniversal, out var parsed))
                {
                    modified = parsed;
                }

                var lengthText = prop.Elements().FirstOrDefault(e => e.Name.LocalName == "getcontentlength")?.Value;
                if (!string.IsNullOrWhiteSpace(lengthText) && long.TryParse(lengthText, out var parsedLength))
                {
                    size = parsedLength;
                }
            }

            result.Add(new WebDavBackupEntry(name, modified, size));
        }

        return result
            .OrderByDescending(e => e.ModifiedAt ?? DateTimeOffset.MinValue)
            .ThenByDescending(e => e.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    // ===== 下载 =====

    /// <summary>按备份条目下载文件内容（按「根地址 + 目录 + 文件名」重新拼 URL，不直接信任服务端返回的 href）。</summary>
    public async Task<string> DownloadAsync(
        string baseUrl, string? userName, string? password, string? directory,
        WebDavBackupEntry entry, CancellationToken ct = default)
    {
        var root = RequireValidBaseUrl(baseUrl);
        var target = BuildUrl(root, directory, entry.Name);
        using var request = CreateRequest(HttpMethod.Get, target, userName, password);
        using var response = await _http.SendAsync(request, ct);
        var body = await response.Content.ReadAsStringAsync(ct);
        if (!response.IsSuccessStatusCode)
        {
            throw new InvalidOperationException(DescribeStatus(response.StatusCode, body, "下载备份"));
        }

        return body;
    }

    /// <summary>是否是本程序生成的备份文件名。</summary>
    internal static bool IsBackupFileName(string? name)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            return false;
        }

        return name.StartsWith("micaagenda-backup-", StringComparison.OrdinalIgnoreCase)
               && name.EndsWith(".json", StringComparison.OrdinalIgnoreCase);
    }

    // ===== 内部工具 =====

    private const string PropfindBody =
        "<?xml version=\"1.0\" encoding=\"utf-8\"?>" +
        "<d:propfind xmlns:d=\"DAV:\"><d:prop>" +
        "<d:displayname/><d:getcontentlength/><d:getlastmodified/><d:resourcetype/>" +
        "</d:prop></d:propfind>";

    /// <summary>
    /// 确保远端目录存在：逐级 MKCOL。已存在（405 / 301 / 200 / 204）视为成功；
    /// 401 / 403 / 409 等翻译成可读错误返回，不抛异常。
    /// </summary>
    private async Task<WebDavTestResult> EnsureDirectoryAsync(
        string root, string? userName, string? password, string? directory, CancellationToken ct)
    {
        var accumulated = new List<string>();
        foreach (var segment in SplitSegments(directory))
        {
            accumulated.Add(segment);
            var url = BuildUrl(root, string.Join('/', accumulated));
            using var request = CreateRequest(new HttpMethod("MKCOL"), url, userName, password);
            using var response = await _http.SendAsync(request, ct);
            var code = (int)response.StatusCode;

            if (response.IsSuccessStatusCode || code is 301 or 302 or 405)
            {
                continue;
            }

            var body = await response.Content.ReadAsStringAsync(ct);
            return new WebDavTestResult(false, DescribeStatus(response.StatusCode, body, $"创建远端目录 {string.Join('/', accumulated)}"));
        }

        return new WebDavTestResult(true, string.Empty);
    }

    private static HttpRequestMessage CreateRequest(HttpMethod method, string url, string? userName, string? password)
    {
        var request = new HttpRequestMessage(method, url);
        if (!string.IsNullOrEmpty(userName))
        {
            var raw = $"{userName}:{password ?? string.Empty}";
            var token = Convert.ToBase64String(Encoding.UTF8.GetBytes(raw));
            request.Headers.Authorization = new AuthenticationHeaderValue("Basic", token);
        }

        return request;
    }

    private static string RequireValidBaseUrl(string? baseUrl)
    {
        var root = NormalizeBaseUrl(baseUrl);
        if (root.Length == 0)
        {
            throw new InvalidOperationException("未配置 WebDAV 地址。");
        }

        if (!Uri.TryCreate(root, UriKind.Absolute, out var uri)
            || (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
        {
            throw new InvalidOperationException("WebDAV 地址需要以 http:// 或 https:// 开头。");
        }

        return root;
    }

    private static string DescribeStatus(HttpStatusCode status, string body, string action) => status switch
    {
        HttpStatusCode.Unauthorized => $"{action}失败：账号或密码不正确（401）。",
        HttpStatusCode.Forbidden => $"{action}失败：没有权限（403），请检查账号对该目录的写权限。",
        HttpStatusCode.NotFound => $"{action}失败：远端路径不存在（404），请检查 WebDAV 地址与目录。",
        HttpStatusCode.Conflict => $"{action}失败：上级目录不存在（409），请检查 WebDAV 地址是否正确。",
        HttpStatusCode.InsufficientStorage => $"{action}失败：远端空间不足（507）。",
        _ => $"{action}失败：HTTP {(int)status} {Truncate(body, 160)}"
    };

    private static string Truncate(string text, int max)
    {
        text = text.Replace("\r", " ").Replace("\n", " ").Trim();
        return text.Length <= max ? text : text[..max] + "…";
    }

    public void Dispose() => _http.Dispose();
}
