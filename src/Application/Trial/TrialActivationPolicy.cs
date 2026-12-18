using Application.Onboarding;

namespace Application.Trial;

/// <summary>
/// saas-v2 F4.5: activation emails on days 1, 3 and 7 of the trial, for dealers whose onboarding is still incomplete.
/// Day N covers the N-th 24-hour window of the trial (day 1 = first day). The job runs hourly, so each window is
/// caught; the notification dedupe key makes each day fire at most once per dealer.
/// </summary>
public static class TrialActivationPolicy
{
    public const int TrialLengthDays = 14;

    public static readonly IReadOnlyList<int> ActivationDays = [1, 3, 7];

    /// <summary>The activation day this instant falls in, or null when no email is due.</summary>
    public static int? ActivationDayFor(DateTime trialEndsAtUtc, DateTime nowUtc)
    {
        if (nowUtc >= trialEndsAtUtc)
        {
            return null;
        }

        DateTime trialStart = trialEndsAtUtc.AddDays(-TrialLengthDays);
        if (nowUtc < trialStart)
        {
            return null;
        }

        int day = (int)Math.Floor((nowUtc - trialStart).TotalDays) + 1;
        return ActivationDays.Contains(day) ? day : null;
    }
}

/// <summary>Copy for each activation email. Kept in code (not templates) so the wording is reviewed with the tests.</summary>
public static class TrialActivationMessages
{
    private static readonly IReadOnlyDictionary<string, string> StepLabels = new Dictionary<string, string>
    {
        ["branding"] = "Subí el logo y elegí los colores",
        ["first_car_with_photos"] = "Cargá tu primer auto con fotos",
        ["invite_user"] = "Invitá a tu equipo",
        ["connect_integration"] = "Conectá una integración o un webhook",
        ["visit_public_site"] = "Mirá tu sitio público",
    };

    public static string LabelFor(string stepKey) => StepLabels.GetValueOrDefault(stepKey, stepKey);

    public static (string Subject, string Body, string InAppBody) Build(int day, IReadOnlyList<string> pendingStepKeys)
    {
        string subject = day switch
        {
            1 => "Empezó tu prueba de CarStore: tres pasos para arrancar",
            3 => "Llevás 3 días de prueba: te faltan algunos pasos",
            _ => "Mitad de tu prueba: te quedan 7 días",
        };

        string lead = day switch
        {
            1 => "Tu prueba de 14 días ya empezó. Para aprovecharla, estos son los pasos que te sugerimos:",
            3 => "Vas por buen camino. Todavía te faltan estos pasos para tener la concesionaria lista:",
            _ => "Te quedan 7 días de prueba. Esto es lo que todavía no hiciste:",
        };

        string items = string.Concat(pendingStepKeys.Select(k => $"<li>{LabelFor(k)}</li>"));
        string body = $"<html><body><p>Hola,</p><p>{lead}</p><ul>{items}</ul><p>Podés retomarlo desde el checklist del panel.</p></body></html>";
        string inApp = $"Te faltan {pendingStepKeys.Count} paso(s) para completar la configuración.";
        return (subject, body, inApp);
    }
}
