using Application.Billing.Fiscal;
using MediatR;
using Microsoft.Extensions.Logging;
using Quartz;
using System.Threading.Tasks;

namespace Infrastructure.BackgroundJobs;

/// <summary>
/// saas-v2 F2.5: every minute, issues the fiscal documents that are due (new ones and scheduled retries). All the
/// logic — ordering, retries, notification — is in <see cref="IssuePendingFiscalDocumentsCommand"/>; the job only
/// triggers it, so it is covered by handler tests and a failed run never leaves half-saved state behind.
/// </summary>
[DisallowConcurrentExecution]
public sealed class IssueFiscalDocumentsJob : IJob
{
    private readonly ISender _sender;
    private readonly Microsoft.Extensions.Options.IOptions<Infrastructure.Fiscal.FiscalOptions> _options;
    private readonly ILogger<IssueFiscalDocumentsJob> _logger;

    public IssueFiscalDocumentsJob(
        ISender sender,
        Microsoft.Extensions.Options.IOptions<Infrastructure.Fiscal.FiscalOptions> options,
        ILogger<IssueFiscalDocumentsJob> logger)
    {
        _sender = sender;
        _options = options;
        _logger = logger;
    }

    public async Task Execute(IJobExecutionContext context)
    {
        var result = await _sender.Send(new IssuePendingFiscalDocumentsCommand(_options.Value.BatchSize), context.CancellationToken);
        if (result.IsFailure)
        {
            _logger.LogError("Fiscal issuance run failed: {Error}", result.Error.Description);
            return;
        }

        var r = result.Value;
        if (r.Issued + r.Retrying + r.Failed > 0)
        {
            _logger.LogInformation("Fiscal issuance run: {Issued} issued, {Retrying} retrying, {Failed} failed, {Deferred} deferred.",
                r.Issued, r.Retrying, r.Failed, r.Deferred);
        }
    }
}
