import { IconName } from '../shared/icon';

/** A product module that is planned but not built yet ("Yakında" page). Content follows PROJECT_ROADMAP.md. */
export interface PlannedModule {
  title: string;
  release: string;
  summary: string;
  features: string[];
  note?: string;
}

export interface NavItem {
  label: string;
  path: string;
  icon: IconName;
  /** Only Owner/Admin see the item (the API enforces the same rule). */
  adminOnly?: boolean;
  /** Owner/Admin/Member only (viewers cannot read financial data; the API enforces the same rule). */
  editorOnly?: boolean;
  /** Active only on this exact path (a parent path whose children have their own items). */
  exact?: boolean;
  /** Set for modules that are not built yet; the route then shows the roadmap page. */
  planned?: PlannedModule;
}

export interface NavGroup {
  label: string | null;
  items: NavItem[];
}

export const NAVIGATION: NavGroup[] = [
  {
    label: null,
    items: [{ label: 'Genel Bakış', path: '/', icon: 'overview' }],
  },
  {
    label: 'Portföy',
    items: [
      { label: 'Müşteriler', path: '/clients', icon: 'clients' },
      { label: 'Projeler', path: '/projects', icon: 'projects' },
      { label: 'Web Sitelerim', path: '/websites', icon: 'globe' },
    ],
  },
  {
    label: 'Satış',
    items: [
      { label: 'CRM ve Satış Hunisi', path: '/crm', icon: 'funnel' },
      { label: 'Teklifler', path: '/sales/quotes', icon: 'quote' },
      { label: 'Ürün ve Hizmetler', path: '/sales/products', icon: 'box' },
    ],
  },
  {
    label: 'Finans',
    items: [
      { label: 'Finans Özeti', path: '/finance', icon: 'wallet', editorOnly: true, exact: true },
      { label: 'Faturalar', path: '/finance/invoices', icon: 'invoice', editorOnly: true },
      { label: 'Abonelikler', path: '/finance/subscriptions', icon: 'clock', editorOnly: true },
      { label: 'Giderler', path: '/finance/expenses', icon: 'receipt', editorOnly: true },
    ],
  },
  {
    label: 'Analiz',
    items: [
      { label: 'Uptime ve Bildirimler', path: '/uptime', icon: 'pulse' },
      { label: 'Güvenlik Merkezi', path: '/security', icon: 'shield' },
      { label: 'Performans', path: '/performance', icon: 'gauge' },
      { label: 'SEO Analizleri', path: '/seo', icon: 'seo' },
      { label: 'Trafik ve Isı Haritaları', path: '/traffic', icon: 'traffic' },
      { label: 'İçerik Analizi', path: '/content', icon: 'content' },
    ],
  },
  {
    label: 'Aksiyon',
    items: [
      { label: 'Aksiyon Merkezi', path: '/actions', icon: 'bolt' },
      { label: 'Yapay Zekâ Danışmanı', path: '/ai', icon: 'spark' },
      { label: 'Görevler', path: '/tasks', icon: 'tasks' },
      { label: 'Onaylarım', path: '/approvals', icon: 'check' },
      { label: 'Akış Stüdyosu', path: '/automation', icon: 'flow', adminOnly: true },
    ],
  },
  {
    label: 'Yönetim',
    items: [
      { label: 'Raporlar', path: '/reports', icon: 'report' },
      { label: 'Formlar', path: '/forms', icon: 'content', adminOnly: true },
      { label: 'Özel Alanlar', path: '/custom-fields', icon: 'box', adminOnly: true },
      { label: 'Entegrasyonlar', path: '/integrations', icon: 'plug', adminOnly: true },
      { label: 'Kullanıcılar ve Yetkiler', path: '/users', icon: 'users', adminOnly: true },
      { label: 'Ayarlar', path: '/settings', icon: 'settings', adminOnly: true },
    ],
  },
];

export const PLANNED_ITEMS: NavItem[] = NAVIGATION.flatMap((group) => group.items).filter((item) => item.planned);
