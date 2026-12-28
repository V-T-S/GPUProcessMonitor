using System.Reflection;
using System.Security.Cryptography;
using GPUProcessMonitor.App;

namespace GPUProcessMonitor.IntegrationTests;

public class UpgradeTests
{
    [Fact]
    public void VerifyPortableBuild()
    {
        var method=typeof(Dashboard).GetMethod("InstallVerifiedPackage",BindingFlags.Static|BindingFlags.NonPublic)!;
        var root=Path.Combine(Path.GetTempPath(),Guid.NewGuid().ToString("N"));
        var file=Environment.GetEnvironmentVariable("GPU_TEST_PACKAGE");
        Assert.IsType<InvalidDataException>(Assert.Throws<TargetInvocationException>(()=>method.Invoke(null,["missing","invalid",root])).InnerException);
        if(string.IsNullOrEmpty(file)) return;
        using var stream=File.OpenRead(file);
        var digest=Convert.ToHexString(SHA256.HashData(stream));
        try {
            Assert.IsType<InvalidDataException>(Assert.Throws<TargetInvocationException>(()=>method.Invoke(null,[file,new string('0',64),root])).InnerException);
            Assert.False(Directory.Exists(root));
            var folder=(string)method.Invoke(null,[file,digest,root])!;
            Assert.True(File.Exists(Path.Combine(folder,"GPUProcessMonitor.App.exe")));
            Assert.IsType<IOException>(Assert.Throws<TargetInvocationException>(()=>method.Invoke(null,[file,digest,root])).InnerException);
        } finally { if(Directory.Exists(root)) Directory.Delete(root,true); }
    }
}
