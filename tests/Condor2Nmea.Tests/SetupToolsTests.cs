using System.IO.Compression;
using System.Text;
using Condor2Nmea.Runtime.Network;
using Condor2Nmea.Runtime.Updates;
using Condor2Nmea.Runtime.VirtualCom;

namespace Condor2Nmea.Tests;

public class SetupToolsTests
{
    // ------------------------------------------------------------ firewall

    [Fact]
    public void FirewallStatusIsParsedFromPowerShellJson()
    {
        var s = FirewallManager.ParseStatus(
            """{"Ports":["4353,4354"],"Block":1,"Profiles":[{"Alias":"WLAN","Category":"Public"},{"Alias":"Ethernet","Category":"Private"}]}""");
        Assert.Equal(new[] { 4353, 4354 }, s.AllowedPorts);
        Assert.Equal(1, s.BlockRules);
        Assert.True(s.ProfileOf("wlan")!.IsPublic);
        Assert.False(s.ProfileOf("Ethernet")!.IsPublic);
        Assert.False(s.Allows(new[] { 4353, 4354 })); // block rule wins
    }

    [Fact]
    public void FirewallStatusAcceptsSingleValuesAndRanges()
    {
        // ConvertTo-Json writes a single profile as object, not array
        var s = FirewallManager.ParseStatus("""{"Ports":"4350-4355","Block":0,"Profiles":{"Alias":"WLAN","Category":"Private"}}""");
        Assert.True(s.Allows(new[] { 4353, 4354 }));
        Assert.Single(s.Profiles);
        Assert.Equal(new[] { 4360 }, s.MissingPorts(new[] { 4353, 4360 }));
    }

    [Fact]
    public void FirewallStatusWithoutRuleMissesAllPorts()
    {
        var s = FirewallManager.ParseStatus("""{"Ports":[],"Block":0,"Profiles":null}""");
        Assert.Equal(new[] { 4353, 4354 }, s.MissingPorts(new[] { 4353, 4354, 4353 }));
    }

    [Fact]
    public void FirewallFixAllowsAllProfilesAndRemovesBlockRules()
    {
        var script = FirewallManager.BuildFixScript(new[] { 4354, 4353, 4354 }, @"C:\Users\O'Brien\Condor2NMEA.exe");
        Assert.Contains("-LocalPort 4353,4354 -Profile Any", script);
        Assert.Contains(@"-Program 'C:\Users\O''Brien\Condor2NMEA.exe'", script);
        Assert.Contains("Remove-NetFirewallRule", script);
    }

    // ------------------------------------------------------------ updates

    [Theory]
    [InlineData("v0.1", "0.1.0")]
    [InlineData("v0.2.1", "0.2.1")]
    [InlineData("1.0-beta", "1.0.0")]
    [InlineData("V2", "2.0.0")]
    [InlineData("nightly", null)]
    public void ReleaseTagsAreParsed(string tag, string? expected) =>
        Assert.Equal(expected, UpdateChecker.ParseTag(tag)?.ToString(3));

    [Fact]
    public void NewestReleaseIgnoresDraftsAndCountsPrereleases()
    {
        const string json = """
            [
              {"tag_name":"v0.3","name":"","draft":true,"prerelease":false,"html_url":"https://x/v0.3"},
              {"tag_name":"v0.1","name":"v0.1 Beta","draft":false,"prerelease":true,"html_url":"https://x/v0.1"},
              {"tag_name":"v0.2","name":"v0.2 Beta","draft":false,"prerelease":true,"html_url":"https://x/v0.2"}
            ]
            """;
        var r = UpdateChecker.NewerThan(json, new Version(0, 1, 0));
        Assert.NotNull(r);
        Assert.Equal("v0.2", r!.Tag);
        Assert.Equal("https://x/v0.2", r.Url);
        Assert.Null(UpdateChecker.NewerThan(json, new Version(0, 2, 0)));
    }

    // ------------------------------------------------------------ com0com download

    [Fact]
    public async Task Com0comSetupWithWrongChecksumIsNeverExtracted()
    {
        var dir = Directory.CreateTempSubdirectory().FullName;
        try
        {
            var zip = Path.Combine(dir, "c.zip");
            using (var archive = ZipFile.Open(zip, ZipArchiveMode.Create))
            {
                var e = archive.CreateEntry("com0com-2.2.2.0-x64-fre-signed/setup.exe");
                await using var s = e.Open();
                await s.WriteAsync(Encoding.ASCII.GetBytes("not the real installer"));
            }
            await Assert.ThrowsAsync<Com0comException>(() => Com0comDownloader.ExtractSetupAsync(zip, dir));
            Assert.False(File.Exists(Path.Combine(dir, "com0com-2.2.2.0-setup.exe")));
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }

    [Fact]
    public void ChecksumComparisonIgnoresCase() =>
        Assert.True(Com0comDownloader.HashMatches(Encoding.ASCII.GetBytes("abc"),
            "BA7816BF8F01CFEA414140DE5DAE2223B00361A396177A9CB410FF61F20015AD"));
}
