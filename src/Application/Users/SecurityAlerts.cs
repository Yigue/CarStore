using System.Globalization;
using Application.Abstractions.Email;
using Domain.Users;

namespace Application.Users;

/// <summary>
/// saas-v2 F5.5: "was this you?" emails after sensitive account changes. Queued in the background so a slow or
/// failing SMTP never blocks or fails the change itself; best effort by design (see <see cref="IBackgroundEmailQueue"/>).
/// </summary>
public static class SecurityAlerts
{
    public const string PasswordChanged = "se cambió la contraseña";
    public const string TwoFactorEnabled = "se activó la verificación en dos pasos";
    public const string TwoFactorDisabled = "se desactivó la verificación en dos pasos";
    public const string RecoveryCodesRegenerated = "se generaron nuevos códigos de recuperación";

    /// <summary>saas-v2 F5.4: first sign-in from a device (user agent) never seen for this user.</summary>
    public static string NewDeviceSignIn(string device, string? ip) =>
        ip is null ? $"se inició sesión desde un dispositivo nuevo ({device})" : $"se inició sesión desde un dispositivo nuevo ({device}, IP {ip})";

    public static void Notify(IBackgroundEmailQueue? queue, User user, string @event, DateTime nowUtc)
    {
        if (queue is null)
            return;

        queue.TryEnqueue(EmailTemplate.SecurityAlert, user.Email.Value, new Dictionary<string, string>
        {
            ["Name"] = string.IsNullOrWhiteSpace(user.FirstName) ? user.Email.Value : user.FirstName,
            ["Event"] = @event,
            ["OccurredAt"] = nowUtc.ToString("dd/MM/yyyy HH:mm", CultureInfo.InvariantCulture),
        });
    }
}
