using System.Globalization;
using AgencyHub.Modules.Automation.Contracts;
using AgencyHub.Modules.Finance.Domain;
using AgencyHub.Modules.Finance.Infrastructure;
using Microsoft.EntityFrameworkCore;

namespace AgencyHub.Modules.Finance.Application;

/// <summary>Akış Stüdyosu data of a sales invoice: published as "invoice.issued" and re-read after waits.</summary>
internal static class InvoiceAutomationData
{
    public static AutomationEvent IssuedEvent(Invoice invoice) =>
        new(AutomationEventTypes.InvoiceIssued, $"invoice-issued:{invoice.Id:N}", new Dictionary<string, string?>(Live(invoice))
        {
            ["invoiceId"] = invoice.Id.ToString(),
            ["clientId"] = invoice.ClientId.ToString(),
            ["invoiceNumber"] = invoice.Number,
            ["clientName"] = invoice.BillingName,
            ["grandTotal"] = Number(invoice.GrandTotal),
            ["currency"] = invoice.Currency,
            ["dueDate"] = invoice.DueDate.ToString("dd.MM.yyyy", CultureInfo.InvariantCulture),
        });

    /// <summary>
    /// "invoice.overdue": same fields as the issued event plus the days past due. One event per invoice
    /// (the key has no date), so a daily run never repeats it.
    /// </summary>
    public static AutomationEvent OverdueEvent(Invoice invoice, DateOnly today)
    {
        var issued = IssuedEvent(invoice);
        var data = new Dictionary<string, string?>(issued.Data)
        {
            ["daysOverdue"] = Math.Max(0, today.DayNumber - invoice.DueDate.DayNumber).ToString(CultureInfo.InvariantCulture),
        };
        return new AutomationEvent(AutomationEventTypes.InvoiceOverdue, $"invoice-overdue-event:{invoice.Id:N}", data);
    }

    /// <summary>Values that change after issuing (payments, returns, cancellation).</summary>
    public static Dictionary<string, string?> Live(Invoice invoice) => new()
    {
        ["openAmount"] = Number(invoice.OpenAmount),
        ["paymentStatus"] = PaymentStatus(invoice),
    };

    public static string PaymentStatus(Invoice invoice)
    {
        if (invoice.Status == InvoiceStatus.Cancelled)
        {
            return InvoicePaymentStatus.Cancelled;
        }

        if (invoice.OpenAmount <= 0)
        {
            return InvoicePaymentStatus.Paid;
        }

        return invoice.PaidAmount + invoice.ReturnedAmount > 0 ? InvoicePaymentStatus.PartiallyPaid : InvoicePaymentStatus.Unpaid;
    }

    private static string Number(decimal value) => value.ToString("0.##", CultureInfo.InvariantCulture);
}

/// <summary>Live invoice values for workflows that continue after a wait or an approval.</summary>
internal sealed class InvoiceAutomationRefresher : IAutomationDataRefresher
{
    private readonly FinanceModuleDbContext _db;

    public InvoiceAutomationRefresher(FinanceModuleDbContext db, string eventType)
    {
        _db = db;
        EventType = eventType;
    }

    public string EventType { get; }

    public async Task<IReadOnlyDictionary<string, string?>?> RefreshAsync(IReadOnlyDictionary<string, string?> data, CancellationToken cancellationToken)
    {
        if (!data.TryGetValue("invoiceId", out var raw) || !Guid.TryParse(raw, out var invoiceId))
        {
            return null;
        }

        var invoice = await _db.Invoices.AsNoTracking().SingleOrDefaultAsync(i => i.Id == invoiceId, cancellationToken);
        return invoice is null ? null : InvoiceAutomationData.Live(invoice);
    }
}
