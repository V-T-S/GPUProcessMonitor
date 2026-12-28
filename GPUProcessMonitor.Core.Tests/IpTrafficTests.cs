using GPUProcessMonitor.Core;

namespace GPUProcessMonitor.Core.Tests;

public class IpTrafficTests
{
    [Fact]
    public void GroupsByAddressAcrossProtocolsWithoutInventingMissingRates()
    {
        var p = new GpuProcess(new(new(42,1), "test", null), null,null,[])
        {
            Peers = [
                new("TCP","192.0.2.1",443,"a.test, b.test",null,null,21,7),
                new("UDP","192.0.2.1",53,"a.test",null,null,10,5),
                new("TCP","2001:db8::1",80,null,null,null,null,0),
                new("TCP","2001:db8::1",443,null,null,null,4,6)]
        };
        var result = IpTraffic.Group(p);
        Assert.Equal(2,result.Length);
        Assert.Equal("a.test, b.test",result[0].Names);
        Assert.Equal("TCP/UDP",result[0].Protocols);
        Assert.Equal(31,result[0].Down);
        Assert.Equal(12,result[0].Up);
        Assert.Null(result[1].Down);
        Assert.Equal(6,result[1].Up);
        Assert.Equal("",result[1].Names);
    }
}
