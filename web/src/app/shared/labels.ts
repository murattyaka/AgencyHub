import {
  ActionStatus,
  AgencyRole,
  CheckFailure,
  ClientStatus,
  CrawlStatus,
  FindingSeverity,
  ProjectStatus,
  SiteState,
  WebsiteStatus,
} from '../core/api/api-models';

export const siteStateLabels: Record<SiteState, string> = {
  Up: 'Çalışıyor',
  Down: 'Erişilemiyor',
  Unknown: 'Bekleniyor',
};

export const failureLabels: Record<CheckFailure, string> = {
  None: '—',
  DnsFailure: 'DNS hatası',
  BlockedAddress: 'Engellenen adres',
  ConnectionRefused: 'Bağlantı reddedildi',
  Unreachable: 'Ulaşılamıyor',
  Timeout: 'Zaman aşımı',
  TlsError: 'SSL/TLS hatası',
  TooManyRedirects: 'Yönlendirme döngüsü',
  RedirectBlocked: 'Engellenen yönlendirme',
  ProtocolError: 'Protokol hatası',
  HttpError: 'HTTP hatası',
};

export const severityLabels: Record<FindingSeverity, string> = {
  Critical: 'Kritik',
  High: 'Yüksek',
  Medium: 'Orta',
  Low: 'Düşük',
};

export const actionStatusLabels: Record<ActionStatus, string> = {
  Open: 'Açık',
  InProgress: 'Üzerinde çalışılıyor',
  Resolved: 'Çözüldü',
  Dismissed: 'Göz ardı edildi',
};

export const findingSourceLabels: Record<string, string> = {
  uptime: 'Uptime',
  ssl: 'SSL',
  'security-headers': 'Güvenlik başlıkları',
  seo: 'SEO',
  content: 'İçerik',
  performance: 'Performans',
  security: 'Güvenlik taraması',
  domain: 'Alan adı',
  email: 'E-posta güvenliği',
};

export const crawlStatusLabels: Record<CrawlStatus, string> = {
  Queued: 'Sırada',
  Running: 'Taranıyor',
  Completed: 'Tamamlandı',
  Failed: 'Başarısız',
};

export const roleLabels: Record<AgencyRole, string> = {
  Owner: 'Sahip',
  Admin: 'Yönetici',
  Member: 'Üye',
  Viewer: 'İzleyici',
};

export const clientStatusLabels: Record<ClientStatus, string> = {
  Active: 'Aktif',
  Archived: 'Arşivlendi',
};

export const projectStatusLabels: Record<ProjectStatus, string> = {
  Active: 'Aktif',
  Completed: 'Tamamlandı',
  Archived: 'Arşivlendi',
};

export const websiteStatusLabels: Record<WebsiteStatus, string> = {
  Active: 'Aktif',
  Paused: 'Duraklatıldı',
};

export function entries<K extends string>(labels: Record<K, string>): { value: K; label: string }[] {
  return (Object.keys(labels) as K[]).map((value) => ({ value, label: labels[value] }));
}
