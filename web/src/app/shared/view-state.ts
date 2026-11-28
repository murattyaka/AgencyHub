/**
 * A saved view's filter object comes back from the server as untrusted JSON (any member could have saved it, and
 * pages change over time): pages take values through these helpers, which keep only what the page understands.
 */

/** A string trimmed to <paramref name="max"/> characters; anything else becomes the fallback. */
export function pickText(value: unknown, max: number, fallback = ''): string {
  return typeof value === 'string' ? value.slice(0, max) : fallback;
}

/** The value when it is one of the allowed ones, else the fallback. */
export function pickOneOf<T extends string>(value: unknown, allowed: readonly T[], fallback: T): T {
  return typeof value === 'string' && (allowed as readonly string[]).includes(value) ? (value as T) : fallback;
}

/** A GUID-looking string or null (ids of members, clients, …). */
export function pickId(value: unknown): string | null {
  return typeof value === 'string' && /^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$/i.test(value) ? value : null;
}