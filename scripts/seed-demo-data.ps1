<#
.SYNOPSIS
  Loads realistic demo data (clients, catalog, CRM, quotes, invoices, payments, expenses, accounts, subscriptions)
  into the LOCAL demo agency through the public API, so every business rule (numbering, VAT, allocations) applies.
.DESCRIPTION
  Development only. Credentials come from .local/dev-users.md (local demo account, never committed) unless given.
  Idempotent: stops if the demo client "Lale Kozmetik A.Ş." already exists (use -Force to add another set).
  Dates are relative to today (Turkey time), so overdue invoices, aging and reminders always look realistic.
  No e-mails are sent: quotes are only marked as sent and the automation is not triggered.
.EXAMPLE
  ./scripts/seed-demo-data.ps1 -BaseUrl https://localhost:7014
#>
param(
    [string]$BaseUrl = 'https://localhost:7014',
    [string]$CredentialsFile = (Join-Path (Split-Path -Parent $PSScriptRoot) '.local/dev-users.md'),
    [string]$Email,
    [string]$Password,
    [switch]$Force
)

$ErrorActionPreference = 'Stop'
if ($BaseUrl -notmatch '^https?://(localhost|127\.0\.0\.1)(:\d+)?$') {
    throw 'This script only talks to a local development API (localhost).'
}

# ---- Credentials (local demo account) ------------------------------------------------------------
if (-not $Email -or -not $Password) {
    if (-not (Test-Path $CredentialsFile)) { throw "Credentials file not found: $CredentialsFile" }
    $text = Get-Content $CredentialsFile -Raw -Encoding UTF8
    if (-not $Email) { $Email = ([regex]::Match($text, '\|\s*Email\s*\|\s*([^|\s]+)\s*\|')).Groups[1].Value }
    if (-not $Password) { $Password = ([regex]::Match($text, '\|\s*Parola\s*\|\s*([^|\s]+)\s*\|')).Groups[1].Value }
}
if ($Email -notlike '*.test') { throw 'Refusing to seed a non-test account (e-mail must end with .test).' }

[Net.ServicePointManager]::SecurityProtocol = [Net.SecurityProtocolType]::Tls12
$script:Token = $null

function Invoke-Api {
    param([string]$Method, [string]$Path, $Body = $null)
    $headers = @{}
    if ($script:Token) { $headers['Authorization'] = "Bearer $($script:Token)" }
    $params = @{ Method = $Method; Uri = "$BaseUrl$Path"; Headers = $headers; ContentType = 'application/json; charset=utf-8' }
    if ($null -ne $Body) { $params['Body'] = [Text.Encoding]::UTF8.GetBytes((ConvertTo-Json -InputObject $Body -Depth 10 -Compress)) }
    try {
        return Invoke-RestMethod @params
    }
    catch {
        $detail = $_.ErrorDetails.Message
        throw "$Method $Path failed: $($_.Exception.Message) $detail"
    }
}

function D([int]$days) { return [DateTime]::UtcNow.AddHours(3).Date.AddDays($days).ToString('yyyy-MM-dd') }
function M([int]$months, [int]$day = 1) {
    $t = [DateTime]::UtcNow.AddHours(3).Date
    return (New-Object DateTime($t.Year, $t.Month, $day)).AddMonths($months).ToString('yyyy-MM-dd')
}
function Line($description, $quantity, $unit, $price, $vat = 20, $discount = $null, $productId = $null) {
    return @{ productId = $productId; description = $description; quantity = $quantity; unit = $unit; unitPrice = $price; discountPercent = $discount; vatRate = $vat }
}

# ---- Login ----------------------------------------------------------------------------------------
$login = Invoke-Api POST '/api/v1/auth/login' @{ email = $Email; password = $Password; agencyId = $null }
if (-not $login.accessToken) { throw 'Login did not return a token (MFA enabled on the demo account?).' }
$script:Token = $login.accessToken
Write-Host "Signed in as $Email (agency $($login.agencyId))"

# The first record created below is the client "Lale Kozmetik A.Ş."; if it exists, a previous run already started.
$existing = Invoke-Api GET '/api/v1/clients?search=Lale%20Kozmetik&pageSize=5'
$coreLoaded = -not $Force -and [bool]($existing.items | Where-Object { $_.name -eq 'Lale Kozmetik A.Ş.' })
if ($coreLoaded) {
    Write-Host 'Sales/finance demo data already loaded (client "Lale Kozmetik A.Ş." exists); only missing sections are added.'
}

# The block below (settings → subscriptions) runs once; it is intentionally not re-indented.
if (-not $coreLoaded) {

# ---- Settings -------------------------------------------------------------------------------------
$settings = Invoke-Api GET '/api/v1/finance/settings'
Invoke-Api PUT '/api/v1/finance/settings' @{
    invoicePrefix = $settings.invoicePrefix; returnPrefix = $settings.returnPrefix; receiptPrefix = $settings.receiptPrefix
    paymentTermDays = 15; rateKind = 'ForexSelling'
    invoiceNotes = "Ödemelerinizi aşağıdaki hesaba yapabilirsiniz:`nDemo Ajans · İş Bankası · TR12 0006 4000 0011 2345 6789 01 (demo)"
    clientRemindersEnabled = $false; teamDigestEnabled = $true
} | Out-Null

# ---- Clients + billing ----------------------------------------------------------------------------
$clientSpecs = @(
    @{ name = 'Lale Kozmetik A.Ş.'; contact = 'Selin Arslan'; email = 'selin@lale-kozmetik.test'; vkn = '6120345671'; office = 'Kozyatağı'; city = 'İstanbul'; address = 'Kozyatağı Mah. Değirmen Sk. 12' }
    @{ name = 'Mavi Lojistik Ltd. Şti.'; contact = 'Burak Demir'; email = 'burak@mavi-lojistik.test'; vkn = '6120345682'; office = 'Gebze'; city = 'Kocaeli'; address = 'OSB 3. Cadde No: 8' }
    @{ name = 'Atlas İnşaat A.Ş.'; contact = 'Kerem Yıldız'; email = 'kerem@atlas-insaat.test'; vkn = '6120345693'; office = 'Çankaya'; city = 'Ankara'; address = 'Kızılırmak Mah. 1443. Cad. 25' }
    @{ name = 'Defne Diş Kliniği'; contact = 'Dr. Defne Aydın'; email = 'defne@defne-klinik.test'; vkn = '12345678950'; office = 'Konak'; city = 'İzmir'; address = 'Alsancak Kıbrıs Şehitleri Cd. 40' }
    @{ name = 'Nova Yazılım Ltd. Şti.'; contact = 'Ece Kara'; email = 'ece@nova-yazilim.test'; vkn = '6120345704'; office = 'Nilüfer'; city = 'Bursa'; address = 'Odunluk Mah. Akademi Cd. 5' }
)
$clients = @{}
foreach ($c in $clientSpecs) {
    $created = Invoke-Api POST '/api/v1/clients' @{ name = $c.name; contactName = $c.contact; contactEmail = $c.email; notes = 'Demo veri' }
    $clients[$c.name] = $created.id
    Invoke-Api PUT "/api/v1/finance/clients/$($created.id)/billing" @{ legalName = $c.name; taxNumber = $c.vkn; taxOffice = $c.office; address = $c.address; city = $c.city; email = $c.email } | Out-Null
    Invoke-Api POST '/api/v1/crm/contacts' @{ clientId = $created.id; fullName = $c.contact; title = 'Yetkili'; email = $c.email; phone = '+90 555 000 00 00'; isPrimary = $true; notes = $null } | Out-Null
}
Write-Host "Clients: $($clients.Count)"

# ---- Catalog --------------------------------------------------------------------------------------
$productSpecs = @(
    @{ name = 'Kurumsal web sitesi'; code = 'WEB-KUR'; unit = 'Project'; price = 45000; rec = 'None' }
    @{ name = 'E-ticaret sitesi'; code = 'WEB-ETC'; unit = 'Project'; price = 90000; rec = 'None' }
    @{ name = 'Logo ve kurumsal kimlik'; code = 'TAS-KIM'; unit = 'Project'; price = 18000; rec = 'None' }
    @{ name = 'Danışmanlık (saat)'; code = 'DAN-SAAT'; unit = 'Hour'; price = 1500; rec = 'None' }
    @{ name = 'Google Ads kurulumu'; code = 'REK-KUR'; unit = 'Package'; price = 5000; rec = 'None' }
    @{ name = 'Web sitesi bakımı (aylık)'; code = 'BKM-AY'; unit = 'Month'; price = 2500; rec = 'Monthly' }
    @{ name = 'SEO danışmanlığı (aylık)'; code = 'SEO-AY'; unit = 'Month'; price = 7500; rec = 'Monthly' }
    @{ name = 'Sosyal medya yönetimi (aylık)'; code = 'SMM-AY'; unit = 'Month'; price = 12000; rec = 'Monthly' }
    @{ name = 'Hosting paketi (yıllık)'; code = 'HST-YIL'; unit = 'Year'; price = 6000; rec = 'Yearly' }
    @{ name = 'Alan adı .com.tr (yıllık)'; code = 'DOM-YIL'; unit = 'Year'; price = 450; rec = 'Yearly' }
)
$products = @{}
foreach ($p in $productSpecs) {
    $created = Invoke-Api POST '/api/v1/sales/products' @{ name = $p.name; code = $p.code; description = $null; unit = $p.unit; unitPrice = $p.price; currency = 'TRY'; vatRate = 20; recurrence = $p.rec; isActive = $true }
    $products[$p.code] = $created
}
Write-Host "Products: $($products.Count)"

# ---- CRM: leads, opportunities, activities --------------------------------------------------------
$leads = @(
    @{ name = 'Murat Şahin'; company = 'Şahin Mobilya'; email = 'murat@sahin-mobilya.test'; source = 'Website'; status = 'New'; value = 60000 }
    @{ name = 'Aylin Çelik'; company = 'Çelik Otomotiv'; email = 'aylin@celik-oto.test'; source = 'Referral'; status = 'Contacted'; value = 85000 }
    @{ name = 'Hakan Öztürk'; company = 'Öztürk Gıda'; email = 'hakan@ozturk-gida.test'; source = 'SocialMedia'; status = 'Qualified'; value = 40000 }
    @{ name = 'Zeynep Koç'; company = 'Koç Butik'; email = 'zeynep@koc-butik.test'; source = 'Event'; status = 'New'; value = 25000 }
)
foreach ($l in $leads) {
    $lead = Invoke-Api POST '/api/v1/crm/leads' @{ name = $l.name; company = $l.company; email = $l.email; phone = $null; source = $l.source; status = $l.status; ownerUserId = $null; estimatedValue = $l.value; notes = 'Demo aday' }
    Invoke-Api POST '/api/v1/crm/activities' @{ type = 'Call'; subject = "İlk görüşme: $($l.company)"; body = $null; dueAtUtc = (Get-Date).ToUniversalTime().AddDays(2).ToString('o'); completed = $false; ownerUserId = $null; leadId = $lead.id; opportunityId = $null; clientId = $null; contactId = $null } | Out-Null
}
$opps = @(
    @{ client = 'Atlas İnşaat A.Ş.'; title = 'Kurumsal site yenileme'; amount = 55000; stage = 'Proposal' }
    @{ client = 'Nova Yazılım Ltd. Şti.'; title = 'SEO + içerik paketi'; amount = 90000; stage = 'Negotiation' }
    @{ client = 'Mavi Lojistik Ltd. Şti.'; title = 'Müşteri portalı'; amount = 140000; stage = 'NeedsAnalysis' }
    @{ client = 'Defne Diş Kliniği'; title = 'Randevu sistemi entegrasyonu'; amount = 30000; stage = 'Discovery' }
)
$opportunities = @{}
foreach ($o in $opps) {
    $created = Invoke-Api POST '/api/v1/crm/opportunities' @{ clientId = $clients[$o.client]; title = $o.title; amount = $o.amount; currency = 'TRY'; ownerUserId = $null; expectedCloseDate = (D 30); notes = $null; probability = $null }
    if ($o.stage -ne 'Discovery') { Invoke-Api POST "/api/v1/crm/opportunities/$($created.id)/stage" @{ stage = $o.stage; lostReason = $null } | Out-Null }
    $opportunities[$o.title] = $created.id
    Invoke-Api POST '/api/v1/crm/activities' @{ type = 'Meeting'; subject = "Toplantı: $($o.title)"; body = 'İhtiyaçlar ve takvim konuşuldu.'; dueAtUtc = $null; completed = $true; ownerUserId = $null; leadId = $null; opportunityId = $created.id; clientId = $clients[$o.client]; contactId = $null } | Out-Null
}
Write-Host "CRM: $($leads.Count) leads, $($opps.Count) opportunities"

# ---- Quotes ---------------------------------------------------------------------------------------
function QuoteLine($code, $qty = 1, $discount = $null) {
    $p = $products[$code]
    return @{ productId = $p.id; description = $p.name; quantity = $qty; unit = $p.unit; unitPrice = $p.unitPrice; discountPercent = $discount; vatRate = 20; recurrence = $p.recurrence }
}
function New-Quote($client, $title, $lines, $opportunity = $null, $validDays = 30, $discount = $null) {
    return Invoke-Api POST '/api/v1/sales/quotes' @{ clientId = $clients[$client]; opportunityId = $opportunity; title = $title; recipientName = $null; recipientEmail = $null; currency = 'TRY'; issueDate = (D 0); validUntil = (D $validDays); discountPercent = $discount; notes = $null; terms = 'Ödeme: %50 peşin, %50 teslimde.'; lines = $lines }
}
$q1 = New-Quote 'Atlas İnşaat A.Ş.' 'Kurumsal web sitesi yenileme' @((QuoteLine 'WEB-KUR'), (QuoteLine 'BKM-AY'), (QuoteLine 'HST-YIL')) $opportunities['Kurumsal site yenileme'] 2
Invoke-Api POST "/api/v1/sales/quotes/$($q1.id)/send" @{ sendEmail = $false; to = $null; message = $null } | Out-Null   # expires in 2 days
$q2 = New-Quote 'Nova Yazılım Ltd. Şti.' 'SEO ve içerik paketi (6 ay)' @((QuoteLine 'SEO-AY' 1 10), (QuoteLine 'DAN-SAAT' 8)) $opportunities['SEO + içerik paketi'] 15
Invoke-Api POST "/api/v1/sales/quotes/$($q2.id)/send" @{ sendEmail = $false; to = $null; message = $null } | Out-Null
$q3 = New-Quote 'Lale Kozmetik A.Ş.' 'Sosyal medya + bakım' @((QuoteLine 'SMM-AY'), (QuoteLine 'BKM-AY'), (QuoteLine 'REK-KUR'))
Invoke-Api POST "/api/v1/sales/quotes/$($q3.id)/send" @{ sendEmail = $false; to = $null; message = $null } | Out-Null
Invoke-Api POST "/api/v1/sales/quotes/$($q3.id)/accept" @{ note = 'Telefonla onaylandı (demo).' } | Out-Null
New-Quote 'Mavi Lojistik Ltd. Şti.' 'Müşteri portalı – ön teklif' @((QuoteLine 'WEB-ETC'), (QuoteLine 'DAN-SAAT' 20)) $opportunities['Müşteri portalı'] | Out-Null
Write-Host 'Quotes: 4 (sent ×2, accepted ×1, draft ×1)'

# ---- Accounts -------------------------------------------------------------------------------------
$cash = Invoke-Api POST '/api/v1/finance/accounts' @{ name = 'Merkez Kasa'; type = 'Cash'; currency = 'TRY'; iban = $null; openingBalance = 15000; isActive = $true }
$bank = Invoke-Api POST '/api/v1/finance/accounts' @{ name = 'İş Bankası TL'; type = 'Bank'; currency = 'TRY'; iban = 'TR120006400000112345678901'; openingBalance = 650000; isActive = $true }
$usd = Invoke-Api POST '/api/v1/finance/accounts' @{ name = 'Garanti USD'; type = 'Bank'; currency = 'USD'; iban = 'TR330006200000098765432101'; openingBalance = 3000; isActive = $true }
$card = Invoke-Api POST '/api/v1/finance/accounts' @{ name = 'Şirket kredi kartı'; type = 'CreditCard'; currency = 'TRY'; iban = $null; openingBalance = 0; isActive = $true }
Write-Host 'Accounts: 4'

# ---- Sales invoices + collections -----------------------------------------------------------------
function Issue-Invoice($client, $issueDays, $dueDays, $lines, $notes = $null, $currency = 'TRY', $rate = $null, $discount = $null) {
    $draft = Invoke-Api POST '/api/v1/finance/invoices' @{ clientId = $clients[$client]; billing = $null; currency = $currency; exchangeRate = $rate; issueDate = (D $issueDays); dueDate = (D $dueDays); discountPercent = $discount; notes = $notes; lines = $lines }
    return Invoke-Api POST "/api/v1/finance/invoices/$($draft.id)/issue" @{}
}
function Collect($client, $account, $days, $amount, $allocations, $description) {
    return Invoke-Api POST '/api/v1/finance/payments' @{ kind = 'ClientCollection'; accountId = $account.id; targetAccountId = $null; clientId = $clients[$client]; supplierId = $null; date = (D $days); amount = $amount; exchangeRate = $null; description = $description; allocations = $allocations }
}

$i1 = Issue-Invoice 'Atlas İnşaat A.Ş.' -95 -80 @((Line 'Logo ve kurumsal kimlik' 1 'Project' 18000 20 $null $products['TAS-KIM'].id))
Collect 'Atlas İnşaat A.Ş.' $bank -78 $i1.grandTotal @(@{ documentId = $i1.id; amount = $i1.grandTotal }) 'Havale' | Out-Null

$i2 = Issue-Invoice 'Lale Kozmetik A.Ş.' -70 -55 @((Line 'E-ticaret sitesi – 1. hakediş' 1 'Project' 45000), (Line 'Google Ads kurulumu' 1 'Package' 5000))
Collect 'Lale Kozmetik A.Ş.' $bank -50 30000 @(@{ documentId = $i2.id; amount = 30000 }) 'Kısmi ödeme' | Out-Null   # partial, overdue rest

$i3 = Issue-Invoice 'Mavi Lojistik Ltd. Şti.' -60 -45 @((Line 'Danışmanlık (saat)' 12 'Hour' 1500 20 $null $products['DAN-SAAT'].id))   # overdue 45 days, unpaid

$i4 = Issue-Invoice 'Nova Yazılım Ltd. Şti.' -40 -25 @((Line 'SEO danışmanlığı – ekim' 1 'Month' 7500), (Line 'İçerik üretimi (8 makale)' 8 'Piece' 900))
Collect 'Nova Yazılım Ltd. Şti.' $bank -20 $i4.grandTotal @(@{ documentId = $i4.id; amount = $i4.grandTotal }) 'EFT' | Out-Null

$i5 = Issue-Invoice 'Defne Diş Kliniği' -20 -10 @((Line 'Kurumsal web sitesi' 1 'Project' 45000 20 10 $products['WEB-KUR'].id))   # overdue 10 days
$i6 = Issue-Invoice 'Atlas İnşaat A.Ş.' -12 3 @((Line 'Kurumsal site – tasarım hakedişi' 1 'Project' 25000))   # due in 3 days
$i7 = Issue-Invoice 'Lale Kozmetik A.Ş.' -5 10 @((Line 'Sosyal medya yönetimi – kasım' 1 'Month' 12000), (Line 'Web sitesi bakımı – kasım' 1 'Month' 2500))
Collect 'Lale Kozmetik A.Ş.' $cash -3 5000 @() 'Avans (nakit)' | Out-Null   # unallocated advance

$rates = Invoke-Api GET "/api/v1/finance/rates?date=$(D -15)"
$usdRate = ($rates | Where-Object { $_.currency -eq 'USD' } | Select-Object -First 1).suggested
if (-not $usdRate) { $usdRate = 34.25 }
$i8 = Issue-Invoice 'Nova Yazılım Ltd. Şti.' -15 0 @((Line 'Mobile app UI design (export)' 1 'Project' 2500 0)) 'İhracat – KDV istisnası (demo)' 'USD' $usdRate
Invoke-Api POST '/api/v1/finance/payments' @{ kind = 'ClientCollection'; accountId = $usd.id; targetAccountId = $null; clientId = $clients['Nova Yazılım Ltd. Şti.']; supplierId = $null; date = (D -2); amount = 2500; exchangeRate = $usdRate; description = 'SWIFT'; allocations = @(@{ documentId = $i8.id; amount = 2500 }) } | Out-Null

# A partial return on the logo invoice (one revision round credited).
$ret = Invoke-Api POST "/api/v1/finance/invoices/$($i1.id)/return" @{}
$retDraft = Invoke-Api PUT "/api/v1/finance/invoices/$($ret.id)" @{ clientId = $clients['Atlas İnşaat A.Ş.']; billing = $null; currency = 'TRY'; exchangeRate = $null; issueDate = (D -30); dueDate = (D -30); discountPercent = $null; notes = "İade – $($i1.number): revizyon turu iptal"; lines = @((Line 'Revizyon turu iadesi' 1 'Project' 3000)) }
Invoke-Api POST "/api/v1/finance/invoices/$($retDraft.id)/issue" @{} | Out-Null
Invoke-Api POST '/api/v1/finance/payments' @{ kind = 'ClientRefund'; accountId = $bank.id; targetAccountId = $null; clientId = $clients['Atlas İnşaat A.Ş.']; supplierId = $null; date = (D -28); amount = 3600; exchangeRate = $null; description = 'İade ödemesi'; allocations = @() } | Out-Null

# One draft waiting to be issued.
Invoke-Api POST '/api/v1/finance/invoices' @{ clientId = $clients['Mavi Lojistik Ltd. Şti.']; billing = $null; currency = 'TRY'; exchangeRate = $null; issueDate = (D 0); dueDate = $null; discountPercent = $null; notes = 'Kontrol edilip kesilecek (demo)'; lines = @((Line 'Müşteri portalı – analiz' 1 'Project' 15000)) } | Out-Null
Write-Host 'Invoices: 8 issued + 1 return + 1 draft, collections and a refund'

# ---- Suppliers + expenses -------------------------------------------------------------------------
$categories = Invoke-Api GET '/api/v1/finance/expense-categories'
function Get-CategoryId($name) { return ($categories | Where-Object { $_.name -eq $name } | Select-Object -First 1).id }
function New-Supplier($name, $vkn, $office, $email) {
    return Invoke-Api POST '/api/v1/finance/suppliers' @{ name = $name; taxNumber = $vkn; taxOffice = $office; email = $email; phone = $null; address = $null; notes = 'Demo tedarikçi'; isActive = $true }
}
$sServer = New-Supplier 'Bulut Sunucu A.Ş.' '7340012345' 'Maslak' 'fatura@bulut-sunucu.test'
$sRent = New-Supplier 'Plaza Yönetim Ltd. Şti.' '7340012356' 'Beşiktaş' 'muhasebe@plaza-yonetim.test'
$sSoft = New-Supplier 'Yazılım Lisans A.Ş.' '7340012367' 'Kadıköy' 'satis@yazilim-lisans.test'
$sAds = New-Supplier 'Reklam Medya A.Ş.' '7340012378' 'Şişli' 'fatura@reklam-medya.test'
$sAcc = New-Supplier 'Güven Mali Müşavirlik' '7340012389' 'Üsküdar' 'ofis@guven-smmm.test'

function Expense($category, $supplier, $description, $doc, $days, $dueDays, $net, $vat, $payFrom) {
    return Invoke-Api POST '/api/v1/finance/expenses' @{ categoryId = (Get-CategoryId $category); supplierId = $supplier; description = $description; documentNumber = $doc; expenseDate = (D $days); dueDate = $(if ($null -ne $dueDays) { D $dueDays } else { $null }); currency = 'TRY'; exchangeRate = $null; netAmount = $net; vatRate = $vat; payFromAccountId = $payFrom; paidOn = $null }
}
foreach ($m in 2, 1, 0) {
    $day = -30 * $m - 10
    Expense 'Kira' $sRent.id "Ofis kirası ($m ay önce)" "KRA2026$('{0:D3}' -f (10 + $m))" $day $day 35000 20 $bank.id | Out-Null
    Expense 'Sunucu ve hosting' $sServer.id "Bulut sunucu ($m ay önce)" "BLT2026$('{0:D3}' -f (20 + $m))" ($day + 5) ($day + 5) 4200 20 $card.id | Out-Null
}
Expense 'Yazılım ve abonelik' $sSoft.id 'Tasarım yazılımı lisansları (yıllık)' 'YZL2026000451' -45 -45 28000 20 $bank.id | Out-Null
Expense 'Reklam' $sAds.id 'Google Ads bütçesi – ekim' 'RKL2026000932' -35 -20 15000 20 $null | Out-Null   # unpaid, overdue
Expense 'Personel' $null 'Personel maaşları – ekim' $null -25 -25 180000 0 $bank.id | Out-Null
Expense 'Vergi ve SGK' $null 'SGK primleri – ekim' $null -22 -22 42000 0 $bank.id | Out-Null
Expense 'Ofis giderleri' $null 'Kırtasiye ve mutfak' 'FIS-8841' -8 $null 1850 20 $cash.id | Out-Null
$accFee = Expense 'Diğer' $sAcc.id 'Mali müşavirlik ücreti – kasım' 'SMM2026000118' -6 14 6000 20 $null   # due later
Invoke-Api POST '/api/v1/finance/payments' @{ kind = 'SupplierPayment'; accountId = $bank.id; targetAccountId = $null; clientId = $null; supplierId = $sAcc.id; date = (D -1); amount = 3000; exchangeRate = $null; description = 'Kısmi ödeme'; allocations = @(@{ documentId = $accFee.id; amount = 3000 }) } | Out-Null
Invoke-Api POST '/api/v1/finance/payments' @{ kind = 'Transfer'; accountId = $bank.id; targetAccountId = $cash.id; clientId = $null; supplierId = $null; date = (D -7); amount = 10000; exchangeRate = $null; description = 'Kasaya para çekildi'; allocations = @() } | Out-Null
Write-Host 'Suppliers: 5, expenses: 13, supplier payments and a transfer'

# ---- Subscriptions --------------------------------------------------------------------------------
$fromQuote = Invoke-Api POST "/api/v1/finance/subscriptions/from-quote/$($q3.id)" @{ startDate = (M 1); autoIssue = $false }
$hosting = Invoke-Api POST '/api/v1/finance/subscriptions' @{ clientId = $clients['Atlas İnşaat A.Ş.']; title = 'Hosting + alan adı'; period = 'Yearly'; currency = 'TRY'; startDate = (M 1 1); endDate = $null; discountPercent = $null; autoIssue = $true; notes = $null; lines = @((Line 'Hosting paketi (yıllık)' 1 'Year' 6000), (Line 'Alan adı .com.tr (yıllık)' 1 'Year' 450)) }
$seo = Invoke-Api POST '/api/v1/finance/subscriptions' @{ clientId = $clients['Nova Yazılım Ltd. Şti.']; title = 'SEO danışmanlığı'; period = 'Monthly'; currency = 'TRY'; startDate = (M -2 1); endDate = (D 25); discountPercent = 10; autoIssue = $false; notes = '6 aylık sözleşme'; lines = @((Line 'SEO danışmanlığı (aylık)' 1 'Month' 7500)) }
# Bill the SEO periods that already started (drafts, as the daily run would).
for ($k = 0; $k -lt 3; $k++) {
    try { Invoke-Api POST "/api/v1/finance/subscriptions/$($seo.id)/invoice-now" @{} | Out-Null } catch { break }
}
Write-Host "Subscriptions: $(@($fromQuote).Count + 2)"
}   # end of the one-time sales/finance block

# ---- Projects, websites, tasks and CRM follow-ups -------------------------------------------------
# Separate marker so this part can be added to an agency that already has the sales/finance data.
# Each project/website is looked up by name first, so an interrupted run can simply be repeated.

# PS 5.1: Invoke-RestMethod emits a JSON array as ONE object; unroll it before indexing.
function Get-List($path) { return @((Invoke-Api GET $path) | ForEach-Object { $_ }) }

function Get-ClientId($name) {
    $r = Invoke-Api GET "/api/v1/clients?search=$([uri]::EscapeDataString($name))&pageSize=5"
    $match = $r.items | Where-Object { $_.name -eq $name } | Select-Object -First 1
    if (-not $match) { throw "Demo client not found: $name" }
    return $match.id
}
$clientIds = @{}
foreach ($n in 'Lale Kozmetik A.Ş.', 'Mavi Lojistik Ltd. Şti.', 'Atlas İnşaat A.Ş.', 'Defne Diş Kliniği', 'Nova Yazılım Ltd. Şti.') { $clientIds[$n] = Get-ClientId $n }

$projectSpecs = @(
    @{ client = 'Lale Kozmetik A.Ş.'; name = 'Lale Kozmetik – E-ticaret sitesi'; description = 'Shopify yerine özel e-ticaret altyapısı, ödeme ve kargo entegrasyonu.'; status = 'Active'; site = 'https://example.org'; siteName = 'Lale Kozmetik Mağaza (demo)' }
    @{ client = 'Atlas İnşaat A.Ş.'; name = 'Atlas İnşaat – Kurumsal site yenileme'; description = 'Proje portföyü, kariyer ve iletişim sayfaları.'; status = 'Active'; site = 'https://example.net'; siteName = 'Atlas İnşaat (demo)' }
    @{ client = 'Nova Yazılım Ltd. Şti.'; name = 'Nova Yazılım – SEO ve içerik'; description = '6 aylık SEO danışmanlığı ve blog içerikleri.'; status = 'Active'; site = 'https://www.example.org'; siteName = 'Nova Yazılım Blog (demo)' }
    @{ client = 'Mavi Lojistik Ltd. Şti.'; name = 'Mavi Lojistik – Müşteri portalı'; description = 'Gönderi takibi ve fatura görüntüleme portalı (analiz aşamasında).'; status = 'Active'; site = $null; siteName = $null }
    @{ client = 'Defne Diş Kliniği'; name = 'Defne Klinik – Web sitesi'; description = 'Teslim edildi; bakım sözleşmesi bekleniyor.'; status = 'Completed'; site = 'https://www.example.net'; siteName = 'Defne Diş Kliniği (demo)' }
)
$projectIds = @{}
$websiteIds = @{}
foreach ($p in $projectSpecs) {
    $clientId = $clientIds[$p.client]
    $project = (Invoke-Api GET "/api/v1/projects?clientId=$clientId&pageSize=50").items | Where-Object { $_.name -eq $p.name } | Select-Object -First 1
    if (-not $project) {
        $project = Invoke-Api POST '/api/v1/projects' @{ clientId = $clientId; name = $p.name; description = $p.description }
        if ($p.status -ne 'Active') {
            Invoke-Api PUT "/api/v1/projects/$($project.id)" @{ name = $p.name; description = $p.description; status = $p.status } | Out-Null
        }
    }
    $projectIds[$p.client] = $project.id
    if ($p.site) {
        # IANA reserved example domains: monitoring them is harmless and returns real results.
        # The Worker picks new sites up on its next monitoring/crawl schedule.
        $site = (Invoke-Api GET "/api/v1/websites?projectId=$($project.id)&pageSize=50").items | Select-Object -First 1
        if (-not $site) {
            try { $site = Invoke-Api POST '/api/v1/websites' @{ projectId = $project.id; url = $p.site; name = $p.siteName } }
            catch { Write-Warning "Website $($p.site) skipped: $_" }
        }
        if ($site) { $websiteIds[$p.client] = $site.id }
    }
}
Write-Host "Projects: $($projectIds.Count), websites: $($websiteIds.Count)"

# Tasks and CRM follow-ups run once (marker: the first task title).
$taskMarker = 'Ödeme altyapısı entegrasyonu'
$existingTasks = Invoke-Api GET "/api/v1/tasks?search=$([uri]::EscapeDataString($taskMarker))&includeClosed=true&pageSize=5"
if (-not $Force -and ($existingTasks.items | Where-Object { $_.title -eq $taskMarker })) {
    Write-Host 'Task and CRM follow-up demo data already loaded.'
    Write-Host 'Demo data loaded.'
    return
}

$assignees = Get-List '/api/v1/tasks/assignees'
function Get-Assignee([int]$i) { if ($assignees.Count -eq 0) { return $null }; return [string]$assignees[$i % $assignees.Count].userId }
function New-Task($title, $description, $type, $status, $priority, $dueDays, $client, $hours, $cost, [int]$who) {
    return Invoke-Api POST '/api/v1/tasks' @{
        title = $title; description = $description; type = $type; status = $status; priority = $priority
        assigneeUserId = (Get-Assignee $who); dueDate = $(if ($null -ne $dueDays) { D $dueDays } else { $null })
        projectId = $projectIds[$client]; websiteId = $websiteIds[$client]; estimatedHours = $hours; cost = $cost
    }
}
$t1 = New-Task $taskMarker 'Sanal POS test ortamı ile 3D Secure akışı.' 'Task' 'InProgress' 'High' 5 'Lale Kozmetik A.Ş.' 16 $null 0
New-Task 'Ürün listeleme sayfası filtreleri' $null 'Task' 'Todo' 'Medium' 12 'Lale Kozmetik A.Ş.' 8 $null 1 | Out-Null
New-Task 'Sepette kupon kodu hatası' 'Kupon iki kez uygulanıyor.' 'Bug' 'Review' 'Urgent' -1 'Lale Kozmetik A.Ş.' 3 $null 0 | Out-Null
New-Task 'Ana sayfa tasarım revizyonu' 'Müşteri geri bildirimine göre hero alanı.' 'Improvement' 'Todo' 'Medium' 7 'Atlas İnşaat A.Ş.' 6 $null 1 | Out-Null
$t2 = New-Task 'Proje portföyü içerik girişi' $null 'Task' 'InProgress' 'Low' -3 'Atlas İnşaat A.Ş.' 10 $null 0
New-Task 'Kasım ayı blog yazıları (4 adet)' 'Anahtar kelime listesi ekte.' 'Task' 'InProgress' 'Medium' 9 'Nova Yazılım Ltd. Şti.' 12 3600 1 | Out-Null
New-Task 'Meta açıklamalarının yenilenmesi' $null 'Improvement' 'Done' 'Medium' -6 'Nova Yazılım Ltd. Şti.' 4 $null 0 | Out-Null
New-Task 'Portal ihtiyaç analizi toplantısı' $null 'Task' 'Todo' 'High' 2 'Mavi Lojistik Ltd. Şti.' 2 $null 0 | Out-Null
New-Task 'SSL sertifikası yenileme kontrolü' 'Yıllık bakım kapsamında.' 'Maintenance' 'Todo' 'Medium' 20 'Defne Diş Kliniği' 1 500 1 | Out-Null
New-Task 'Randevu formu spam koruması' $null 'Bug' 'Done' 'High' -10 'Defne Diş Kliniği' 2 $null 0 | Out-Null
foreach ($t in $t1, $t2) {
    Invoke-Api POST "/api/v1/tasks/$($t.id)/time" @{ hours = 3.5; note = 'Geliştirme (demo)' } | Out-Null
    Invoke-Api POST "/api/v1/tasks/$($t.id)/comments" @{ text = 'Müşteriyle ara durum paylaşıldı.' } | Out-Null
}
Write-Host 'Tasks: 10 (with time logs and comments)'

# CRM follow-ups so every client card has history and planned work.
function New-Activity($type, $subject, $client, $dueDays, $completed) {
    $due = $(if ($null -ne $dueDays) { (Get-Date).ToUniversalTime().AddDays($dueDays).ToString('o') } else { $null })
    Invoke-Api POST '/api/v1/crm/activities' @{ type = $type; subject = $subject; body = $null; dueAtUtc = $due; completed = $completed; ownerUserId = $null; leadId = $null; opportunityId = $null; clientId = $clientIds[$client]; contactId = $null } | Out-Null
}
New-Activity 'Meeting' 'Aylık sosyal medya raporu sunumu' 'Lale Kozmetik A.Ş.' 4 $false
New-Activity 'Call' 'Kampanya takvimi görüşmesi' 'Lale Kozmetik A.Ş.' $null $true
New-Activity 'Email' 'Geciken fatura hatırlatması' 'Mavi Lojistik Ltd. Şti.' -2 $false
New-Activity 'Call' 'Tasarım onayı' 'Atlas İnşaat A.Ş.' 1 $false
New-Activity 'Note' 'Klinik yeni şube açıyor, ikinci site fırsatı' 'Defne Diş Kliniği' $null $true
New-Activity 'Meeting' 'SEO çeyrek değerlendirmesi' 'Nova Yazılım Ltd. Şti.' 10 $false
$won = Invoke-Api POST '/api/v1/crm/opportunities' @{ clientId = $clientIds['Lale Kozmetik A.Ş.']; title = 'Sosyal medya + bakım yıllık'; amount = 172800; currency = 'TRY'; ownerUserId = $null; expectedCloseDate = (D -10); notes = $null; probability = $null }
Invoke-Api POST "/api/v1/crm/opportunities/$($won.id)/stage" @{ stage = 'Won'; lostReason = $null } | Out-Null
Write-Host 'CRM: 6 client activities, 1 won opportunity'

Write-Host 'Demo data loaded.'
