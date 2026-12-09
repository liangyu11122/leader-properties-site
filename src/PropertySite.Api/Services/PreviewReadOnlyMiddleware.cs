using Microsoft.Extensions.Options;
using PropertySite.Api.Options;

namespace PropertySite.Api.Services;

/// <summary>
/// Site:PreviewReadOnly. For a public preview that strangers can open: every API call that is not a read (GET/HEAD/OPTIONS) is refused
/// before it reaches authentication, antiforgery or a controller, so no form, login or admin action can do anything.
/// </summary>
public class PreviewReadOnlyMiddleware(RequestDelegate next, IOptions<SiteOptions> site)
{
    public const string Message = "This is a read-only preview of the website. Enquiries, applications and sign-in are switched off here.";

    public Task InvokeAsync(HttpContext ctx)
    {
        if (site.Value.PreviewReadOnly && ctx.Request.Path.StartsWithSegments("/api") && !IsRead(ctx.Request.Method))
        {
            ctx.Response.StatusCode = StatusCodes.Status403Forbidden;
            ctx.Response.Headers.CacheControl = "no-store";
            return ctx.Response.WriteAsJsonAsync(new { error = Message, previewReadOnly = true });
        }
        return next(ctx);
    }

    private static bool IsRead(string method) =>
        HttpMethods.IsGet(method) || HttpMethods.IsHead(method) || HttpMethods.IsOptions(method);
}
