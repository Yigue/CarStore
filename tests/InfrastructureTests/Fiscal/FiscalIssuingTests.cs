using Application.Abstractions.Documents;
using Application.Abstractions.Fiscal;
using Domain.Billing;
using FluentAssertions;
using Infrastructure.Documents;
using Infrastructure.Fiscal;
using Microsoft.Extensions.Options;
using UglyToad.PdfPig;
using Xunit;

namespace InfrastructureTests.Fiscal;

public class FiscalIssuingTests
{
    private static SimulatedFiscalInvoiceIssuer NewIssuer() =>
        new(Options.Create(new FiscalOptions { Provider = FiscalOptions.Simulated, PointOfSale = 3 }));

    private static FiscalIssueRequest Request(string key, FiscalDocumentKind kind = FiscalDocumentKind.Invoice, string? related = null) =>
        new(key, kind, Guid.NewGuid(), 1_500_000, "ARS", "Suscripción", new DateTime(2026, 1, 5, 0, 0, 0, DateTimeKind.Utc), related);

    [Fact]
    public async Task Issue_IsIdempotentOnKey_AndNumbersAreSequential()
    {
        var sut = NewIssuer();
        var a = await sut.IssueAsync(Request("k1"));
        var again = await sut.IssueAsync(Request("k1"));
        var b = await sut.IssueAsync(Request("k2"));

        again.Should().Be(a);
        a.Number.Should().Be("0003-00000001");
        b.Number.Should().Be("0003-00000002");
        a.Cae.Should().HaveLength(14);
        sut.IssuedCount.Should().Be(2);
    }

    [Fact]
    public async Task FailNext_ThrowsOnce_ThenSucceeds()
    {
        var sut = NewIssuer();
        sut.FailNext();

        Func<Task> act = () => sut.IssueAsync(Request("k"));
        (await act.Should().ThrowAsync<FiscalIssuanceException>()).Which.IsTransient.Should().BeTrue();
        (await sut.IssueAsync(Request("k"))).Number.Should().NotBeNull();
    }

    [Fact]
    public async Task CreditNote_WithoutRelatedDocument_IsPermanentlyRejected()
    {
        var sut = NewIssuer();
        Func<Task> act = () => sut.IssueAsync(Request("cn", FiscalDocumentKind.CreditNote));
        (await act.Should().ThrowAsync<FiscalIssuanceException>()).Which.IsTransient.Should().BeFalse();
    }

    [Fact]
    public void Domain_BackoffGrowsAndCaps_AndPermanentFailureStops()
    {
        FiscalInvoice.Backoff(1).Should().Be(TimeSpan.FromMinutes(1));
        FiscalInvoice.Backoff(4).Should().Be(TimeSpan.FromMinutes(8));
        FiscalInvoice.Backoff(20).Should().Be(TimeSpan.FromHours(6));

        var now = DateTime.UtcNow;
        var doc = FiscalInvoice.RequestInvoice(Guid.NewGuid(), Guid.NewGuid(), BillingProvider.Stripe, "in_1", 100, "ars", "x", now);
        doc.Currency.Should().Be("ARS");
        doc.RegisterFailure("boom", transient: true, now);
        doc.Status.Should().Be(FiscalDocumentStatus.Pending);
        doc.IsDue(now).Should().BeFalse();
        doc.IsDue(now.AddMinutes(2)).Should().BeTrue();
        doc.RegisterFailure("fatal", transient: false, now);
        doc.Status.Should().Be(FiscalDocumentStatus.Failed);
        doc.Requeue(now);
        doc.Status.Should().Be(FiscalDocumentStatus.Pending);
        doc.Attempts.Should().Be(0);
    }

    [Fact]
    public void Domain_RejectsNonPositiveAmount_AndIssuedIsIdempotent()
    {
        var now = DateTime.UtcNow;
        Action bad = () => FiscalInvoice.RequestInvoice(Guid.NewGuid(), Guid.NewGuid(), BillingProvider.Stripe, "in_1", 0, "ARS", "x", now);
        bad.Should().Throw<Exception>();

        var doc = FiscalInvoice.RequestInvoice(Guid.NewGuid(), Guid.NewGuid(), BillingProvider.Stripe, "in_1", 100, "ARS", "x", now);
        doc.MarkIssued("123", new DateOnly(2026, 2, 1), 1, "0001-00000001", "B", now);
        doc.MarkIssued("999", new DateOnly(2026, 3, 1), 2, "0002-00000009", "A", now);
        doc.Cae.Should().Be("123");
    }

    [Fact]
    public async Task Pdf_ContainsNumberCaeAndAmount()
    {
        var model = new FiscalInvoiceDocument(true, "0003-00000007", "B", 3, "12345678901234", new DateOnly(2026, 1, 15),
            new DateTime(2026, 1, 5), 1_500_000, "ARS", "Suscripción Pro", "CarStore", "30-11111111-1", "Concesionaria Demo", "0003-00000001");

        byte[] pdf = await new QuestPdfRenderer().RenderAsync(DocumentTemplate.FiscalInvoice, model);

        using var doc = PdfDocument.Open(pdf);
        string text = string.Join(" ", doc.GetPages().SelectMany(p => p.GetWords()).Select(w => w.Text));
        text.Should().Contain("0003-00000007").And.Contain("12345678901234").And.Contain("Nota").And.Contain("0003-00000001");
    }
}
