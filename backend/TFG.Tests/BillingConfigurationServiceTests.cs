using TFG.Application.BillingRules;
using TFG.Application.BillingSeries;

namespace TFG.Tests;

public sealed class BillingConfigurationServiceTests
{
    [Fact]
    public async Task BillingVersionKeepsZeroVatSeparateFromExemptionAndNormalizesCodes()
    {
        var repository = new RecordingBillingRuleRepository();
        var service = new BillingRuleVersionService(repository);
        var input = new BillingRuleVersionData(
            null, null,
            [new VatRuleData(null, " zero ", "Tipo cero", 0m, true)],
            [new ExemptionReasonData(null, " ex-1 ", "Motivo exento", true)],
            [new WithholdingRuleData(null, " ret-1 ", "Retención", 15m, " base-1 ", true)]);

        await service.CreateAsync(Guid.NewGuid(), input, CancellationToken.None);

        Assert.Equal("ZERO", repository.Saved!.VatRules[0].Code);
        Assert.Equal(0m, repository.Saved.VatRules[0].RatePercent);
        Assert.Single(repository.Saved.ExemptionReasons);
        Assert.Equal("EX-1", repository.Saved.ExemptionReasons[0].Code);
        Assert.Equal("BASE-1", repository.Saved.WithholdingRules[0].ApplicationBaseCode);
    }

    [Fact]
    public async Task BillingVersionRejectsDuplicateCodesAndUnsupportedDecimalPrecision()
    {
        var service = new BillingRuleVersionService(new RecordingBillingRuleRepository());
        var duplicate = new BillingRuleVersionData(null, null,
            [new VatRuleData(null, "VAT", "Uno", 21m, true), new VatRuleData(null, " vat ", "Dos", 10m, true)],
            [], []);
        await Assert.ThrowsAsync<BillingRuleValidationException>(() =>
            service.CreateAsync(Guid.NewGuid(), duplicate, CancellationToken.None));

        var precision = new BillingRuleVersionData(null, null,
            [new VatRuleData(null, "VAT", "Uno", 21.1234567m, true)], [], []);
        await Assert.ThrowsAsync<BillingRuleValidationException>(() =>
            service.CreateAsync(Guid.NewGuid(), precision, CancellationToken.None));
    }

    [Fact]
    public async Task InvoiceSeriesStartsAtOneAndRequiresCalendarYearAndDocumentType()
    {
        var repository = new RecordingInvoiceSeriesRepository();
        var service = new InvoiceSeriesService(repository);
        await service.CreateAsync(Guid.NewGuid(), new InvoiceSeriesData(" serie-01 ", 99, 2026, TFG.Domain.Entities.InvoiceDocumentType.Ordinary), CancellationToken.None);
        Assert.Equal("SERIE-01", repository.Saved!.Code);
        Assert.Equal(1L, repository.Saved.InitialNumber);

        await Assert.ThrowsAsync<InvoiceSeriesValidationException>(() =>
            service.CreateAsync(Guid.NewGuid(), new InvoiceSeriesData("S", 1), CancellationToken.None));
    }

    private sealed class RecordingBillingRuleRepository : IBillingRuleVersionRepository
    {
        public BillingRuleVersionData? Saved { get; private set; }
        public Task<IReadOnlyList<BillingRuleVersionView>> ListAsync(Guid organizationId, CancellationToken cancellationToken)
            => Task.FromResult<IReadOnlyList<BillingRuleVersionView>>([]);
        public Task<BillingRuleVersionView?> GetAsync(Guid organizationId, Guid versionId, CancellationToken cancellationToken)
            => Task.FromResult<BillingRuleVersionView?>(null);
        public Task<BillingRuleVersionView> AddAsync(Guid organizationId, BillingRuleVersionData data, CancellationToken cancellationToken)
        {
            Saved = data;
            return Task.FromResult(new BillingRuleVersionView(Guid.NewGuid(), 1, data.EffectiveFrom, data.EffectiveTo,
                DateTimeOffset.UtcNow, false, data.VatRules, data.ExemptionReasons, data.WithholdingRules));
        }
        public Task<BillingRuleVersionView?> UpdateAsync(Guid organizationId, Guid versionId, BillingRuleVersionData data, CancellationToken cancellationToken)
            => Task.FromResult<BillingRuleVersionView?>(null);
        public Task<bool> MarkUsedAsync(Guid organizationId, Guid versionId, CancellationToken cancellationToken)
            => Task.FromResult(false);
    }

    private sealed class RecordingInvoiceSeriesRepository : IInvoiceSeriesRepository
    {
        public InvoiceSeriesData? Saved { get; private set; }
        public Task<IReadOnlyList<InvoiceSeriesView>> ListAsync(Guid organizationId, CancellationToken cancellationToken)
            => Task.FromResult<IReadOnlyList<InvoiceSeriesView>>([]);
        public Task<InvoiceSeriesView?> GetAsync(Guid organizationId, Guid seriesId, CancellationToken cancellationToken)
            => Task.FromResult<InvoiceSeriesView?>(null);
        public Task<InvoiceSeriesView> AddAsync(Guid organizationId, InvoiceSeriesData data, CancellationToken cancellationToken)
        {
            Saved = data;
            return Task.FromResult(new InvoiceSeriesView(Guid.NewGuid(), data.Code, data.InitialNumber, data.InitialNumber, false, data.FiscalYear, data.DocumentType));
        }
        public Task<InvoiceSeriesView?> UpdateAsync(Guid organizationId, Guid seriesId, InvoiceSeriesUpdateData data, CancellationToken cancellationToken)
            => Task.FromResult<InvoiceSeriesView?>(null);
        public Task<long?> ReserveNextNumberAsync(Guid organizationId, Guid seriesId, CancellationToken cancellationToken)
            => Task.FromResult<long?>(null);
    }
}
