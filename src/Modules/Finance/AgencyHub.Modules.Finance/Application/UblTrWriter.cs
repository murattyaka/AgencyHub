using System.Globalization;
using System.Text;
using System.Xml;
using System.Xml.Linq;
using AgencyHub.Modules.Finance.Domain;

namespace AgencyHub.Modules.Finance.Application;

/// <summary>Everything a UBL-TR invoice needs, independent of the integrator.</summary>
internal sealed record UblDocument(
    EDocumentType Type,
    string ProfileId,
    string OfficialNumber,
    Guid Ettn,
    DateTimeOffset IssuedAt,
    bool IsReturn,
    string? OriginalNumber,
    DateOnly? OriginalDate,
    SellerInfo Seller,
    Invoice Invoice);

/// <summary>
/// Writes a UBL 2.1 / UBL-TR 1.2 invoice (CustomizationID TR1.2). Unsigned: the integrator applies the financial seal.
/// Line discounts (line + general) are written as line allowances so LineExtensionAmount equals the VAT base, exactly
/// as the invoice was calculated. Not validated against GİB's schematron here – the integrator does that (see ADR-040).
/// </summary>
internal static class UblTrWriter
{
    public static readonly XNamespace Inv = "urn:oasis:names:specification:ubl:schema:xsd:Invoice-2";
    public static readonly XNamespace Cac = "urn:oasis:names:specification:ubl:schema:xsd:CommonAggregateComponents-2";
    public static readonly XNamespace Cbc = "urn:oasis:names:specification:ubl:schema:xsd:CommonBasicComponents-2";

    /// <summary>"KDV" tax scheme code in GİB's code list.</summary>
    public const string VatTypeCode = "0015";

    /// <summary>Exemption code used for 0 % VAT lines ("other, non-exempt"); the agency should review it for real exemptions.</summary>
    public const string ZeroVatExemptionCode = "351";

    public static string ProfileFor(EDocumentType type, EInvoiceProfile profile) =>
        type == EDocumentType.EArchive ? "EARSIVFATURA" : profile == EInvoiceProfile.Commercial ? "TICARIFATURA" : "TEMELFATURA";

    public static string UnitCode(InvoiceUnit unit) => unit switch
    {
        InvoiceUnit.Hour => "HUR",
        InvoiceUnit.Day => "DAY",
        InvoiceUnit.Month => "MON",
        InvoiceUnit.Year => "ANN",
        _ => "C62", // piece, package, project
    };

    public static string Write(UblDocument d)
    {
        var i = d.Invoice;
        var currency = i.Currency;
        var lines = i.Lines.OrderBy(l => l.SortOrder).ToList();
        var turkey = d.IssuedAt.ToOffset(TimeSpan.FromHours(3));

        var root = new XElement(Inv + "Invoice",
            new XAttribute(XNamespace.Xmlns + "cac", Cac.NamespaceName),
            new XAttribute(XNamespace.Xmlns + "cbc", Cbc.NamespaceName),
            B("UBLVersionID", "2.1"),
            B("CustomizationID", "TR1.2"),
            B("ProfileID", d.ProfileId),
            B("ID", d.OfficialNumber),
            B("CopyIndicator", "false"),
            B("UUID", d.Ettn.ToString().ToUpperInvariant()),
            B("IssueDate", Date(i.IssueDate)),
            B("IssueTime", turkey.ToString("HH:mm:ss", CultureInfo.InvariantCulture)),
            B("InvoiceTypeCode", d.IsReturn ? "IADE" : "SATIS"),
            string.IsNullOrWhiteSpace(i.Notes) ? null : B("Note", i.Notes),
            B("Note", $"İç belge no: {i.Number}"),
            B("DocumentCurrencyCode", currency),
            B("LineCountNumeric", lines.Count.ToString(CultureInfo.InvariantCulture)),
            d.IsReturn && d.OriginalNumber is not null
                ? new XElement(Cac + "BillingReference",
                    new XElement(Cac + "InvoiceDocumentReference",
                        B("ID", d.OriginalNumber),
                        d.OriginalDate is { } od ? B("IssueDate", Date(od)) : null))
                : null,
            d.Type == EDocumentType.EArchive
                ? new XElement(Cac + "AdditionalDocumentReference",
                    B("ID", "ELEKTRONIK"),
                    B("IssueDate", Date(i.IssueDate)),
                    B("DocumentTypeCode", "SEND_TYPE"))
                : null,
            Party("AccountingSupplierParty", d.Seller.TaxNumber, d.Seller.LegalName, d.Seller.Address, d.Seller.District, d.Seller.City, d.Seller.TaxOffice, d.Seller.Email, d.Seller.Phone),
            Party("AccountingCustomerParty", i.TaxNumber ?? "11111111111", i.BillingName, i.BillingAddress ?? "-", null, i.BillingCity ?? "-", i.TaxOffice, i.BillingEmail, null),
            currency == Money.BaseCurrency
                ? null
                : new XElement(Cac + "PricingExchangeRate",
                    B("SourceCurrencyCode", currency),
                    B("TargetCurrencyCode", Money.BaseCurrency),
                    B("CalculationRate", i.ExchangeRate.ToString("0.0000", CultureInfo.InvariantCulture))),
            TaxTotal(currency, i.VatTotal, lines.GroupBy(l => l.VatRate).OrderBy(g => g.Key)
                .Select(g => (g.Key, g.Sum(l => l.DiscountedAmount), g.Sum(l => l.VatAmount)))),
            new XElement(Cac + "LegalMonetaryTotal",
                Amount("LineExtensionAmount", lines.Sum(l => l.DiscountedAmount), currency),
                Amount("TaxExclusiveAmount", i.NetTotal, currency),
                Amount("TaxInclusiveAmount", i.GrandTotal, currency),
                Amount("AllowanceTotalAmount", lines.Sum(l => Gross(l) - l.DiscountedAmount), currency),
                Amount("PayableAmount", i.GrandTotal, currency)),
            lines.Select((l, index) => Line(l, index + 1, currency)));

        var settings = new XmlWriterSettings { Encoding = new UTF8Encoding(false), Indent = true, OmitXmlDeclaration = false };
        var builder = new StringBuilder();
        using (var writer = XmlWriter.Create(new Utf8StringWriter(builder), settings))
        {
            new XDocument(new XDeclaration("1.0", "UTF-8", null), root).Save(writer);
        }

        return builder.ToString();
    }

    /// <summary>Quantity × unit price before any discount.</summary>
    private static decimal Gross(InvoiceLine l) => Money.Round(l.Quantity * l.UnitPrice);

    private static XElement Line(InvoiceLine l, int id, string currency)
    {
        var allowance = Gross(l) - l.DiscountedAmount;
        return new XElement(Cac + "InvoiceLine",
            B("ID", id.ToString(CultureInfo.InvariantCulture)),
            new XElement(Cbc + "InvoicedQuantity", new XAttribute("unitCode", UnitCode(l.Unit)), l.Quantity.ToString("0.###", CultureInfo.InvariantCulture)),
            Amount("LineExtensionAmount", l.DiscountedAmount, currency),
            allowance > 0
                ? new XElement(Cac + "AllowanceCharge",
                    B("ChargeIndicator", "false"),
                    B("MultiplierFactorNumeric", (Gross(l) == 0 ? 0 : allowance / Gross(l)).ToString("0.####", CultureInfo.InvariantCulture)),
                    Amount("Amount", allowance, currency),
                    Amount("BaseAmount", Gross(l), currency))
                : null,
            TaxTotal(currency, l.VatAmount, [(l.VatRate, l.DiscountedAmount, l.VatAmount)]),
            new XElement(Cac + "Item", B("Name", l.Description)),
            new XElement(Cac + "Price", Amount("PriceAmount", l.UnitPrice, currency)));
    }

    private static XElement TaxTotal(string currency, decimal total, IEnumerable<(int Rate, decimal Base, decimal Vat)> subtotals) =>
        new(Cac + "TaxTotal",
            Amount("TaxAmount", total, currency),
            subtotals.Select(s => new XElement(Cac + "TaxSubtotal",
                Amount("TaxableAmount", s.Base, currency),
                Amount("TaxAmount", s.Vat, currency),
                B("Percent", s.Rate.ToString(CultureInfo.InvariantCulture)),
                new XElement(Cac + "TaxCategory",
                    s.Rate == 0 ? B("TaxExemptionReasonCode", ZeroVatExemptionCode) : null,
                    s.Rate == 0 ? B("TaxExemptionReason", "KDV istisnası olmayan diğer") : null,
                    new XElement(Cac + "TaxScheme", B("Name", "KDV"), B("TaxTypeCode", VatTypeCode))))));

    private static XElement Party(string element, string taxNumber, string name, string address, string? district, string city, string? taxOffice, string? email, string? phone)
    {
        var isPerson = taxNumber.Length == 11;
        var (first, family) = SplitName(name);
        return new XElement(Cac + element,
            new XElement(Cac + "Party",
                new XElement(Cac + "PartyIdentification", new XElement(Cbc + "ID", new XAttribute("schemeID", isPerson ? "TCKN" : "VKN"), taxNumber)),
                new XElement(Cac + "PartyName", B("Name", name)),
                new XElement(Cac + "PostalAddress",
                    B("StreetName", address),
                    B("CitySubdivisionName", district ?? city),
                    B("CityName", city),
                    new XElement(Cac + "Country", B("Name", "Türkiye"))),
                new XElement(Cac + "PartyTaxScheme", new XElement(Cac + "TaxScheme", B("Name", taxOffice ?? "-"))),
                email is null && phone is null ? null : new XElement(Cac + "Contact", phone is null ? null : B("Telephone", phone), email is null ? null : B("ElectronicMail", email)),
                isPerson ? new XElement(Cac + "Person", B("FirstName", first), B("FamilyName", family)) : null));
    }

    /// <summary>"Ayşe Nur Yılmaz" → ("Ayşe Nur", "Yılmaz"); a single word is used for both.</summary>
    internal static (string First, string Family) SplitName(string name)
    {
        var parts = name.Trim().Split(' ', StringSplitOptions.RemoveEmptyEntries);
        return parts.Length < 2 ? (name.Trim(), name.Trim()) : (string.Join(' ', parts[..^1]), parts[^1]);
    }

    private static XElement B(string name, string value) => new(Cbc + name, value);

    private static XElement Amount(string name, decimal value, string currency) =>
        new(Cbc + name, new XAttribute("currencyID", currency), value.ToString("0.00", CultureInfo.InvariantCulture));

    private static string Date(DateOnly date) => date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    private sealed class Utf8StringWriter(StringBuilder builder) : StringWriter(builder, CultureInfo.InvariantCulture)
    {
        public override Encoding Encoding => new UTF8Encoding(false);
    }
}
