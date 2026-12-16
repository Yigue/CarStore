using System.Security.Cryptography;
using System.Text;

namespace Application.Users.Sessions;

/// <summary>saas-v2 F5.4: a human label ("Chrome en Windows") and a stable fingerprint for a user agent.</summary>
public static class DeviceLabels
{
    public static string Fingerprint(string? userAgent) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(userAgent?.Trim() ?? string.Empty)));

    public static string Describe(string? userAgent)
    {
        if (string.IsNullOrWhiteSpace(userAgent))
            return "Dispositivo desconocido";

        string ua = userAgent;
        string browser =
            Has(ua, "Edg/") ? "Edge"
            : Has(ua, "OPR/") || Has(ua, "Opera") ? "Opera"
            : Has(ua, "Firefox/") ? "Firefox"
            : Has(ua, "Chrome/") || Has(ua, "CriOS/") ? "Chrome"
            : Has(ua, "Safari/") ? "Safari"
            : "Navegador";
        string os =
            Has(ua, "iPhone") || Has(ua, "iPad") ? "iOS"
            : Has(ua, "Android") ? "Android"
            : Has(ua, "Windows") ? "Windows"
            : Has(ua, "Mac OS X") || Has(ua, "Macintosh") ? "macOS"
            : Has(ua, "Linux") ? "Linux"
            : "sistema desconocido";
        return $"{browser} en {os}";
    }

    private static bool Has(string ua, string token) => ua.Contains(token, StringComparison.OrdinalIgnoreCase);
}
