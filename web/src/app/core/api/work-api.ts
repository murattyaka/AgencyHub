import { HttpClient } from '@angular/common/http';
import { Injectable, inject } from '@angular/core';
import { Observable } from 'rxjs';
import { PagedResult } from './api-models';
import { toHttpParams } from './resource-api';

export type TaskStatus = 'Todo' | 'InProgress' | 'Review' | 'Done' | 'Cancelled';
export type TaskPriority = 'Low' | 'Medium' | 'High' | 'Urgent';
export type TaskType = 'Task' | 'Bug' | 'Improvement' | 'Maintenance';
export type TaskEventKind =
  | 'Created'
  | 'StatusChanged'
  | 'Assigned'
  | 'DueDateChanged'
  | 'Edited'
  | 'Comment'
  | 'TimeLogged'
  | 'PriorityChanged';

export interface TaskItem {
  id: string;
  title: string;
  description: string | null;
  type: TaskType;
  status: TaskStatus;
  priority: TaskPriority;
  assigneeUserId: string | null;
  assigneeName: string | null;
  dueDate: string | null;
  isOverdue: boolean;
  projectId: string | null;
  projectName: string | null;
  websiteId: string | null;
  websiteName: string | null;
  sourceActionId: string | null;
  estimatedHours: number | null;
  spentHours: number;
  cost: number | null;
  createdAtUtc: string;
  updatedAtUtc: string | null;
  completedAtUtc: string | null;
}

export interface TaskEvent {
  id: string;
  kind: TaskEventKind;
  actorUserId: string | null;
  actorName: string | null;
  atUtc: string;
  oldValue: string | null;
  newValue: string | null;
  comment: string | null;
  hours: number | null;
}

export interface TaskDetail {
  item: TaskItem;
  history: TaskEvent[];
}

export interface TaskInput {
  title: string;
  description: string | null;
  type: TaskType;
  status: TaskStatus;
  priority: TaskPriority;
  assigneeUserId: string | null;
  dueDate: string | null;
  projectId: string | null;
  websiteId: string | null;
  estimatedHours: number | null;
  cost: number | null;
}

export interface TaskQuery {
  page?: number;
  pageSize?: number;
  status?: TaskStatus | null;
  assigneeId?: string | null;
  websiteId?: string | null;
  mine?: boolean | null;
  overdue?: boolean | null;
  includeClosed?: boolean | null;
  search?: string | null;
  fieldKey?: string | null;
  fieldValue?: string | null;
}

export interface ProjectWorkSummary {
  projectId: string;
  projectName: string;
  openItems: number;
  spentHours: number;
  totalCost: number;
}

export interface TaskSummary {
  todo: number;
  inProgress: number;
  review: number;
  overdue: number;
  assignedToMeOpen: number;
  dueThisWeek: number;
  projects: ProjectWorkSummary[];
}

export interface Assignee {
  userId: string;
  displayName: string;
  role: string;
}

@Injectable({ providedIn: 'root' })
export class TasksApi {
  private readonly http = inject(HttpClient);

  list(query: TaskQuery): Observable<PagedResult<TaskItem>> {
    return this.http.get<PagedResult<TaskItem>>('/api/v1/tasks', { params: toHttpParams(query) });
  }

  get(id: string): Observable<TaskDetail> {
    return this.http.get<TaskDetail>(`/api/v1/tasks/${id}`);
  }

  summary(): Observable<TaskSummary> {
    return this.http.get<TaskSummary>('/api/v1/tasks/summary');
  }

  assignees(): Observable<Assignee[]> {
    return this.http.get<Assignee[]>('/api/v1/tasks/assignees');
  }

  create(input: TaskInput): Observable<TaskItem> {
    return this.http.post<TaskItem>('/api/v1/tasks', input);
  }

  createFromAction(actionId: string): Observable<TaskItem> {
    return this.http.post<TaskItem>(`/api/v1/tasks/from-action/${actionId}`, {});
  }

  update(id: string, input: TaskInput): Observable<TaskItem> {
    return this.http.put<TaskItem>(`/api/v1/tasks/${id}`, input);
  }

  comment(id: string, text: string): Observable<void> {
    return this.http.post<void>(`/api/v1/tasks/${id}/comments`, { text });
  }

  logTime(id: string, hours: number, note: string | null): Observable<void> {
    return this.http.post<void>(`/api/v1/tasks/${id}/time`, { hours, note });
  }

  delete(id: string): Observable<void> {
    return this.http.delete<void>(`/api/v1/tasks/${id}`);
  }
}

export const taskStatusLabels: Record<TaskStatus, string> = {
  Todo: 'Yapılacak',
  InProgress: 'Devam ediyor',
  Review: 'İncelemede',
  Done: 'Tamamlandı',
  Cancelled: 'İptal',
};

export const taskPriorityLabels: Record<TaskPriority, string> = {
  Urgent: 'Acil',
  High: 'Yüksek',
  Medium: 'Orta',
  Low: 'Düşük',
};

export const taskTypeLabels: Record<TaskType, string> = {
  Task: 'Görev',
  Bug: 'Hata',
  Improvement: 'İyileştirme',
  Maintenance: 'Bakım',
};

/** Turkish sentence for one history entry. Values of assignment events are user ids, resolved via names. */
export function describeEvent(event: TaskEvent, names: Map<string, string>): string {
  const status = (v: string | null) => (v ? (taskStatusLabels[v as TaskStatus] ?? v) : '—');
  const priority = (v: string | null) => (v ? (taskPriorityLabels[v as TaskPriority] ?? v) : '—');
  const person = (v: string | null) => (v ? (names.get(v) ?? 'eski bir üye') : 'kimse');
  const date = (v: string | null) => (v ? v.split('-').reverse().join('.') : 'yok');

  switch (event.kind) {
    case 'Created':
      return event.comment ? `Görevi oluşturdu. ${event.comment}` : 'Görevi oluşturdu.';
    case 'StatusChanged':
      return `Durumu değiştirdi: ${status(event.oldValue)} → ${status(event.newValue)}`;
    case 'PriorityChanged':
      return `Önceliği değiştirdi: ${priority(event.oldValue)} → ${priority(event.newValue)}`;
    case 'Assigned':
      return `Atamayı değiştirdi: ${person(event.newValue)}`;
    case 'DueDateChanged':
      return `Son tarihi değiştirdi: ${date(event.oldValue)} → ${date(event.newValue)}`;
    case 'Edited':
      return 'Görev ayrıntılarını düzenledi.';
    case 'TimeLogged':
      return `${event.hours} saat çalışma kaydetti${event.comment ? `: ${event.comment}` : '.'}`;
    case 'Comment':
      return event.comment ?? '';
  }
}
