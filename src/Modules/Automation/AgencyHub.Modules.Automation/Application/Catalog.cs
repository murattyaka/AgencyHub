using AgencyHub.Modules.Automation.Contracts;
using AgencyHub.Modules.Automation.Domain;

namespace AgencyHub.Modules.Automation.Application;

internal enum FieldType
{
    Text = 1,
    Number = 2,
    Choice = 3,
}

internal enum ParameterType
{
    Text = 1,
    LongText = 2,
    Choice = 3,
    Member = 4,
    Number = 5,
}

internal sealed record FieldOption(string Value, string Label);

/// <param name="Key">Data key, used in conditions and as {{key}} placeholder.</param>
/// <param name="Label">Turkish label for the editor.</param>
/// <param name="Type">How conditions compare the value.</param>
/// <param name="Options">Choice fields: allowed raw values and their labels (templates print the label).</param>
/// <param name="Hidden">Technical ids: available to actions, not offered in conditions or placeholders.</param>
/// <param name="Sample">Example value for dry runs.</param>
internal sealed record TriggerField(string Key, string Label, FieldType Type, IReadOnlyList<FieldOption>? Options = null, bool Hidden = false, string? Sample = null);

internal sealed record EventTriggerInfo(string Type, string Label, string Description, IReadOnlyList<TriggerField> Fields);

internal sealed record ActionParameter(
    string Key,
    string Label,
    ParameterType Type,
    bool Required,
    int MaxLength,
    bool Template = false,
    IReadOnlyList<FieldOption>? Options = null,
    string? Default = null,
    int? Min = null,
    int? Max = null,
    string? RequiredWhen = null);

/// <param name="Type">Catalog key, e.g. "task.create".</param>
/// <param name="Label">Turkish name.</param>
/// <param name="Description">Turkish explanation for the editor.</param>
/// <param name="Parameters">Settings the user fills in.</param>
/// <param name="RequiresField">Hidden data field the action needs (e.g. clientId); only offered for triggers providing it.</param>
/// <param name="Control">Flow control (wait, approval, branch) rather than a business action; grouped apart in the editor.</param>
internal sealed record ActionInfo(string Type, string Label, string Description, IReadOnlyList<ActionParameter> Parameters, string? RequiresField = null, bool Control = false);

/// <param name="Key">Stable id (?template= in the editor URL).</param>
/// <param name="Name">Turkish name.</param>
/// <param name="Description">What it does.</param>
/// <param name="Definition">The workflow it starts from.</param>
/// <param name="Category">Gallery group (ADR-047).</param>
internal sealed record WorkflowTemplate(string Key, string Name, string Description, WorkflowDefinition Definition, string Category = TemplateCategories.Team);

internal static class TemplateCategories
{
    public const string Sites = "Site izleme";
    public const string Sales = "Satış ve CRM";
    public const string Finance = "Finans";
    public const string Team = "Ekip ve görevler";
}

internal sealed record OperatorInfo(ConditionOperator Operator, string Label, bool NeedsValue, IReadOnlyList<FieldType> FieldTypes);

internal sealed record CatalogResponse(
    IReadOnlyList<EventTriggerInfo> Events,
    IReadOnlyList<TriggerField> CommonFields,
    IReadOnlyList<OperatorInfo> Operators,
    IReadOnlyList<ActionInfo> Actions,
    IReadOnlyList<WorkflowTemplate> Templates);

/// <summary>
/// Everything a workflow may use. Fixed in code: users combine these building blocks but cannot add new code paths.
/// </summary>
internal static class AutomationCatalog
{
    public const string ChatAction = "notify.chat";
    public const string EmailAction = "email.members";
    public const string TaskAction = "task.create";
    public const string CrmAction = "crm.followup";
    public const string WebhookAction = "webhook.send";
    public const string WaitAction = "flow.wait";
    public const string ApprovalAction = "flow.approval";
    public const string BranchAction = "flow.branch";

    public const int MaxConditions = 10;

    /// <summary>Steps in the main list and in each branch path.</summary>
    public const int MaxActions = 10;

    /// <summary>All steps of a workflow, branch paths included.</summary>
    public const int MaxTotalActions = 30;

    public const int MaxWaitDays = 90;
    public const int MaxWebhookFields = 20;
    public const int WebhookFieldLabelMaxLength = 60;
    public const int ConditionValueMaxLength = 200;

    public static readonly IReadOnlyList<FieldOption> WaitUnits =
    [
        new("Minutes", "dakika"), new("Hours", "saat"), new("Days", "gün"),
    ];

    public static readonly IReadOnlyList<FieldOption> Approvers =
    [
        new("Admins", "Yöneticilerden biri (sahip ve yöneticiler)"), new("Member", "Seçili üye"),
    ];

    private static readonly IReadOnlyList<FieldOption> PaymentStatuses =
    [
        new(InvoicePaymentStatus.Unpaid, "Ödenmedi"), new(InvoicePaymentStatus.PartiallyPaid, "Kısmen ödendi"),
        new(InvoicePaymentStatus.Paid, "Ödendi"), new(InvoicePaymentStatus.Cancelled, "İptal edildi"),
    ];

    private static readonly IReadOnlyList<FieldOption> SiteStatuses =
    [
        new("Up", "Erişilebilir"), new("Down", "Erişilemiyor"),
    ];

    public static readonly IReadOnlyList<FieldOption> Priorities =
    [
        new("Low", "Düşük"), new("Medium", "Orta"), new("High", "Yüksek"), new("Urgent", "Acil"),
    ];

    public static readonly IReadOnlyList<FieldOption> Recipients =
    [
        new("Admins", "Yöneticiler (sahip ve yöneticiler)"), new("AllMembers", "Tüm üyeler"), new("Member", "Seçili üye"),
    ];

    private static readonly IReadOnlyList<FieldOption> LeadSources =
    [
        new("Website", "Web sitesi"), new("Referral", "Referans"), new("Phone", "Telefon"), new("Email", "E-posta"),
        new("SocialMedia", "Sosyal medya"), new("Event", "Etkinlik"), new("Other", "Diğer"),
    ];

    private static readonly IReadOnlyList<FieldOption> LeadStatuses =
    [
        new("New", "Yeni"), new("Contacted", "İletişime geçildi"), new("Qualified", "Nitelikli"),
        new("Converted", "Müşteriye dönüştü"), new("Lost", "Kaybedildi"),
    ];

    private static readonly IReadOnlyList<FieldOption> TaskStatuses =
    [
        new("Todo", "Yapılacak"), new("InProgress", "Devam ediyor"), new("Review", "İncelemede"),
        new("Done", "Tamamlandı"), new("Cancelled", "İptal edildi"),
    ];

    /// <summary>Available in every workflow (added by the engine).</summary>
    public static readonly IReadOnlyList<TriggerField> CommonFields =
    [
        new("workflowName", "Akış adı", FieldType.Text, Sample: "Örnek akış"),
        new("runDate", "Çalışma tarihi", FieldType.Text, Sample: "22.11.2026"),
        new("approvedBy", "Onaylayan", FieldType.Text, Sample: "Murat"),
        new("approvalComment", "Onay notu", FieldType.Text, Sample: "Uygundur."),

        // Results of earlier steps (ActionContext.Outputs): empty until such a step has run in this run.
        new(OutputKeys.CreatedTaskTitle, "Oluşturulan görev", FieldType.Text, Sample: "Siteyi kontrol et"),
        new(OutputKeys.EmailRecipientCount, "E-postanın alıcı sayısı", FieldType.Number, Sample: "3"),
        new(OutputKeys.CreatedTaskDue, "Oluşturulan görevin son tarihi", FieldType.Text, Sample: "05.12.2026"),
        new(OutputKeys.CrmFollowUpCreated, "CRM takip görevi yeni açıldı mı", FieldType.Choice, [new FieldOption("true", "Evet"), new FieldOption("false", "Hayır (zaten vardı)")], Sample: "true"),
    ];

    public static readonly IReadOnlyList<EventTriggerInfo> Events =
    [
        new(AutomationEventTypes.WebsiteDown, "Site erişilemiyor", "İzlenen bir site yanıt vermeyi bıraktığında. Site durumu, bekleme ya da onaydan sonra güncel haliyle okunur (ör. \"10 dakika sonra hâlâ erişilemiyorsa\").",
        [
            new("websiteId", "Site kimliği", FieldType.Text, Hidden: true),
            new("websiteName", "Site adı", FieldType.Text, Sample: "Örnek Mağaza"),
            new("url", "Adres", FieldType.Text, Sample: "https://www.example.com"),
            new("siteStatus", "Site durumu (güncel)", FieldType.Choice, SiteStatuses, Sample: "Down"),
            new("cause", "Olası neden", FieldType.Text, Sample: "Sunucu hatası (5xx)"),
            new("recommendation", "Önerilen çözüm", FieldType.Text, Sample: "Barındırma firmasıyla iletişime geçin."),
            new("httpStatus", "HTTP durum kodu", FieldType.Number, Sample: "503"),
        ]),
        new(AutomationEventTypes.WebsiteRecovered, "Site yeniden erişilebilir", "Erişilemeyen bir site yeniden yanıt verdiğinde. Site durumu, bekleme ya da onaydan sonra güncel haliyle okunur.",
        [
            new("websiteId", "Site kimliği", FieldType.Text, Hidden: true),
            new("websiteName", "Site adı", FieldType.Text, Sample: "Örnek Mağaza"),
            new("url", "Adres", FieldType.Text, Sample: "https://www.example.com"),
            new("siteStatus", "Site durumu (güncel)", FieldType.Choice, SiteStatuses, Sample: "Up"),
            new("cause", "Kesinti nedeni", FieldType.Text, Sample: "Sunucu hatası (5xx)"),
            new("downtimeMinutes", "Kesinti süresi (dk)", FieldType.Number, Sample: "12"),
        ]),
        new(AutomationEventTypes.SslExpiring, "SSL sertifikası bitiyor", "Bir sitenin geçerli SSL sertifikasının bitmesine 30 gün veya daha az kaldığında (her sertifika için bir kez).",
        [
            new("websiteId", "Site kimliği", FieldType.Text, Hidden: true),
            new("websiteName", "Site adı", FieldType.Text, Sample: "Örnek Mağaza"),
            new("url", "Adres", FieldType.Text, Sample: "https://www.example.com"),
            new("daysLeft", "Kalan gün", FieldType.Number, Sample: "12"),
            new("expiresOn", "Bitiş tarihi", FieldType.Text, Sample: "10.12.2026"),
        ]),
        new(AutomationEventTypes.DomainExpiring, "Alan adı bitiyor", "Bir sitenin alan adı kaydının bitmesine 30 gün veya daha az kaldığında (her bitiş tarihi için bir kez; gün sayısı Ayarlar'dan değişir).",
        [
            new("websiteId", "Site kimliği", FieldType.Text, Hidden: true),
            new("domain", "Alan adı", FieldType.Text, Sample: "ornek-ajans.com.tr"),
            new("daysLeft", "Kalan gün", FieldType.Number, Sample: "21"),
            new("expiresOn", "Bitiş tarihi", FieldType.Text, Sample: "24.12.2026"),
            new("registrar", "Kayıt kuruluşu", FieldType.Text, Sample: "Örnek Registrar"),
        ]),
        new(AutomationEventTypes.LeadCreated, "Yeni aday eklendi", "CRM'e yeni bir aday (potansiyel müşteri) eklendiğinde. Aday durumu, tahmini değer ve sorumlu, bekleme ya da onaydan sonra güncel haliyle okunur (ör. \"2 gün sonra hâlâ Yeni ise\").",
        [
            new("leadId", "Aday kimliği", FieldType.Text, Hidden: true),
            new("ownerUserId", "Sorumlu kimliği", FieldType.Text, Hidden: true),
            new("leadName", "Aday adı", FieldType.Text, Sample: "Ayşe Yılmaz"),
            new("company", "Firma", FieldType.Text, Sample: "Lale Tekstil"),
            new("email", "E-posta", FieldType.Text, Sample: "ayse@example.com"),
            new("phone", "Telefon", FieldType.Text, Sample: "0532 000 00 00"),
            new("source", "Kaynak", FieldType.Choice, LeadSources, Sample: "Website"),
            new("leadStatus", "Aday durumu (güncel)", FieldType.Choice, LeadStatuses, Sample: "New"),
            new("ownerName", "Sorumlu", FieldType.Text, Sample: "Murat"),
            new("estimatedValue", "Tahmini değer (güncel)", FieldType.Number, Sample: "25000"),
        ]),
        new(AutomationEventTypes.QuoteAccepted, "Teklif kabul edildi", "Bir teklif kabul edildi olarak işaretlendiğinde.",
        [
            new("quoteId", "Teklif kimliği", FieldType.Text, Hidden: true),
            new("clientId", "Müşteri kimliği", FieldType.Text, Hidden: true),
            new("opportunityId", "Fırsat kimliği", FieldType.Text, Hidden: true),
            new("quoteNumber", "Teklif no", FieldType.Text, Sample: "TKL-2026-0042"),
            new("quoteTitle", "Teklif başlığı", FieldType.Text, Sample: "Kurumsal web sitesi"),
            new("clientName", "Müşteri", FieldType.Text, Sample: "Lale Tekstil"),
            new("netTotal", "Net tutar", FieldType.Number, Sample: "48000"),
            new("grandTotal", "KDV dahil tutar", FieldType.Number, Sample: "57600"),
            new("currency", "Para birimi", FieldType.Text, Sample: "TRY"),
        ]),
        new(AutomationEventTypes.TaskCompleted, "Görev tamamlandı", "Bir görevin durumu \"Tamamlandı\" yapıldığında. Görev durumu, öncelik ve başlık, bekleme ya da onaydan sonra güncel haliyle okunur (ör. görev yeniden açıldıysa).",
        [
            new("taskStatus", "Görev durumu (güncel)", FieldType.Choice, TaskStatuses, Sample: "Done"),
            new("taskId", "Görev kimliği", FieldType.Text, Hidden: true),
            new("websiteId", "Site kimliği", FieldType.Text, Hidden: true),
            new("taskTitle", "Görev", FieldType.Text, Sample: "Ödeme altyapısı entegrasyonu"),
            new("priority", "Öncelik", FieldType.Choice, Priorities, Sample: "High"),
            new("assigneeName", "Atanan kişi", FieldType.Text, Sample: "Murat"),
            new("projectName", "Proje", FieldType.Text, Sample: "Lale e-ticaret"),
            new("websiteName", "Site", FieldType.Text, Sample: "Örnek Mağaza"),
        ]),
        new(AutomationEventTypes.InvoiceIssued, "Fatura kesildi", "Bir satış faturası kesildiğinde. Ödeme durumu ve kalan tutar, bekleme ya da onaydan sonra güncel haliyle okunur.",
        [
            new("invoiceId", "Fatura kimliği", FieldType.Text, Hidden: true),
            new("clientId", "Müşteri kimliği", FieldType.Text, Hidden: true),
            new("invoiceNumber", "Fatura no", FieldType.Text, Sample: "FTR-2026-0107"),
            new("clientName", "Müşteri", FieldType.Text, Sample: "Lale Tekstil"),
            new("grandTotal", "Fatura tutarı", FieldType.Number, Sample: "57600"),
            new("openAmount", "Kalan tutar (güncel)", FieldType.Number, Sample: "57600"),
            new("currency", "Para birimi", FieldType.Text, Sample: "TRY"),
            new("dueDate", "Vade tarihi", FieldType.Text, Sample: "05.12.2026"),
            new("paymentStatus", "Ödeme durumu (güncel)", FieldType.Choice, PaymentStatuses, Sample: InvoicePaymentStatus.Unpaid),
        ]),
        new(AutomationEventTypes.InvoiceOverdue, "Fatura vadesi geçti", "Bir satış faturasının vadesi geçtiği ve hâlâ ödenmediği ilk günde (her fatura için bir kez; yalnızca son 7 gün içinde vadesi geçenler).",
        [
            new("invoiceId", "Fatura kimliği", FieldType.Text, Hidden: true),
            new("clientId", "Müşteri kimliği", FieldType.Text, Hidden: true),
            new("invoiceNumber", "Fatura no", FieldType.Text, Sample: "FTR-2026-0107"),
            new("clientName", "Müşteri", FieldType.Text, Sample: "Lale Tekstil"),
            new("grandTotal", "Fatura tutarı", FieldType.Number, Sample: "57600"),
            new("openAmount", "Kalan tutar (güncel)", FieldType.Number, Sample: "57600"),
            new("currency", "Para birimi", FieldType.Text, Sample: "TRY"),
            new("dueDate", "Vade tarihi", FieldType.Text, Sample: "05.12.2026"),
            new("daysOverdue", "Gecikme (gün)", FieldType.Number, Sample: "1"),
            new("paymentStatus", "Ödeme durumu (güncel)", FieldType.Choice, PaymentStatuses, Sample: InvoicePaymentStatus.Unpaid),
        ]),
        new(AutomationEventTypes.FormSubmitted, "Form gönderildi", "Seçtiğiniz herkese açık form doldurulduğunda. Formdaki cevaplar alan olarak kullanılabilir.",
        [
            new("formId", "Form kimliği", FieldType.Text, Hidden: true),
            new("submissionId", "Başvuru kimliği", FieldType.Text, Hidden: true),
            new("leadId", "Aday kimliği", FieldType.Text, Hidden: true),
            new("formName", "Form adı", FieldType.Text, Sample: "Müşteri talep formu"),
        ]),
    ];

    public static readonly IReadOnlyList<OperatorInfo> Operators =
    [
        new(ConditionOperator.Equals, "eşittir", true, [FieldType.Text, FieldType.Number, FieldType.Choice]),
        new(ConditionOperator.NotEquals, "eşit değildir", true, [FieldType.Text, FieldType.Number, FieldType.Choice]),
        new(ConditionOperator.Contains, "içerir", true, [FieldType.Text]),
        new(ConditionOperator.NotContains, "içermez", true, [FieldType.Text]),
        new(ConditionOperator.GreaterThan, "büyüktür", true, [FieldType.Number]),
        new(ConditionOperator.LessThan, "küçüktür", true, [FieldType.Number]),
        new(ConditionOperator.IsEmpty, "boştur", false, [FieldType.Text, FieldType.Number, FieldType.Choice]),
        new(ConditionOperator.IsNotEmpty, "boş değildir", false, [FieldType.Text, FieldType.Number, FieldType.Choice]),
    ];

    public static readonly IReadOnlyList<ActionInfo> Actions =
    [
        new(ChatAction, "Teams / Telegram bildirimi", "\"Akış Stüdyosu\" bildirimlerine abone sohbet kanallarına mesaj gönderir.",
        [
            new("title", "Başlık", ParameterType.Text, true, 200, Template: true),
            new("message", "Mesaj", ParameterType.LongText, false, 2000, Template: true),
        ]),
        new(EmailAction, "Ekibe e-posta", "Ajansın kendi üyelerine e-posta gönderir (dış adrese gönderilemez).",
        [
            new("recipients", "Alıcılar", ParameterType.Choice, true, 20, Options: Recipients, Default: "Admins"),
            new("userId", "Üye", ParameterType.Member, false, 36, RequiredWhen: "recipients=Member"),
            new("subject", "Konu", ParameterType.Text, true, 200, Template: true),
            new("body", "İleti", ParameterType.LongText, true, 4000, Template: true),
        ]),
        new(TaskAction, "Görev oluştur", "Görevler sayfasında yeni bir görev açar; olayda site varsa göreve bağlanır.",
        [
            new("title", "Görev başlığı", ParameterType.Text, true, 200, Template: true),
            new("description", "Açıklama", ParameterType.LongText, false, 4000, Template: true),
            new("priority", "Öncelik", ParameterType.Choice, true, 20, Options: Priorities, Default: "Medium"),
            new("assigneeUserId", "Atanacak kişi", ParameterType.Member, false, 36),
            new("dueInDays", "Kaç gün içinde", ParameterType.Number, false, 3, Min: 0, Max: 365),
        ]),
        new(CrmAction, "CRM takip görevi", "Müşterinin CRM kaydına bir takip görevi ekler.",
        [
            new("subject", "Konu", ParameterType.Text, true, 200, Template: true),
            new("body", "Ayrıntı", ParameterType.LongText, false, 2000, Template: true),
            new("ownerUserId", "Sorumlu", ParameterType.Member, false, 36),
            new("dueInDays", "Kaç gün içinde", ParameterType.Number, false, 3, Default: "1", Min: 0, Max: 365),
        ], RequiresField: "clientId"),
        new(WebhookAction, "Webhook gönder", "Başka bir sisteme (ör. Zapier, Make, kendi yazılımınız) olay verisini JSON olarak HTTPS ile gönderir. İstekler akışa özel gizli anahtarla imzalanır.",
        [
            new("url", "Adres (https://…)", ParameterType.Text, true, 500),
            new("message", "Ek mesaj", ParameterType.LongText, false, 2000, Template: true),
        ]),
        new(WaitAction, "Bekle", "Akışı belirtilen süre kadar bekletir; sonraki adımlar süre dolunca çalışır. Fatura gibi kayıtların durumu beklemeden sonra güncel haliyle okunur.",
        [
            new("amount", "Süre", ParameterType.Number, true, 3, Default: "1", Min: 1, Max: 999),
            new("unit", "Birim", ParameterType.Choice, true, 10, Options: WaitUnits, Default: "Days"),
        ], Control: true),
        new(ApprovalAction, "Onay iste", "Akışı bir kişinin onayına kadar durdurur. Onaylanırsa devam eder; reddedilir ya da süresi dolarsa akış durur.",
        [
            new("approver", "Onaylayacak", ParameterType.Choice, true, 10, Options: Approvers, Default: "Admins"),
            new("approverUserId", "Üye", ParameterType.Member, false, 36, RequiredWhen: "approver=Member"),
            new("title", "Ne onaylanacak?", ParameterType.Text, true, 200, Template: true),
            new("message", "Ayrıntı", ParameterType.LongText, false, 2000, Template: true),
            new("timeoutDays", "Kaç gün içinde karar verilmeli", ParameterType.Number, true, 2, Default: "3", Min: 1, Max: 30),
        ], Control: true),
        new(BranchAction, "Koşullu dal (Evet / Hayır)", "Bir soruya göre iki yoldan birini çalıştırır: koşullar sağlanırsa \"Evet\" adımları, sağlanmazsa \"Hayır\" adımları.",
            [], Control: true),
    ];

    public static readonly IReadOnlyList<WorkflowTemplate> Templates =
    [
        new("site-down-task", "Site çökünce görev aç ve haber ver",
            "Bir site erişilemez olduğunda sohbet kanalına bildirim gönderir ve acil bir görev açar.",
            new WorkflowDefinition(
                new TriggerDefinition(TriggerKind.Event, AutomationEventTypes.WebsiteDown, null),
                null,
                [
                    Action(ChatAction, ("title", "🔴 {{websiteName}} erişilemiyor"), ("message", "Adres: {{url}}\nOlası neden: {{cause}}")),
                    Action(TaskAction, ("title", "{{websiteName}} erişilemiyor"), ("description", "Adres: {{url}}\nOlası neden: {{cause}}\nÖneri: {{recommendation}}"), ("priority", "Urgent"), ("dueInDays", "0")),
                ]), TemplateCategories.Sites),
        new("quote-accepted", "Teklif kabul edilince ekibi bilgilendir",
            "Kabul edilen teklifi yöneticilere e-postayla bildirir ve müşteri için başlangıç toplantısı takibi açar.",
            new WorkflowDefinition(
                new TriggerDefinition(TriggerKind.Event, AutomationEventTypes.QuoteAccepted, null),
                null,
                [
                    Action(EmailAction, ("recipients", "Admins"), ("subject", "Teklif kabul edildi: {{quoteNumber}}"), ("body", "{{clientName}} \"{{quoteTitle}}\" teklifini kabul etti.\nNet tutar: {{netTotal}} {{currency}}")),
                    Action(CrmAction, ("subject", "Başlangıç toplantısı: {{clientName}}"), ("body", "{{quoteNumber}} numaralı teklif kabul edildi; proje başlangıcını planlayın."), ("dueInDays", "2")),
                ]), TemplateCategories.Sales),
        new("lead-follow-up", "Yeni adaya takip görevi",
            "Yeni bir aday eklendiğinde ertesi gün için iletişim görevi açar.",
            new WorkflowDefinition(
                new TriggerDefinition(TriggerKind.Event, AutomationEventTypes.LeadCreated, null),
                null,
                [
                    Action(TaskAction, ("title", "{{leadName}} ile iletişime geç"), ("description", "Firma: {{company}}\nE-posta: {{email}}\nTelefon: {{phone}}\nKaynak: {{source}}"), ("priority", "High"), ("dueInDays", "1")),
                ]), TemplateCategories.Sales),
        new("weekly-reminder", "Haftalık ekip hatırlatması",
            "Her pazartesi 09:00'da tüm üyelere haftalık planlama e-postası gönderir.",
            new WorkflowDefinition(
                new TriggerDefinition(TriggerKind.Schedule, null, new ScheduleDefinition(ScheduleFrequency.Weekly, 9, 0, DayOfWeek.Monday, null)),
                null,
                [
                    Action(EmailAction, ("recipients", "AllMembers"), ("subject", "Haftalık planlama"), ("body", "Günaydın! Bu haftanın açık görevlerini ve takvimini gözden geçirmeyi unutmayın.\n({{runDate}})")),
                ]), TemplateCategories.Team),
        new("unpaid-invoice", "Ödenmeyen faturayı takip et",
            "Fatura kesildikten 3 gün sonra hâlâ ödenmediyse yöneticilere haber verir ve müşteri için tahsilat takibi açar.",
            new WorkflowDefinition(
                new TriggerDefinition(TriggerKind.Event, AutomationEventTypes.InvoiceIssued, null),
                null,
                [
                    Action(WaitAction, ("amount", "3"), ("unit", "Days")),
                    new ActionDefinition(
                        BranchAction,
                        new Dictionary<string, string?>(),
                        new ConditionGroup(ConditionMatch.Any,
                        [
                            new ConditionRule("paymentStatus", ConditionOperator.Equals, InvoicePaymentStatus.Unpaid),
                            new ConditionRule("paymentStatus", ConditionOperator.Equals, InvoicePaymentStatus.PartiallyPaid),
                        ]),
                        [
                            Action(EmailAction, ("recipients", "Admins"), ("subject", "Ödenmedi: {{invoiceNumber}}"), ("body", "{{clientName}} için kesilen {{invoiceNumber}} numaralı faturanın {{openAmount}} {{currency}} tutarı hâlâ açık.\nVade: {{dueDate}}")),
                            Action(CrmAction, ("subject", "Tahsilat: {{invoiceNumber}}"), ("body", "Kalan tutar: {{openAmount}} {{currency}}, vade {{dueDate}}."), ("dueInDays", "1")),
                        ],
                        []),
                ]), TemplateCategories.Finance),
        new("big-quote-approval", "Büyük teklifte yönetici onayı",
            "50.000'in üzerindeki kabul edilen tekliflerde yönetici onayı ister; onaylanınca proje başlangıç görevi açar.",
            new WorkflowDefinition(
                new TriggerDefinition(TriggerKind.Event, AutomationEventTypes.QuoteAccepted, null),
                new ConditionGroup(ConditionMatch.All, [new ConditionRule("netTotal", ConditionOperator.GreaterThan, "50000")]),
                [
                    Action(ApprovalAction, ("approver", "Admins"), ("title", "{{clientName}} projesi başlatılsın mı?"), ("message", "{{quoteNumber}} – {{quoteTitle}}\nNet tutar: {{netTotal}} {{currency}}"), ("timeoutDays", "3")),
                    Action(TaskAction, ("title", "{{clientName}} projesini başlat"), ("description", "{{quoteNumber}} kabul edildi, {{approvedBy}} onayladı.\n{{approvalComment}}"), ("priority", "High"), ("dueInDays", "2")),
                ]), TemplateCategories.Sales),
        new("site-recovered", "Site düzelince ekibe haber ver",
            "Erişilemeyen bir site yeniden yanıt verdiğinde sohbet kanalına ve yöneticilere kesinti süresini bildirir.",
            new WorkflowDefinition(
                new TriggerDefinition(TriggerKind.Event, AutomationEventTypes.WebsiteRecovered, null),
                null,
                [
                    Action(ChatAction, ("title", "🟢 {{websiteName}} yeniden erişilebilir"), ("message", "Kesinti süresi: {{downtimeMinutes}} dk\nNeden: {{cause}}")),
                    Action(EmailAction, ("recipients", "Admins"), ("subject", "Düzeldi: {{websiteName}}"), ("body", "{{url}} yeniden yanıt veriyor. Kesinti {{downtimeMinutes}} dakika sürdü.")),
                ]), TemplateCategories.Sites),
        new("urgent-task-done", "Acil görev bitince yöneticilere haber ver",
            "Önceliği \"Acil\" olan bir görev tamamlandığında yöneticilere e-posta gönderir.",
            new WorkflowDefinition(
                new TriggerDefinition(TriggerKind.Event, AutomationEventTypes.TaskCompleted, null),
                new ConditionGroup(ConditionMatch.All, [new ConditionRule("priority", ConditionOperator.Equals, "Urgent")]),
                [
                    Action(EmailAction, ("recipients", "Admins"), ("subject", "Acil iş tamamlandı: {{taskTitle}}"), ("body", "{{assigneeName}} \"{{taskTitle}}\" görevini tamamladı.\nProje: {{projectName}}")),
                ]), TemplateCategories.Team),
    ];

    public static CatalogResponse Response { get; } = new(Events, CommonFields, Operators, Actions, Templates);

    public static EventTriggerInfo? FindEvent(string? type) => Events.FirstOrDefault(e => e.Type == type);

    public static ActionInfo? FindAction(string? type) => Actions.FirstOrDefault(a => a.Type == type);

    /// <summary>Fields of a trigger including the common ones (hidden ids included).</summary>
    public static IReadOnlyList<TriggerField> FieldsFor(TriggerDefinition trigger, TenantCatalog? tenant = null) => trigger.Kind switch
    {
        TriggerKind.Event when FindEvent(trigger.EventType) is { } info => [.. info.Fields, .. (tenant ?? TenantCatalog.Empty).ExtraFor(trigger), .. CommonFields],
        TriggerKind.Webhook when trigger.WebhookFields is { Count: > 0 } custom =>
        [
            .. custom.Where(f => f is not null && CommonFields.All(c => c.Key != f.Key))
                .Select(f => new TriggerField(f.Key, f.Label, f.Type == FieldType.Number ? FieldType.Number : FieldType.Text, Sample: f.Type == FieldType.Number ? "100" : "örnek")),
            .. CommonFields,
        ],
        _ => CommonFields,
    };

    public static string TriggerLabel(TriggerDefinition trigger) => trigger.Kind switch
    {
        TriggerKind.Event => FindEvent(trigger.EventType)?.Label ?? trigger.EventType ?? "Olay",
        TriggerKind.Schedule => "Zamanlanmış çalışma",
        TriggerKind.Webhook => "Webhook çağrısı",
        _ => "Elle çalıştırma",
    };

    /// <summary>Every step of the definition, branch paths included (depth-first, in execution order).</summary>
    public static IEnumerable<ActionDefinition> Flatten(IReadOnlyList<ActionDefinition>? actions)
    {
        foreach (var action in actions ?? [])
        {
            if (action is null)
            {
                continue;
            }

            yield return action;
            foreach (var inner in Flatten(action.Then).Concat(Flatten(action.Else)))
            {
                yield return inner;
            }
        }
    }

    /// <summary>Wait length of a "flow.wait" step, or null when its settings are invalid.</summary>
    public static TimeSpan? WaitDuration(IReadOnlyDictionary<string, string?>? parameters)
    {
        if (parameters is null
            || !int.TryParse(parameters.GetValueOrDefault("amount"), System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var amount)
            || amount < 1)
        {
            return null;
        }

        return parameters.GetValueOrDefault("unit") switch
        {
            "Minutes" => TimeSpan.FromMinutes(amount),
            "Hours" => TimeSpan.FromHours(amount),
            "Days" => TimeSpan.FromDays(amount),
            _ => null,
        };
    }

    public static string DescribeDuration(TimeSpan duration)
    {
        var minutes = Math.Max(1, (long)duration.TotalMinutes);
        return minutes % 1440 == 0 ? Invariant(minutes / 1440) + " gün"
            : minutes % 60 == 0 ? Invariant(minutes / 60) + " saat"
            : Invariant(minutes) + " dakika";

        static string Invariant(long value) => value.ToString(System.Globalization.CultureInfo.InvariantCulture);
    }

    private static ActionDefinition Action(string type, params (string Key, string Value)[] parameters) =>
        new(type, parameters.ToDictionary(p => p.Key, p => (string?)p.Value));
}
