using System.Net;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using PropertySite.Api.Sync;

namespace PropertySite.Tests;

/// <summary>Guards the parts of the Fly.io deployment that can be checked without a Fly machine.</summary>
public class FlyDeploymentTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "propsite-fly-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        try { Directory.Delete(_dir, true); } catch { /* best effort */ }
    }

    private static string FlyToml()
    {
        for (var d = new DirectoryInfo(AppContext.BaseDirectory); d != null; d = d.Parent)
            if (File.Exists(Path.Combine(d.FullName, "fly.toml"))) return File.ReadAllText(Path.Combine(d.FullName, "fly.toml"));
        throw new FileNotFoundException("fly.toml not found above the test output folder");
    }

    private static string Setting(string toml, string key) =>
        Regex.Match(toml, @"^\s*" + Regex.Escape(key) + @"\s*=\s*""([^""]*)""", RegexOptions.Multiline).Groups[1].Value;

    [Fact]
    public void Fly_toml_health_check_sends_the_host_the_site_accepts_and_holds_no_secrets_or_feed_details()
    {
        var toml = FlyToml();
        var allowed = Setting(toml, "AllowedHosts");
        Assert.False(string.IsNullOrEmpty(allowed));
        Assert.DoesNotContain("*", allowed);
        // Fly's own health checker must not be rejected by host filtering, or fly-proxy stops routing to the machine.
        Assert.Matches(@"Host\s*=\s*""" + Regex.Escape(allowed.Split(';')[0]) + @"""", toml);
        Assert.Contains("/health", toml);
        var settings = string.Join("\n", toml.Split('\n').Where(l => !l.TrimStart().StartsWith('#')));
        Assert.DoesNotMatch(@"(?i)password|username|ovh\.net|Feed__Sftp", settings);
        Assert.Matches(@"(?m)^\s*min_machines_running\s*=\s*1\b", toml);
        Assert.Matches(@"(?m)^\s*auto_stop_machines\s*=\s*['""]off['""]", toml);
    }

    private HttpClient Client(string allowedHosts) => new WebApplicationFactory<Program>().WithWebHostBuilder(b =>
    {
        b.UseEnvironment("Development");
        b.UseSetting("AllowedHosts", allowedHosts);
        b.UseSetting("Storage:DataPath", Path.Combine(_dir, Guid.NewGuid().ToString("N")));
        b.UseSetting("Sync:Enabled", "false");
        b.UseSetting("Geocoding:Enabled", "false");
        b.UseSetting("Nearby:Enabled", "false");
        b.UseSetting("Feed:Local:Path", Path.Combine(_dir, "feed"));
    }).CreateClient();

    private static async Task<HttpStatusCode> Get(HttpClient c, string host)
    {
        var req = new HttpRequestMessage(HttpMethod.Get, "/health");
        req.Headers.Host = host;
        return (await c.SendAsync(req)).StatusCode;
    }

    [Fact]
    public async Task Health_answers_for_the_configured_host_and_not_for_a_forged_one()
    {
        var c = Client(Setting(FlyToml(), "AllowedHosts"));
        Assert.Equal(HttpStatusCode.OK, await Get(c, Setting(FlyToml(), "AllowedHosts").Split(';')[0]));
        Assert.Equal(HttpStatusCode.BadRequest, await Get(c, "evil.example"));
    }

    [Theory]
    [InlineData(null, null)]
    [InlineData("*", null)]
    [InlineData("leader-properties-site.fly.dev", "leader-properties-site.fly.dev")]
    [InlineData("www.example.com.au; example.com.au", "www.example.com.au")]
    [InlineData("*.example.com.au", "health.example.com.au")]
    [InlineData("*;www.example.com.au", "www.example.com.au")]
    public void The_container_health_check_sends_a_host_the_site_accepts(string? allowed, string? expected) =>
        Assert.Equal(expected, PropertySite.Api.Services.HealthCheckHost.From(allowed));

    [Fact]
    public void Big_photos_are_encoded_to_the_large_and_thumbnail_sizes_from_a_reduced_size_decode()
    {
        // The encoder decodes a 24-megapixel JPEG at 1/2 size (not ~96 MB at full size); the output must still be exactly the large size.
        var big = SkiaTestImages.Jpeg(6000, 4000);
        var r = ImageVariants.Encode(big, 400, 1600, ".jpg", 80);
        Assert.NotNull(r);
        Assert.Equal(1600, r!.Width);
        Assert.Equal(1067, r.Height);
        Assert.NotNull(r.Thumb);
    }
}

internal static class SkiaTestImages
{
    public static byte[] Jpeg(int w, int h)
    {
        using var bmp = new SkiaSharp.SKBitmap(w, h);
        using (var c = new SkiaSharp.SKCanvas(bmp))
        {
            c.Clear(SkiaSharp.SKColors.SteelBlue);
            using var p = new SkiaSharp.SKPaint { Color = SkiaSharp.SKColors.White };
            c.DrawCircle(w / 2f, h / 2f, h / 4f, p);
        }
        using var img = SkiaSharp.SKImage.FromBitmap(bmp);
        using var data = img.Encode(SkiaSharp.SKEncodedImageFormat.Jpeg, 80);
        return data.ToArray();
    }
}
