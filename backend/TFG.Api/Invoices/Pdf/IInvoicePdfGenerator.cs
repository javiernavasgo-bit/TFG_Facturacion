namespace TFG.Api.Invoices.Pdf;

public interface IInvoicePdfGenerator
{
    byte[] Generate(InvoicePdfData invoice);
}
