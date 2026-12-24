import type { HttpRequest } from '@angular/common/http';
import type { SupportGrant } from '@evidgate/sdk';
import { findFixtureEntry, findFixtureEntryByCursor, type FixtureEntry } from './fixture-catalog';
import { queryParameter } from './fixture-routes';

/** The instant the corpus pages were written for. */
const CORPUS_NOW = Date.parse('2026-12-24T09:00:00Z');

/**
 * Makes the support grant corpus behave like a live organization in a review: its times move so
 * "now" is the corpus's now (an approved grant stays open), its grants belong to the organization
 * asked about, and an approval or a revocation is read back by the next list.
 */
export class SupportGrantsFixtureScenario {
  private readonly shift = Date.now() - CORPUS_NOW;
  private readonly decisions = new Map<string, Partial<SupportGrant>>();

  entry(
    request: HttpRequest<unknown>,
    relativePath: string,
    variantFor: (operationId: string) => string,
  ): FixtureEntry | undefined {
    const list = /^\/orgs\/([^/]+)\/support-grants$/.exec(relativePath);
    if (list?.[1] && request.method === 'GET') {
      return this.page(request, list[1], variantFor('listSupportGrants'));
    }
    const decision = /^\/support-grants\/([^/]+)\/(approve|revoke)$/.exec(relativePath);
    if (!decision?.[1] || request.method !== 'POST') return undefined;
    const operation = decision[2] === 'approve' ? 'approveSupportGrant' : 'revokeSupportGrant';
    const entry = findFixtureEntry(operation, variantFor(operation));
    if (entry?.document.status === 200) this.record(decision[1], decision[2] === 'approve');
    return entry;
  }

  private record(grantId: string, approved: boolean): void {
    const at = new Date().toISOString();
    this.decisions.set(
      grantId,
      approved
        ? {
            state: 'approved',
            approved_at: at,
            approved_by: '018f0000-0000-7000-8000-0000000000b1',
          }
        : { state: 'revoked', revoked_at: at },
    );
  }

  private page(
    request: HttpRequest<unknown>,
    orgId: string,
    variant: string,
  ): FixtureEntry | undefined {
    const cursor = queryParameter(request.urlWithParams, 'cursor');
    const entry =
      (cursor ? findFixtureEntryByCursor('listSupportGrants', cursor) : undefined) ??
      findFixtureEntry('listSupportGrants', variant);
    if (entry?.document.status !== 200) return entry;
    const body = entry.document.body as { items: SupportGrant[]; next_cursor: string | null };
    const items = body.items.map((grant) => this.live(grant, orgId));
    return { ...entry, document: { ...entry.document, body: { ...body, items } } };
  }

  private live(grant: SupportGrant, orgId: string): SupportGrant {
    const moved = (value: string): string => new Date(Date.parse(value) + this.shift).toISOString();
    return {
      ...grant,
      org_id: orgId,
      created_at: moved(grant.created_at),
      expires_at: moved(grant.expires_at),
      approved_at: grant.approved_at && moved(grant.approved_at),
      revoked_at: grant.revoked_at && moved(grant.revoked_at),
      ...this.decisions.get(grant.id),
    };
  }
}
