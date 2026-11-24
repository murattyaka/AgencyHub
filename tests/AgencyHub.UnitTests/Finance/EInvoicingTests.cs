using System.Xml.Linq;
using AgencyHub.Modules.Finance.Application;
using AgencyHub.Modules.Finance.Domain;

namespace AgencyHub.UnitTests.Finance;

public sealed class EInvoicingTests
{
    private static readonly DateOnly Day = new(2026, 11, 19);
    private static readonly DateTimeOffset Now = new(2026, 11, 19, 9, 30, 0, TimeSpan.Zero);
    private static readonly SellerInfo Seller = new("Örnek Ajans Ltd. Şti.", "9876543210", "Beşiktaş", "Barbaros Bulvarı 1", "Beşiktaş", "İstanbul", "fatura@ajans.test", null);
    private static readonly XNamespace Cbc = UblTrWriter.Cbc;
    private static readonly XNamespace Cac = UblTrWriter.Cac;

    private static Invoice Invoice(string currency = "TRY", decimal rate = 1m, string taxNumber = "1234567890", decimal generalDiscount = 0, params InvoiceLineValues[] lines)
    {
        var invoice = new Invoice(InvoiceKind.Sales, Guid.NewGuid(),
            new InvoiceHeader(new BillingValues("Alıcı Ltd.", taxNumber, "Kadıköy", "Moda Cad. 1", "İstanbul", null), currency, rate, Day, Day.AddDays(15), generalDiscount, "Not"));
        invoice.ReplaceLines(lines.Length == 0 ? [new InvoiceLineValues(null, "Danışmanlık", 2, InvoiceUnit.Hour, 1_000m, 10, 20)] : lines);
        invoice.Issue("FTR-2026-000001", Now);
        return invoice;
    }

    private static XDocument Write(Invoice invoice, EDocumentType type = EDocumentType.EInvoice, bool isReturn = false, Guid? ettn = null) =>
        XDocument.Parse(UblTrWriter.Write(new UblDocument(type, UblTrWriter.ProfileFor(type, EInvoiceProfile.Basic), "EFT2026000000001", ettn ?? Guid.NewGuid(), Now,
            isReturn, isReturn ? "EFT2026000000000" : null, isReturn ? Day : null, Seller, invoice)));

    private static string? Value(XDocument xml, XName name) => xml.Root!.Element(name)?.Value;

    [Fact]
    public void Writes_the_ubl_tr_header_parties_and_totals()
    {
        var ettn = Guid.NewGuid();
        var xml = Write(Invoice(), ettn: ettn);

        Assert.Equal(UblTrWriter.Inv + "Invoice", xml.Root!.Name);
        Assert.Equal(("TR1.2", "TEMELFATURA", "EFT2026000000001", "SATIS", "TRY"),
            (Value(xml, Cbc + "CustomizationID"), Value(xml, Cbc + "ProfileID"), Value(xml, Cbc + "ID"), Value(xml, Cbc + "InvoiceTypeCode"), Value(xml, Cbc + "DocumentCurrencyCode")));
        Assert.Equal(ettn.ToString().ToUpperInvariant(), Value(xml, Cbc + "UUID"));
        Assert.Equal(("2026-11-19", "12:30:00"), (Value(xml, Cbc + "IssueDate"), Value(xml, Cbc + "IssueTime"))); // Turkey time

        var supplierId = xml.Descendants(Cac + "AccountingSupplierParty").Descendants(Cbc + "ID").Single();
        Assert.Equal(("VKN", "9876543210"), (supplierId.Attribute("schemeID")!.Value, supplierId.Value));

        // 2 × 1.000 − %10 = 1.800 net, KDV 360, toplam 2.160; iskonto 200 satır indirimi olarak.
        var totals = xml.Root.Element(Cac + "LegalMonetaryTotal")!;
        Assert.Equal(("1800.00", "1800.00", "2160.00", "200.00", "2160.00"),
            (totals.Element(Cbc + "LineExtensionAmount")!.Value, totals.Element(Cbc + "TaxExclusiveAmount")!.Value, totals.Element(Cbc + "TaxInclusiveAmount")!.Value,
             totals.Element(Cbc + "AllowanceTotalAmount")!.Value, totals.Element(Cbc + "PayableAmount")!.Value));
        var line = xml.Root.Element(Cac + "InvoiceLine")!;
        Assert.Equal(("HUR", "2"), (line.Element(Cbc + "InvoicedQuantity")!.Attribute("unitCode")!.Value, line.Element(Cbc + "InvoicedQuantity")!.Value));
        Assert.Equal("0015", xml.Descendants(Cbc + "TaxTypeCode").First().Value);
    }

    [Fact]
    public void General_discount_is_part_of_the_line_allowance_so_lines_add_up_to_the_vat_base()
    {
        var invoice = Invoice(generalDiscount: 10, lines:
        [
            new InvoiceLineValues(null, "A", 3, InvoiceUnit.Piece, 333.33m, 0, 20),
            new InvoiceLineValues(null, "B", 1, InvoiceUnit.Month, 100m, 50, 10),
        ]);
        var xml = Write(invoice);

        var lineSum = xml.Root!.Elements(Cac + "InvoiceLine").Sum(l => decimal.Parse(l.Element(Cbc + "LineExtensionAmount")!.Value, System.Globalization.CultureInfo.InvariantCulture));
        Assert.Equal(invoice.NetTotal, lineSum);
        Assert.Equal(2, xml.Root.Element(Cac + "TaxTotal")!.Elements(Cac + "TaxSubtotal").Count());
        Assert.Null(SimulatorEInvoiceProvider.Validate(Outgoing(xml), Credentials()));
    }

    [Fact]
    public void Return_e_archive_foreign_currency_person_and_zero_vat_are_written()
    {
        var invoice = Invoice("USD", 41.1234m, "12345678901", lines: [new InvoiceLineValues(null, "İhracat danışmanlığı", 1, InvoiceUnit.Project, 500m, 0, 0)]);
        var xml = Write(invoice, EDocumentType.EArchive, isReturn: true);

        Assert.Equal(("EARSIVFATURA", "IADE"), (Value(xml, Cbc + "ProfileID"), Value(xml, Cbc + "InvoiceTypeCode")));
        Assert.Equal("EFT2026000000000", xml.Descendants(Cac + "BillingReference").Descendants(Cbc + "ID").Single().Value);
        Assert.Equal("ELEKTRONIK", xml.Descendants(Cac + "AdditionalDocumentReference").Elements(Cbc + "ID").Single().Value);
        Assert.Equal("41.1234", xml.Descendants(Cbc + "CalculationRate").Single().Value);
        var customer = xml.Descendants(Cac + "AccountingCustomerParty").Single();
        Assert.Equal("TCKN", customer.Descendants(Cbc + "ID").First().Attribute("schemeID")!.Value);
        Assert.Equal(("Alıcı", "Ltd."), (customer.Descendants(Cbc + "FirstName").Single().Value, customer.Descendants(Cbc + "FamilyName").Single().Value));
        Assert.Equal(UblTrWriter.ZeroVatExemptionCode, xml.Descendants(Cbc + "TaxExemptionReasonCode").First().Value);
        Assert.Equal("C62", xml.Descendants(Cbc + "InvoicedQuantity").Single().Attribute("unitCode")!.Value);
    }

    [Fact]
    public void Text_is_escaped_not_injected()
    {
        var invoice = Invoice(lines: [new InvoiceLineValues(null, "<script>alert(1)</script> & \"x\"", 1, InvoiceUnit.Piece, 10m, 0, 20)]);
        var raw = UblTrWriter.Write(new UblDocument(EDocumentType.EInvoice, "TEMELFATURA", "EFT2026000000001", Guid.NewGuid(), Now, false, null, null, Seller, invoice));

        Assert.DoesNotContain("<script>", raw, StringComparison.Ordinal);
        Assert.Equal("<script>alert(1)</script> & \"x\"", XDocument.Parse(raw).Descendants(Cac + "Item").Single().Element(Cbc + "Name")!.Value);
    }

    [Theory]
    [InlineData("EFT2026000000001", null)]
    [InlineData("EFT26000000001", "16 characters")]
    public void Simulator_checks_number_seller_and_alias(string number, string? expectedError)
    {
        var invoice = Invoice();
        var raw = UblTrWriter.Write(new UblDocument(EDocumentType.EInvoice, "TEMELFATURA", number, Guid.NewGuid(), Now, false, null, null, Seller, invoice));
        var doc = new OutgoingDocument(EDocumentType.EInvoice, "TEMELFATURA", number, Guid.Parse(XDocument.Parse(raw).Root!.Element(Cbc + "UUID")!.Value), "urn:mail:pk", raw);

        var error = SimulatorEInvoiceProvider.Validate(doc, Credentials());
        if (expectedError is null)
        {
            Assert.Null(error);
            Assert.Contains("Supplier", SimulatorEInvoiceProvider.Validate(doc, Credentials() with { SellerTaxNumber = "1111111111" }), StringComparison.Ordinal);
            Assert.Contains("PK alias", SimulatorEInvoiceProvider.Validate(doc with { ReceiverAlias = null }, Credentials()), StringComparison.Ordinal);
            Assert.Contains("well-formed", SimulatorEInvoiceProvider.Validate(doc with { Xml = "<x" }, Credentials()), StringComparison.Ordinal);
        }
        else
        {
            Assert.Contains(expectedError, error, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void Temporary_errors_back_off_and_end_as_failed()
    {
        var doc = new EDocument(Guid.NewGuid(), Guid.NewGuid(), Now);
        doc.MarkTemporaryError("down", Now);
        Assert.Equal((EDocumentStatus.Queued, Now.AddMinutes(1)), (doc.Status, doc.NextAttemptAtUtc));
        doc.MarkTemporaryError("down", Now);
        Assert.Equal(Now.AddMinutes(5), doc.NextAttemptAtUtc);

        for (var i = 2; i < EDocument.MaxAttempts; i++)
        {
            doc.MarkTemporaryError("down", Now);
        }

        Assert.Equal((EDocumentStatus.Failed, (DateTimeOffset?)null), (doc.Status, doc.NextAttemptAtUtc));
        doc.Retry(Now);
        Assert.Equal((EDocumentStatus.Queued, 0, (DateTimeOffset?)Now), (doc.Status, doc.Attempts, doc.NextAttemptAtUtc));
        Assert.Throws<InvalidOperationException>(() => doc.Retry(Now));
    }

    [Fact]
    public void Number_and_ubl_are_fixed_once_and_polling_reaches_a_final_state()
    {
        var doc = new EDocument(Guid.NewGuid(), Guid.NewGuid(), Now);
        doc.Prepare(EDocumentType.EInvoice, "TICARIFATURA", "urn:mail:pk", "EFT2026000000007", "<xml/>");
        Assert.Throws<InvalidOperationException>(() => doc.Prepare(EDocumentType.EArchive, "EARSIVFATURA", null, "EAR2026000000001", "<xml/>"));

        doc.MarkSubmitted("REF-1", null, Now);
        Assert.Equal(("EFT2026000000007", Now.AddMinutes(5)), (doc.OfficialNumber, doc.NextAttemptAtUtc!.Value));
        doc.ApplyStatus(EDocumentStatus.Submitted, null, Now.AddMinutes(5));
        Assert.Equal(Now.AddMinutes(15), doc.NextAttemptAtUtc);
        doc.ApplyStatus(EDocumentStatus.Rejected, "Alıcı reddetti", Now.AddMinutes(15));
        Assert.Equal((EDocumentStatus.Rejected, "Alıcı reddetti", (DateTimeOffset?)null), (doc.Status, doc.LastError, doc.NextAttemptAtUtc));
        Assert.Throws<InvalidOperationException>(() => doc.RequestCancel(Now)); // only sent e-Arşiv
    }

    [Fact]
    public void An_integrator_that_numbers_documents_itself_wins()
    {
        var doc = new EDocument(Guid.NewGuid(), Guid.NewGuid(), Now);
        doc.Prepare(EDocumentType.EArchive, "EARSIVFATURA", null, "EAR2026000000001", "<xml/>");
        doc.MarkSubmitted("REF", "ABC2026000000099", Now);
        Assert.Equal("ABC2026000000099", doc.OfficialNumber);
        doc.RequestCancel(Now);
        Assert.Equal(Now, doc.CancelRequestedAtUtc);
    }

    [Fact]
    public void Settings_report_what_is_missing_and_need_distinct_series()
    {
        var settings = new EInvoiceSettings(EInvoiceProviderKind.Simulator);
        Assert.Equal(3, settings.MissingForSending().Count);

        settings.Update(EInvoiceProviderKind.Simulator, true, "user", null, Seller, "eft", "ear", EInvoiceProfile.Commercial, true);
        settings.SetProtectedSecret("cipher");
        settings.SetProtectedSecret(null); // keeps the stored secret
        Assert.Empty(settings.MissingForSending());
        Assert.Equal(("EFT", "EAR", true), (settings.EInvoicePrefix, settings.EArchivePrefix, settings.HasSecret));
        Assert.Throws<InvalidOperationException>(() => settings.Update(EInvoiceProviderKind.Simulator, true, "user", null, Seller, "ABC", "abc", EInvoiceProfile.Basic, false));
        Assert.Equal("ABC2026000000042", EInvoiceSettings.FormatOfficialNumber("ABC", 2026, 42));
    }

    [Theory]
    [InlineData("Ayşe Nur Yılmaz", "Ayşe Nur", "Yılmaz")]
    [InlineData("Cem", "Cem", "Cem")]
    public void Person_names_are_split_for_tckn_parties(string name, string first, string family)
    {
        Assert.Equal((first, family), UblTrWriter.SplitName(name));
    }

    private static ProviderCredentials Credentials() => new("user", "secret", null, Seller.TaxNumber);

    private static OutgoingDocument Outgoing(XDocument xml) =>
        new(EDocumentType.EInvoice, xml.Root!.Element(Cbc + "ProfileID")!.Value, xml.Root.Element(Cbc + "ID")!.Value, Guid.Parse(xml.Root.Element(Cbc + "UUID")!.Value), "urn:mail:pk", xml.ToString());
}
