using System.Globalization;
using System.Net;
using System.Text;
using AgencyHub.Modules.Sales.Domain;

namespace AgencyHub.Modules.Sales.Application;

/// <summary>Renders the quote e-mail. Every value is HTML-encoded; no external images, scripts or tracking.</summary>
internal static class QuoteEmail
{
    private static readonly CultureInfo Tr = CultureInfo.GetCultureInfo("tr-TR");

    public static string Subject(string agencyName, QuoteResponse quote) =>
        $"[{agencyName}] Teklif {quote.DisplayNumber}: {quote.Title}";

    public static string Amount(decimal value, string currency) =>
        string.Create(Tr, $"{value:N2} {currency}");

    public static string UnitLabel(ProductUnit unit) => unit switch
    {
        ProductUnit.Piece => "Adet",
        ProductUnit.Hour => "Saat",
        ProductUnit.Day => "Gün",
        ProductUnit.Month => "Ay",
        ProductUnit.Year => "Yıl",
        ProductUnit.Package => "Paket",
        _ => "Proje",
    };

    public static string RecurrenceSuffix(Recurrence recurrence) => recurrence switch
    {
        Recurrence.Monthly => " / ay",
        Recurrence.Yearly => " / yıl",
        _ => string.Empty,
    };

    public static (string Html, string Text) Render(string agencyName, QuoteResponse q, string? message)
    {
        static string E(string? value) => WebUtility.HtmlEncode(value ?? string.Empty);
        static string Br(string? value) => E(value).Replace("\n", "<br>", StringComparison.Ordinal);

        var html = new StringBuilder();
        html.Append("<div style=\"font-family:Segoe UI,Arial,sans-serif;font-size:14px;color:#1b2333;max-width:760px\">");
        html.Append(CultureInfo.InvariantCulture, $"<h2 style=\"margin:0 0 4px\">{E(agencyName)} – Fiyat teklifi</h2>");
        html.Append(CultureInfo.InvariantCulture, $"<p style=\"margin:0 0 16px;color:#5b6475\">{E(q.DisplayNumber)} · {E(q.Title)}<br>Düzenleme: {q.IssueDate:dd.MM.yyyy} · Geçerlilik: {q.ValidUntil:dd.MM.yyyy}</p>");
        if (!string.IsNullOrWhiteSpace(q.RecipientName))
        {
            html.Append(CultureInfo.InvariantCulture, $"<p>Sayın {E(q.RecipientName)},</p>");
        }

        if (!string.IsNullOrWhiteSpace(message))
        {
            html.Append(CultureInfo.InvariantCulture, $"<p>{Br(message)}</p>");
        }

        html.Append("<table style=\"width:100%;border-collapse:collapse;margin:12px 0\" cellpadding=\"6\">");
        html.Append("<tr style=\"background:#eef1f6;text-align:left\"><th>Açıklama</th><th style=\"text-align:right\">Miktar</th><th style=\"text-align:right\">Birim fiyat</th><th style=\"text-align:right\">İsk.</th><th style=\"text-align:right\">KDV</th><th style=\"text-align:right\">Tutar</th></tr>");
        foreach (var line in q.Lines)
        {
            html.Append(CultureInfo.InvariantCulture,
                $"<tr style=\"border-bottom:1px solid #e3e7ee\"><td>{E(line.Description)}{E(RecurrenceSuffix(line.Recurrence))}</td>" +
                $"<td style=\"text-align:right\">{line.Quantity.ToString("0.###", Tr)} {E(UnitLabel(line.Unit))}</td>" +
                $"<td style=\"text-align:right\">{E(Amount(line.UnitPrice, q.Currency))}</td>" +
                $"<td style=\"text-align:right\">{(line.DiscountPercent > 0 ? "%" + line.DiscountPercent.ToString("0.##", Tr) : "")}</td>" +
                $"<td style=\"text-align:right\">%{line.VatRate}</td>" +
                $"<td style=\"text-align:right\">{E(Amount(line.NetAmount, q.Currency))}</td></tr>");
        }

        html.Append("</table><table style=\"margin-left:auto;border-collapse:collapse\" cellpadding=\"4\">");
        AppendTotal(html, "Ara toplam", q.Subtotal, q.Currency, false);
        if (q.DiscountTotal > 0)
        {
            AppendTotal(html, $"Genel iskonto (%{q.DiscountPercent.ToString("0.##", Tr)})", -q.DiscountTotal, q.Currency, false);
        }

        foreach (var vat in q.Vat)
        {
            AppendTotal(html, $"KDV %{vat.Rate}", vat.Vat, q.Currency, false);
        }

        AppendTotal(html, "Genel toplam", q.GrandTotal, q.Currency, true);
        html.Append("</table>");

        if (q.RecurringMonthlyNet > 0 || q.RecurringYearlyNet > 0)
        {
            html.Append("<p style=\"color:#5b6475\">Tekrarlayan kalemler (KDV hariç): ");
            if (q.RecurringMonthlyNet > 0)
            {
                html.Append(E(Amount(q.RecurringMonthlyNet, q.Currency))).Append(" / ay ");
            }

            if (q.RecurringYearlyNet > 0)
            {
                html.Append(E(Amount(q.RecurringYearlyNet, q.Currency))).Append(" / yıl");
            }

            html.Append("</p>");
        }

        if (!string.IsNullOrWhiteSpace(q.Notes))
        {
            html.Append(CultureInfo.InvariantCulture, $"<h3 style=\"font-size:14px;margin:16px 0 4px\">Notlar</h3><p>{Br(q.Notes)}</p>");
        }

        if (!string.IsNullOrWhiteSpace(q.Terms))
        {
            html.Append(CultureInfo.InvariantCulture, $"<h3 style=\"font-size:14px;margin:16px 0 4px\">Koşullar</h3><p style=\"color:#5b6475\">{Br(q.Terms)}</p>");
        }

        html.Append("<p style=\"color:#5b6475\">Teklifi onaylamak veya soru sormak için bu e-postayı yanıtlayabilirsiniz.</p></div>");

        var text = new StringBuilder();
        text.AppendLine(CultureInfo.InvariantCulture, $"{agencyName} – Fiyat teklifi {q.DisplayNumber}: {q.Title}");
        text.AppendLine(CultureInfo.InvariantCulture, $"Düzenleme: {q.IssueDate:dd.MM.yyyy} · Geçerlilik: {q.ValidUntil:dd.MM.yyyy}");
        if (!string.IsNullOrWhiteSpace(message))
        {
            text.AppendLine().AppendLine(message);
        }

        text.AppendLine();
        foreach (var line in q.Lines)
        {
            text.AppendLine(CultureInfo.InvariantCulture, $"- {line.Description}{RecurrenceSuffix(line.Recurrence)}: {line.Quantity.ToString("0.###", Tr)} {UnitLabel(line.Unit)} × {Amount(line.UnitPrice, q.Currency)} = {Amount(line.NetAmount, q.Currency)} (KDV %{line.VatRate})");
        }

        text.AppendLine().AppendLine(CultureInfo.InvariantCulture, $"Genel toplam (KDV dahil): {Amount(q.GrandTotal, q.Currency)}");
        if (!string.IsNullOrWhiteSpace(q.Terms))
        {
            text.AppendLine().AppendLine("Koşullar:").AppendLine(q.Terms);
        }

        return (html.ToString(), text.ToString());
    }

    private static void AppendTotal(StringBuilder html, string label, decimal value, string currency, bool strong)
    {
        var weight = strong ? "font-weight:700;border-top:2px solid #1b2333" : string.Empty;
        html.Append(CultureInfo.InvariantCulture,
            $"<tr style=\"{weight}\"><td>{WebUtility.HtmlEncode(label)}</td><td style=\"text-align:right\">{WebUtility.HtmlEncode(Amount(value, currency))}</td></tr>");
    }
}
