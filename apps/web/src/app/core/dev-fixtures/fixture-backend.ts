// 09.1.1-T12.1 (plan 09.1.1 §2 AC10, §10 T12; ADR-0008 shape A): a dev-only Angular `HttpBackend`
// that answers the SDK's requests from `fixtures/web-api/<name>/` instead of the network, so the
// app can be run and reviewed before the API exists (`npm run start:fixtures -w apps/web`).
//
// It is installed as `HttpBackend` — the last link of `HttpClient`'s chain — rather than as an
// interceptor, and that placement is the whole point: `provideApi()` builds the SDK's `fetch` on
// `HttpClient` (`http-client-fetch.ts`), so requests still pass the `X-Request-Id`/`traceparent`
// interceptor, the `Idempotency-Key` interceptor and Angular's XSRF interceptor, and responses
// still travel back through the adapter and `ApiGateway`'s error mapper. A fixture refusal is
// therefore the same typed `ApiRequestError` a real 403/412 produces, which is exactly what a UI
// state review needs to exercise.
//
// Request -> fixture: the method and `/v1`-relative path select a corpus operation or the
// supplemental usage-summary read; `FixtureToggles` selects its variant (default `ok`).
// Missing routes and variants answer `501 fixture_not_found` rather than inventing an empty page.
//
// ID-keyed routes answer the document whose declared resource-id field matches the path value.
// This lets policy comparisons and release selection read distinct bodies. Cursor-keyed routes
// (`cursorQueryParameter`) answer the catalog row whose `cursor` equals the request's cursor:
// `listRuns` does so for the Runs list, so its Load more gets a second page from the same backend
// and the control's terminal state is reachable in a browser. An id no
// document carries, a cursor no page declares, and every request-agnostic operation still answer by
// variant alone; `selectEntry` below holds that order and nothing else changes.
// `getRun` is likewise variant-only: run-detail's ready/404/403/ref-format/null-evidence
// documents exercise the real SDK response/error path without manufacturing missing wire fields.
//
// Shapes: a `>= 400` answer is raised as `HttpErrorResponse` and a `2xx` as `HttpResponse`, which is
// what Angular's real backends produce; the adapter reads text (09.1.1-T8), so the body is the JSON
// text for `responseType: 'text'` (a `Blob` for 'blob', the parsed value otherwise). Every answer
// carries `Content-Type: application/json`, the fixture's own headers and
// `X-Evidgate-Fixture: <fixture name>` so a review can identify the supplied specimen.
//
// Dev-only: this module is reachable only from `dev-backend.fixtures.ts`, which the `fixtures`
// angular.json configuration substitutes for the empty `dev-backend.ts`; the production build
// therefore contains none of it, and `scripts/check-no-fixture-code.mjs` greps the bundle for the
// three marker strings this module re-exports (plus the corpus's own long string values) to prove
// it. The wire shapes those helpers build live in `fixture-backend-wire.ts`, which only this
// module and the fixture specs reach.

import { AuthoringPendingFixtureScenario } from './fixture-authoring-pending';
import {
  HttpBackend,
  HttpErrorResponse,
  HttpHeaders,
  type HttpEvent,
  type HttpRequest,
  HttpResponse,
} from '@angular/common/http';
import {
  inject,
  Injectable,
  InjectionToken,
  makeEnvironmentProviders,
  type EnvironmentProviders,
} from '@angular/core';
import type { RetentionPolicy } from '@evidgate/sdk';
import { mergeMap, type Observable, of, throwError, timer } from 'rxjs';

import {
  findFixtureEntry,
  findFixtureEntryByCursor,
  findFixtureEntryById,
  type FixtureEntry,
} from './fixture-catalog';
import { findRetentionFixture } from './fixture-retention';
import { findRunArtifactsFixture } from './fixture-run-artifacts';
import { findHealingSwitchFixture, seededHealingSwitches } from './fixture-healing-switch';
import { HealingOptInFixtureScenario } from './fixture-healing-optin';
import { RunCancelFixtureScenario } from './fixture-run-cancel';
import { GenerationFixtureScenario } from './fixture-generation-scenario';
import { SampleRunFixtureScenario } from './fixture-onboarding-sample-run';
import {
  apiRelativePath,
  matchFixtureRoute,
  pathParameter,
  queryParameter,
  type FixtureRoute,
} from './fixture-routes';
import { findMyPermissionsFixture } from './fixture-my-permissions';
import { findSettingsRetentionWriteFixture } from './fixture-settings-permissions';
import { findCatalogOwnerPermissionsFixture } from './fixture-catalog-owner-permissions';
import { findHealingPermissionsFixture } from './fixture-healing-permissions';
import { findLoginProvidersFixture } from './fixture-login-providers';
import {
  findOnboardingReportFixture,
  findReportPermissionsFixture,
} from './fixture-onboarding-report';
import { FixtureToggles } from './fixture-toggles';
import { findUsageSummaryFixture } from './fixture-usage-summary';
import { dashboardFixture } from './fixture-dashboard';
import { caseListFixtureBody } from './fixture-case-list';
import { findBulkCaseListFixture } from './fixture-case-list-bulk';
import { findBrowseCapFixture } from './fixture-browse-cap';
import { CaseMappingsFixtureScenario } from './fixture-case-mappings';
import { CursorPagingFixtureScenario } from './fixture-cursor-paging';
import { AuthoringTreeFixtureScenario } from './fixture-authoring-tree';
import { AuthoringCasesFixtureScenario } from './fixture-authoring-cases';
import { AuthoringItemsFixtureScenario } from './fixture-authoring-items';
import { AiSettingsFixtureScenario, aiSettingsPermissions } from './fixture-ai-settings';
import { RoleProfileFixtureScenario, roleProfilePermissions } from './fixture-role-profile';
import {
  AuthoringEditorFixtureScenario,
  authoringEditorPermissions,
} from './fixture-authoring-editor';
import { RequirementsFixtureScenario } from './fixture-requirements';
import { RequirementCoverageFixtureScenario } from './fixture-requirement-coverage';
import { ReportsFixtureScenario } from './fixture-reports';
import { manualRunReleaseList } from './fixture-manual-run-releases';
import { ManualRunsFixtureScenario, manualRunPermissions } from './fixture-manual-run-scenario';
import { TrackerFixtureScenario } from './fixture-tracker';
import { SupportGrantsFixtureScenario } from './fixture-support';
import { ReportSharesFixtureScenario } from './fixture-report-shares';
import { ReleasesFixtureScenario } from './fixture-releases';
import { GeneratedScriptsFixtureScenario } from './fixture-generated-scripts';

import {
  FIXTURE_CORPUS_HINT,
  FIXTURE_NOT_FOUND_CODE,
  FIXTURE_RESPONSE_HEADER,
  fixtureHeaders,
  fixtureNotFoundBody,
  JSON_CONTENT_TYPE,
  listDecisionBody,
  recordRequest,
  STATUS_TEXT,
  wireBody,
} from './fixture-backend-wire';

export { FIXTURE_CORPUS_HINT, FIXTURE_NOT_FOUND_CODE, FIXTURE_RESPONSE_HEADER };

/** The token description; also a production-leak marker. */
export const FIXTURE_BACKEND_TOKEN_DESCRIPTION = 'evidgate.fixture-backend';

/**
 * The fixture backend itself, injectable on its own so a spec (or a future review-only state panel)
 * can reach the instance the request chain uses. `provideFixtureBackend()` binds the same instance
 * to `HttpBackend`.
 */
export const FIXTURE_BACKEND = new InjectionToken<FixtureHttpBackend>(
  FIXTURE_BACKEND_TOKEN_DESCRIPTION,
);

/**
 * The dev fixture `HttpBackend`. One instance answers every request (`useExisting`), so the toggles
 * are read per request instead of being captured at construction.
 */
@Injectable()
export class FixtureHttpBackend implements HttpBackend {
  private readonly toggles: FixtureToggles = inject(FixtureToggles);
  private readonly variant = (operation: string): string => this.toggles.variantFor(operation);
  private readonly retentionPolicies = new Map<string, RetentionPolicy>();
  private readonly healingSwitches = seededHealingSwitches();
  private readonly healingOptIn = new HealingOptInFixtureScenario();
  private readonly runCancellation = new RunCancelFixtureScenario();
  private readonly sampleRun = new SampleRunFixtureScenario();
  private readonly authoring = new AuthoringTreeFixtureScenario();
  private readonly authoringCases = new AuthoringCasesFixtureScenario();
  private readonly authoringItems = new AuthoringItemsFixtureScenario();
  private readonly aiSettings = new AiSettingsFixtureScenario();
  private readonly roleProfiles = new RoleProfileFixtureScenario();
  private readonly authoringPending = new AuthoringPendingFixtureScenario();
  private readonly authoringEditor = new AuthoringEditorFixtureScenario();
  private readonly requirements = new RequirementsFixtureScenario();
  private readonly requirementCoverage = new RequirementCoverageFixtureScenario((project, id) =>
    this.requirements.head(project, id),
  );
  private readonly generation = new GenerationFixtureScenario(
    (project, id) => this.requirements.head(project, id),
    (...linked) => this.requirementCoverage.linkGenerated(...linked),
  );
  private readonly reports = new ReportsFixtureScenario();
  private readonly tracker = new TrackerFixtureScenario((id) => this.manualRuns.resultFacts(id));
  private readonly supportGrants = new SupportGrantsFixtureScenario();
  private readonly reportShares = new ReportSharesFixtureScenario((project, report) =>
    this.reports.detail(project, report),
  );
  private readonly cursorPaging = new CursorPagingFixtureScenario();
  private readonly caseMappings = new CaseMappingsFixtureScenario();
  private readonly manualRuns = new ManualRunsFixtureScenario();
  private readonly releases = new ReleasesFixtureScenario();
  private readonly generatedScripts = new GeneratedScriptsFixtureScenario();

  handle(request: HttpRequest<unknown>): Observable<HttpEvent<unknown>> {
    const relativePath = apiRelativePath(request.url);
    recordRequest(request, relativePath);
    const entry = relativePath === null ? undefined : this.requestEntry(request, relativePath);
    if (entry === undefined) {
      return this.respond(
        request,
        501,
        fixtureNotFoundBody(request, relativePath ?? request.url),
        new HttpHeaders({ 'Content-Type': JSON_CONTENT_TYPE }),
        0,
      );
    }
    const latency =
      this.toggles.latencyFor(entry.document.operation_id) ?? entry.document.latency_ms;
    return this.respond(
      request,
      entry.document.status,
      entry.document.operation_id === 'listCases'
        ? caseListFixtureBody(entry, request)
        : listDecisionBody(entry, request),
      fixtureHeaders(entry),
      Math.max(0, latency),
    );
  }

  private authoringEntry(request: HttpRequest<unknown>, path: string): FixtureEntry | undefined {
    if (request.method !== 'GET') return this.authoring.nodes.write(request, path, this.variant);
    if (/^\/projects\/[^/]+\/authoring\/tree$/.test(path)) {
      return this.authoring.entry(request, this.toggles.variantFor('listAuthoringTree'));
    }
    if (/^\/projects\/[^/]+\/authoring\/manual-cases$/.test(path)) {
      return this.authoringCases.entry(request, this.toggles.variantFor('listManualCases'));
    }
    if (/^\/projects\/[^/]+\/authoring\/checklist-items$/.test(path)) {
      const variant = this.toggles.variantFor('listChecklistItems');
      // The scenario models ok, empty, error and the query checks; any other variant a review
      // names is served from the corpus when one exists.
      const catalog =
        variant === 'ok' || variant === 'empty' || variant === 'error'
          ? undefined
          : findFixtureEntry('listChecklistItems', variant);
      return catalog ?? this.authoringItems.entry(request, variant);
    }
    return undefined;
  }

  private xlsxEntry(request: HttpRequest<unknown>, relativePath: string): FixtureEntry | undefined {
    if (queryParameter(request.urlWithParams, 'format') !== 'xlsx') return undefined;
    const importing =
      request.method === 'POST' && /^\/projects\/[^/]+\/authoring\/import$/.test(relativePath);
    const exporting =
      request.method === 'GET' && /^\/projects\/[^/]+\/authoring\/export$/.test(relativePath);
    const operation = importing ? 'importAuthoring' : exporting ? 'exportAuthoring' : null;
    if (!operation) return undefined;
    const variant = this.toggles.variantFor(operation);
    if (variant !== 'ok' && variant !== 'xlsx') return undefined;
    const confirmed = importing && queryParameter(request.urlWithParams, 'dry_run') === 'false';
    return findFixtureEntry(operation, confirmed ? 'xlsx-confirmed' : 'xlsx');
  }

  private requestEntry(
    request: HttpRequest<unknown>,
    relativePath: string,
  ): FixtureEntry | undefined {
    const dashboard = dashboardFixture(
      request.method,
      relativePath,
      (operation) => this.toggles.variantFor(operation),
      request.urlWithParams,
    );
    if (dashboard !== undefined) return dashboard;
    const manualReleases = manualRunReleaseList(request, relativePath, this.variant);
    if (manualReleases !== undefined) return manualReleases;
    const releases = this.releases.entry(request, relativePath, this.variant);
    if (releases !== undefined) return releases;
    const generatedScripts = this.generatedScripts.entry(request, relativePath, this.variant);
    if (generatedScripts !== undefined) return generatedScripts;
    const manualRun = this.manualRuns.entry(request, relativePath, this.variant);
    if (manualRun !== undefined) return manualRun;
    const generation = this.generation.entry(request, relativePath, this.variant);
    if (generation !== undefined) return generation;
    const capped = findBrowseCapFixture(
      request.method,
      relativePath,
      request.urlWithParams,
      this.variant,
    );
    if (capped !== undefined) return capped;
    const mapping = this.caseMappings.entry(request, relativePath, this.variant);
    if (mapping !== undefined) return mapping;
    const pending = this.authoringPending.entry(request, relativePath, this.variant);
    if (pending !== undefined) return pending;
    const authoring = this.authoringEntry(request, relativePath);
    if (authoring !== undefined) return authoring;
    const settings = this.aiSettings.entry(request, relativePath, this.variant);
    if (settings !== undefined) return settings;
    const consent = this.healingOptIn.entry(request, relativePath, this.variant);
    if (consent !== undefined) return consent;
    const roleProfile = this.roleProfiles.entry(request, relativePath, this.variant);
    if (roleProfile !== undefined) return roleProfile;
    const editor = this.authoringEditor.entry(request, relativePath, this.variant);
    if (editor !== undefined) return editor;
    const requirement = this.requirements.entry(request, relativePath, this.variant);
    if (requirement !== undefined) return requirement;
    const requirementLinks = this.requirementCoverage.entry(request, relativePath, this.variant);
    if (requirementLinks !== undefined) return requirementLinks;
    const report = this.reports.entry(request, relativePath, this.variant);
    if (report !== undefined) return report;
    const tracker = this.tracker.entry(request, relativePath, this.variant);
    if (tracker !== undefined) return tracker;
    const support = this.supportGrants.entry(request, relativePath, this.variant);
    if (support !== undefined) return support;
    const share = this.reportShares.entry(request, relativePath, this.variant);
    if (share !== undefined) return share;
    const stored = findRunArtifactsFixture(request, relativePath, this.variant);
    if (stored !== undefined) return stored;
    const compared = findOnboardingReportFixture(request, relativePath, this.variant);
    if (compared !== undefined) return compared;
    const sampled = this.sampleRun.entry(
      request,
      relativePath,
      this.toggles.variantFor('listRuns'),
    );
    if (sampled !== undefined) return sampled;
    const cancellation = this.runCancellation.entry(
      request,
      relativePath,
      this.toggles.variantFor('getRun'),
      this.toggles.variantFor('cancelRun'),
    );
    if (cancellation !== undefined) return cancellation;
    const retention = /^\/projects\/([^/]+)\/retention$/.exec(relativePath);
    if (retention?.[1] && (request.method === 'GET' || request.method === 'PUT')) {
      const operation = request.method === 'GET' ? 'getRetentionPolicy' : 'setRetentionPolicy';
      // A variant the supplement does not model (the corpus's `out_of_range` 422) falls through.
      const supplement = findRetentionFixture(
        request.method,
        this.toggles.variantFor(operation),
        retention[1],
        request.body,
        this.retentionPolicies,
      );
      // The supplement stays authoritative for `ok`; a malformed write must not reach the corpus row.
      const variant = this.toggles.variantFor(operation);
      if (supplement !== undefined || variant === 'ok') return supplement;
    }
    // The healing kill switch keeps one row per scope, so a confirmed write reads back on the next GET.
    if (
      relativePath === '/healing/switch' &&
      (request.method === 'GET' || request.method === 'PUT')
    ) {
      const operation = request.method === 'GET' ? 'getHealingSwitch' : 'setHealingSwitch';
      const variant = this.toggles.variantFor(operation);
      const supplement = findHealingSwitchFixture(
        request.method,
        variant,
        queryParameter(request.urlWithParams, 'project_id'),
        request.body,
        this.healingSwitches,
      );
      if (supplement !== undefined || variant === 'ok') return supplement;
    }
    if (request.method === 'GET' && relativePath === '/auth/providers') {
      return findLoginProvidersFixture(this.toggles.variantFor('listLoginProviders'));
    }
    // Keep computed UI specimens outside the corpus registry, whose rows mirror on-disk examples.
    if (request.method === 'GET' && /^\/orgs\/[^/]+\/usage\/summary$/.test(relativePath)) {
      return findUsageSummaryFixture(this.toggles.variantFor('getUsageSummary'));
    }
    // The retention writer session needs one grant no corpus row holds; a toggle that names no
    // specimen falls through, so every corpus variant answers exactly as before.
    if (request.method === 'GET' && relativePath === '/permissions') {
      const supplemental = this.supplementalPermissions(this.toggles.variantFor('listPermissions'));
      if (supplemental !== undefined) return supplemental;
    }
    // The caller's own grants follow the session's `listPermissions` toggle; only a failure state is
    // reached through its own toggle.
    if (request.method === 'GET' && relativePath === '/me/permissions') {
      const failure = this.toggles.variantFor('getMyPermissions');
      if (failure !== 'ok') return findFixtureEntry('getMyPermissions', failure);
      return findMyPermissionsFixture(
        this.toggles.variantFor('listPermissions'),
        request.headers.get('X-Evidgate-Org'),
        queryParameter(request.urlWithParams, 'project'),
        (variant) =>
          this.supplementalPermissions(variant) ?? findFixtureEntry('listPermissions', variant),
      );
    }
    // The catalogue's 200-row threshold is reviewed on a computed page, like usage summary: the
    // variant names no corpus file, and every other toggle still answers its directory.
    if (request.method === 'GET' && /^\/projects\/[^/]+\/cases$/.test(relativePath)) {
      const bulk = findBulkCaseListFixture(this.toggles.variantFor('listCases'));
      if (bulk !== undefined) return bulk;
    }
    const workbook = this.xlsxEntry(request, relativePath);
    if (workbook) return workbook;
    if (
      request.method === 'POST' &&
      /^\/projects\/[^/]+\/authoring\/import$/.test(relativePath) &&
      queryParameter(request.urlWithParams, 'dry_run') === 'false' &&
      this.toggles.variantFor('importAuthoring') === 'ok'
    ) {
      return findFixtureEntry('importAuthoring', 'confirmed');
    }
    const route = matchFixtureRoute(request.method, relativePath);
    return route === undefined ? undefined : this.selectEntry(route, relativePath, request);
  }

  /** The computed `listPermissions` sessions no corpus directory holds; `undefined` means the corpus answers. */
  private supplementalPermissions(variant: string): FixtureEntry | undefined {
    return (
      dashboardFixture('GET', '/permissions', () => variant) ??
      aiSettingsPermissions(variant) ??
      roleProfilePermissions(variant) ??
      authoringEditorPermissions(variant) ??
      manualRunPermissions(variant) ??
      findSettingsRetentionWriteFixture(variant) ??
      findCatalogOwnerPermissionsFixture(variant) ??
      findHealingPermissionsFixture(variant) ??
      findReportPermissionsFixture(variant)
    );
  }

  /** A matching resource id or cursor wins over the fallback variant selected in the URL. */
  private selectEntry(
    route: FixtureRoute,
    relativePath: string,
    request: HttpRequest<unknown>,
  ): FixtureEntry | undefined {
    const parameter = route.idKeyParameter;
    const requestedId =
      parameter === undefined ? undefined : pathParameter(route.path, relativePath, parameter);
    if (requestedId !== undefined) {
      const byId = findFixtureEntryById(route.operationId, requestedId, route.idKeyField);
      if (byId !== undefined) {
        return byId;
      }
    }
    const paged = this.cursorPaging.entry(
      request,
      route.operationId,
      this.toggles.variantFor(route.operationId),
    );
    if (paged !== undefined) return paged;
    const cursorParameter = route.cursorQueryParameter;
    if (cursorParameter !== undefined) {
      const requestedCursor = queryParameter(request.urlWithParams, cursorParameter);
      // An empty cursor is the first page (the app omits the parameter, and a `cursor=` would name
      // no page); only a row that declares THIS value answers.
      if (requestedCursor !== null && requestedCursor !== '') {
        const byCursor = findFixtureEntryByCursor(route.operationId, requestedCursor);
        if (byCursor !== undefined) {
          return byCursor;
        }
      }
    }
    return findFixtureEntry(route.operationId, this.toggles.variantFor(route.operationId));
  }

  /**
   * One answer: a `>= 400` status becomes the `HttpErrorResponse` the adapter expects from a real
   * backend (so `ApiGateway` maps the envelope), and a delay is applied with `timer` — a promise or
   * zone-aware scheduler is not available, the app is zoneless.
   */
  private respond(
    request: HttpRequest<unknown>,
    status: number,
    body: unknown,
    headers: HttpHeaders,
    latencyMs: number,
  ): Observable<HttpEvent<unknown>> {
    const contentType = headers.get('Content-Type') ?? JSON_CONTENT_TYPE;
    const event = (): Observable<HttpEvent<unknown>> => {
      const wire = wireBody(
        body,
        request.responseType,
        contentType,
        headers.get('Content-Disposition'),
      );
      const statusText = STATUS_TEXT[status] ?? '';
      if (status === 0 /* a lost answer */ || status >= 400) {
        const failure = new HttpErrorResponse({
          status,
          statusText,
          headers,
          url: request.url,
          error: wire,
        });
        return throwError(() => failure);
      }
      const response = new HttpResponse<unknown>({
        status,
        statusText,
        headers,
        url: request.url,
        body: wire,
      });
      return of(response);
    };
    return latencyMs > 0 ? timer(latencyMs).pipe(mergeMap(event)) : event();
  }
}

/**
 * The dev-only provider set: the fixture `HttpBackend` (replacing the XHR/fetch backend
 * `provideHttpClient()` installed) and the toggles it reads. Registration order matters — this must
 * come after `provideApi()`, whose `provideHttpClient()` also provides `HttpBackend`; the last
 * provider of a token wins, so the fixture backend answers and the interceptors still run.
 *
 * Imported by `dev-backend.fixtures.ts` only (the `fixtures` build/serve configuration replaces
 * `dev-backend.ts` with it). Production code importing this file would ship fixture data, which
 * `scripts/check-no-fixture-code.mjs` fails the build for.
 */
export function provideFixtureBackend(): EnvironmentProviders {
  return makeEnvironmentProviders([
    { provide: FIXTURE_BACKEND, useClass: FixtureHttpBackend },
    { provide: HttpBackend, useExisting: FIXTURE_BACKEND },
  ]);
}
