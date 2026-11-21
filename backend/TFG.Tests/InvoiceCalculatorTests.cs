using TFG.Application.Invoices;

namespace TFG.Tests;

public sealed class InvoiceCalculatorTests
{
    private static InvoiceCalculationLine Line(decimal quantity = 1, decimal price = 100,
        decimal rate = 21, string code = "VAT21", bool exempt = false, string? reason = null,
        decimal? percent = null, decimal? amount = null, string? withholding = null, int version = 1)
        => new(quantity, price, percent, amount, code, code, rate, exempt, reason,
            reason is null ? null : "Motivo", version, withholding);

    [Fact]
    public void CAL01_EqualLargestRemaindersAreBlockedUntilTreatmentKeyIsDefined()
        => AssertBlockedTie([Line(price: 100, code: "A"), Line(price: 100, code: "B"), Line(price: 100, code: "C")], 1m);

    [Fact]
    public void CAL02_OneCentTieIsBlockedUntilTreatmentKeyIsDefined()
        => AssertBlockedTie([Line(price: 100, code: "A"), Line(price: 100, code: "B"), Line(price: 100, code: "C")], 0.01m);

    [Fact]
    public void CAL03_TwoResidualCentsWithEqualRemaindersAreBlocked()
        => AssertBlockedTie([Line(price: 100, code: "A"), Line(price: 100, code: "B"), Line(price: 100, code: "C")], 0.02m);

    [Fact]
    public void CAL04_ReorderingLinesPreservesNonTiedCalculation()
    {
        var lines = new[] { Line(price: 60, code: "A"), Line(price: 40, code: "B") };
        var forward = InvoiceCalculator.Calculate(new(lines, 10m));
        var reverse = InvoiceCalculator.Calculate(new(lines.Reverse().ToArray(), 10m));
        Assert.Equal(forward.Taxes.OrderBy(x => x.Code), reverse.Taxes.OrderBy(x => x.Code));
        Assert.Equal(forward.Total, reverse.Total);
    }

    [Fact]
    public void CAL05_ProportionalDistributionUsesTheTreatmentBases()
    {
        var result = InvoiceCalculator.Calculate(new([Line(price: 66.67m, amount: 6.67m, code: "A"), Line(price: 40, code: "B")], 10m));
        Assert.Equal(6m, result.Taxes.Single(x => x.Code == "A").DiscountAllocated);
        Assert.Equal(4m, result.Taxes.Single(x => x.Code == "B").DiscountAllocated);
        Assert.Equal(90m, result.TaxableBase);
    }

    [Fact]
    public void CAL06_LineDiscountIsRoundedAndAppliedBeforeGlobalDistribution()
    {
        var result = InvoiceCalculator.Calculate(new([Line(price: 10, rate: 0, amount: 0.996m)], null));
        Assert.Equal(1m, result.Lines[0].Discount);
        Assert.Equal(9m, result.Lines[0].Net);
        Assert.Equal(9m, result.Taxes[0].BaseBeforeDiscount);
    }

    [Fact]
    public void CAL07_NoGlobalDiscountLeavesNetLineBasesUnchanged()
    {
        var result = InvoiceCalculator.Calculate(new([Line(price: 12.34m, code: "A", rate: 0), Line(price: 5m, code: "B", rate: 0)], null));
        Assert.Equal(17.34m, result.TaxableBase);
        Assert.All(result.Taxes, x => Assert.Equal(x.BaseBeforeDiscount, x.TaxableBase));
    }

    [Fact]
    public void CAL08_ExactHalfCentIsRejectedUntilRoundingRuleIsApproved()
        => Assert.Equal("rounding_midpoint_unresolved", Assert.Throws<InvoiceCalculationException>(() =>
            InvoiceCalculator.Calculate(new([Line(price: 1.005m)], null))).Code);

    [Fact]
    public void CAL09_NegativeAndPositiveLinesCanNetWithinOneTreatment()
    {
        var result = InvoiceCalculator.Calculate(new([Line(price: 100, rate: 0, code: "A"), Line(quantity: -0.6m, price: 100, rate: 0, code: "A")], 4m));
        Assert.Equal(40m, result.Taxes.Single().BaseBeforeDiscount);
        Assert.Equal(4m, result.Taxes.Single().DiscountAllocated);
        Assert.Equal(36m, result.TaxableBase);
    }

    [Fact]
    public void CAL10_ZeroTreatmentReceivesNoGlobalDiscount()
    {
        var result = InvoiceCalculator.Calculate(new([Line(price: 10, rate: 0, code: "A"), Line(quantity: -1, price: 10, rate: 0, code: "A"), Line(price: 20, rate: 0, code: "B")], 2m));
        Assert.Equal(0m, result.Taxes.Single(x => x.Code == "A").DiscountAllocated);
        Assert.Equal(2m, result.Taxes.Single(x => x.Code == "B").DiscountAllocated);
    }

    [Fact]
    public void CAL11_NegativeTreatmentBaseIsRejected()
        => Assert.Equal("negative_treatment_base", Assert.Throws<InvoiceCalculationException>(() =>
            InvoiceCalculator.Calculate(new([Line(quantity: -1, price: 5, code: "A")], null))).Code);

    [Fact]
    public void CAL12_NegativeTreatmentCannotBeCompensatedByPositiveTreatment()
        => Assert.Equal("negative_treatment_base", Assert.Throws<InvoiceCalculationException>(() =>
            InvoiceCalculator.Calculate(new([Line(quantity: -1, price: 5, code: "A"), Line(price: 20, code: "B")], null))).Code);

    [Fact]
    public void CAL13_NegativeGroupsRejectAndZeroGroupsRemainNonnegative()
    {
        Assert.Equal("negative_treatment_base", Assert.Throws<InvoiceCalculationException>(() =>
            InvoiceCalculator.Calculate(new([Line(quantity: -1, price: 3, code: "A")], 0m))).Code);
        var zero = InvoiceCalculator.Calculate(new([Line(price: 10, rate: 0, code: "A"), Line(quantity: -1, price: 10, rate: 0, code: "A")], 0m));
        Assert.Equal(0m, zero.TaxableBase);
    }

    [Fact]
    public void CAL14_GlobalDiscountAboveBaseIsRejectedWithoutCapping()
        => Assert.Equal("global_discount_exceeds_base", Assert.Throws<InvoiceCalculationException>(() =>
            InvoiceCalculator.Calculate(new([Line(price: 30)], 30.01m))).Code);

    [Fact]
    public void CAL15_GlobalDiscountEqualToBaseLeavesZeroBases()
    {
        var result = InvoiceCalculator.Calculate(new([Line(price: 10, rate: 0, code: "A"), Line(price: 20, rate: 0, code: "B")], 30m));
        Assert.Equal(0m, result.TaxableBase);
        Assert.All(result.Taxes, x => Assert.Equal(0m, x.TaxableBase));
    }

    [Fact]
    public void CAL18_TiedRemainderRemainsExplicitlyBlockedAfterLineReordering()
    {
        var lines = new[] { Line(price: 1, code: "A"), Line(price: 1, code: "B") };
        var first = Assert.Throws<InvoiceCalculationException>(() => InvoiceCalculator.Calculate(new(lines, 0.01m)));
        var second = Assert.Throws<InvoiceCalculationException>(() => InvoiceCalculator.Calculate(new(lines.Reverse().ToArray(), 0.01m)));
        Assert.Equal("discount_tie_key_unresolved", first.Code);
        Assert.Equal(first.Code, second.Code);
    }

    [Fact]
    public void CAL19_ZeroRateAndExemptionRemainDistinctDuringAllocation()
    {
        var result = InvoiceCalculator.Calculate(new([
            Line(price: 50, rate: 0, code: "ZERO"),
            Line(price: 50, rate: 0, code: "EXEMPT", exempt: true, reason: "EX1")], 10m));
        Assert.Equal(2, result.Taxes.Count);
        Assert.Equal(5m, result.Taxes.Single(x => x.Code == "ZERO").DiscountAllocated);
        Assert.Equal(5m, result.Taxes.Single(x => x.IsExempt).DiscountAllocated);
    }

    [Fact]
    public void CAL20_PercentageAndAmountDiscountsOnNegativeLinesAreExplicitlyRejected()
    {
        foreach (var line in new[] { Line(quantity: -1, price: 10, percent: 10), Line(quantity: -1, price: 10, amount: 1) })
            Assert.Equal("negative_line_discount_unresolved", Assert.Throws<InvoiceCalculationException>(() =>
                InvoiceCalculator.Calculate(new([line], null))).Code);
    }

    [Fact]
    public void CAL22_ProfessionalWithholdingUsesTaxExclusiveBaseAfterGlobalDiscount()
    {
        var line = new InvoiceCalculationLine(1m, 100m, null, null, "VAT21", "IVA 21", 21m,
            false, null, null, 1, "IRPF", "Retención IRPF", 10m, "PROFESSIONAL_IRPF_EXCLUDING_VAT");
        var result = InvoiceCalculator.Calculate(new([line], 10m));
        Assert.Equal(90m, result.Withholdings.Single().BaseAmount);
        Assert.Equal(9m, result.Withholdings.Single().Amount);
        Assert.Equal(108.90m, result.Total);
        Assert.Equal(99.90m, result.Total - result.Withholdings.Sum(x => x.Amount));
    }

    [Fact]
    public void CAL23_UnsupportedWithholdingBaseIsRejected()
    {
        var line = new InvoiceCalculationLine(1m, 100m, null, null, "VAT21", "IVA 21", 21m,
            false, null, null, 1, "IRPF", "Retención IRPF", 10m, "UNSUPPORTED");
        Assert.Equal("withholding_base_unsupported", Assert.Throws<InvoiceCalculationException>(() =>
            InvoiceCalculator.Calculate(new([line], null))).Code);
    }

    private static void AssertBlockedTie(IReadOnlyList<InvoiceCalculationLine> lines, decimal discount)
        => Assert.Equal("discount_tie_key_unresolved", Assert.Throws<InvoiceCalculationException>(() =>
            InvoiceCalculator.Calculate(new(lines, discount))).Code);
}
