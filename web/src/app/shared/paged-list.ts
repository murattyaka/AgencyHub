import { DestroyRef, Signal, inject, signal } from '@angular/core';
import { takeUntilDestroyed, toObservable } from '@angular/core/rxjs-interop';
import { PageEvent } from '@angular/material/paginator';
import { Observable, Subject, catchError, combineLatest, debounceTime, distinctUntilChanged, of, startWith, switchMap, tap } from 'rxjs';
import { PagedResult } from '../core/api/api-models';
import { toApiError } from '../core/api/api-error';
import { Notifier } from './notifier.service';

export interface PageState<TFilter> {
  search: string;
  filter: TFilter;
  pageIndex: number;
  pageSize: number;
}

/**
 * Server-side paged list with debounced search, filters and reload. Must be created in an injection context.
 * Any change of search or filter goes back to the first page.
 */
export class PagedList<T, TFilter> {
  readonly search = signal('');
  readonly filter: ReturnType<typeof signal<TFilter>>;
  readonly pageIndex = signal(0);
  readonly pageSize = signal(20);
  readonly loading = signal(false);
  readonly result = signal<PagedResult<T> | null>(null);

  private readonly reloads = new Subject<void>();

  constructor(initialFilter: TFilter, load: (state: PageState<TFilter>) => Observable<PagedResult<T>>) {
    this.filter = signal(initialFilter);
    const notifier = inject(Notifier);

    combineLatest([
      toObservable(this.search).pipe(debounceTime(300), distinctUntilChanged()),
      toObservable(this.filter as Signal<TFilter>),
      toObservable(this.pageIndex),
      toObservable(this.pageSize),
      this.reloads.pipe(startWith(undefined)),
    ])
      .pipe(
        tap(() => this.loading.set(true)),
        switchMap(([search, filter, pageIndex, pageSize]) =>
          load({ search: search.trim(), filter, pageIndex, pageSize }).pipe(
            catchError((e: unknown) => {
              notifier.error(toApiError(e));
              return of(null);
            }),
          ),
        ),
        takeUntilDestroyed(inject(DestroyRef)),
      )
      .subscribe((result) => {
        if (result) {
          this.result.set(result);
        }
        this.loading.set(false);
      });
  }

  setSearch(value: string): void {
    this.search.set(value);
    this.pageIndex.set(0);
  }

  setFilter(filter: TFilter): void {
    this.filter.set(filter);
    this.pageIndex.set(0);
  }

  page(event: PageEvent): void {
    this.pageSize.set(event.pageSize);
    this.pageIndex.set(event.pageIndex);
  }

  reload(): void {
    this.reloads.next();
  }
}
