/* eslint-disable */
/* tslint:disable */
// @ts-nocheck
/*
 * ---------------------------------------------------------------
 * ## THIS FILE WAS GENERATED VIA SWAGGER-TYPESCRIPT-API        ##
 * ##                                                           ##
 * ## AUTHOR: acacode                                           ##
 * ## SOURCE: https://github.com/acacode/swagger-typescript-api ##
 * ---------------------------------------------------------------
 */

export interface AccountPage {
  /**
   * @format int64
   * @pattern ^-?(?:0|[1-9]\d*)$
   */
  revision: number | string;
  items: AccountResponse[];
  /** @format uuid */
  next: string | null;
}

export interface AccountResponse {
  /** @format uuid */
  id: string;
  code: string;
  name: string;
  kind: string;
  classification: string;
  /** @format uuid */
  parentId: string | null;
  currency: string | null;
  role: string | null;
  archived: boolean;
  native: string | null;
  book: string | null;
  /**
   * @format int64
   * @pattern ^-?(?:0|[1-9]\d*)$
   */
  revision: number | string;
}

export interface AccountStatement {
  /** @format uuid */
  accountId: string;
  currency: string;
  baseCurrency: string;
  timeZone: string;
  /** @format date-time */
  from: string;
  /** @format date-time */
  until: string;
  /**
   * @format int64
   * @pattern ^-?(?:0|[1-9]\d*)$
   */
  revision: number | string;
  /** @format date-time */
  recordedAt: string | null;
  openingNative: string;
  openingBook: string;
  closingNative: string;
  closingBook: string;
  items: StatementItem[];
  next: string | null;
}

export interface AllTimeOperatingReport {
  /**
   * @format int64
   * @pattern ^-?(?:0|[1-9]\d*)$
   */
  revision: number | string;
  baseCurrency: string;
  operating: OperatingTotals;
}

export interface ApiKeySummary {
  /** @format uuid */
  id: string;
  name: string;
  scopes: string[];
  /** @format date-time */
  createdAt: string;
  /** @format date-time */
  revokedAt: string | null;
}

export interface AuditItem {
  /** @format uuid */
  id: string;
  /** @format date-time */
  recordedAt: string;
  action: string;
  actorId: string;
  targetId: string;
}

export interface AuditPage {
  items: AuditItem[];
  /** @format uuid */
  next: string | null;
}

export interface ConfirmRateRequest {
  /** @format uuid */
  previewId: string;
}

export interface CorrectionJobReceipt {
  /** @format uuid */
  id: string;
  /**
   * @format int64
   * @pattern ^-?(?:0|[1-9]\d*)$
   */
  sourceRevision: number | string;
}

export interface CorrectionJobStatus {
  /** @format uuid */
  id: string;
  /**
   * @format int64
   * @pattern ^-?(?:0|[1-9]\d*)$
   */
  sourceRevision: number | string;
  /** @format date-time */
  createdAt: string;
  state: string;
  /**
   * @format int32
   * @pattern ^-?(?:0|[1-9]\d*)$
   */
  evaluated: number | string;
  /**
   * @format int32
   * @pattern ^-?(?:0|[1-9]\d*)$
   */
  completedChunks: number | string;
  failure: string | null;
  /**
   * @format int64
   * @pattern ^-?(?:0|[1-9]\d*)$
   */
  publishedRevision: number | string | null;
}

export interface CorrectionReceipt {
  /**
   * @format int64
   * @pattern ^-?(?:0|[1-9]\d*)$
   */
  revision: number | string;
  journals: string[];
}

export interface CorrectionRequest {
  reason: string;
  changes: JournalChange[];
}

export interface CreateAccountRequest {
  code: string;
  name: string;
  kind: string;
  classification: string;
  /** @format uuid */
  parentId?: string | null;
  currency?: string | null;
  role?: string | null;
}

export interface CreateApiKeyRequest {
  name: string;
  scopes: string[];
}

export interface CreatedApiKeyResponse {
  key: ApiKeySummary;
  token: string;
}

export interface CreateJournalGroupRequest {
  reference: string;
  journals: JournalRequest[];
  description?: string | null;
  source?: string | null;
  externalId?: string | null;
}

export interface CreateOrganisationRequest {
  baseCurrency: string;
  timeZone: string;
}

export interface CurrencyPosition {
  currency: string;
  /**
   * @format int32
   * @pattern ^-?(?:0|[1-9]\d*)$
   */
  wallets: number | string;
  native: string;
  book: string;
  marketValue: string | null;
  unrealisedFx: string | null;
}

export interface DailyMovementItem {
  /** @format uuid */
  accountId: string;
  currency: string;
  nativeDebit: string;
  nativeCredit: string;
  nativeNet: string;
  bookDebit: string;
  bookCredit: string;
  bookNet: string;
}

export interface DailyMovementPage {
  /** @format uuid */
  id: string;
  /** @format date */
  date: string;
  timeZone: string;
  baseCurrency: string;
  /**
   * @format int64
   * @pattern ^-?(?:0|[1-9]\d*)$
   */
  sourceRevision: number | string;
  /** @format date-time */
  sourceRecordedAt: string | null;
  /** @format date-time */
  publicationRecordedAt: string;
  /**
   * @format int64
   * @pattern ^-?(?:0|[1-9]\d*)$
   */
  ledgerRevision: number | string;
  items: DailyMovementItem[];
  /** @format uuid */
  next: string | null;
  operating: null | OperatingTotals;
}

export interface DailyMovementPublication {
  /** @format uuid */
  id: string;
  /** @format date */
  date: string;
  /**
   * @format int64
   * @pattern ^-?(?:0|[1-9]\d*)$
   */
  sourceRevision: number | string;
  /** @format date-time */
  sourceRecordedAt: string | null;
  /** @format date-time */
  publicationRecordedAt: string;
}

export interface HistoricalPostingReceipt {
  /** @format uuid */
  id: string;
  /**
   * @format int64
   * @pattern ^-?(?:0|[1-9]\d*)$
   */
  sourceRevision: number | string;
  /** @format uuid */
  groupId: string;
  journals: string[];
}

export interface HttpValidationProblemDetails {
  type?: string | null;
  title?: string | null;
  /**
   * @format int32
   * @pattern ^-?(?:0|[1-9]\d*)$
   */
  status?: number | string | null;
  detail?: string | null;
  instance?: string | null;
  errors?: Record<string, string[]>;
  code: string;
  traceId: string;
}

export interface JournalChange {
  /** @format uuid */
  journalId: string;
  /**
   * @format int64
   * @pattern ^-?(?:0|[1-9]\d*)$
   */
  expectedVersion: number | string;
  /** @default false */
  void?: boolean;
  replacement?: null | JournalRequest;
}

export interface JournalEntryResponse {
  /** @format uuid */
  accountId: string;
  /**
   * @format int32
   * @pattern ^-?(?:0|[1-9]\d*)$
   */
  ordinal: number | string;
  currency: string;
  native: string;
  book: string;
  economic: string;
  /** @format uuid */
  ratePointId: string | null;
  statementReference: string | null;
}

export interface JournalFactsResponse {
  /** @format uuid */
  walletId: string;
  amount: string;
  /** @format uuid */
  categoryId: string | null;
  baseValue: string | null;
  rate: string | null;
  statementReference: string | null;
  fees: JournalFeeRequest[];
  /** @format uuid */
  destinationWalletId: string | null;
  destinationAmount: string | null;
  /** @format uuid */
  refundOf: string | null;
  /**
   * @format int32
   * @pattern ^-?(?:0|[1-9]\d*)$
   */
  feeIndex: number | string | null;
  notes?: string | null;
}

export interface JournalFeeRequest {
  /** @format uuid */
  categoryId: string;
  amount: string;
  statementReference?: string | null;
}

export interface JournalGroupItem {
  /** @format uuid */
  id: string;
  reference: string;
  description: string | null;
  /** @format date-time */
  effectiveAt?: string | null;
}

export interface JournalGroupPage {
  /**
   * @format int64
   * @pattern ^-?(?:0|[1-9]\d*)$
   */
  revision: number | string;
  items: JournalGroupItem[];
  /** @format uuid */
  next: string | null;
}

export interface JournalGroupReceipt {
  /** @format uuid */
  id: string;
  /**
   * @format int64
   * @pattern ^-?(?:0|[1-9]\d*)$
   */
  revision: number | string;
  journals: string[];
}

export interface JournalGroupResponse {
  /** @format uuid */
  id: string;
  reference: string;
  description: string | null;
  source: string | null;
  externalId: string | null;
  journals: string[];
}

export interface JournalPostingResponse {
  /** @format uuid */
  id: string;
  /** @format uuid */
  groupId: string;
  /**
   * @format int64
   * @pattern ^-?(?:0|[1-9]\d*)$
   */
  sequence: number | string;
  /**
   * @format int64
   * @pattern ^-?(?:0|[1-9]\d*)$
   */
  revision: number | string;
  /**
   * @format int64
   * @pattern ^-?(?:0|[1-9]\d*)$
   */
  version: number | string;
  /** @format date-time */
  effectiveAt: string;
  kind: string;
  source: string | null;
  externalId: string | null;
  facts: JournalFactsResponse;
  entries: JournalEntryResponse[];
}

export interface JournalRequest {
  kind: string;
  effectiveAt: string;
  /** @format uuid */
  walletId: string;
  amount: string;
  /** @format uuid */
  categoryId?: string | null;
  baseValue?: string | null;
  rate?: string | null;
  fees?: JournalFeeRequest[] | null;
  statementReference?: string | null;
  source?: string | null;
  externalId?: string | null;
  /** @format uuid */
  destinationWalletId?: string | null;
  destinationAmount?: string | null;
  /** @format uuid */
  refundOf?: string | null;
  /**
   * @format int32
   * @pattern ^-?(?:0|[1-9]\d*)$
   */
  feeIndex?: number | string | null;
  notes?: string | null;
}

export interface MeResponse {
  clerkUserId: string;
  activeClerkOrganisationId: string | null;
  role: string | null;
}

export interface MonthlyOperatingReport {
  month: string;
  baseCurrency: string;
  timeZone: string;
  /**
   * @format int64
   * @pattern ^-?(?:0|[1-9]\d*)$
   */
  sourceRevision: number | string;
  /**
   * @format int64
   * @pattern ^-?(?:0|[1-9]\d*)$
   */
  ledgerRevision: number | string;
  /** @format date-time */
  sourceRecordedAt: string | null;
  /** @format date-time */
  publicationRecordedAt: string;
  operating: OperatingTotals;
  days: OperatingDay[];
}

export interface OperatingDay {
  /** @format date */
  date: string;
  /** @format uuid */
  publicationId: string;
  operating: OperatingTotals;
}

export interface OperatingTotals {
  income: string;
  expenses: string;
  profit: string;
  realisedFx: string;
}

export interface OrganisationResponse {
  /** @format uuid */
  id: string;
  clerkOrganisationId: string;
  baseCurrency: string;
  timeZone: string;
}

export interface ProblemDetails {
  type?: string | null;
  title?: string | null;
  /**
   * @format int32
   * @pattern ^-?(?:0|[1-9]\d*)$
   */
  status?: number | string | null;
  detail?: string | null;
  instance?: string | null;
  code: string;
  traceId: string;
}

export interface PublishDailyMovementsRequest {
  date: string;
}

export interface RateChangeRequest {
  currency: string;
  effectiveFrom: string;
  rate: string | null;
}

export interface RateImpact {
  /**
   * @format int32
   * @pattern ^-?(?:0|[1-9]\d*)$
   */
  journalCount: number | string;
  operatingProfitChange: string;
  realisedFxChange: string;
  wallets: RateWalletChange[];
}

export interface RateJobStatus {
  /** @format uuid */
  id: string;
  /**
   * @format int64
   * @pattern ^-?(?:0|[1-9]\d*)$
   */
  sourceRevision: number | string;
  state: string;
  /**
   * @format int32
   * @pattern ^-?(?:0|[1-9]\d*)$
   */
  evaluated: number | string;
  failure: string | null;
  preview: null | RatePreviewResponse;
}

export interface RatePage {
  /**
   * @format int64
   * @pattern ^-?(?:0|[1-9]\d*)$
   */
  revision: number | string;
  items: RateResponse[];
  /** @format uuid */
  next: string | null;
}

export interface RatePreviewResponse {
  /** @format uuid */
  previewId: string;
  /**
   * @format int64
   * @pattern ^-?(?:0|[1-9]\d*)$
   */
  revision: number | string;
  currency: string;
  /** @format date-time */
  effectiveFrom: string;
  /** @format date-time */
  effectiveUntil: string | null;
  before: string | null;
  after: string | null;
  rate: string | null;
  impact: null | RateImpact;
}

export interface RateResponse {
  /** @format uuid */
  id: string;
  currency: string;
  /** @format date-time */
  effectiveFrom: string;
  rate: string | null;
  /**
   * @format int64
   * @pattern ^-?(?:0|[1-9]\d*)$
   */
  revision: number | string;
}

export interface RateWalletChange {
  /** @format uuid */
  accountId: string;
  currency: string;
  nativeChange: string;
  bookChange: string;
}

export interface ReportJobDay {
  enabled: boolean;
  /**
   * @format int64
   * @pattern ^-?(?:0|[1-9]\d*)$
   */
  ledgerRevision: number | string;
  job: null | ReportJobStatus;
}

export interface ReportJobReceipt {
  /** @format uuid */
  id: string;
  /** @format date */
  date: string;
  /**
   * @format int64
   * @pattern ^-?(?:0|[1-9]\d*)$
   */
  sourceRevision: number | string;
}

export interface ReportJobStatus {
  /** @format uuid */
  id: string;
  /** @format date */
  date: string;
  /**
   * @format int64
   * @pattern ^-?(?:0|[1-9]\d*)$
   */
  sourceRevision: number | string;
  /** @format date-time */
  createdAt: string;
  state: string;
  /**
   * @format int32
   * @pattern ^-?(?:0|[1-9]\d*)$
   */
  completedChunks: number | string;
  /**
   * @format int32
   * @pattern ^-?(?:0|[1-9]\d*)$
   */
  attempts: number | string;
  /** @format uuid */
  publicationId: string | null;
  failure: string | null;
}

export interface ReportMonthReceipt {
  month: string;
  /**
   * @format int64
   * @pattern ^-?(?:0|[1-9]\d*)$
   */
  sourceRevision: number | string;
  /**
   * @format int32
   * @pattern ^-?(?:0|[1-9]\d*)$
   */
  created: number | string;
}

export interface ReportMonthRequest {
  month: string;
}

export interface ReportMonthStatus {
  enabled: boolean;
  /**
   * @format int64
   * @pattern ^-?(?:0|[1-9]\d*)$
   */
  sourceRevision: number | string;
  /**
   * @format int64
   * @pattern ^-?(?:0|[1-9]\d*)$
   */
  ledgerRevision: number | string;
  /**
   * @format int32
   * @pattern ^-?(?:0|[1-9]\d*)$
   */
  days: number | string;
  /**
   * @format int32
   * @pattern ^-?(?:0|[1-9]\d*)$
   */
  published: number | string;
  /**
   * @format int32
   * @pattern ^-?(?:0|[1-9]\d*)$
   */
  pending: number | string;
  failed: ReportJobReceipt[];
}

export interface StatementItem {
  /** @format uuid */
  journalId: string;
  /** @format date-time */
  effectiveAt: string;
  /**
   * @format int64
   * @pattern ^-?(?:0|[1-9]\d*)$
   */
  sequence: number | string;
  /**
   * @format int32
   * @pattern ^-?(?:0|[1-9]\d*)$
   */
  ordinal: number | string;
  reference: string;
  statementReference: string | null;
  native: string;
  book: string;
  runningNative: string;
  runningBook: string;
}

export interface WalletOverview {
  /** @format date-time */
  at: string;
  /**
   * @format int64
   * @pattern ^-?(?:0|[1-9]\d*)$
   */
  revision: number | string;
  baseCurrency: string;
  book: string;
  marketValue: string | null;
  unrealisedFx: string | null;
  currencies: CurrencyPosition[];
}

export interface WalletValuation {
  /** @format uuid */
  accountId: string;
  currency: string;
  baseCurrency: string;
  /** @format date-time */
  at: string;
  /**
   * @format int64
   * @pattern ^-?(?:0|[1-9]\d*)$
   */
  revision: number | string;
  /** @format date-time */
  recordedAt: string | null;
  native: string;
  book: string;
  /** @format uuid */
  ratePointId: string | null;
  rate: string | null;
  marketValue: string;
  unrealisedFx: string;
}

export type QueryParamsType = Record<string | number, any>;
export type ResponseFormat = keyof Omit<Body, "body" | "bodyUsed">;

export interface FullRequestParams extends Omit<RequestInit, "body"> {
  /** set parameter to `true` for call `securityWorker` for this request */
  secure?: boolean;
  /** request path */
  path: string;
  /** content type of request body */
  type?: ContentType;
  /** query params */
  query?: QueryParamsType;
  /** format of response (i.e. response.json() -> format: "json") */
  format?: ResponseFormat;
  /** request body */
  body?: unknown;
  /** base url */
  baseUrl?: string;
  /** request cancellation token */
  cancelToken?: CancelToken;
}

export type RequestParams = Omit<
  FullRequestParams,
  "body" | "method" | "query" | "path"
>;

export interface ApiConfig<SecurityDataType = unknown> {
  baseUrl?: string;
  baseApiParams?: Omit<RequestParams, "baseUrl" | "cancelToken" | "signal">;
  securityWorker?: (
    securityData: SecurityDataType | null,
  ) => Promise<RequestParams | void> | RequestParams | void;
  customFetch?: typeof fetch;
}

export interface HttpResponse<D extends unknown, E extends unknown = unknown>
  extends Response {
  data: D;
  error: E;
}

type CancelToken = Symbol | string | number;

export enum ContentType {
  Json = "application/json",
  JsonApi = "application/vnd.api+json",
  FormData = "multipart/form-data",
  UrlEncoded = "application/x-www-form-urlencoded",
  Text = "text/plain",
}

export class HttpClient<SecurityDataType = unknown> {
  public baseUrl: string = "http://localhost/";
  private securityData: SecurityDataType | null = null;
  private securityWorker?: ApiConfig<SecurityDataType>["securityWorker"];
  private abortControllers = new Map<CancelToken, AbortController>();
  private customFetch = (...fetchParams: Parameters<typeof fetch>) =>
    fetch(...fetchParams);

  private baseApiParams: RequestParams = {
    credentials: "same-origin",
    headers: {},
    redirect: "follow",
    referrerPolicy: "no-referrer",
  };

  constructor(apiConfig: ApiConfig<SecurityDataType> = {}) {
    Object.assign(this, apiConfig);
  }

  public setSecurityData = (data: SecurityDataType | null) => {
    this.securityData = data;
  };

  protected encodeQueryParam(key: string, value: any) {
    const encodedKey = encodeURIComponent(key);
    return `${encodedKey}=${encodeURIComponent(typeof value === "number" ? value : `${value}`)}`;
  }

  protected addQueryParam(query: QueryParamsType, key: string) {
    return this.encodeQueryParam(key, query[key]);
  }

  protected addArrayQueryParam(query: QueryParamsType, key: string) {
    const value = query[key];
    return value.map((v: any) => this.encodeQueryParam(key, v)).join("&");
  }

  protected toQueryString(rawQuery?: QueryParamsType): string {
    const query = rawQuery || {};
    const keys = Object.keys(query).filter(
      (key) => "undefined" !== typeof query[key],
    );
    return keys
      .map((key) =>
        Array.isArray(query[key])
          ? this.addArrayQueryParam(query, key)
          : this.addQueryParam(query, key),
      )
      .join("&");
  }

  protected addQueryParams(rawQuery?: QueryParamsType): string {
    const queryString = this.toQueryString(rawQuery);
    return queryString ? `?${queryString}` : "";
  }

  private contentFormatters: Record<ContentType, (input: any) => any> = {
    [ContentType.Json]: (input: any) =>
      input !== null && (typeof input === "object" || typeof input === "string")
        ? JSON.stringify(input)
        : input,
    [ContentType.JsonApi]: (input: any) =>
      input !== null && (typeof input === "object" || typeof input === "string")
        ? JSON.stringify(input)
        : input,
    [ContentType.Text]: (input: any) =>
      input !== null && typeof input !== "string"
        ? JSON.stringify(input)
        : input,
    [ContentType.FormData]: (input: any) => {
      if (input instanceof FormData) {
        return input;
      }

      return Object.keys(input || {}).reduce((formData, key) => {
        const property = input[key];
        formData.append(
          key,
          property instanceof Blob
            ? property
            : typeof property === "object" && property !== null
              ? JSON.stringify(property)
              : `${property}`,
        );
        return formData;
      }, new FormData());
    },
    [ContentType.UrlEncoded]: (input: any) => this.toQueryString(input),
  };

  protected mergeRequestParams(
    params1: RequestParams,
    params2?: RequestParams,
  ): RequestParams {
    return {
      ...this.baseApiParams,
      ...params1,
      ...(params2 || {}),
      headers: {
        ...(this.baseApiParams.headers || {}),
        ...(params1.headers || {}),
        ...((params2 && params2.headers) || {}),
      },
    };
  }

  protected createAbortSignal = (
    cancelToken: CancelToken,
  ): AbortSignal | undefined => {
    if (this.abortControllers.has(cancelToken)) {
      const abortController = this.abortControllers.get(cancelToken);
      if (abortController) {
        return abortController.signal;
      }
      return void 0;
    }

    const abortController = new AbortController();
    this.abortControllers.set(cancelToken, abortController);
    return abortController.signal;
  };

  public abortRequest = (cancelToken: CancelToken) => {
    const abortController = this.abortControllers.get(cancelToken);

    if (abortController) {
      abortController.abort();
      this.abortControllers.delete(cancelToken);
    }
  };

  public request = async <T = any, E = any>({
    body,
    secure,
    path,
    type,
    query,
    format,
    baseUrl,
    cancelToken,
    ...params
  }: FullRequestParams): Promise<HttpResponse<T, E>> => {
    const secureParams =
      ((typeof secure === "boolean" ? secure : this.baseApiParams.secure) &&
        this.securityWorker &&
        (await this.securityWorker(this.securityData))) ||
      {};
    const requestParams = this.mergeRequestParams(params, secureParams);
    const queryString = query && this.toQueryString(query);
    const payloadFormatter = this.contentFormatters[type || ContentType.Json];
    const responseFormat = format || requestParams.format;

    return this.customFetch(
      `${baseUrl || this.baseUrl || ""}${path}${queryString ? `?${queryString}` : ""}`,
      {
        ...requestParams,
        headers: {
          ...(requestParams.headers || {}),
          ...(type && type !== ContentType.FormData
            ? { "Content-Type": type }
            : {}),
        },
        signal:
          (cancelToken
            ? this.createAbortSignal(cancelToken)
            : requestParams.signal) || null,
        body:
          typeof body === "undefined" || body === null
            ? null
            : payloadFormatter(body),
      },
    ).then(async (response) => {
      const r = response as HttpResponse<T, E>;
      r.data = null as unknown as T;
      r.error = null as unknown as E;

      const responseToParse = responseFormat ? response.clone() : response;
      const data = !responseFormat
        ? r
        : await responseToParse[responseFormat]()
            .then((data) => {
              if (r.ok) {
                r.data = data;
              } else {
                r.error = data;
              }
              return r;
            })
            .catch((e) => {
              r.error = e;
              return r;
            });

      if (cancelToken) {
        this.abortControllers.delete(cancelToken);
      }

      if (!response.ok) throw data;
      return data;
    });
  };
}

/**
 * @title Api | v1
 * @version 1.0.0
 * @baseUrl http://localhost/
 */
export class Api<
  SecurityDataType extends unknown,
> extends HttpClient<SecurityDataType> {
  identity = {
    /**
     * No description
     *
     * @tags Identity
     * @name GetMe
     * @request GET:/v1/me
     * @secure
     */
    getMe: (params: RequestParams = {}) =>
      this.request<MeResponse, ProblemDetails>({
        path: `/v1/me`,
        method: "GET",
        secure: true,
        format: "json",
        ...params,
      }),
  };
  journals = {
    /**
     * No description
     *
     * @tags Journals
     * @name CorrectJournals
     * @request POST:/v1/organisations/{organisationId}/corrections
     * @secure
     */
    correctJournals: (
      organisationId: string,
      data: CorrectionRequest,
      params: RequestParams = {},
    ) =>
      this.request<
        CorrectionReceipt,
        HttpValidationProblemDetails | ProblemDetails
      >({
        path: `/v1/organisations/${organisationId}/corrections`,
        method: "POST",
        body: data,
        secure: true,
        type: ContentType.Json,
        format: "json",
        ...params,
      }),

    /**
     * No description
     *
     * @tags Journals
     * @name QueueHistoricalGroup
     * @request POST:/v1/organisations/{organisationId}/correction-jobs/groups
     * @secure
     */
    queueHistoricalGroup: (
      organisationId: string,
      data: CreateJournalGroupRequest,
      params: RequestParams = {},
    ) =>
      this.request<
        HistoricalPostingReceipt,
        HttpValidationProblemDetails | ProblemDetails
      >({
        path: `/v1/organisations/${organisationId}/correction-jobs/groups`,
        method: "POST",
        body: data,
        secure: true,
        type: ContentType.Json,
        format: "json",
        ...params,
      }),

    /**
     * No description
     *
     * @tags Journals
     * @name QueueHistoricalAppend
     * @request POST:/v1/organisations/{organisationId}/correction-jobs/groups/{id}/journals
     * @secure
     */
    queueHistoricalAppend: (
      organisationId: string,
      id: string,
      data: JournalRequest,
      params: RequestParams = {},
    ) =>
      this.request<
        HistoricalPostingReceipt,
        HttpValidationProblemDetails | ProblemDetails
      >({
        path: `/v1/organisations/${organisationId}/correction-jobs/groups/${id}/journals`,
        method: "POST",
        body: data,
        secure: true,
        type: ContentType.Json,
        format: "json",
        ...params,
      }),

    /**
     * No description
     *
     * @tags Journals
     * @name CreateJournalGroup
     * @request POST:/v1/organisations/{organisationId}/groups
     * @secure
     */
    createJournalGroup: (
      organisationId: string,
      data: CreateJournalGroupRequest,
      query?: {
        /** @default false */
        replay?: boolean;
      },
      params: RequestParams = {},
    ) =>
      this.request<
        JournalGroupReceipt,
        HttpValidationProblemDetails | ProblemDetails
      >({
        path: `/v1/organisations/${organisationId}/groups`,
        method: "POST",
        query: query,
        body: data,
        secure: true,
        type: ContentType.Json,
        format: "json",
        ...params,
      }),

    /**
     * No description
     *
     * @tags Journals
     * @name ListJournalGroups
     * @request GET:/v1/organisations/{organisationId}/groups
     * @secure
     */
    listJournalGroups: (
      organisationId: string,
      query?: {
        /** @format uuid */
        after?: string;
        /**
         * @format int64
         * @pattern ^-?(?:0|[1-9]\d*)$
         */
        revision?: number | string;
        /**
         * @format int32
         * @default 50
         * @pattern ^-?(?:0|[1-9]\d*)$
         */
        limit?: number | string;
        reference?: string;
        order?: string;
        search?: string;
      },
      params: RequestParams = {},
    ) =>
      this.request<
        JournalGroupPage,
        HttpValidationProblemDetails | ProblemDetails
      >({
        path: `/v1/organisations/${organisationId}/groups`,
        method: "GET",
        query: query,
        secure: true,
        format: "json",
        ...params,
      }),

    /**
     * No description
     *
     * @tags Journals
     * @name AppendJournal
     * @request POST:/v1/organisations/{organisationId}/groups/{id}/journals
     * @secure
     */
    appendJournal: (
      organisationId: string,
      id: string,
      data: JournalRequest,
      query?: {
        /** @default false */
        replay?: boolean;
      },
      params: RequestParams = {},
    ) =>
      this.request<
        JournalGroupReceipt,
        HttpValidationProblemDetails | ProblemDetails
      >({
        path: `/v1/organisations/${organisationId}/groups/${id}/journals`,
        method: "POST",
        query: query,
        body: data,
        secure: true,
        type: ContentType.Json,
        format: "json",
        ...params,
      }),

    /**
     * No description
     *
     * @tags Journals
     * @name GetJournalGroup
     * @request GET:/v1/organisations/{organisationId}/groups/{id}
     * @secure
     */
    getJournalGroup: (
      organisationId: string,
      id: string,
      query?: {
        /**
         * @format int64
         * @pattern ^-?(?:0|[1-9]\d*)$
         */
        revision?: number | string;
      },
      params: RequestParams = {},
    ) =>
      this.request<
        JournalGroupResponse,
        HttpValidationProblemDetails | ProblemDetails
      >({
        path: `/v1/organisations/${organisationId}/groups/${id}`,
        method: "GET",
        query: query,
        secure: true,
        format: "json",
        ...params,
      }),

    /**
     * No description
     *
     * @tags Journals
     * @name GetJournal
     * @request GET:/v1/organisations/{organisationId}/journals/{id}
     * @secure
     */
    getJournal: (
      organisationId: string,
      id: string,
      query?: {
        /**
         * @format int64
         * @pattern ^-?(?:0|[1-9]\d*)$
         */
        revision?: number | string;
      },
      params: RequestParams = {},
    ) =>
      this.request<
        JournalPostingResponse,
        HttpValidationProblemDetails | ProblemDetails
      >({
        path: `/v1/organisations/${organisationId}/journals/${id}`,
        method: "GET",
        query: query,
        secure: true,
        format: "json",
        ...params,
      }),

    /**
     * No description
     *
     * @tags Journals
     * @name StartCorrectionJob
     * @request POST:/v1/organisations/{organisationId}/correction-jobs
     * @secure
     */
    startCorrectionJob: (
      organisationId: string,
      data: CorrectionRequest,
      params: RequestParams = {},
    ) =>
      this.request<
        CorrectionJobReceipt,
        HttpValidationProblemDetails | ProblemDetails
      >({
        path: `/v1/organisations/${organisationId}/correction-jobs`,
        method: "POST",
        body: data,
        secure: true,
        type: ContentType.Json,
        format: "json",
        ...params,
      }),

    /**
     * No description
     *
     * @tags Journals
     * @name GetCorrectionJob
     * @request GET:/v1/organisations/{organisationId}/correction-jobs/{id}
     * @secure
     */
    getCorrectionJob: (
      organisationId: string,
      id: string,
      params: RequestParams = {},
    ) =>
      this.request<
        CorrectionJobStatus,
        HttpValidationProblemDetails | ProblemDetails
      >({
        path: `/v1/organisations/${organisationId}/correction-jobs/${id}`,
        method: "GET",
        secure: true,
        format: "json",
        ...params,
      }),

    /**
     * No description
     *
     * @tags Journals
     * @name ResumeCorrectionJob
     * @request POST:/v1/organisations/{organisationId}/correction-jobs/{id}/resume
     * @secure
     */
    resumeCorrectionJob: (
      organisationId: string,
      id: string,
      params: RequestParams = {},
    ) =>
      this.request<
        CorrectionJobReceipt,
        HttpValidationProblemDetails | ProblemDetails
      >({
        path: `/v1/organisations/${organisationId}/correction-jobs/${id}/resume`,
        method: "POST",
        secure: true,
        format: "json",
        ...params,
      }),
  };
  reports = {
    /**
     * No description
     *
     * @tags Reports
     * @name GetAllTimeOperating
     * @request GET:/v1/organisations/{organisationId}/reports/all-time-operating
     * @secure
     */
    getAllTimeOperating: (
      organisationId: string,
      query?: {
        /**
         * @format int64
         * @pattern ^-?(?:0|[1-9]\d*)$
         */
        revision?: number | string;
      },
      params: RequestParams = {},
    ) =>
      this.request<
        AllTimeOperatingReport,
        HttpValidationProblemDetails | ProblemDetails
      >({
        path: `/v1/organisations/${organisationId}/reports/all-time-operating`,
        method: "GET",
        query: query,
        secure: true,
        format: "json",
        ...params,
      }),

    /**
     * No description
     *
     * @tags Reports
     * @name GetMonthlyOperating
     * @request GET:/v1/organisations/{organisationId}/reports/monthly-operating
     * @secure
     */
    getMonthlyOperating: (
      organisationId: string,
      query: {
        month: string;
        /**
         * @format int64
         * @pattern ^-?(?:0|[1-9]\d*)$
         */
        revision?: number | string;
      },
      params: RequestParams = {},
    ) =>
      this.request<
        MonthlyOperatingReport,
        HttpValidationProblemDetails | ProblemDetails
      >({
        path: `/v1/organisations/${organisationId}/reports/monthly-operating`,
        method: "GET",
        query: query,
        secure: true,
        format: "json",
        ...params,
      }),

    /**
     * No description
     *
     * @tags Reports
     * @name GetWalletOverview
     * @request GET:/v1/organisations/{organisationId}/reports/wallet-overview
     * @secure
     */
    getWalletOverview: (organisationId: string, params: RequestParams = {}) =>
      this.request<
        WalletOverview,
        HttpValidationProblemDetails | ProblemDetails
      >({
        path: `/v1/organisations/${organisationId}/reports/wallet-overview`,
        method: "GET",
        secure: true,
        format: "json",
        ...params,
      }),

    /**
     * No description
     *
     * @tags Reports
     * @name GetAccountStatement
     * @request GET:/v1/organisations/{organisationId}/accounts/{id}/statement
     * @secure
     */
    getAccountStatement: (
      organisationId: string,
      id: string,
      query: {
        from: string;
        until: string;
        /**
         * @format int64
         * @pattern ^-?(?:0|[1-9]\d*)$
         */
        revision?: number | string;
        after?: string;
        /**
         * @format int32
         * @default 50
         * @pattern ^-?(?:0|[1-9]\d*)$
         */
        limit?: number | string;
      },
      params: RequestParams = {},
    ) =>
      this.request<
        AccountStatement,
        HttpValidationProblemDetails | ProblemDetails
      >({
        path: `/v1/organisations/${organisationId}/accounts/${id}/statement`,
        method: "GET",
        query: query,
        secure: true,
        format: "json",
        ...params,
      }),

    /**
     * No description
     *
     * @tags Reports
     * @name GetWalletValuation
     * @request GET:/v1/organisations/{organisationId}/accounts/{id}/valuation
     * @secure
     */
    getWalletValuation: (
      organisationId: string,
      id: string,
      query: {
        at: string;
        /**
         * @format int64
         * @pattern ^-?(?:0|[1-9]\d*)$
         */
        revision?: number | string;
      },
      params: RequestParams = {},
    ) =>
      this.request<
        WalletValuation,
        HttpValidationProblemDetails | ProblemDetails
      >({
        path: `/v1/organisations/${organisationId}/accounts/${id}/valuation`,
        method: "GET",
        query: query,
        secure: true,
        format: "json",
        ...params,
      }),

    /**
     * No description
     *
     * @tags Reports
     * @name GetDailyMovements
     * @request GET:/v1/organisations/{organisationId}/reports/daily-movements
     * @secure
     */
    getDailyMovements: (
      organisationId: string,
      query: {
        date: string;
        /**
         * @format int64
         * @pattern ^-?(?:0|[1-9]\d*)$
         */
        revision?: number | string;
        /** @format uuid */
        after?: string;
        /**
         * @format int32
         * @default 50
         * @pattern ^-?(?:0|[1-9]\d*)$
         */
        limit?: number | string;
        /** @format uuid */
        publicationId?: string;
      },
      params: RequestParams = {},
    ) =>
      this.request<
        DailyMovementPage,
        HttpValidationProblemDetails | ProblemDetails
      >({
        path: `/v1/organisations/${organisationId}/reports/daily-movements`,
        method: "GET",
        query: query,
        secure: true,
        format: "json",
        ...params,
      }),

    /**
     * No description
     *
     * @tags Reports
     * @name PublishDailyMovements
     * @request POST:/v1/organisations/{organisationId}/reports/daily-movements
     * @secure
     */
    publishDailyMovements: (
      organisationId: string,
      data: PublishDailyMovementsRequest,
      params: RequestParams = {},
    ) =>
      this.request<
        DailyMovementPublication,
        HttpValidationProblemDetails | ProblemDetails
      >({
        path: `/v1/organisations/${organisationId}/reports/daily-movements`,
        method: "POST",
        body: data,
        secure: true,
        type: ContentType.Json,
        format: "json",
        ...params,
      }),

    /**
     * No description
     *
     * @tags Reports
     * @name StartReportMonth
     * @request POST:/v1/organisations/{organisationId}/reports/jobs/month
     * @secure
     */
    startReportMonth: (
      organisationId: string,
      data: ReportMonthRequest,
      params: RequestParams = {},
    ) =>
      this.request<
        ReportMonthReceipt,
        HttpValidationProblemDetails | ProblemDetails
      >({
        path: `/v1/organisations/${organisationId}/reports/jobs/month`,
        method: "POST",
        body: data,
        secure: true,
        type: ContentType.Json,
        format: "json",
        ...params,
      }),

    /**
     * No description
     *
     * @tags Reports
     * @name GetReportMonth
     * @request GET:/v1/organisations/{organisationId}/reports/jobs/month
     * @secure
     */
    getReportMonth: (
      organisationId: string,
      query: {
        month: string;
        /**
         * @format int64
         * @pattern ^-?(?:0|[1-9]\d*)$
         */
        revision?: number | string;
      },
      params: RequestParams = {},
    ) =>
      this.request<
        ReportMonthStatus,
        HttpValidationProblemDetails | ProblemDetails
      >({
        path: `/v1/organisations/${organisationId}/reports/jobs/month`,
        method: "GET",
        query: query,
        secure: true,
        format: "json",
        ...params,
      }),

    /**
     * No description
     *
     * @tags Reports
     * @name GetReportJobDay
     * @request GET:/v1/organisations/{organisationId}/reports/jobs
     * @secure
     */
    getReportJobDay: (
      organisationId: string,
      query: {
        date: string;
      },
      params: RequestParams = {},
    ) =>
      this.request<ReportJobDay, HttpValidationProblemDetails | ProblemDetails>(
        {
          path: `/v1/organisations/${organisationId}/reports/jobs`,
          method: "GET",
          query: query,
          secure: true,
          format: "json",
          ...params,
        },
      ),

    /**
     * No description
     *
     * @tags Reports
     * @name StartReportJob
     * @request POST:/v1/organisations/{organisationId}/reports/jobs
     * @secure
     */
    startReportJob: (
      organisationId: string,
      data: PublishDailyMovementsRequest,
      params: RequestParams = {},
    ) =>
      this.request<
        ReportJobReceipt,
        HttpValidationProblemDetails | ProblemDetails
      >({
        path: `/v1/organisations/${organisationId}/reports/jobs`,
        method: "POST",
        body: data,
        secure: true,
        type: ContentType.Json,
        format: "json",
        ...params,
      }),

    /**
     * No description
     *
     * @tags Reports
     * @name ResumeReportJob
     * @request POST:/v1/organisations/{organisationId}/reports/jobs/{id}/resume
     * @secure
     */
    resumeReportJob: (
      organisationId: string,
      id: string,
      params: RequestParams = {},
    ) =>
      this.request<
        ReportJobReceipt,
        HttpValidationProblemDetails | ProblemDetails
      >({
        path: `/v1/organisations/${organisationId}/reports/jobs/${id}/resume`,
        method: "POST",
        secure: true,
        format: "json",
        ...params,
      }),

    /**
     * No description
     *
     * @tags Reports
     * @name GetReportJob
     * @request GET:/v1/organisations/{organisationId}/reports/jobs/{id}
     * @secure
     */
    getReportJob: (
      organisationId: string,
      id: string,
      params: RequestParams = {},
    ) =>
      this.request<
        ReportJobStatus,
        HttpValidationProblemDetails | ProblemDetails
      >({
        path: `/v1/organisations/${organisationId}/reports/jobs/${id}`,
        method: "GET",
        secure: true,
        format: "json",
        ...params,
      }),
  };
  organisations = {
    /**
     * No description
     *
     * @tags Organisations
     * @name ListAuditEvents
     * @request GET:/v1/organisations/{organisationId}/audit-events
     * @secure
     */
    listAuditEvents: (
      organisationId: string,
      query?: {
        /** @format uuid */
        after?: string;
        /**
         * @format int32
         * @default 25
         * @pattern ^-?(?:0|[1-9]\d*)$
         */
        limit?: number | string;
      },
      params: RequestParams = {},
    ) =>
      this.request<AuditPage, HttpValidationProblemDetails | ProblemDetails>({
        path: `/v1/organisations/${organisationId}/audit-events`,
        method: "GET",
        query: query,
        secure: true,
        format: "json",
        ...params,
      }),

    /**
     * No description
     *
     * @tags Organisations
     * @name CreateCurrentOrganisation
     * @request POST:/v1/organisations/current
     * @secure
     */
    createCurrentOrganisation: (
      data: CreateOrganisationRequest,
      params: RequestParams = {},
    ) =>
      this.request<
        OrganisationResponse,
        HttpValidationProblemDetails | ProblemDetails
      >({
        path: `/v1/organisations/current`,
        method: "POST",
        body: data,
        secure: true,
        type: ContentType.Json,
        format: "json",
        ...params,
      }),

    /**
     * No description
     *
     * @tags Organisations
     * @name GetCurrentOrganisation
     * @request GET:/v1/organisations/current
     * @secure
     */
    getCurrentOrganisation: (params: RequestParams = {}) =>
      this.request<OrganisationResponse, ProblemDetails>({
        path: `/v1/organisations/current`,
        method: "GET",
        secure: true,
        format: "json",
        ...params,
      }),

    /**
     * No description
     *
     * @tags Organisations
     * @name GetOrganisation
     * @request GET:/v1/organisations/{organisationId}
     * @secure
     */
    getOrganisation: (organisationId: string, params: RequestParams = {}) =>
      this.request<OrganisationResponse, ProblemDetails>({
        path: `/v1/organisations/${organisationId}`,
        method: "GET",
        secure: true,
        format: "json",
        ...params,
      }),
  };
  apiKeys = {
    /**
     * No description
     *
     * @tags ApiKeys
     * @name ListApiKeys
     * @request GET:/v1/organisations/{organisationId}/api-keys
     * @secure
     */
    listApiKeys: (organisationId: string, params: RequestParams = {}) =>
      this.request<ApiKeySummary[], ProblemDetails>({
        path: `/v1/organisations/${organisationId}/api-keys`,
        method: "GET",
        secure: true,
        format: "json",
        ...params,
      }),

    /**
     * No description
     *
     * @tags ApiKeys
     * @name CreateApiKey
     * @request POST:/v1/organisations/{organisationId}/api-keys
     * @secure
     */
    createApiKey: (
      organisationId: string,
      data: CreateApiKeyRequest,
      params: RequestParams = {},
    ) =>
      this.request<
        CreatedApiKeyResponse,
        HttpValidationProblemDetails | ProblemDetails
      >({
        path: `/v1/organisations/${organisationId}/api-keys`,
        method: "POST",
        body: data,
        secure: true,
        type: ContentType.Json,
        format: "json",
        ...params,
      }),

    /**
     * No description
     *
     * @tags ApiKeys
     * @name RevokeApiKey
     * @request DELETE:/v1/organisations/{organisationId}/api-keys/{keyId}
     * @secure
     */
    revokeApiKey: (
      organisationId: string,
      keyId: string,
      params: RequestParams = {},
    ) =>
      this.request<void, ProblemDetails>({
        path: `/v1/organisations/${organisationId}/api-keys/${keyId}`,
        method: "DELETE",
        secure: true,
        ...params,
      }),
  };
  accounts = {
    /**
     * No description
     *
     * @tags Accounts
     * @name ListAccounts
     * @request GET:/v1/organisations/{organisationId}/accounts
     * @secure
     */
    listAccounts: (
      organisationId: string,
      query?: {
        /** @format uuid */
        after?: string;
        /**
         * @format int64
         * @pattern ^-?(?:0|[1-9]\d*)$
         */
        revision?: number | string;
        /**
         * @format int32
         * @default 50
         * @pattern ^-?(?:0|[1-9]\d*)$
         */
        limit?: number | string;
      },
      params: RequestParams = {},
    ) =>
      this.request<AccountPage, HttpValidationProblemDetails | ProblemDetails>({
        path: `/v1/organisations/${organisationId}/accounts`,
        method: "GET",
        query: query,
        secure: true,
        format: "json",
        ...params,
      }),

    /**
     * No description
     *
     * @tags Accounts
     * @name CreateAccount
     * @request POST:/v1/organisations/{organisationId}/accounts
     * @secure
     */
    createAccount: (
      organisationId: string,
      data: CreateAccountRequest,
      params: RequestParams = {},
    ) =>
      this.request<
        AccountResponse,
        HttpValidationProblemDetails | ProblemDetails
      >({
        path: `/v1/organisations/${organisationId}/accounts`,
        method: "POST",
        body: data,
        secure: true,
        type: ContentType.Json,
        format: "json",
        ...params,
      }),

    /**
     * No description
     *
     * @tags Accounts
     * @name GetAccount
     * @request GET:/v1/organisations/{organisationId}/accounts/{id}
     * @secure
     */
    getAccount: (
      organisationId: string,
      id: string,
      params: RequestParams = {},
    ) =>
      this.request<
        AccountResponse,
        HttpValidationProblemDetails | ProblemDetails
      >({
        path: `/v1/organisations/${organisationId}/accounts/${id}`,
        method: "GET",
        secure: true,
        format: "json",
        ...params,
      }),

    /**
     * No description
     *
     * @tags Accounts
     * @name ArchiveAccount
     * @request POST:/v1/organisations/{organisationId}/accounts/{id}/archive
     * @secure
     */
    archiveAccount: (
      organisationId: string,
      id: string,
      params: RequestParams = {},
    ) =>
      this.request<
        AccountResponse,
        HttpValidationProblemDetails | ProblemDetails
      >({
        path: `/v1/organisations/${organisationId}/accounts/${id}/archive`,
        method: "POST",
        secure: true,
        format: "json",
        ...params,
      }),

    /**
     * No description
     *
     * @tags Accounts
     * @name RestoreAccount
     * @request POST:/v1/organisations/{organisationId}/accounts/{id}/restore
     * @secure
     */
    restoreAccount: (
      organisationId: string,
      id: string,
      params: RequestParams = {},
    ) =>
      this.request<
        AccountResponse,
        HttpValidationProblemDetails | ProblemDetails
      >({
        path: `/v1/organisations/${organisationId}/accounts/${id}/restore`,
        method: "POST",
        secure: true,
        format: "json",
        ...params,
      }),
  };
  rates = {
    /**
     * No description
     *
     * @tags Rates
     * @name QueueRatePreview
     * @request POST:/v1/organisations/{organisationId}/rates/preview-jobs
     * @secure
     */
    queueRatePreview: (
      organisationId: string,
      data: RateChangeRequest,
      params: RequestParams = {},
    ) =>
      this.request<
        CorrectionJobReceipt,
        HttpValidationProblemDetails | ProblemDetails
      >({
        path: `/v1/organisations/${organisationId}/rates/preview-jobs`,
        method: "POST",
        body: data,
        secure: true,
        type: ContentType.Json,
        format: "json",
        ...params,
      }),

    /**
     * No description
     *
     * @tags Rates
     * @name GetRatePreviewJob
     * @request GET:/v1/organisations/{organisationId}/rates/preview-jobs/{id}
     * @secure
     */
    getRatePreviewJob: (
      organisationId: string,
      id: string,
      params: RequestParams = {},
    ) =>
      this.request<
        RateJobStatus,
        HttpValidationProblemDetails | ProblemDetails
      >({
        path: `/v1/organisations/${organisationId}/rates/preview-jobs/${id}`,
        method: "GET",
        secure: true,
        format: "json",
        ...params,
      }),

    /**
     * No description
     *
     * @tags Rates
     * @name ConfirmRatePreviewJob
     * @request POST:/v1/organisations/{organisationId}/rates/preview-jobs/{id}/confirm
     * @secure
     */
    confirmRatePreviewJob: (
      organisationId: string,
      id: string,
      params: RequestParams = {},
    ) =>
      this.request<RateResponse, HttpValidationProblemDetails | ProblemDetails>(
        {
          path: `/v1/organisations/${organisationId}/rates/preview-jobs/${id}/confirm`,
          method: "POST",
          secure: true,
          format: "json",
          ...params,
        },
      ),

    /**
     * No description
     *
     * @tags Rates
     * @name ListRates
     * @request GET:/v1/organisations/{organisationId}/rates
     * @secure
     */
    listRates: (
      organisationId: string,
      query?: {
        currency?: string;
        at?: string;
        /**
         * @format int64
         * @pattern ^-?(?:0|[1-9]\d*)$
         */
        revision?: number | string;
        /** @format uuid */
        after?: string;
        /**
         * @format int32
         * @default 50
         * @pattern ^-?(?:0|[1-9]\d*)$
         */
        limit?: number | string;
      },
      params: RequestParams = {},
    ) =>
      this.request<RatePage, HttpValidationProblemDetails | ProblemDetails>({
        path: `/v1/organisations/${organisationId}/rates`,
        method: "GET",
        query: query,
        secure: true,
        format: "json",
        ...params,
      }),

    /**
     * No description
     *
     * @tags Rates
     * @name PreviewRate
     * @request POST:/v1/organisations/{organisationId}/rates/preview
     * @secure
     */
    previewRate: (
      organisationId: string,
      data: RateChangeRequest,
      params: RequestParams = {},
    ) =>
      this.request<
        RatePreviewResponse,
        HttpValidationProblemDetails | ProblemDetails
      >({
        path: `/v1/organisations/${organisationId}/rates/preview`,
        method: "POST",
        body: data,
        secure: true,
        type: ContentType.Json,
        format: "json",
        ...params,
      }),

    /**
     * No description
     *
     * @tags Rates
     * @name ConfirmRate
     * @request POST:/v1/organisations/{organisationId}/rates/confirm
     * @secure
     */
    confirmRate: (
      organisationId: string,
      data: ConfirmRateRequest,
      params: RequestParams = {},
    ) =>
      this.request<RateResponse, HttpValidationProblemDetails | ProblemDetails>(
        {
          path: `/v1/organisations/${organisationId}/rates/confirm`,
          method: "POST",
          body: data,
          secure: true,
          type: ContentType.Json,
          format: "json",
          ...params,
        },
      ),
  };
}
