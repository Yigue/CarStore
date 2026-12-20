using Application.Abstractions.Billing;
using Application.Billing.ApplyBillingEvent;
using Application.Billing.Fiscal;
using Domain.Billing;
using FluentAssertions;
using Infrastructure.Database;
using Infrastructure.Fiscal;
using MediatR;
using Microsoft.AspNetCore.Hosting;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Xunit;

namespace WebApiTests.IntegrationTests.Billing;

/// <summary>
/// saas-v2 F2.5–F2.7 against the simulated fiscal provider: payment → invoice → refund → credit note,
/// including the retry policy and idempotency on a replayed event.
/// </summary>
public class FiscalInvoiceFlowTests
{
    [Fact]
    public async Task Payment_Refund_ProduceInvoiceAndCreditNote_WithRetryAndIdempotency()
    {
        await using var factory = new CustomWebApplicationFactory();
        var configured = factory.WithWebHostBuilder(b => b.ConfigureAppConfiguration((_, c) =>
            c.AddInMemoryCollection(new Dictionary<string, string?> { ["Fiscal:Provider"] = "simulated" })));
        using var client = configured.CreateClient();
        var services = configured.Services;
        using (var scope = services.CreateScope())
        {
            await scope.ServiceProvider.GetRequiredService<ApplicationDbContext>().Database.EnsureCreatedAsync();
        }

        var dealerId = Guid.NewGuid();
        using (var scope = services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            db.DealerSubscriptions.Add(DealerSubscription.CreatePending(dealerId, "cus_fiscal", "sub_fiscal"));
            await db.SaveChangesAsync();
        }

        var now = DateTime.UtcNow;

        async Task Apply(BillingEvent e)
        {
            using var scope = services.CreateScope();
            (await scope.ServiceProvider.GetRequiredService<ISender>().Send(new ApplyBillingEventCommand(e))).IsSuccess.Should().BeTrue();
            // Like the webhook jobs do: the command stages changes, the caller commits them.
            await scope.ServiceProvider.GetRequiredService<ApplicationDbContext>().SaveChangesAsync();
        }

        async Task<IssuePendingFiscalDocumentsResult> Issue()
        {
            using var scope = services.CreateScope();
            var r = await scope.ServiceProvider.GetRequiredService<ISender>().Send(new IssuePendingFiscalDocumentsCommand());
            r.IsSuccess.Should().BeTrue();
            return r.Value;
        }

        async Task<List<FiscalInvoice>> Docs()
        {
            using var scope = services.CreateScope();
            return await scope.ServiceProvider.GetRequiredService<ApplicationDbContext>().FiscalInvoices
                .IgnoreQueryFilters().AsNoTracking().OrderBy(i => i.CreatedAtUtc).ToListAsync();
        }

        var payment = new PaymentSucceeded("evt_pay_1", now, "cus_fiscal", "sub_fiscal", now, now.AddMonths(1), 1_000_000, "ars", "in_100");
        await Apply(payment);
        await Apply(payment with { ProviderEventId = "evt_pay_1_replay" }); // same payment reference: still one invoice

        (await Docs()).Should().ContainSingle(d => d.Kind == FiscalDocumentKind.Invoice && d.Status == FiscalDocumentStatus.Pending);

        // The first attempt fails transiently: it stays pending with a retry scheduled, not lost.
        var simulated = services.GetRequiredService<SimulatedFiscalInvoiceIssuer>();
        simulated.FailNext();
        (await Issue()).Retrying.Should().Be(1);
        (await Docs()).Single().Attempts.Should().Be(1);

        // Not due yet → nothing happens until the backoff elapses; fast-forward by clearing the schedule.
        using (var scope = services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var doc = await db.FiscalInvoices.IgnoreQueryFilters().SingleAsync();
            db.Entry(doc).Property(x => x.NextAttemptAtUtc).CurrentValue = now.AddMinutes(-1);
            await db.SaveChangesAsync();
        }

        (await Issue()).Issued.Should().Be(1);
        var invoice = (await Docs()).Single();
        invoice.Status.Should().Be(FiscalDocumentStatus.Issued);
        invoice.Cae.Should().HaveLength(14);

        await Apply(new ChargeRefunded("evt_ref_1", now, "cus_fiscal", "ch_1", "in_100", 1_000_000, 400_000, "ars", null));
        (await Issue()).Issued.Should().Be(1);
        await Apply(new ChargeRefunded("evt_ref_2", now, "cus_fiscal", "ch_1", "in_100", 1_000_000, 1_000_000, "ars", null));
        (await Issue()).Issued.Should().Be(1);

        var docs = await Docs();
        var notes = docs.Where(d => d.Kind == FiscalDocumentKind.CreditNote).ToList();
        notes.Select(n => n.AmountMinor).Should().BeEquivalentTo(new long[] { 400_000, 600_000 });
        notes.Should().OnlyContain(n => n.RelatedInvoiceId == invoice.Id && n.Status == FiscalDocumentStatus.Issued);
    }
}
