namespace PropertySite.Api.Services;

public static class HealthCheckHost
{
    /// <summary>
    /// The Host header the container's own health check must send. With a restricted AllowedHosts (production) a request to 127.0.0.1 is rejected
    /// with 400, which would make Docker report the container unhealthy. Null when any host is allowed.
    /// </summary>
    public static string? From(string? allowedHosts)
    {
        var first = (allowedHosts ?? "").Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .FirstOrDefault(h => h != "*");
        if (string.IsNullOrEmpty(first)) return null;
        return first.StartsWith("*.", StringComparison.Ordinal) ? "health." + first[2..] : first;
    }
}
