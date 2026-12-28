using GPUProcessMonitor.Infrastructure;

namespace GPUProcessMonitor.IntegrationTests;

public class NetworkTests
{
    [Fact]
    public void SeparatesDirectionsPidsAndWindows()
    {
        var window = new TrafficWindow();
        window.Add(1, 100, true, 30);
        window.Add(2, 20, false, 10);
        window.Add(1, 300, false, 20);
        window.Add(1, 200, true, 40);
        var result = window.Drain();
        Assert.Equal((300L,300L,20L),result[1]);
        Assert.Equal((20L,0L,10L),result[2]);
        Assert.Empty(window.Drain());
    }

    [Fact]
    public void DistinctPeersAndDnsAliases()
    {
        var traffic = new TrafficWindow();
        Remote one = new(5,"TCP","192.0.2.1",443), two = new(5,"UDP","192.0.2.2",443);
        traffic.Add(5, 123,true,1,one);
        traffic.Add(5, 456,false,1,one);
        traffic.Add(5, 789,false,1,two);
        Dictionary<Remote,(long Down,long Up)> endpoints = [];
        var totals = traffic.Drain(endpoints);
        Assert.Equal((456L,123L), endpoints[one]);
        Assert.Equal(1245, totals[5].Down);
        Assert.Equal(789, endpoints[two].Down);
        var cache = EndpointNames.Parse("a.example\n--------\n A (Host) Record : 192.0.2.1\nb.example\n--------\n A (Host) Record : 192.0.2.1\n AAAA Record : 2001:db8::1");
        Assert.Equal("a.example, b.example", cache["192.0.2.1"]);
        Assert.Equal("b.example", cache["2001:db8::1"]);
    }

    [Fact]
    public void EnumeratesAnEstablishedLocalSocket()
    {
        using var listener = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);
        listener.Start();
        using var client = new System.Net.Sockets.TcpClient();
        client.Connect((System.Net.IPEndPoint)listener.LocalEndpoint);
        using var accepted = listener.AcceptTcpClient();
        client.GetStream().Write(new byte[4096]);
        accepted.GetStream().ReadExactly(new byte[4096]);
        using var collector = new WindowsCollector();
        var sample = collector.Sample(default);
        var row = Assert.Single(sample.Network.Where(p => p.Info.Key.Pid == Environment.ProcessId));
        Assert.True(row.TcpConnections >= 2);
        Assert.Contains(row.Peers, e => e.Ip == "127.0.0.1" && e.Port == ((System.Net.IPEndPoint)listener.LocalEndpoint).Port);
        Assert.Null(row.DownloadBps);
        Assert.Null(row.UploadBps);
    }
}

