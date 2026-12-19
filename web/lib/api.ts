import { Api, ContentType, type FullRequestParams } from "@/lib/generated/api";

export class ApiError extends Error {
  constructor(
    public readonly status: number,
    message: string,
    public readonly code?: string,
    public readonly fieldErrors: Record<string, string[]> = {},
  ) {
    super(message);
    this.name = "ApiError";
  }
}

function readFieldErrors(
  status: number,
  value: unknown,
): Record<string, string[]> {
  if (value === undefined) return {};
  if (typeof value !== "object" || value === null || Array.isArray(value)) {
    throw new ApiError(status, "The API returned invalid field errors");
  }
  const entries: [string, string[]][] = [];
  for (const [field, messages] of Object.entries(value)) {
    if (
      !Array.isArray(messages) ||
      !messages.every(
        (message): message is string => typeof message === "string",
      )
    ) {
      throw new ApiError(status, "The API returned invalid field errors");
    }
    entries.push([field, messages]);
  }
  // Field names are untrusted data, including "__proto__".
  return Object.fromEntries(entries);
}

export function createApi(
  baseUrl: string,
  getToken: () => Promise<string | null>,
): Api<unknown> {
  const api = new Api<unknown>({
    baseUrl,
    customFetch: async (input, init) => {
      init?.signal?.throwIfAborted();
      const token = await getToken();
      init?.signal?.throwIfAborted();
      if (!token) throw new Error("Sign in is required");
      const headers = new Headers(init?.headers);
      headers.set("Authorization", `Bearer ${token}`);
      const response = await fetch(input, { ...init, headers });
      if (!response.ok) {
        let body: unknown;
        try {
          body = await response.json();
        } catch (error) {
          if (error instanceof SyntaxError) {
            throw new ApiError(
              response.status,
              "The API returned an invalid error response",
            );
          }
          throw error;
        }
        if (
          typeof body !== "object" ||
          body === null ||
          Array.isArray(body) ||
          !("title" in body) ||
          typeof body.title !== "string" ||
          body.title.trim().length === 0
        ) {
          throw new ApiError(
            response.status,
            "The API returned an invalid error response",
          );
        }
        throw new ApiError(
          response.status,
          body.title,
          "code" in body && typeof body.code === "string"
            ? body.code
            : undefined,
          readFieldErrors(
            response.status,
            "errors" in body ? body.errors : undefined,
          ),
        );
      }
      return response;
    },
  });

  const cancellations = new Map<
    NonNullable<FullRequestParams["cancelToken"]>,
    { controller: AbortController; requests: number }
  >();
  api.abortRequest = (token) => {
    const scope = cancellations.get(token);
    cancellations.delete(token);
    scope?.controller.abort();
  };
  const request = api.request;
  api.request = async <T, E>(params: FullRequestParams) => {
    const { cancelToken, ...options } = params;
    let scope: { controller: AbortController; requests: number } | undefined;
    if (cancelToken !== undefined && cancelToken !== null) {
      scope = cancellations.get(cancelToken);
      if (!scope) {
        scope = { controller: new AbortController(), requests: 0 };
        cancellations.set(cancelToken, scope);
      }
      scope.requests++;
    }
    try {
      const signal = scope
        ? options.signal
          ? AbortSignal.any([options.signal, scope.controller.signal])
          : scope.controller.signal
        : options.signal;
      signal?.throwIfAborted();
      const headers = new Headers(options.headers);
      // The generated body formatter sets Content-Type; avoid a case-variant duplicate.
      if (options.type && options.type !== ContentType.FormData) {
        headers.delete("Content-Type");
      }
      // Own cancel tokens here: generated transport otherwise replaces the caller signal.
      const response = await request<T, E>({
        ...options,
        signal,
        headers: Object.fromEntries(headers),
      });
      // The generator captures decoding failures even for successful HTTP statuses.
      if (response.error !== null) {
        if (
          options.format === "json" &&
          response.error instanceof SyntaxError
        ) {
          throw new ApiError(
            response.status,
            "The API returned invalid success JSON",
          );
        }
        throw response.error;
      }
      signal?.throwIfAborted();
      return response;
    } finally {
      if (
        scope &&
        --scope.requests === 0 &&
        cancellations.get(cancelToken!) === scope
      ) {
        cancellations.delete(cancelToken!);
      }
    }
  };
  return api;
}
