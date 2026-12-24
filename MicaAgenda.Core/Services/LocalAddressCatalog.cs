using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using MicaAgenda.App.Helpers;

namespace MicaAgenda.App.Services;

/// <summary>本机 IPv4 地址的分类：组网 / 局域网 / 其他 / 回环。</summary>
public enum LocalAddressKind
{
    Mesh,
    Lan,
    Other,
    Loopback
}

/// <summary>一个可作为 MCP 连接地址的本机 IPv4 地址。</summary>
public sealed record LocalAddressCandidate(string Address, LocalAddressKind Kind, string Label, int Priority = 0)
{
    public string Display => Kind switch
    {
        LocalAddressKind.Mesh => $"{Address}（组网 · {Label}）",
        LocalAddressKind.Lan => $"{Address}（局域网）",
        LocalAddressKind.Other => $"{Address}（{Label}）",
        _ => $"{Address}（本机）"
    };
}

/// <summary>
/// 本机可用于外部连接的 IPv4 地址目录（借鉴 zhuoyangnotes 实现）。
///
/// <para><b>为什么不用 Dns.GetHostAddresses(Dns.GetHostName())</b>：返回顺序跟 DNS 注册顺序走，
/// 多网卡机器上经常把 WLAN 的 192.168.x 排在最前，界面上的 MCP 连接地址和「一键复制 MCP JSON」
/// 就只给了局域网 IP —— 另一台机器拿着它走 EasyTier / Tailscale 组网当然连不上。
/// 这里直接枚举网卡：能认出 EasyTier（默认网卡名形如 <c>et_xxxxx</c>，名字里并没有 easytier）、
/// Tailscale、ZeroTier 等组网网卡，组网地址永远排在局域网前面；没有组网时才退回局域网。</para>
/// </summary>
public static class LocalAddressCatalog
{
    /// <summary>已知组网 / VPN 网卡关键字。数字越小越优先（EasyTier、Tailscale 排最前）。</summary>
    private static readonly (string Keyword, string Label, int Priority)[] MeshAdapters =
    [
        ("easytier", "EasyTier", 10),
        ("tailscale", "Tailscale", 20),
        ("zerotier", "ZeroTier", 30),
        ("wireguard", "WireGuard", 40),
        ("netbird", "NetBird", 50),
        ("radmin", "Radmin VPN", 60),
        ("hamachi", "Hamachi", 70),
        ("oray", "蒲公英", 80),
        ("pgy", "蒲公英", 80),
        ("蒲公英", "蒲公英", 80),
        ("cloudflare warp", "Cloudflare WARP", 90),
        ("cloudflarewarp", "Cloudflare WARP", 90),
        ("openvpn", "OpenVPN", 100),
        ("tap-windows", "VPN (TAP)", 110),
        ("softether", "SoftEther", 120),
        ("nebula", "Nebula", 130),
        ("n2n", "n2n", 140),
        ("wintun", "VPN (Wintun)", 150)
    ];

    /// <summary>没认出网卡名、但地址落在 100.64.0.0/10 这个组网常用段时的优先级。</summary>
    private const int MeshRangePriority = 200;

    /// <summary>
    /// 列出本机所有候选地址：组网 &gt; 局域网 &gt; 其他网卡；一个都没有时退回 127.0.0.1。
    /// 第一项就是默认应该展示给用户的地址。
    /// </summary>
    public static IReadOnlyList<LocalAddressCandidate> GetCandidates()
    {
        var found = new List<LocalAddressCandidate>();
        try
        {
            foreach (var adapter in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (adapter.NetworkInterfaceType == NetworkInterfaceType.Loopback)
                {
                    continue;
                }

                var isUp = adapter.OperationalStatus == OperationalStatus.Up;
                if (!isUp)
                {
                    continue;
                }

                IPInterfaceProperties properties;
                try
                {
                    properties = adapter.GetIPProperties();
                }
                catch
                {
                    // 某个网卡正在热插拔 / 驱动异常：跳过它，不影响其余网卡。
                    continue;
                }

                foreach (var unicast in properties.UnicastAddresses)
                {
                    var candidate = Classify(adapter.Name, adapter.Description, unicast.Address.ToString(), isUp);
                    if (candidate is not null)
                    {
                        found.Add(candidate);
                    }
                }
            }
        }
        catch (Exception ex)
        {
            AppLog.Error(ex, "LocalAddressCatalog.Enumerate");
        }

        if (found.Count == 0)
        {
            // 网卡枚举失败时退回旧的 DNS 口径，至少不比以前更差。
            try
            {
                foreach (var address in Dns.GetHostAddresses(Dns.GetHostName()))
                {
                    var candidate = Classify(string.Empty, string.Empty, address.ToString(), true);
                    if (candidate is not null)
                    {
                        found.Add(candidate);
                    }
                }
            }
            catch (Exception ex)
            {
                AppLog.Error(ex, "LocalAddressCatalog.DnsFallback");
            }
        }

        var ordered = Order(found);
        if (ordered.Count == 0)
        {
            return [new LocalAddressCandidate("127.0.0.1", LocalAddressKind.Loopback, "本机")];
        }

        return ordered;
    }

    /// <summary>默认对外展示的地址：有组网 IP 用组网 IP，没有才用局域网 IP，最后才是 127.0.0.1。</summary>
    public static string PrimaryAddress() => GetCandidates()[0].Address;

    /// <summary>
    /// 把一块网卡上的 IPv4 地址归类。纯函数，不碰真实网卡，便于单测覆盖各种组网适配器。
    /// 返回 null 表示这个地址不该给用户当连接地址（未启用 / 回环 / APIPA / 组播）。
    /// </summary>
    public static LocalAddressCandidate? Classify(string? adapterName, string? adapterDescription, string? addressText, bool isUp)
    {
        if (!isUp || string.IsNullOrWhiteSpace(addressText))
        {
            return null;
        }

        if (!IPAddress.TryParse(addressText.Trim(), out var address)
            || address.AddressFamily != AddressFamily.InterNetwork)
        {
            return null;
        }

        if (IPAddress.IsLoopback(address))
        {
            return null;
        }

        var bytes = address.GetAddressBytes();
        // 0.0.0.0（未配置）/ 169.254.x.x（APIPA，DHCP 没拿到地址）/ 组播与保留段
        if (bytes[0] == 0 || (bytes[0] == 169 && bytes[1] == 254) || bytes[0] >= 224)
        {
            return null;
        }

        var normalized = address.ToString();
        var identity = (adapterName ?? string.Empty) + " " + (adapterDescription ?? string.Empty);
        if (TryMatchMesh(identity, out var provider, out var priority))
        {
            return new LocalAddressCandidate(normalized, LocalAddressKind.Mesh, provider, priority);
        }

        // 100.64.0.0/10 是 CGNAT 共享地址段，Tailscale / EasyTier 等组网默认都用它；
        // 即使网卡名没认出来，落在这个段里也应当成组网地址。
        if (bytes[0] == 100 && bytes[1] is >= 64 and <= 127)
        {
            return new LocalAddressCandidate(normalized, LocalAddressKind.Mesh, "组网地址", MeshRangePriority);
        }

        if (IsVirtualMachineAdapter(identity))
        {
            return new LocalAddressCandidate(normalized, LocalAddressKind.Other, "虚拟网卡");
        }

        if (IsLan(bytes))
        {
            return new LocalAddressCandidate(normalized, LocalAddressKind.Lan, "局域网");
        }

        return new LocalAddressCandidate(normalized, LocalAddressKind.Other, "其他网卡");
    }

    /// <summary>去重后按「组网 &gt; 局域网 &gt; 其他 &gt; 回环」排序；同类里按组网优先级、再按地址排。</summary>
    public static IReadOnlyList<LocalAddressCandidate> Order(IEnumerable<LocalAddressCandidate> candidates)
    {
        return candidates
            .GroupBy(candidate => candidate.Address, StringComparer.Ordinal)
            .Select(group => group
                .OrderBy(candidate => KindRank(candidate.Kind))
                .ThenBy(candidate => candidate.Priority)
                .First())
            .OrderBy(candidate => KindRank(candidate.Kind))
            .ThenBy(candidate => candidate.Priority)
            .ThenBy(candidate => candidate.Address, StringComparer.Ordinal)
            .ToList();
    }

    private static bool TryMatchMesh(string identity, out string label, out int priority)
    {
        if (HasEasyTierAdapterPrefix(identity) || identity.Contains("easytier", StringComparison.OrdinalIgnoreCase))
        {
            label = "EasyTier";
            priority = 10;
            return true;
        }

        foreach (var (keyword, name, rank) in MeshAdapters)
        {
            if (identity.Contains(keyword, StringComparison.OrdinalIgnoreCase))
            {
                label = name;
                priority = rank;
                return true;
            }
        }

        label = string.Empty;
        priority = 0;
        return false;
    }

    /// <summary>
    /// EasyTier 在 Windows 上的虚拟网卡名默认是 <c>et_</c> 加随机后缀（例如 <c>et_xxxxx</c>），
    /// 网卡描述也只是 "<c>et_xxxxx Tunnel</c>"，不含 easytier 字样，只能按网卡名里的 et_ 前缀识别。
    /// </summary>
    private static bool HasEasyTierAdapterPrefix(string identity)
    {
        foreach (var token in identity.Split([' ', '\t', '(', ')', '[', ']', ':', '/', '\\'], StringSplitOptions.RemoveEmptyEntries))
        {
            if (token.Length > 3 && token.StartsWith("et_", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>VMware / Hyper-V / WSL 这类虚拟网卡也是 192.168 / 172.x，不能把它当成局域网地址。</summary>
    private static bool IsVirtualMachineAdapter(string identity)
    {
        return identity.Contains("vmware", StringComparison.OrdinalIgnoreCase)
               || identity.Contains("virtualbox", StringComparison.OrdinalIgnoreCase)
               || identity.Contains("hyper-v", StringComparison.OrdinalIgnoreCase)
               || identity.Contains("vethernet", StringComparison.OrdinalIgnoreCase)
               || identity.Contains("wsl", StringComparison.OrdinalIgnoreCase)
               || identity.Contains("docker", StringComparison.OrdinalIgnoreCase)
               || identity.Contains("wi-fi direct", StringComparison.OrdinalIgnoreCase)
               || identity.Contains("bluetooth", StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsLan(byte[] bytes)
    {
        return bytes[0] == 10
               || (bytes[0] == 172 && bytes[1] >= 16 && bytes[1] <= 31)
               || (bytes[0] == 192 && bytes[1] == 168);
    }

    private static int KindRank(LocalAddressKind kind) => kind switch
    {
        LocalAddressKind.Mesh => 0,
        LocalAddressKind.Lan => 1,
        LocalAddressKind.Other => 2,
        _ => 3
    };
}
