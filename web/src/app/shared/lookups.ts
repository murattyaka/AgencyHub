import { DestroyRef, computed, inject, signal } from '@angular/core';
import { takeUntilDestroyed } from '@angular/core/rxjs-interop';
import { Observable } from 'rxjs';
import { PagedResult } from '../core/api/api-models';

/**
 * Small id → name lookup used for dropdowns and table columns.
 * Loads the first 100 records (the API maximum page size); larger agencies need a search-as-you-type
 * picker instead (PROJECT_STATUS technical debt).
 */
export class Lookup<T extends { id: string; name: string }> {
  readonly items = signal<T[]>([]);
  readonly names = computed(() => new Map(this.items().map((item) => [item.id, item.name])));

  constructor(load: () => Observable<PagedResult<T>>) {
    load()
      .pipe(takeUntilDestroyed(inject(DestroyRef)))
      .subscribe({ next: (result) => this.items.set(result.items), error: () => this.items.set([]) });
  }

  nameOf(id: string): string {
    return this.names().get(id) ?? '—';
  }
}

export const LOOKUP_PAGE = { page: 1, pageSize: 100 } as const;
