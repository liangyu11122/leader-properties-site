namespace PropertySite.Api.Domain;

/// <summary>A setting an administrator changed in the Settings screen. Values override configuration/environment; secrets inside are encrypted.</summary>
public class AppSetting
{
    public string Key { get; set; } = "";
    public string Value { get; set; } = "";
    public DateTime UpdatedUtc { get; set; } = DateTime.UtcNow;
    public string? UpdatedBy { get; set; }
}
