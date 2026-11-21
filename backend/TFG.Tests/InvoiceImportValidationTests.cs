using TFG.Application.BillingRules;
using TFG.Application.Customers;
using TFG.Application.Imports;
using TFG.Application.Invoices;
using TFG.Application.Products;

namespace TFG.Tests;

public sealed class InvoiceImportValidationTests
{
    private const string Headers = "ID_Operacion;Fecha_Factura;Codigo_Cliente;Codigo_Producto;Concepto;Cantidad;Precio_Unitario;Tipo_Descuento;Valor_Descuento;Tipo_IVA;Motivo_Exencion;Codigo_Retencion";

    [Fact]
    public async Task GroupsConsecutiveRowsAndPreservesTheirOrderAndSourceNumbers()
    {
        var groups = await GroupAsync(
            Row("op-a", quantity: "1"), Row("op-a", quantity: "2"));

        Assert.Single(groups);
        Assert.Equal(new[] { 2, 3 }, groups[0].Rows.Select(x => x.RowNumber));
        Assert.Equal(new[] { "1", "2" }, groups[0].Rows.Select(x => x.NormalizedValues["Cantidad"]));
    }

    [Fact]
    public async Task GroupsNonconsecutiveRowsInFirstAppearanceOrderAndKeepsLineOrder()
    {
        var groups = await GroupAsync(
            Row("op-b", quantity: "1"), Row("op-a", quantity: "2"), Row("op-b", quantity: "3"), Row("op-c", quantity: "4"));

        Assert.Equal(new[] { "op-b", "op-a", "op-c" }, groups.Select(x => x.OperationId));
        Assert.Equal(new[] { "1", "3" }, groups[0].Rows.Select(x => x.NormalizedValues["Cantidad"]));
        Assert.Equal(new[] { 2, 4 }, groups[0].Rows.Select(x => x.RowNumber));
        Assert.Equal("cli-1", groups[0].Rows[0].OriginalValues["Codigo_Cliente"]);
    }

    [Fact]
    public async Task ValidatesExistingActiveCustomerAndUsesCalculatorForAmounts()
    {
        var fixture = new Fixture();
        var group = (await GroupAsync(Row("op-a", quantity: "2", price: "10", vat: "21"))).Single();

        var result = await fixture.Validator.ValidateAsync(fixture.OrganizationId, fixture.RuleVersionId, group);

        Assert.True(result.IsValid);
        Assert.Equal(fixture.CustomerId, result.CustomerId);
        Assert.Equal(20m, result.Calculation!.TaxableBase);
        Assert.Equal(4.2m, result.Calculation.Vat);
        Assert.Equal(24.2m, result.Calculation.Total);
        Assert.Single(result.Lines);
    }

    [Fact]
    public async Task RejectsInactiveCustomerForImportedOrdinaryDraft()
    {
        var fixture = new Fixture();
        fixture.AddCustomer(fixture.OrganizationId, "CLI-1", fixture.CustomerId, isActive: false);
        var group = (await GroupAsync(Row("op-inactive"))).Single();

        var result = await fixture.Validator.ValidateAsync(fixture.OrganizationId, fixture.RuleVersionId, group);

        var issue = Assert.Single(result.Issues, x => x.Code == "customer_inactive");
        Assert.Equal("Codigo_Cliente", issue.Field);
        Assert.False(result.IsValid);
        Assert.Equal(fixture.CustomerId, result.CustomerId);
    }

    [Fact]
    public async Task RejectsUnknownCustomerAndCustomerCodeFromAnotherOrganization()
    {
        var fixture = new Fixture();
        var ownGroup = (await GroupAsync(Row("op-a", customer: "missing"))).Single();
        var otherTenantGroup = (await GroupAsync(Row("op-b", customer: "other-only"))).Single();

        var missing = await fixture.Validator.ValidateAsync(fixture.OrganizationId, fixture.RuleVersionId, ownGroup);
        var otherTenant = await fixture.Validator.ValidateAsync(fixture.OrganizationId, fixture.RuleVersionId, otherTenantGroup);

        Assert.Contains(missing.Issues, x => x.Code == "customer_not_found");
        Assert.Contains(otherTenant.Issues, x => x.Code == "customer_not_found");
    }

    [Fact]
    public async Task RejectsProductFromAnotherOrganizationAndUnknownProduct()
    {
        var fixture = new Fixture();
        var otherOrg = Guid.NewGuid();
        fixture.AddProduct(otherOrg, "P-OTHER", true);
        var group = (await GroupAsync(Row("op-a", product: "P-OTHER"), Row("op-b", product: "missing"))).ToArray();

        var results = await fixture.Validator.ValidateAllAsync(fixture.OrganizationId, fixture.RuleVersionId, group);

        Assert.Contains(results[0].Issues, x => x.Code == "product_not_found");
        Assert.Contains(results[1].Issues, x => x.Code == "product_not_found");
    }

    [Fact]
    public async Task RejectsDisabledProduct()
    {
        var fixture = new Fixture();
        fixture.AddProduct(fixture.OrganizationId, "P-OFF", false);
        var group = (await GroupAsync(Row("op-a", product: "P-OFF"))).Single();

        var result = await fixture.Validator.ValidateAsync(fixture.OrganizationId, fixture.RuleVersionId, group);

        Assert.Contains(result.Issues, x => x.Code == "product_disabled" && x.Field == "Codigo_Producto");
    }

    [Fact]
    public async Task RejectsInvalidDateAndInconsistentCommonFieldsPerInvoice()
    {
        var fixture = new Fixture();
        var invalidDate = (await GroupAsync(Row("op-a", date: "05/11/2026"))).Single();
        var inconsistent = (await GroupAsync(Row("op-b", customer: "cli-1"), Row("op-b", customer: "cli-2", date: "2026-11-06"))).Single();

        var invalid = await fixture.Validator.ValidateAsync(fixture.OrganizationId, fixture.RuleVersionId, invalidDate);
        var mismatch = await fixture.Validator.ValidateAsync(fixture.OrganizationId, fixture.RuleVersionId, inconsistent);

        Assert.Contains(invalid.Issues, x => x.Code == "invoice_date_invalid" && x.Field == "Fecha_Factura");
        Assert.Contains(mismatch.Issues, x => x.Code == "invoice_customer_mismatch");
        Assert.Contains(mismatch.Issues, x => x.Code == "invoice_date_mismatch");
    }

    [Theory]
    [InlineData("0", "10", "quantity_zero", "Cantidad")]
    [InlineData("1.001", "10", "decimal_invalid", "Cantidad")]
    [InlineData("1", "-1", "negative_unit_price", "Precio_Unitario")]
    [InlineData("1", "1,000", "decimal_invalid", "Precio_Unitario")]
    public async Task RejectsInvalidQuantityAndPriceValues(string quantity, string price, string code, string field)
    {
        var fixture = new Fixture();
        var group = (await GroupAsync(Row("op-a", quantity: quantity, price: price))).Single();

        var result = await fixture.Validator.ValidateAsync(fixture.OrganizationId, fixture.RuleVersionId, group);

        Assert.Contains(result.Issues, x => x.Code == code && x.Field == field);
    }

    [Fact]
    public async Task AcceptsVatByConfiguredCodeOrUniqueConfiguredRateAndRejectsUnknownOrDisabled()
    {
        var fixture = new Fixture();
        fixture.AddVat("OFF", 10m, false);
        fixture.AddVat("OVER", 101m, true);
        var byRate = (await GroupAsync(Row("op-a", vat: "21.00"))).Single();
        var unknown = (await GroupAsync(Row("op-b", vat: "17"))).Single();
        var disabled = (await GroupAsync(Row("op-c", vat: "OFF"))).Single();
        var unsupported = (await GroupAsync(Row("op-d", vat: "OVER"))).Single();

        var rateResult = await fixture.Validator.ValidateAsync(fixture.OrganizationId, fixture.RuleVersionId, byRate);
        var unknownResult = await fixture.Validator.ValidateAsync(fixture.OrganizationId, fixture.RuleVersionId, unknown);
        var disabledResult = await fixture.Validator.ValidateAsync(fixture.OrganizationId, fixture.RuleVersionId, disabled);
        var unsupportedResult = await fixture.Validator.ValidateAsync(fixture.OrganizationId, fixture.RuleVersionId, unsupported);

        Assert.True(rateResult.IsValid);
        Assert.Contains(unknownResult.Issues, x => x.Code == "vat_not_found");
        Assert.Contains(disabledResult.Issues, x => x.Code == "vat_disabled");
        Assert.Contains(unsupportedResult.Issues, x => x.Code == "vat_rate_unsupported" && x.Field == "Tipo_IVA");
    }

    [Fact]
    public async Task ZeroVatDoesNotImplyExemptionAndExemptionNeedsEnabledReason()
    {
        var fixture = new Fixture();
        fixture.AddVat("VAT0", 0m, true);
        fixture.AddExemption("EX-1", true);
        fixture.AddExemption("EX-OFF", false);
        var noReason = (await GroupAsync(Row("op-a", vat: "VAT0"))).Single();
        var unknownReason = (await GroupAsync(Row("op-b", vat: "VAT0", exemption: "NOPE"))).Single();
        var disabledReason = (await GroupAsync(Row("op-c", vat: "VAT0", exemption: "EX-OFF"))).Single();
        var validReason = (await GroupAsync(Row("op-d", vat: "VAT0", exemption: "EX-1"))).Single();

        var noReasonResult = await fixture.Validator.ValidateAsync(fixture.OrganizationId, fixture.RuleVersionId, noReason);
        var unknownResult = await fixture.Validator.ValidateAsync(fixture.OrganizationId, fixture.RuleVersionId, unknownReason);
        var disabledResult = await fixture.Validator.ValidateAsync(fixture.OrganizationId, fixture.RuleVersionId, disabledReason);
        var validResult = await fixture.Validator.ValidateAsync(fixture.OrganizationId, fixture.RuleVersionId, validReason);

        Assert.True(noReasonResult.IsValid);
        Assert.False(noReasonResult.Lines[0].IsExempt);
        Assert.Contains(unknownResult.Issues, x => x.Code == "exemption_reason_not_found");
        Assert.Contains(disabledResult.Issues, x => x.Code == "exemption_reason_disabled");
        Assert.True(validResult.Lines[0].IsExempt);
    }

    [Fact]
    public async Task RejectsExemptionWithNonzeroVatAndUnsupportedWithholdingBase()
    {
        var fixture = new Fixture();
        fixture.AddExemption("EX-1", true);
        fixture.AddWithholding("OTHER", 10m, "GENERIC_BASE", true);
        var badExemption = (await GroupAsync(Row("op-a", vat: "VAT21", exemption: "EX-1"))).Single();
        var badWithholding = (await GroupAsync(Row("op-b", withholding: "OTHER"))).Single();

        var exemptResult = await fixture.Validator.ValidateAsync(fixture.OrganizationId, fixture.RuleVersionId, badExemption);
        var withholdingResult = await fixture.Validator.ValidateAsync(fixture.OrganizationId, fixture.RuleVersionId, badWithholding);

        Assert.Contains(exemptResult.Issues, x => x.Code == "exemption_requires_zero_vat");
        Assert.Contains(withholdingResult.Issues, x => x.Code == "withholding_base_unsupported");
    }

    [Fact]
    public async Task CalculatesLineDiscountVatAndProfessionalWithholdingThroughSharedCalculator()
    {
        var fixture = new Fixture();
        fixture.AddWithholding("IRPF", 15m, "PROFESSIONAL_IRPF_EXCLUDING_VAT", true);
        var group = (await GroupAsync(Row("op-a", quantity: "2", price: "10", discountType: "IMPORTE",
            discountValue: "2", withholding: "IRPF"))).Single();

        var result = await fixture.Validator.ValidateAsync(fixture.OrganizationId, fixture.RuleVersionId, group);

        Assert.True(result.IsValid);
        Assert.Equal(18m, result.Calculation!.TaxableBase);
        Assert.Equal(3.78m, result.Calculation.Vat);
        Assert.Equal(2.70m, result.Calculation.Withholdings.Single().Amount);
        Assert.Equal(21.78m, result.Calculation.Total);
        Assert.Equal(2.70m, result.WithholdingTotal);
        Assert.Equal(19.08m, result.AmountPayable);
    }

    [Fact]
    public async Task CAL16_ImportLineDiscountMatchesSharedCalculatorWithoutGlobalDiscount()
    {
        var fixture = new Fixture();
        var group = (await GroupAsync(Row("op-a", price: "100", discountType: "IMPORTE", discountValue: "10"))).Single();

        var imported = await fixture.Validator.ValidateAsync(fixture.OrganizationId, fixture.RuleVersionId, group);
        var shared = InvoiceCalculator.Calculate(new([
            new(1m, 100m, null, 10m, "VAT21", "IVA 21 %", 21m, false, null, null, 1)], null));

        Assert.True(imported.IsValid);
        Assert.Equal(shared.Lines.Single().Net, imported.Calculation!.Lines.Single().Net);
        Assert.Equal(shared.TaxableBase, imported.Calculation.TaxableBase);
        Assert.Equal(shared.Vat, imported.Calculation.Vat);
        Assert.Equal(shared.Total, imported.Calculation.Total);
        Assert.Equal(0m, imported.Calculation.GlobalDiscount);
    }

    [Fact]
    public async Task AppliesValidLinePercentageDiscountUsingSharedCalculator()
    {
        var fixture = new Fixture();
        var group = (await GroupAsync(Row("op-a", price: "100", discountType: "PORCENTAJE", discountValue: "10"))).Single();

        var result = await fixture.Validator.ValidateAsync(fixture.OrganizationId, fixture.RuleVersionId, group);

        Assert.True(result.IsValid);
        Assert.Equal(10m, result.Calculation!.LineDiscount);
        Assert.Equal(18.9m, result.Calculation.Vat);
        Assert.Equal(108.9m, result.Calculation.Total);
    }

    [Fact]
    public async Task CAL17_GlobalDiscountColumnIsRejectedAsUnknownByStructuralReader()
    {
        var csv = Headers + ";Descuento_Global\n" + Row("op-a") + ";1";
        var exception = await Assert.ThrowsAsync<ImportStructuralException>(() =>
            InvoiceImportFileReader.ReadAsync(new MemoryStream(System.Text.Encoding.UTF8.GetBytes(csv)), ".csv"));

        Assert.Equal("unknown_headers", exception.Code);
    }

    [Theory]
    [InlineData("PORCENTAJE", "", "discount_pair_incomplete")]
    [InlineData("OTRO", "5", "discount_type_invalid")]
    [InlineData("PORCENTAJE", "101", "invalid_discount")]
    [InlineData("IMPORTE", "25", "invalid_discount")]
    public async Task RejectsDiscountsIncompatibleWithSpecification(string type, string value, string expectedCode)
    {
        var fixture = new Fixture();
        var group = (await GroupAsync(Row("op-a", price: "20", discountType: type, discountValue: value))).Single();

        var result = await fixture.Validator.ValidateAsync(fixture.OrganizationId, fixture.RuleVersionId, group);

        Assert.Contains(result.Issues, x => x.Code == expectedCode);
    }

    [Fact]
    public async Task OneRejectedInvoiceDoesNotPreventFollowingInvoiceValidation()
    {
        var fixture = new Fixture();
        var groups = await GroupAsync(Row("op-a", customer: "missing"), Row("op-b"));

        var results = await fixture.Validator.ValidateAllAsync(fixture.OrganizationId, fixture.RuleVersionId, groups);

        Assert.Equal(2, results.Count);
        Assert.False(results[0].IsValid);
        Assert.True(results[1].IsValid);
    }

    private static async Task<IReadOnlyList<ImportInvoiceGroup>> GroupAsync(params string[] rows)
    {
        var csv = Headers + "\n" + string.Join('\n', rows);
        var read = await InvoiceImportFileReader.ReadAsync(new MemoryStream(System.Text.Encoding.UTF8.GetBytes(csv)), ".csv");
        return InvoiceImportGrouper.Group(read);
    }

    private static string Row(
        string operation,
        string date = "2026-11-05",
        string customer = "cli-1",
        string product = "",
        string concept = "Servicio",
        string quantity = "1",
        string price = "10",
        string discountType = "",
        string discountValue = "",
        string vat = "VAT21",
        string exemption = "",
        string withholding = "")
        => string.Join(';', operation, date, customer, product, concept, quantity, price,
            discountType, discountValue, vat, exemption, withholding);

    private sealed class Fixture
    {
        public Guid OrganizationId { get; } = Guid.NewGuid();
        public Guid OtherOrganizationId { get; } = Guid.NewGuid();
        public Guid CustomerId { get; } = Guid.NewGuid();
        public Guid RuleVersionId { get; } = Guid.NewGuid();
        private readonly FakeCustomerRepository _customers = new();
        private readonly FakeProductRepository _products = new();
        private readonly FakeBillingRuleRepository _rules;

        public InvoiceImportValidator Validator { get; }

        public Fixture()
        {
            _customers.Add(OrganizationId, "CLI-1", CustomerId);
            _customers.Add(OtherOrganizationId, "OTHER-ONLY", Guid.NewGuid());
            _rules = new FakeBillingRuleRepository(OrganizationId, RuleVersionId, CreateRules());
            Validator = new InvoiceImportValidator(new CustomerService(_customers), new ProductService(_products),
                new BillingRuleVersionService(_rules));
        }

        public void AddProduct(Guid organizationId, string code, bool enabled)
            => _products.Add(organizationId, code, enabled);

        public void AddCustomer(Guid organizationId, string code, Guid id, bool isActive = true)
            => _customers.Add(organizationId, code, id, isActive);

        public void AddVat(string code, decimal rate, bool enabled) => _rules.AddVat(code, rate, enabled);
        public void AddExemption(string code, bool enabled) => _rules.AddExemption(code, enabled);
        public void AddWithholding(string code, decimal rate, string baseCode, bool enabled)
            => _rules.AddWithholding(code, rate, baseCode, enabled);

        private BillingRuleVersionData CreateRules()
            => new(null, null,
                [new(null, "VAT21", "IVA 21 %", 21m, true)], [], []);
    }

    private sealed class FakeCustomerRepository : ICustomerRepository
    {
        private readonly Dictionary<(Guid OrganizationId, string Code), CustomerView> _values = [];
        public void Add(Guid organizationId, string code, Guid id, bool isActive = true)
            => _values[(organizationId, code)] = new(id, code, "Cliente", "X123", null, null, null, null, null, null, null, isActive);
        public Task<IReadOnlyList<CustomerView>> ListAsync(Guid organizationId, CancellationToken cancellationToken)
            => Task.FromResult<IReadOnlyList<CustomerView>>(_values.Where(x => x.Key.OrganizationId == organizationId).Select(x => x.Value).ToArray());
        public Task<CustomerView?> GetAsync(Guid organizationId, Guid customerId, CancellationToken cancellationToken)
            => Task.FromResult(_values.Where(x => x.Key.OrganizationId == organizationId).Select(x => x.Value).SingleOrDefault(x => x.Id == customerId));
        public Task<CustomerView?> FindByCodeAsync(Guid organizationId, string code, CancellationToken cancellationToken)
            => Task.FromResult(_values.GetValueOrDefault((organizationId, code)));
        public Task<bool> CodeExistsAsync(Guid organizationId, string code, Guid? exceptCustomerId, CancellationToken cancellationToken)
            => Task.FromResult(_values.ContainsKey((organizationId, code)));
        public Task<bool> TaxIdExistsAsync(Guid organizationId, string taxId, Guid? exceptCustomerId, CancellationToken cancellationToken)
            => Task.FromResult(false);
        public Task<CustomerView> AddAsync(Guid organizationId, CustomerData data, CancellationToken cancellationToken)
            => throw new NotSupportedException();
        public Task<CustomerView?> UpdateAsync(Guid organizationId, Guid customerId, CustomerData data, CancellationToken cancellationToken)
            => throw new NotSupportedException();
        public Task<CustomerView?> UpdateStatusAsync(Guid organizationId, Guid customerId, bool isActive, CancellationToken cancellationToken)
            => throw new NotSupportedException();
    }

    private sealed class FakeProductRepository : IProductRepository
    {
        private readonly Dictionary<(Guid OrganizationId, string Code), ProductView> _values = [];
        public void Add(Guid organizationId, string code, bool enabled)
            => _values[(organizationId, code)] = new(Guid.NewGuid(), code, "Producto", enabled);
        public Task<IReadOnlyList<ProductView>> ListAsync(Guid organizationId, CancellationToken cancellationToken)
            => Task.FromResult<IReadOnlyList<ProductView>>(_values.Where(x => x.Key.OrganizationId == organizationId).Select(x => x.Value).ToArray());
        public Task<ProductView?> GetAsync(Guid organizationId, Guid productId, CancellationToken cancellationToken)
            => Task.FromResult(_values.Where(x => x.Key.OrganizationId == organizationId).Select(x => x.Value).SingleOrDefault(x => x.Id == productId));
        public Task<ProductView?> FindByCodeAsync(Guid organizationId, string code, CancellationToken cancellationToken)
            => Task.FromResult(_values.GetValueOrDefault((organizationId, code)));
        public Task<bool> CodeExistsAsync(Guid organizationId, string code, Guid? exceptProductId, CancellationToken cancellationToken)
            => Task.FromResult(_values.ContainsKey((organizationId, code)));
        public Task<ProductView> AddAsync(Guid organizationId, ProductData data, CancellationToken cancellationToken)
            => throw new NotSupportedException();
        public Task<ProductView?> UpdateAsync(Guid organizationId, Guid productId, ProductData data, CancellationToken cancellationToken)
            => throw new NotSupportedException();
    }

    private sealed class FakeBillingRuleRepository : IBillingRuleVersionRepository
    {
        private readonly Guid _organizationId;
        private readonly Guid _versionId;
        private readonly List<VatRuleData> _vat;
        private readonly List<ExemptionReasonData> _exemptions = [];
        private readonly List<WithholdingRuleData> _withholdings = [];
        public FakeBillingRuleRepository(Guid organizationId, Guid versionId, BillingRuleVersionData rules)
        {
            _organizationId = organizationId; _versionId = versionId; _vat = rules.VatRules.ToList();
        }
        public void AddVat(string code, decimal rate, bool enabled) => _vat.Add(new(null, code, code, rate, enabled));
        public void AddExemption(string code, bool enabled) => _exemptions.Add(new(null, code, code, enabled));
        public void AddWithholding(string code, decimal rate, string baseCode, bool enabled)
            => _withholdings.Add(new(null, code, code, rate, baseCode, enabled));
        public Task<IReadOnlyList<BillingRuleVersionView>> ListAsync(Guid organizationId, CancellationToken cancellationToken)
            => Task.FromResult<IReadOnlyList<BillingRuleVersionView>>(organizationId == _organizationId ? [View()] : []);
        public Task<BillingRuleVersionView?> GetAsync(Guid organizationId, Guid versionId, CancellationToken cancellationToken)
            => Task.FromResult<BillingRuleVersionView?>(organizationId == _organizationId && versionId == _versionId ? View() : null);
        public Task<BillingRuleVersionView> AddAsync(Guid organizationId, BillingRuleVersionData data, CancellationToken cancellationToken)
            => throw new NotSupportedException();
        public Task<BillingRuleVersionView?> UpdateAsync(Guid organizationId, Guid versionId, BillingRuleVersionData data, CancellationToken cancellationToken)
            => throw new NotSupportedException();
        public Task<bool> MarkUsedAsync(Guid organizationId, Guid versionId, CancellationToken cancellationToken)
            => throw new NotSupportedException();
        private BillingRuleVersionView View() => new(_versionId, 1, null, null, DateTimeOffset.UnixEpoch, false,
            _vat.ToArray(), _exemptions.ToArray(), _withholdings.ToArray());
    }
}
