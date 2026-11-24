using System.Collections.Concurrent;
using System.Xml;
using System.Xml.Linq;
using AgencyHub.Modules.Finance.Domain;
using Microsoft.Extensions.Options;

namespace AgencyHub.Modules.Finance.Application;

/// <summary>Decrypted integrator credentials; lives only for one Worker operation and is never logged.</summary>
internal sealed record ProviderCredentials(string Username, string Secret, string? SenderAlias, string SellerTaxNumber);

/// <summary>The recipient is a registered e-Fatura user with this mailbox label (PK alias).</summary>
internal sealed record RecipientInfo(string Alias);

internal enum ProviderOutcome
{
    Ok = 1,

    /// <summary>Network problem or integrator unavailable: retry later.</summary>
    Temporary = 2,

    /// <summary>Invalid document or credentials: retrying the same request will not help.</summary>
    Permanent = 3,
}

internal sealed record SendResult(ProviderOutcome Outcome, string? ProviderReference, string? OfficialNumber, string? Error);

internal sealed record StatusResult(ProviderOutcome Outcome, EDocumentStatus Status, string? Message);

internal sealed record OutgoingDocument(EDocumentType Type, string ProfileId, string OfficialNumber, Guid Ettn, string? ReceiverAlias, string Xml);

/// <summary>
/// Adapter to one GİB private integrator. Implementations must be idempotent on the ETTN (a resend after a lost
/// response must not create a second document) and must call only their fixed HTTPS hosts through TrustedApiClient.
/// </summary>
internal interface IEInvoiceProvider
{
    EInvoiceProviderKind Kind { get; }

    /// <summary>Null when the recipient is not an e-Fatura user (→ e-Arşiv).</summary>
    Task<(ProviderOutcome Outcome, RecipientInfo? Recipient, string? Error)> LookupRecipientAsync(ProviderCredentials credentials, string taxNumber, CancellationToken cancellationToken);

    Task<SendResult> SendAsync(ProviderCredentials credentials, OutgoingDocument document, CancellationToken cancellationToken);

    Task<StatusResult> GetStatusAsync(ProviderCredentials credentials, EDocumentType type, Guid ettn, string? providerReference, CancellationToken cancellationToken);

    Task<(ProviderOutcome Outcome, string? Error)> CancelArchiveAsync(ProviderCredentials credentials, Guid ettn, CancellationToken cancellationToken);
}

internal sealed class EInvoiceSimulatorOptions
{
    public const string SectionName = "Finance:EInvoiceSimulator";

    /// <summary>Tax numbers the simulator treats as registered e-Fatura users (everyone else gets e-Arşiv).</summary>
    public string[] RegisteredTaxNumbers { get; set; } = ["1234567890"];

    /// <summary>Username that makes the simulator reject the credentials (to exercise the failure path).</summary>
    public string InvalidUsername { get; set; } = "invalid";

    /// <summary>Username that makes the simulator behave like an integrator that is down (temporary error).</summary>
    public string UnavailableUsername { get; set; } = "unavailable";
}

/// <summary>
/// Local stand-in for an integrator (no network). It checks the UBL the way an integrator would at the door
/// (well-formed, required fields, totals add up) and moves documents to a final state on the first status poll:
/// TEMELFATURA/e-Arşiv → Delivered, TICARIFATURA → Accepted (or Rejected when the buyer name contains "RED-TEST").
/// </summary>
internal sealed class SimulatorEInvoiceProvider : IEInvoiceProvider
{
    private readonly IOptions<EInvoiceSimulatorOptions> _options;
    private readonly ConcurrentDictionary<Guid, (EDocumentType Type, string Profile, bool Reject)> _documents = new();

    public SimulatorEInvoiceProvider(IOptions<EInvoiceSimulatorOptions> options)
    {
        _options = options;
    }

    public EInvoiceProviderKind Kind => EInvoiceProviderKind.Simulator;

    public Task<(ProviderOutcome Outcome, RecipientInfo? Recipient, string? Error)> LookupRecipientAsync(ProviderCredentials credentials, string taxNumber, CancellationToken cancellationToken)
    {
        if (CheckCredentials(credentials) is { } failure)
        {
            return Task.FromResult<(ProviderOutcome, RecipientInfo?, string?)>((failure.Outcome, null, failure.Error));
        }

        var registered = _options.Value.RegisteredTaxNumbers.Contains(taxNumber, StringComparer.Ordinal);
        return Task.FromResult<(ProviderOutcome, RecipientInfo?, string?)>((ProviderOutcome.Ok, registered ? new RecipientInfo($"urn:mail:defaultpk@{taxNumber}.test") : null, null));
    }

    public Task<SendResult> SendAsync(ProviderCredentials credentials, OutgoingDocument document, CancellationToken cancellationToken)
    {
        if (CheckCredentials(credentials) is { } failure)
        {
            return Task.FromResult(new SendResult(failure.Outcome, null, null, failure.Error));
        }

        if (Validate(document, credentials) is { } error)
        {
            return Task.FromResult(new SendResult(ProviderOutcome.Permanent, null, null, error));
        }

        var buyer = XDocument.Parse(document.Xml).Descendants(UblTrWriter.Cac + "AccountingCustomerParty").Descendants(UblTrWriter.Cbc + "Name").FirstOrDefault()?.Value ?? string.Empty;
        _documents[document.Ettn] = (document.Type, document.ProfileId, buyer.Contains("RED-TEST", StringComparison.OrdinalIgnoreCase));
        return Task.FromResult(new SendResult(ProviderOutcome.Ok, $"SIM-{document.Ettn:N}", null, null)); // idempotent on ETTN
    }

    public Task<StatusResult> GetStatusAsync(ProviderCredentials credentials, EDocumentType type, Guid ettn, string? providerReference, CancellationToken cancellationToken)
    {
        if (!_documents.TryGetValue(ettn, out var doc))
        {
            // The simulator forgets documents on restart; treat them as delivered like a real integrator would report.
            return Task.FromResult(new StatusResult(ProviderOutcome.Ok, EDocumentStatus.Delivered, null));
        }

        var status = doc.Profile == "TICARIFATURA"
            ? doc.Reject ? EDocumentStatus.Rejected : EDocumentStatus.Accepted
            : EDocumentStatus.Delivered;
        return Task.FromResult(new StatusResult(ProviderOutcome.Ok, status, status == EDocumentStatus.Rejected ? "Alıcı faturayı reddetti (simülatör)." : null));
    }

    public Task<(ProviderOutcome Outcome, string? Error)> CancelArchiveAsync(ProviderCredentials credentials, Guid ettn, CancellationToken cancellationToken) =>
        Task.FromResult<(ProviderOutcome, string?)>(CheckCredentials(credentials) is { } failure ? (failure.Outcome, failure.Error) : (ProviderOutcome.Ok, null));

    private (ProviderOutcome Outcome, string Error)? CheckCredentials(ProviderCredentials credentials)
    {
        if (string.Equals(credentials.Username, _options.Value.UnavailableUsername, StringComparison.OrdinalIgnoreCase))
        {
            return (ProviderOutcome.Temporary, "Simulated integrator is unavailable.");
        }

        return string.Equals(credentials.Username, _options.Value.InvalidUsername, StringComparison.OrdinalIgnoreCase) || string.IsNullOrEmpty(credentials.Secret)
            ? (ProviderOutcome.Permanent, "Integrator rejected the credentials.")
            : null;
    }

    /// <summary>The checks an integrator does before accepting a document (a small subset of GİB's schematron).</summary>
    internal static string? Validate(OutgoingDocument document, ProviderCredentials credentials)
    {
        XDocument xml;
        try
        {
            using var reader = XmlReader.Create(new StringReader(document.Xml), new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null });
            xml = XDocument.Load(reader);
        }
        catch (XmlException ex)
        {
            return "UBL is not well-formed: " + ex.Message;
        }

        string? Value(XName name) => xml.Root?.Element(name)?.Value;
        if (Value(UblTrWriter.Cbc + "CustomizationID") != "TR1.2" || Value(UblTrWriter.Cbc + "ProfileID") != document.ProfileId)
        {
            return "CustomizationID/ProfileID is invalid.";
        }

        if (Value(UblTrWriter.Cbc + "ID") is not { Length: 16 } id || id != document.OfficialNumber)
        {
            return "Invoice number must be 16 characters (series + year + sequence).";
        }

        if (!Guid.TryParse(Value(UblTrWriter.Cbc + "UUID"), out var uuid) || uuid != document.Ettn)
        {
            return "UUID (ETTN) is invalid.";
        }

        var supplierId = xml.Descendants(UblTrWriter.Cac + "AccountingSupplierParty").Descendants(UblTrWriter.Cbc + "ID").FirstOrDefault()?.Value;
        if (supplierId != credentials.SellerTaxNumber)
        {
            return "Supplier tax number does not match the integrator account.";
        }

        var customerId = xml.Descendants(UblTrWriter.Cac + "AccountingCustomerParty").Descendants(UblTrWriter.Cbc + "ID").FirstOrDefault()?.Value;
        if (customerId is null || (customerId.Length != 10 && customerId.Length != 11) || !customerId.All(char.IsAsciiDigit))
        {
            return "Customer VKN/TCKN is invalid.";
        }

        if (document.Type == EDocumentType.EInvoice && string.IsNullOrEmpty(document.ReceiverAlias))
        {
            return "e-Fatura needs the receiver mailbox (PK alias).";
        }

        decimal Total(XName name) => decimal.Parse(xml.Root!.Element(UblTrWriter.Cac + "LegalMonetaryTotal")!.Element(name)!.Value, System.Globalization.CultureInfo.InvariantCulture);
        var lineSum = xml.Root!.Elements(UblTrWriter.Cac + "InvoiceLine")
            .Sum(l => decimal.Parse(l.Element(UblTrWriter.Cbc + "LineExtensionAmount")!.Value, System.Globalization.CultureInfo.InvariantCulture));
        var tax = decimal.Parse(xml.Root.Element(UblTrWriter.Cac + "TaxTotal")!.Element(UblTrWriter.Cbc + "TaxAmount")!.Value, System.Globalization.CultureInfo.InvariantCulture);
        if (lineSum != Total(UblTrWriter.Cbc + "LineExtensionAmount") || Total(UblTrWriter.Cbc + "TaxExclusiveAmount") + tax != Total(UblTrWriter.Cbc + "PayableAmount"))
        {
            return "Totals do not add up.";
        }

        return lineSum <= 0 ? "Invoice total must be positive." : null;
    }
}
