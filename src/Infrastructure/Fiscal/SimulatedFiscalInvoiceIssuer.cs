using Application.Abstractions.Fiscal;
using Domain.Billing;
using Microsoft.Extensions.Options;
using System;
using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace Infrastructure.Fiscal;

/// <summary>
/// saas-v2 F2.5: in-memory fiscal provider. Behaves like the contract of the real one — sequential numbers per
/// (point of sale, type, kind), a 14-digit CAE valid 10 days, and full idempotency on the request key (a retry
/// returns the document already issued) — but nothing it produces is a legally valid document.
/// Test hooks (<see cref="FailNext"/>) let the retry policy be exercised deterministically.
/// </summary>
public sealed class SimulatedFiscalInvoiceIssuer : IFiscalInvoiceIssuer
{
    private readonly FiscalOptions _options;
    private readonly ConcurrentDictionary<string, FiscalIssueResult> _issued = new();
    private readonly ConcurrentDictionary<string, long> _counters = new();
    private readonly ConcurrentQueue<(string Message, bool Transient)> _failures = new();
    private readonly object _gate = new();

    public SimulatedFiscalInvoiceIssuer(IOptions<FiscalOptions> options)
    {
        _options = options.Value;
    }

    public bool IsEnabled => true;

    public FiscalIssuerProfile Profile => new(_options.IssuerName, _options.IssuerCuit);

    /// <summary>Number of distinct documents issued (idempotent retries do not count).</summary>
    public int IssuedCount => _issued.Count;

    /// <summary>The next call fails once with the given outcome (queued, in order).</summary>
    public void FailNext(string message = "ARCA no disponible", bool transient = true) => _failures.Enqueue((message, transient));

    public Task<FiscalIssueResult> IssueAsync(FiscalIssueRequest request, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();

        lock (_gate)
        {
            if (_issued.TryGetValue(request.IdempotencyKey, out var existing))
            {
                return Task.FromResult(existing);
            }

            if (_failures.TryDequeue(out var failure))
            {
                throw new FiscalIssuanceException(failure.Message, failure.Transient);
            }

            if (request.AmountMinor <= 0)
            {
                throw new FiscalIssuanceException("El importe del comprobante debe ser mayor a cero.", isTransient: false);
            }

            if (request.Kind == FiscalDocumentKind.CreditNote && string.IsNullOrWhiteSpace(request.RelatedDocumentNumber))
            {
                throw new FiscalIssuanceException("Una nota de crédito requiere el comprobante original.", isTransient: false);
            }

            var counterKey = $"{_options.PointOfSale}:{_options.DocumentType}:{request.Kind}";
            var sequence = _counters.AddOrUpdate(counterKey, 1, (_, current) => current + 1);
            var number = $"{_options.PointOfSale:D4}-{sequence:D8}";
            var cae = Cae(request.IdempotencyKey);
            var result = new FiscalIssueResult(
                cae,
                DateOnly.FromDateTime(request.EmissionDateUtc.AddDays(10)),
                _options.PointOfSale,
                number,
                _options.DocumentType.ToUpperInvariant());

            _issued[request.IdempotencyKey] = result;
            return Task.FromResult(result);
        }
    }

    private static string Cae(string key)
    {
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(key));
        var value = BitConverter.ToUInt64(hash, 0) % 100_000_000_000_000UL;
        return value.ToString("D14");
    }
}
