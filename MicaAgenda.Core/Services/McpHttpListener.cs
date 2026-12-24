using System.Collections.Specialized;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading.Channels;
using MicaAgenda.App.Helpers;

namespace MicaAgenda.App.Services;

/// <summary>
/// 零权限的 HTTP/1.1 监听垫片：用 <see cref="TcpListener(IPAddress, int)"/> 绑定 <c>0.0.0.0</c>，
/// 解析请求行 / 头 / Content-Length，并以最小兼容面暴露给 <see cref="McpServer"/>。
///
/// <para><b>为什么不用 HttpListener</b>：绑 <c>http://localhost</c> 只能本机访问；
/// 绑通配地址 <c>http://+:port/</c> 在 Windows 上要先执行 <c>netsh http add urlacl</c>
/// （需要管理员权限），装个桌面挂件不该要求这个。TcpListener 自己啃 HTTP/1.1 不到两百行，
/// 零权限、零配置，同时天然支持局域网与 EasyTier / Tailscale 等组网地址。</para>
/// </summary>
internal sealed class McpHttpListener : IDisposable
{
    private const int MaxHeaderBytes = 64 * 1024;
    private const int MaxBodyBytes = 1024 * 1024;
    private const int ConnectionTimeoutSeconds = 180;

    private TcpListener? _listener;
    private CancellationTokenSource? _cts;
    private readonly Channel<McpHttpContext> _pending = Channel.CreateUnbounded<McpHttpContext>(
        new UnboundedChannelOptions { SingleReader = true, SingleWriter = false });

    public IReadOnlyList<string> Prefixes { get; private set; } = [];

    public void Start(int port)
    {
        Stop();

        _cts = new CancellationTokenSource();
        var listener = new TcpListener(IPAddress.Any, port);
        listener.Start();
        _listener = listener;
        Prefixes = [$"http://0.0.0.0:{port}/"];
        _ = AcceptLoopAsync(listener, _cts.Token);
    }

    public async Task<McpHttpContext> GetContextAsync(CancellationToken token)
    {
        return await _pending.Reader.ReadAsync(token);
    }

    public void Stop()
    {
        try { _cts?.Cancel(); } catch { /* 已取消 */ }
        try { _listener?.Stop(); } catch { /* 已停止 */ }
        _listener = null;
        _cts?.Dispose();
        _cts = null;
    }

    public void Close() => Stop();

    public void Dispose() => Stop();

    private async Task AcceptLoopAsync(TcpListener listener, CancellationToken token)
    {
        while (!token.IsCancellationRequested)
        {
            TcpClient client;
            try
            {
                client = await listener.AcceptTcpClientAsync(token);
            }
            catch (OperationCanceledException)
            {
                return;
            }
            catch (Exception ex)
            {
                AppLog.Error(ex, "McpHttpListener.Accept");
                return;
            }

            _ = Task.Run(async () =>
            {
                using (client)
                {
                    try
                    {
                        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(ConnectionTimeoutSeconds));
                        using var linked = CancellationTokenSource.CreateLinkedTokenSource(token, timeout.Token);
                        await using var stream = client.GetStream();
                        var request = await ReadRequestAsync(stream, linked.Token);
                        if (request is not null)
                        {
                            var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                            var context = new McpHttpContext(
                                request,
                                new McpHttpResponse(stream, () => completion.TrySetResult()),
                                completion);
                            await _pending.Writer.WriteAsync(context, linked.Token);
                            // 必须等 McpServer 写完响应再释放 TcpClient，否则连接会被提前关掉。
                            await context.Completion.WaitAsync(linked.Token);
                        }
                    }
                    catch (OperationCanceledException)
                    {
                        // 客户端超时或监听停止
                    }
                    catch (Exception ex)
                    {
                        AppLog.Error(ex, "McpHttpListener.Connection");
                    }
                }
            }, CancellationToken.None);
        }
    }

    private static async Task<McpHttpRequest?> ReadRequestAsync(Stream stream, CancellationToken token)
    {
        var buffer = new List<byte>(2048);
        var one = new byte[1];
        var headerEnd = -1;

        while (buffer.Count < MaxHeaderBytes)
        {
            var read = await stream.ReadAsync(one, token);
            if (read == 0)
            {
                return null;
            }

            buffer.Add(one[0]);
            var count = buffer.Count;
            if (count >= 4
                && buffer[count - 4] == '\r' && buffer[count - 3] == '\n'
                && buffer[count - 2] == '\r' && buffer[count - 1] == '\n')
            {
                headerEnd = count;
                break;
            }
        }

        if (headerEnd < 0)
        {
            return null;
        }

        var headerText = Encoding.UTF8.GetString(buffer.ToArray(), 0, headerEnd);
        var lines = headerText.Split("\r\n", StringSplitOptions.RemoveEmptyEntries);
        if (lines.Length == 0)
        {
            return null;
        }

        var requestLine = lines[0].Split(' ');
        if (requestLine.Length < 2)
        {
            return null;
        }

        var headers = new NameValueCollection(StringComparer.OrdinalIgnoreCase);
        foreach (var line in lines.Skip(1))
        {
            var colon = line.IndexOf(':');
            if (colon <= 0)
            {
                continue;
            }

            headers[line[..colon].Trim()] = line[(colon + 1)..].Trim();
        }

        var length = headers.Get("content-length") is { } lengthText
                     && int.TryParse(lengthText, out var parsed)
            ? Math.Clamp(parsed, 0, MaxBodyBytes)
            : 0;

        var body = Array.Empty<byte>();
        if (length > 0)
        {
            body = new byte[length];
            await stream.ReadExactlyAsync(body, token);
        }

        // 用回环基址拼成绝对 Uri，保证调用方读 Url.AbsolutePath 不会因相对 Uri 抛异常。
        var url = Uri.TryCreate(requestLine[1], UriKind.Absolute, out var absolute)
            ? absolute
            : new Uri(new Uri("http://localhost"), requestLine[1]);

        return new McpHttpRequest(
            requestLine[0],
            url,
            headers,
            length,
            new MemoryStream(body, writable: false));
    }
}

internal sealed class McpHttpContext(McpHttpRequest request, McpHttpResponse response, TaskCompletionSource completion)
{
    public McpHttpRequest Request { get; } = request;
    public McpHttpResponse Response { get; } = response;
    public Task Completion => completion.Task;
}

internal sealed class McpHttpRequest(
    string httpMethod,
    Uri url,
    NameValueCollection headers,
    long contentLength64,
    Stream inputStream)
{
    public string HttpMethod { get; } = httpMethod;
    public Uri Url { get; } = url;
    public NameValueCollection Headers { get; } = headers;
    public long ContentLength64 { get; } = contentLength64;
    public Encoding ContentEncoding { get; } = Encoding.UTF8;
    public Stream InputStream { get; } = inputStream;
}

internal sealed class McpHttpResponse(Stream stream, Action onCompleted)
{
    private readonly Stream _stream = stream;
    private readonly Action _onCompleted = onCompleted;
    private bool _closed;

    public int StatusCode { get; set; } = 200;
    public string ContentType { get; set; } = "application/json; charset=utf-8";
    public long ContentLength64 { get; set; }
    public NameValueCollection Headers { get; } = new(StringComparer.OrdinalIgnoreCase);
    public Stream OutputStream { get; } = new MemoryStream();

    public void Close()
    {
        if (_closed)
        {
            return;
        }

        _closed = true;
        var body = OutputStream is MemoryStream memory ? memory.ToArray() : [];
        var head = new StringBuilder();
        head.Append("HTTP/1.1 ").Append(StatusCode).Append(' ').Append(StatusText(StatusCode)).Append("\r\n");
        head.Append("Content-Type: ").Append(ContentType).Append("\r\n");
        head.Append("Content-Length: ").Append(body.Length).Append("\r\n");
        foreach (var key in Headers.AllKeys)
        {
            if (key is null)
            {
                continue;
            }

            head.Append(key).Append(": ").Append(Headers[key]).Append("\r\n");
        }

        head.Append("Connection: close\r\n\r\n");

        try
        {
            _stream.Write(Encoding.UTF8.GetBytes(head.ToString()));
            if (body.Length > 0)
            {
                _stream.Write(body);
            }

            _stream.Flush();
        }
        catch
        {
            // 客户端已断开，忽略写入失败
        }
        finally
        {
            _onCompleted();
        }
    }

    private static string StatusText(int status) => status switch
    {
        200 => "OK",
        202 => "Accepted",
        204 => "No Content",
        400 => "Bad Request",
        401 => "Unauthorized",
        403 => "Forbidden",
        405 => "Method Not Allowed",
        413 => "Payload Too Large",
        500 => "Internal Server Error",
        _ => "OK"
    };
}
