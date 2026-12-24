using System.Net;
using System.Net.Sockets;
using MicaAgenda.App.Services;

namespace MicaAgenda.Tests;

/// <summary>
/// 本机地址目录：MCP 连接地址靠它选 IP。
/// 关键回归是「有 EasyTier / Tailscale 组网 IP 时优先给组网地址，没有组网才给局域网地址」——
/// 旧实现走 Dns.GetHostAddresses(Dns.GetHostName())，多网卡机器上总是把 192.168.x 排在前面。
/// </summary>
public sealed class LocalAddressCatalogTests
{
    [Fact]
    public void EasyTierAdapter_WithEtPrefix_IsRecognizedAsMesh()
    {
        var candidate = LocalAddressCatalog.Classify("et_0_sample", "et_0_sample Tunnel", "10.0.0.3", true);

        Assert.NotNull(candidate);
        Assert.Equal(LocalAddressKind.Mesh, candidate!.Kind);
        Assert.Equal("EasyTier", candidate.Label);
        Assert.Equal("10.0.0.3", candidate.Address);
        Assert.Contains("组网", candidate.Display);
        Assert.Contains("EasyTier", candidate.Display);
    }

    [Fact]
    public void EasyTierAdapter_WithBrandName_IsRecognizedAsMesh()
    {
        var candidate = LocalAddressCatalog.Classify(
            "EasyTier", "EasyTier Virtual Adapter", "10.0.0.1", true);

        Assert.NotNull(candidate);
        Assert.Equal(LocalAddressKind.Mesh, candidate!.Kind);
        Assert.Equal("EasyTier", candidate.Label);
    }

    [Fact]
    public void TailscaleAdapter_IsRecognizedAsMesh()
    {
        var candidate = LocalAddressCatalog.Classify("Tailscale", "Tailscale Tunnel", "100.64.0.75", true);

        Assert.NotNull(candidate);
        Assert.Equal(LocalAddressKind.Mesh, candidate!.Kind);
        Assert.Equal("Tailscale", candidate.Label);
        Assert.Contains("Tailscale", candidate.Display);
    }

    [Theory]
    [InlineData("ZeroTier One [abcdef1234]", "ZeroTier Virtual Port", "10.147.0.5", "ZeroTier")]
    [InlineData("Radmin VPN", "Radmin VPN", "26.0.0.30", "Radmin VPN")]
    [InlineData("wg0", "WireGuard Tunnel", "10.10.0.2", "WireGuard")]
    [InlineData("wt0", "NetBird", "100.64.1.2", "NetBird")]
    [InlineData("蒲公英", "Oray PgyVisitor", "10.0.1.9", "蒲公英")]
    public void OtherMeshAdapters_AreRecognized(string name, string description, string address, string expectedLabel)
    {
        var candidate = LocalAddressCatalog.Classify(name, description, address, true);

        Assert.NotNull(candidate);
        Assert.Equal(LocalAddressKind.Mesh, candidate!.Kind);
        Assert.Equal(expectedLabel, candidate.Label);
    }

    [Fact]
    public void UnknownAdapter_InCgnatRange_IsStillTreatedAsMesh()
    {
        var candidate = LocalAddressCatalog.Classify("tun9", "Some Tunnel", "100.100.1.2", true);

        Assert.NotNull(candidate);
        Assert.Equal(LocalAddressKind.Mesh, candidate!.Kind);
    }

    [Fact]
    public void WlanAddress_IsClassifiedAsLan()
    {
        var candidate = LocalAddressCatalog.Classify("WLAN", "Sample Wi-Fi Adapter", "192.168.1.50", true);

        Assert.NotNull(candidate);
        Assert.Equal(LocalAddressKind.Lan, candidate!.Kind);
        Assert.Equal("192.168.1.50（局域网）", candidate.Display);
    }

    [Fact]
    public void VirtualMachineAdapters_AreNotMistakenForLan()
    {
        var vmware = LocalAddressCatalog.Classify(
            "VMware Network Adapter VMnet1", "VMware Virtual Ethernet Adapter for VMnet1", "192.168.80.1", true);
        var hyperV = LocalAddressCatalog.Classify(
            "vEthernet (Default Switch)", "Hyper-V Virtual Ethernet Adapter", "172.24.0.1", true);

        Assert.NotNull(vmware);
        Assert.NotNull(hyperV);
        Assert.Equal(LocalAddressKind.Other, vmware!.Kind);
        Assert.Equal(LocalAddressKind.Other, hyperV!.Kind);
    }

    [Theory]
    [InlineData("127.0.0.1", true)]
    [InlineData("169.254.137.89", true)]
    [InlineData("0.0.0.0", true)]
    [InlineData("fe80::1", true)]
    [InlineData("192.168.1.50", false)]
    public void UnusableAddresses_AreFilteredOut(string address, bool isUp)
    {
        Assert.Null(LocalAddressCatalog.Classify("WLAN", "Intel Wi-Fi", address, isUp));
    }

    [Fact]
    public void Order_PutsMeshFirst_ThenLan_ThenOther()
    {
        var lan = LocalAddressCatalog.Classify("WLAN", "Sample Wi-Fi Adapter", "192.168.1.50", true)!;
        var tailscale = LocalAddressCatalog.Classify("Tailscale", "Tailscale Tunnel", "100.64.0.75", true)!;
        var easyTier = LocalAddressCatalog.Classify("et_0_sample", "et_0_sample Tunnel", "10.0.0.3", true)!;
        var other = LocalAddressCatalog.Classify("Ethernet 2", "Realtek PCIe GbE", "8.8.8.8", true)!;

        var ordered = LocalAddressCatalog.Order([lan, tailscale, easyTier, other]);

        Assert.Equal(
            ["10.0.0.3", "100.64.0.75", "192.168.1.50", "8.8.8.8"],
            ordered.Select(candidate => candidate.Address).ToArray());
    }

    [Fact]
    public void Order_WithoutMesh_FallsBackToLan()
    {
        var lan = LocalAddressCatalog.Classify("WLAN", "Sample Wi-Fi Adapter", "192.168.1.50", true)!;
        var other = LocalAddressCatalog.Classify("Ethernet 2", "Realtek PCIe GbE", "8.8.8.8", true)!;

        var ordered = LocalAddressCatalog.Order([other, lan]);

        Assert.Equal(["192.168.1.50", "8.8.8.8"], ordered.Select(candidate => candidate.Address).ToArray());
        Assert.Equal(LocalAddressKind.Lan, ordered[0].Kind);
    }

    [Fact]
    public void Order_DeduplicatesSameAddress_KeepingMesh()
    {
        var ordered = LocalAddressCatalog.Order(
        [
            new LocalAddressCandidate("10.0.0.3", LocalAddressKind.Lan, "局域网"),
            new LocalAddressCandidate("10.0.0.3", LocalAddressKind.Mesh, "EasyTier", 10)
        ]);

        var only = Assert.Single(ordered);
        Assert.Equal(LocalAddressKind.Mesh, only.Kind);
        Assert.Equal("EasyTier", only.Label);
    }

    [Fact]
    public void GetCandidates_ReturnsUsableNonEmptyList()
    {
        var candidates = LocalAddressCatalog.GetCandidates();

        Assert.NotEmpty(candidates);
        Assert.All(candidates, candidate =>
        {
            Assert.True(IPAddress.TryParse(candidate.Address, out var ip));
            Assert.Equal(AddressFamily.InterNetwork, ip!.AddressFamily);
            Assert.False(string.IsNullOrWhiteSpace(candidate.Display));
        });
        Assert.Equal(candidates.Count, candidates.Select(candidate => candidate.Address).Distinct().Count());
        Assert.Equal(candidates[0].Address, LocalAddressCatalog.PrimaryAddress());
        // 有真实网卡时第一项必须是非回环地址（组网或局域网），不能退回 127.0.0.1。
        if (candidates.Count > 1)
        {
            Assert.NotEqual(LocalAddressKind.Loopback, candidates[0].Kind);
        }
    }
}
