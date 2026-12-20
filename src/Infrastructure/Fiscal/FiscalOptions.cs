using Microsoft.Extensions.Options;
using System;
using System.Collections.Generic;

namespace Infrastructure.Fiscal;

/// <summary>
/// saas-v2 F2.5: <c>Fiscal:*</c>. <see cref="Provider"/> is <c>disabled</c> (default — no fiscal documents are
/// requested), <c>simulated</c> (in-memory CAE/number generator for tests and demos; refused in Production) or, once
/// F2.8 is done, <c>arca</c>.
/// </summary>
public sealed class FiscalOptions
{
    public const string SectionName = "Fiscal";
    public const string Disabled = "disabled";
    public const string Simulated = "simulated";
    public const string Arca = "arca";

    public string Provider { get; set; } = Disabled;

    public int PointOfSale { get; set; } = 1;

    /// <summary>Document letter CarStore issues (A/B/C), decided with its accountant.</summary>
    public string DocumentType { get; set; } = "B";

    public string IssuerName { get; set; } = "CarStore";

    public string? IssuerCuit { get; set; }

    /// <summary>Documents processed per job run (bounds the run time; the rest waits for the next tick).</summary>
    public int BatchSize { get; set; } = 20;

    public bool IsEnabled => !string.Equals(Provider, Disabled, StringComparison.OrdinalIgnoreCase);
}

public sealed class FiscalOptionsValidator : IValidateOptions<FiscalOptions>
{
    private static readonly string[] Letters = ["A", "B", "C"];

    public ValidateOptionsResult Validate(string? name, FiscalOptions options)
    {
        var failures = new List<string>();
        var provider = options.Provider?.ToLowerInvariant();

        if (provider is not (FiscalOptions.Disabled or FiscalOptions.Simulated or FiscalOptions.Arca))
        {
            failures.Add($"Fiscal:Provider '{options.Provider}' is unknown (disabled | simulated | arca).");
        }

        if (options.IsEnabled)
        {
            if (options.PointOfSale is < 1 or > 99_999)
            {
                failures.Add("Fiscal:PointOfSale must be between 1 and 99999.");
            }

            if (Array.IndexOf(Letters, options.DocumentType?.ToUpperInvariant()) < 0)
            {
                failures.Add("Fiscal:DocumentType must be A, B or C.");
            }

            if (options.BatchSize is < 1 or > 200)
            {
                failures.Add("Fiscal:BatchSize must be between 1 and 200.");
            }

            if (provider == FiscalOptions.Arca)
            {
                failures.Add("Fiscal:Provider 'arca' is not available yet (ARCA homologation F2.8 is pending).");
            }
        }

        return failures.Count == 0 ? ValidateOptionsResult.Success : ValidateOptionsResult.Fail(failures);
    }
}
