// The checklist items of a project, as the requirement link dialog lists them. The ids are the ones
// the coverage catalogue (`fixture-requirement-coverage.ts`) accepts as link targets, so an item a
// reviewer picks here can be linked and then shows up in the requirement's coverage; the three items
// the manual-case list points at (`fixture-authoring-cases.ts`) are served too, so a case's
// `checklist_item_id` is always an item the list offers.
//
// Dev-only, like the rest of `core/dev-fixtures`: see the module comment of `fixture-toggles.ts`.

import type { HttpRequest } from '@angular/common/http';
import type { ChecklistItemDto, ChecklistItemListResponse, ErrorEnvelope } from '@evidgate/sdk';
import roots from '../../../../../../fixtures/web-api/authoring-tree-roots/input.json';
import refusal from '../../../../../../fixtures/web-api/authoring-tree-error/input.json';
import type { FixtureEntry } from './fixture-catalog';
import { queryParameter } from './fixture-routes';

const ROOT = '018f0000-0000-7000-8000-000000000101';
const DEFAULT_PAGE = 50;
const CURSOR_PREFIX = 'authoring-items-';
const GUID = /^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$/i;

export function itemId(n: number): string {
  return 'a7130000-0000-4000-c000-' + n.toString(16).padStart(12, '0');
}

function item(
  id: string,
  position: number,
  title: string,
  priority: ChecklistItemDto['priority'],
  state: ChecklistItemDto['state'] = 'active',
): ChecklistItemDto {
  return {
    item_id: id,
    node_id: ROOT,
    title,
    description: null,
    priority,
    state,
    source: 'manual',
    position,
    version: 1,
  };
}

/** In the `(position, id)` order of the route; the retired one is what `state=active` leaves out. */
export const CHECKLIST_ITEMS: readonly ChecklistItemDto[] = [
  item(itemId(1), 1, 'Pay by card', 'critical'),
  item(itemId(2), 2, 'Declined payment keeps the cart', 'high'),
  item(itemId(3), 3, 'Refund a payment', 'medium'),
  item('018f0000-0000-7000-8000-000000000201', 4, 'Tuỳ chọn giao hàng', 'high'),
  item('018f0000-0000-7000-8000-000000000202', 5, 'Địa chỉ giao hàng', 'critical'),
  item('018f0000-0000-7000-8000-000000000203', 6, 'Mã giảm giá', 'medium', 'retired'),
];

function refused(variant: string): FixtureEntry {
  const body: ErrorEnvelope = {
    error: {
      ...refusal.body.error,
      code: 'unavailable',
      message: 'The checklist-item list is unavailable.',
      retryable: true,
    },
  };
  return {
    name: `authoring-items-${variant}`,
    derived: true,
    document: { ...refusal, operation_id: 'listChecklistItems', variant, status: 503, body },
  };
}

function invalidQuery(
  variant: string,
  details: NonNullable<ErrorEnvelope['error']['details']>,
): FixtureEntry {
  const body: ErrorEnvelope = {
    error: {
      ...refusal.body.error,
      code: 'request_invalid',
      message: 'The checklist-item query is invalid.',
      retryable: false,
      details,
    },
  };
  return {
    name: `authoring-items-${variant}`,
    derived: true,
    document: { ...refusal, operation_id: 'listChecklistItems', variant, status: 422, body },
  };
}

// The route accepts a `generation_id` that appears once and holds a UUID; an empty value, a
// malformed one and a repeated one are all refused, so a page that sends them fails here as it
// would against the server.
function generationFilterValid(url: string): boolean {
  const values = new URL(url, 'http://fixture.invalid').searchParams.getAll('generation_id');
  if (values.length === 0) return true;
  return values.length === 1 && GUID.test(values[0] ?? '');
}

export class AuthoringItemsFixtureScenario {
  entry(request: HttpRequest<unknown>, variant: string): FixtureEntry {
    if (variant === 'error') return refused(variant);
    const query = (key: string) => queryParameter(request.urlWithParams, key);
    const cursor = query('cursor');
    const offset = cursor?.startsWith(CURSOR_PREFIX)
      ? Number(cursor.slice(CURSOR_PREFIX.length))
      : 0;
    const limit = Number(query('limit') ?? DEFAULT_PAGE);
    const invalid =
      (cursor !== null && (!Number.isInteger(offset) || offset <= 0)) ||
      !Number.isInteger(limit) ||
      limit < 1 ||
      limit > 200;
    if (invalid) return invalidQuery(variant, []);
    if (!generationFilterValid(request.urlWithParams)) {
      return invalidQuery(variant, [{ path: '/generation_id', reason: 'invalid' }]);
    }
    // Every item here was written by hand, so no generation produced any of them.
    const filtered =
      variant === 'empty' || query('generation_id') !== null
        ? []
        : CHECKLIST_ITEMS.filter((row) => !query('state') || row.state === query('state'));
    const body: ChecklistItemListResponse = {
      items: filtered.slice(offset, offset + limit),
      next_cursor: offset + limit < filtered.length ? `${CURSOR_PREFIX}${offset + limit}` : null,
    };
    return {
      name: `authoring-items-${variant}`,
      derived: true,
      document: {
        ...roots,
        operation_id: 'listChecklistItems',
        variant,
        latency_ms: 0,
        body,
      },
    };
  }
}
