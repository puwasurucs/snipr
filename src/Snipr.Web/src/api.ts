export type NewLink = { url: string; alias?: string; expiresAt?: string };
export type CreatedLink = { code: string; shortUrl: string; url: string; expiresAt: string | null };
export type FormErrors = { url?: string; alias?: string; expiresAt?: string; form?: string };
export type LinkStats = { code: string; from: string; clicks: number; days: DayClicks[] };
export type DayClicks = { day: string; clicks: number };

const TIMEOUT_MS = 10_000;
const TRY_AGAIN = 'Snipr can’t be reached right now. Try again in a moment.';

export async function createLink(
  link: NewLink,
  idempotencyKey: string,
): Promise<{ link: CreatedLink } | { errors: FormErrors }> {
  try {
    const response = await fetch('/api/links', {
      method: 'POST',
      headers: { 'Content-Type': 'application/json', 'Idempotency-Key': idempotencyKey },
      body: JSON.stringify(link),
      signal: AbortSignal.timeout(TIMEOUT_MS),
    });

    if (response.ok) {
      return { link: (await response.json()) as CreatedLink };
    }

    if (response.status === 409) {
      return { errors: { alias: 'This ending is already taken. Try another one.' } };
    }

    if (response.status === 413) {
      return { errors: { url: 'This link is too long.' } };
    }

    if (response.status === 429) {
      const seconds = response.headers.get('Retry-After') ?? '60';
      return { errors: { form: `You’ve made a lot of links in the last minute. Try again in ${seconds} seconds.` } };
    }

    if (response.status === 400) {
      return { errors: fieldErrors(((await response.json()) as { errors?: Record<string, string[]> }).errors) };
    }
  } catch {
    // A timeout, no network, or a reply that isn't JSON. All of them are worth another try.
  }

  return { errors: { form: TRY_AGAIN } };
}

export async function getStats(
  code: string,
  signal: AbortSignal,
): Promise<{ stats: LinkStats } | { problem: 'missing' | 'unavailable' }> {
  try {
    const response = await fetch(`/api/links/${encodeURIComponent(code)}/stats`, {
      signal: AbortSignal.any([signal, AbortSignal.timeout(TIMEOUT_MS)]),
    });

    if (response.ok) {
      return { stats: (await response.json()) as LinkStats };
    }

    return { problem: response.status === 404 ? 'missing' : 'unavailable' };
  } catch {
    return { problem: 'unavailable' };
  }
}

function fieldErrors(errors: Record<string, string[]> = {}): FormErrors {
  const found = { url: errors.url?.[0], alias: errors.alias?.[0], expiresAt: errors.expiresAt?.[0] };
  return Object.values(found).some(Boolean)
    ? found
    : { form: 'Snipr couldn’t read this link. Check it and try again.' };
}
