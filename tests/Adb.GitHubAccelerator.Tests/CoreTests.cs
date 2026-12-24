using System;
using System.Collections.Generic;
using System.IO;
using System.Text.RegularExpressions;
using Xunit;
using Adb.GitHubAccelerator.Shared;

namespace Adb.GitHubAccelerator.Tests;

// 只测纯逻辑（PAC 生成、域名判定、静态 IP 池、版本单一真源），
// 涉及注册表、证书、真实网络的部分交给 build\smoke.ps1 做端到端验证。
public class CoreTests
{
    [Fact]
    public void PacScript_使用传入端口()
    {
        string pac = Core.PacScript(9001);
        Assert.Contains("127.0.0.1:9001", pac);
        Assert.DoesNotContain("127.0.0.1:8848", pac);
    }

    [Fact]
    public void PacScript_覆盖GitHub域名()
    {
        string pac = Core.PacScript(8848);
        Assert.Contains("github.com", pac);
        Assert.Contains("githubusercontent.com", pac);
    }

    [Fact]
    public void PacScript_默认直连不劫持全站()
    {
        string pac = Core.PacScript(8848);
        Assert.Contains("return 'DIRECT'", pac);
        Assert.DoesNotContain("baidu.com", pac);
        Assert.DoesNotContain("PROXY 127.0.0.1:8848; PROXY", pac);
    }

    [Theory]
    [InlineData("github.com", true)]
    [InlineData("GitHub.COM", true)]
    [InlineData("api.github.com", true)]
    [InlineData("codeload.github.com", true)]
    [InlineData("raw.githubusercontent.com", true)]
    [InlineData("release-assets.githubusercontent.com", true)]
    [InlineData("github.com.evil.example", false)]
    [InlineData("notgithub.com", false)]
    [InlineData("github.io", false)]
    [InlineData("", false)]
    public void IsGithubHost_边界判定(string host, bool expected)
    {
        Assert.Equal(expected, Const.IsGithubHost(host));
    }

    [Fact]
    public void IsGithubHost_空引用返回false()
    {
        Assert.False(Const.IsGithubHost(null));
    }

    [Fact]
    public void DefaultPool_返回合法IP且非空()
    {
        List<string> pool = Core.DefaultPool("github.com");
        Assert.NotEmpty(pool);
        foreach (string ip in pool)
            Assert.Matches(@"^\d{1,3}\.\d{1,3}\.\d{1,3}\.\d{1,3}$", ip);
    }

    [Fact]
    public void DefaultPool_未知域名返回空池()
    {
        Assert.Empty(Core.DefaultPool("example.com"));
    }

    [Fact]
    public void 版本号格式合法()
    {
        Assert.Matches(@"^\d+\.\d+\.\d+$", Const.Version);
    }

    [Fact]
    public void 版本号与工程文件单一真源一致()
    {
        string root = RequireRepoRoot();
        string props = Path.Combine(root, "Directory.Build.props");
        Assert.True(File.Exists(props), "找不到 Directory.Build.props");
        Match m = Regex.Match(File.ReadAllText(props), "<AppVersion>([^<]+)</AppVersion>");
        Assert.True(m.Success, "Directory.Build.props 里没有 <AppVersion>");
        Assert.Equal(Const.Version, m.Groups[1].Value.Trim());
    }

    [Fact]
    public void 源码里不再双写版本常量()
    {
        string root = RequireRepoRoot();
        string core = Path.Combine(root, "app", "Adb.GitHubAccelerator", "Shared", "Core.cs");
        Assert.True(File.Exists(core));
        // 版本只能来自 Directory.Build.props 注入，源文件里不该再有字面量
        Assert.DoesNotMatch(@"public const string Version = """, File.ReadAllText(core));
    }

    [Theory]
    [InlineData(true, true, false)]    // 管理员 + 证书已装：不需要提权
    [InlineData(true, false, false)]   // 管理员：直接装就行，不弹 UAC
    [InlineData(false, true, false)]   // 普通账户 + 证书已装：直接加速，这是「装过一次之后人人可用」的关键
    [InlineData(false, false, true)]   // 普通账户 + 证书没装：唯一需要提权的场景
    public void ShouldRequestElevation_只在缺证书且非管理员时提权(bool elevated, bool caTrusted, bool expected)
    {
        Assert.Equal(expected, Core.ShouldRequestElevation(elevated, caTrusted));
    }

    [Fact]
    public void 清单以普通权限启动()
    {
        string root = RequireRepoRoot();
        string manifest = Path.Combine(root, "app", "Adb.GitHubAccelerator", "app.manifest");
        Assert.True(File.Exists(manifest));
        string text = File.ReadAllText(manifest);
        Assert.Contains("level=\"asInvoker\"", text);
        Assert.DoesNotContain("requireAdministrator", text);
    }

    [Fact]
    public void 工程按自包含单文件发布()
    {
        string root = RequireRepoRoot();
        string csproj = Path.Combine(root, "app", "Adb.GitHubAccelerator", "Adb.GitHubAccelerator.csproj");
        string text = File.ReadAllText(csproj);
        Assert.Contains("<SelfContained>true</SelfContained>", text);
        Assert.Contains("<PublishSingleFile>true</PublishSingleFile>", text);
    }

    static string RequireRepoRoot()
    {
        string? root = FindRepoRoot();
        if (root is null) throw new InvalidOperationException("找不到仓库根目录（应同时存在 global.json 与 Directory.Build.props）");
        return root;
    }

    static string? FindRepoRoot()
    {
        string? dir = AppContext.BaseDirectory;
        for (int i = 0; i < 8 && dir != null; i++)
        {
            if (File.Exists(Path.Combine(dir, "global.json")) && File.Exists(Path.Combine(dir, "Directory.Build.props")))
                return dir;
            dir = Path.GetDirectoryName(dir.TrimEnd(Path.DirectorySeparatorChar));
        }
        return null;
    }
}
