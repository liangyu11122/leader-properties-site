using Microsoft.Extensions.DependencyInjection;

namespace PropertySite.Api.Services;

/// <summary>
/// Operator commands for staff accounts, run on the server (`docker-entrypoint.sh create-staff EMAIL "Name" Admin|Agent`).
/// They reuse <see cref="StaffAccounts"/> so the rules are the web app's. The temporary password is written to the output once and is
/// never logged, audited or taken as an argument.
/// </summary>
public static class StaffCli
{
    public const string Actor = "cli";

    public static bool IsCommand(string[] args) => args.Length >= 1 && args[0] is "create-staff" or "reset-staff-password";

    public static async Task<int> RunAsync(string[] args, IServiceProvider services, TextWriter output, TextWriter error, CancellationToken ct = default)
    {
        using var scope = services.CreateScope();
        var accounts = scope.ServiceProvider.GetRequiredService<StaffAccounts>();

        if (args[0] == "create-staff")
        {
            if (args.Length != 4)
            {
                await error.WriteLineAsync("Usage: create-staff EMAIL \"Display name\" Admin|Agent");
                return 2;
            }
            var temporary = StaffAccounts.NewTemporaryPassword();
            var created = await accounts.CreateAsync(Actor, args[2], args[1], args[3], temporary, mustChange: true, ct);
            if (!created.Ok)
            {
                await error.WriteLineAsync($"Error: {created.Error}");
                return 1;
            }
            await output.WriteLineAsync($"Created {created.User!.Role} {created.User.Email} ({created.User.DisplayName}). They must choose a new password at first sign-in.");
            await output.WriteLineAsync($"Temporary password (shown once): {temporary}");
            return 0;
        }

        if (args.Length != 2)
        {
            await error.WriteLineAsync("Usage: reset-staff-password EMAIL");
            return 2;
        }
        var user = await accounts.FindByEmailAsync(args[1], ct);
        if (user == null)
        {
            await error.WriteLineAsync("Error: no account with that email.");
            return 1;
        }
        var reset = await accounts.ResetPasswordAsync(Actor, user.Id, ct);
        if (!reset.Ok)
        {
            await error.WriteLineAsync($"Error: {reset.Error}");
            return 1;
        }
        await output.WriteLineAsync($"Password reset for {user.Email}. They must choose a new password at next sign-in.");
        await output.WriteLineAsync($"Temporary password (shown once): {reset.TemporaryPassword}");
        return 0;
    }
}
