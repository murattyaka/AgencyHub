import { Routes } from '@angular/router';
import { adminGuard, authGuard, guestGuard } from './core/auth/auth.guards';
import { pageTitle } from './core/brand';
import { PLANNED_ITEMS } from './layout/navigation';

/** Roadmap pages for planned modules ("Yakında"), generated from the navigation definition. */
const plannedRoutes: Routes = PLANNED_ITEMS.map((item) => ({
  path: item.path.slice(1),
  title: pageTitle(item.label),
  canActivate: item.adminOnly ? [adminGuard] : [],
  data: { module: item.planned, icon: item.icon },
  loadComponent: () => import('./features/coming-soon/coming-soon.page').then((m) => m.ComingSoonPage),
}));

export const routes: Routes = [
  {
    path: 'login',
    canActivate: [guestGuard],
    title: pageTitle('Giriş'),
    loadComponent: () => import('./features/auth/login.page').then((m) => m.LoginPage),
  },
  {
    path: 'register',
    canActivate: [guestGuard],
    title: pageTitle('Ajans kaydı'),
    loadComponent: () => import('./features/auth/register.page').then((m) => m.RegisterPage),
  },
  {
    // Public: opened from the invitation e-mail (token in the URL fragment). Works signed in or out.
    path: 'accept-invite',
    title: pageTitle('Davet'),
    loadComponent: () => import('./features/auth/accept-invite.page').then((m) => m.AcceptInvitePage),
  },
  {
    // Public form (ADR-046): anyone with the link, signed in or not; outside the app shell.
    path: 'f/:token',
    title: pageTitle('Form'),
    loadComponent: () => import('./features/public-form/public-form.page').then((m) => m.PublicFormPage),
  },
  {
    path: '',
    canActivate: [authGuard],
    loadComponent: () => import('./layout/shell').then((m) => m.Shell),
    children: [
      {
        path: '',
        title: pageTitle('Genel Bakış'),
        loadComponent: () => import('./features/dashboard/dashboard.page').then((m) => m.DashboardPage),
      },
      {
        path: 'clients',
        title: pageTitle('Müşteriler'),
        loadComponent: () => import('./features/clients/clients.page').then((m) => m.ClientsPage),
      },
      {
        path: 'clients/:id',
        title: pageTitle('Müşteri Kartı'),
        loadComponent: () => import('./features/clients/client-detail.page').then((m) => m.ClientDetailPage),
      },
      {
        path: 'crm',
        title: pageTitle('CRM · Satış Hunisi'),
        loadComponent: () => import('./features/crm/pipeline.page').then((m) => m.PipelinePage),
      },
      {
        path: 'crm/leads',
        title: pageTitle('CRM · Adaylar'),
        loadComponent: () => import('./features/crm/leads.page').then((m) => m.LeadsPage),
      },
      {
        path: 'crm/activities',
        title: pageTitle('CRM · Aktiviteler'),
        loadComponent: () => import('./features/crm/activities.page').then((m) => m.ActivitiesPage),
      },
      {
        path: 'sales/quotes',
        title: pageTitle('Teklifler'),
        loadComponent: () => import('./features/sales/quotes.page').then((m) => m.QuotesPage),
      },
      {
        path: 'sales/quotes/new',
        title: pageTitle('Yeni teklif'),
        loadComponent: () => import('./features/sales/quote-editor.page').then((m) => m.QuoteEditorPage),
      },
      {
        path: 'sales/quotes/:id',
        title: pageTitle('Teklif'),
        loadComponent: () => import('./features/sales/quote-editor.page').then((m) => m.QuoteEditorPage),
      },
      {
        path: 'sales/products',
        title: pageTitle('Ürün ve Hizmetler'),
        loadComponent: () => import('./features/sales/products.page').then((m) => m.ProductsPage),
      },
      {
        path: 'finance',
        title: pageTitle('Finans'),
        loadComponent: () => import('./features/finance/finance-overview.page').then((m) => m.FinanceOverviewPage),
      },
      {
        path: 'finance/invoices',
        title: pageTitle('Faturalar'),
        loadComponent: () => import('./features/finance/invoices.page').then((m) => m.InvoicesPage),
      },
      {
        path: 'finance/invoices/new',
        title: pageTitle('Yeni fatura'),
        loadComponent: () => import('./features/finance/invoice-editor.page').then((m) => m.InvoiceEditorPage),
      },
      {
        path: 'finance/invoices/:id',
        title: pageTitle('Fatura'),
        loadComponent: () => import('./features/finance/invoice-editor.page').then((m) => m.InvoiceEditorPage),
      },
      {
        path: 'finance/payments',
        title: pageTitle('Tahsilat ve ödemeler'),
        loadComponent: () => import('./features/finance/payments.page').then((m) => m.PaymentsPage),
      },
      {
        path: 'finance/payments/:id',
        title: pageTitle('Makbuz'),
        loadComponent: () => import('./features/finance/payment-detail.page').then((m) => m.PaymentDetailPage),
      },
      {
        path: 'finance/expenses',
        title: pageTitle('Giderler'),
        loadComponent: () => import('./features/finance/expenses.page').then((m) => m.ExpensesPage),
      },
      {
        path: 'finance/balances',
        title: pageTitle('Cari hesaplar'),
        loadComponent: () => import('./features/finance/balances.page').then((m) => m.BalancesPage),
      },
      {
        path: 'finance/clients/:id',
        title: pageTitle('Cari ekstre'),
        data: { party: 'client' },
        loadComponent: () => import('./features/finance/statement.page').then((m) => m.StatementPage),
      },
      {
        path: 'finance/suppliers',
        title: pageTitle('Tedarikçiler'),
        loadComponent: () => import('./features/finance/suppliers.page').then((m) => m.SuppliersPage),
      },
      {
        path: 'finance/suppliers/:id',
        title: pageTitle('Tedarikçi ekstresi'),
        data: { party: 'supplier' },
        loadComponent: () => import('./features/finance/statement.page').then((m) => m.StatementPage),
      },
      {
        path: 'finance/subscriptions',
        title: pageTitle('Abonelikler'),
        loadComponent: () => import('./features/finance/subscriptions.page').then((m) => m.SubscriptionsPage),
      },
      {
        path: 'finance/accounts',
        title: pageTitle('Kasa ve banka'),
        loadComponent: () => import('./features/finance/accounts.page').then((m) => m.AccountsPage),
      },
      {
        path: 'projects',
        title: pageTitle('Projeler'),
        loadComponent: () => import('./features/projects/projects.page').then((m) => m.ProjectsPage),
      },
      {
        path: 'websites',
        title: pageTitle('Web Sitelerim'),
        loadComponent: () => import('./features/websites/websites.page').then((m) => m.WebsitesPage),
      },
      {
        path: 'uptime',
        title: pageTitle('Uptime ve Bildirimler'),
        loadComponent: () => import('./features/uptime/uptime.page').then((m) => m.UptimePage),
      },
      {
        path: 'seo',
        title: pageTitle('SEO Analizleri'),
        data: { mode: 'seo' },
        loadComponent: () => import('./features/analysis/site-analysis.page').then((m) => m.SiteAnalysisPage),
      },
      {
        path: 'content',
        title: pageTitle('İçerik Analizi'),
        data: { mode: 'content' },
        loadComponent: () => import('./features/analysis/site-analysis.page').then((m) => m.SiteAnalysisPage),
      },
      {
        path: 'performance',
        title: pageTitle('Performans'),
        loadComponent: () => import('./features/analysis/performance.page').then((m) => m.PerformancePage),
      },
      {
        path: 'actions',
        title: pageTitle('Aksiyon Merkezi'),
        loadComponent: () => import('./features/actions/actions.page').then((m) => m.ActionsPage),
      },
      {
        path: 'agency',
        canActivate: [adminGuard],
        title: pageTitle('Ajans Ayarları'),
        loadComponent: () => import('./features/agency/agency-settings.page').then((m) => m.AgencySettingsPage),
      },
      {
        path: 'users',
        canActivate: [adminGuard],
        title: pageTitle('Kullanıcılar ve Yetkiler'),
        loadComponent: () => import('./features/users/users.page').then((m) => m.UsersPage),
      },
      {
        path: 'security',
        title: pageTitle('Güvenlik Merkezi'),
        loadComponent: () => import('./features/security/security.page').then((m) => m.SecurityPage),
      },
      {
        path: 'automation',
        canActivate: [adminGuard],
        title: pageTitle('Akış Stüdyosu'),
        loadComponent: () => import('./features/automation/automation.page').then((m) => m.AutomationPage),
      },
      {
        path: 'automation/:id',
        canActivate: [adminGuard],
        title: pageTitle('Akış'),
        loadComponent: () => import('./features/automation/workflow-editor.page').then((m) => m.WorkflowEditorPage),
      },
      {
        path: 'settings',
        canActivate: [adminGuard],
        title: pageTitle('Ayarlar'),
        loadComponent: () => import('./features/settings/settings.page').then((m) => m.SettingsPage),
      },
      {
        path: 'custom-fields',
        canActivate: [adminGuard],
        title: pageTitle('Özel Alanlar'),
        loadComponent: () => import('./features/customization/custom-fields.page').then((m) => m.CustomFieldsPage),
      },
      {
        path: 'forms',
        canActivate: [adminGuard],
        title: pageTitle('Formlar'),
        loadComponent: () => import('./features/customization/forms.page').then((m) => m.FormsPage),
      },
      {
        path: 'forms/:id',
        canActivate: [adminGuard],
        title: pageTitle('Form'),
        loadComponent: () => import('./features/customization/form-editor.page').then((m) => m.FormEditorPage),
      },
      {
        path: 'approvals',
        title: pageTitle('Onaylarım'),
        loadComponent: () => import('./features/automation/approvals.page').then((m) => m.ApprovalsPage),
      },
      {
        path: 'integrations',
        canActivate: [adminGuard],
        title: pageTitle('Entegrasyonlar'),
        loadComponent: () => import('./features/integrations/integrations.page').then((m) => m.IntegrationsPage),
      },
      {
        path: 'reports',
        title: pageTitle('Raporlar'),
        loadComponent: () => import('./features/reports/reports.page').then((m) => m.ReportsPage),
      },
      {
        path: 'ai',
        title: pageTitle('Yapay Zekâ Danışmanı'),
        loadComponent: () => import('./features/ai/ai.page').then((m) => m.AiPage),
      },
      {
        path: 'traffic',
        title: pageTitle('Trafik ve Isı Haritaları'),
        loadComponent: () => import('./features/traffic/traffic.page').then((m) => m.TrafficPage),
      },
      {
        path: 'tasks',
        title: pageTitle('Görevler'),
        loadComponent: () => import('./features/tasks/tasks.page').then((m) => m.TasksPage),
      },
      {
        path: 'account',
        title: pageTitle('Hesabım'),
        loadComponent: () => import('./features/account/account.page').then((m) => m.AccountPage),
      },
      ...plannedRoutes,
    ],
  },
  { path: '**', redirectTo: '' },
];
