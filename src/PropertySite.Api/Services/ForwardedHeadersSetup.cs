using System.Net;
using Microsoft.AspNetCore.Builder;
using PropertySite.Api.Options;

namespace PropertySite.Api.Services;

public static class ForwardedHeadersSetup
{
    /// <summary>Applies the settings on top of ASP.NET's defaults, which already trust loopback only. A bad entry fails startup rather than silently trusting nothing or everything.</summary>
    public static void Apply(ForwardedHeadersOptions o, ForwardedHeadersSettings s)
    {
        o.ForwardedHeaders = Microsoft.AspNetCore.HttpOverrides.ForwardedHeaders.XForwardedFor | Microsoft.AspNetCore.HttpOverrides.ForwardedHeaders.XForwardedProto;
        o.ForwardLimit = Math.Max(1, s.ForwardLimit);
        if (!string.IsNullOrWhiteSpace(s.ClientIpHeader)) o.ForwardedForHeaderName = s.ClientIpHeader.Trim();
        foreach (var raw in s.Trusted.SelectMany(t => (t ?? "").Split([',', ';', ' '], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)))
        {
            if (raw.Contains('/'))
            {
                if (!IPNetwork.TryParse(raw, out var net))
                    throw new InvalidOperationException($"ForwardedHeaders:Trusted contains an invalid network '{raw}' (expected e.g. 172.28.0.0/16).");
                o.KnownIPNetworks.Add(net);
            }
            else
            {
                if (!IPAddress.TryParse(raw, out var ip))
                    throw new InvalidOperationException($"ForwardedHeaders:Trusted contains an invalid address '{raw}' (expected an IP address or CIDR network; wildcards are not allowed).");
                o.KnownProxies.Add(ip);
            }
        }
    }
}
