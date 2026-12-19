import { describe, expect, it, vi } from "vitest";
import { ApiError, createApi } from "@/lib/api";
import type { MeResponse } from "@/lib/generated/api";

const baseUrl = "https://api.alizep.test";
const me: MeResponse = {
  clerkUserId: "user_test",
  activeClerkOrganisationId: null,
  role: null,
};

function mockProblem(status: number, body: unknown) {
  return vi
    .spyOn(globalThis, "fetch")
    .mockResolvedValue(Response.json(body, { status }));
}

describe("authenticated API boundary", () => {
  it.each(["", 0, "shared", Symbol("shared")])(
    "keeps token %s cancellable until all sharing requests settle",
    async (cancelToken) => {
      const signals: AbortSignal[] = [];
      const finish: (() => void)[] = [];
      vi.spyOn(globalThis, "fetch").mockImplementation((_input, init) => {
        const signal = init!.signal!;
        signals.push(signal);
        return new Promise<Response>((resolve, reject) => {
          finish.push(() => resolve(Response.json(me)));
          signal.addEventListener("abort", () => reject(signal.reason), {
            once: true,
          });
        });
      });
      const api = createApi(baseUrl, async () => "token");
      const first = api.identity.getMe({ cancelToken });
      const second = api.identity.getMe({
        cancelToken,
        signal: new AbortController().signal,
      });
      const rejected = expect(second).rejects.toMatchObject({
        name: "AbortError",
      });
      await vi.waitFor(() => expect(signals).toHaveLength(2));
      finish[0]();
      await first;
      api.abortRequest(cancelToken);
      expect(signals[1].aborted).toBe(true);
      await rejected;
    },
  );

  it("old aborted completion does not remove a reused token's cancellation", async () => {
    let release!: (token: string) => void;
    const getToken = vi
      .fn()
      .mockReturnValueOnce(
        new Promise<string>((resolve) => {
          release = resolve;
        }),
      )
      .mockResolvedValue("token");
    let signal: AbortSignal;
    const fetcher = vi
      .spyOn(globalThis, "fetch")
      .mockImplementation((_input, init) => {
        signal = init!.signal!;
        return new Promise<Response>((_resolve, reject) => {
          signal.addEventListener("abort", () => reject(signal.reason), {
            once: true,
          });
        });
      });
    const api = createApi(baseUrl, getToken);
    const first = api.identity.getMe({ cancelToken: "reuse" });
    const firstRejected = expect(first).rejects.toMatchObject({
      name: "AbortError",
    });
    api.abortRequest("reuse");
    const second = api.identity.getMe({ cancelToken: "reuse" });
    const secondRejected = expect(second).rejects.toMatchObject({
      name: "AbortError",
    });
    await vi.waitFor(() => expect(fetcher).toHaveBeenCalledOnce());
    release("late");
    await firstRejected;
    api.abortRequest("reuse");
    expect(signal!.aborted).toBe(true);
    await secondRejected;
    expect(fetcher).toHaveBeenCalledOnce();
  });

  it("does not fetch or retain a token for an already-aborted caller", async () => {
    const caller = new AbortController();
    caller.abort();
    const getToken = vi.fn().mockResolvedValue("token");
    const fetcher = vi.spyOn(globalThis, "fetch");
    const api = createApi(baseUrl, getToken);
    await expect(
      api.identity.getMe({ cancelToken: "early", signal: caller.signal }),
    ).rejects.toMatchObject({ name: "AbortError" });
    expect(getToken).not.toHaveBeenCalled();
    expect(fetcher).not.toHaveBeenCalled();
    const abort = vi.spyOn(AbortController.prototype, "abort");
    api.abortRequest("early");
    expect(abort).not.toHaveBeenCalled();
  });

  describe.each(["caller", "token"] as const)(
    "%s cancellation with both options",
    (source) => {
      it.each(["transport", "success-body", "error-body"] as const)(
        "aborts during %s",
        async (stage) => {
          const caller = new AbortController();
          let signal: AbortSignal;
          const pending = vi.fn(
            () =>
              new Promise<never>((_resolve, reject) => {
                signal.addEventListener("abort", () => reject(signal.reason), {
                  once: true,
                });
              }),
          );
          vi.spyOn(globalThis, "fetch").mockImplementation(
            async (_input, init) => {
              signal = init!.signal!;
              if (stage === "transport") return pending();
              const response = Response.json(me, {
                status: stage === "error-body" ? 400 : 200,
              });
              if (stage === "error-body")
                vi.spyOn(response, "json").mockImplementation(pending);
              else {
                const body = response.clone();
                vi.spyOn(body, "json").mockImplementation(pending);
                vi.spyOn(response, "clone").mockReturnValue(body);
              }
              return response;
            },
          );
          const api = createApi(baseUrl, async () => "token");
          const result = api.identity.getMe({
            signal: caller.signal,
            cancelToken: "both",
          });
          const rejected = expect(result).rejects.toMatchObject({
            name: "AbortError",
          });
          await vi.waitFor(() => expect(pending).toHaveBeenCalledOnce());
          if (source === "caller") caller.abort();
          else api.abortRequest("both");
          expect(signal!.aborted).toBe(true);
          await rejected;
        },
      );
    },
  );

  it.each(["token", "network", "problem", "body", "success"] as const)(
    "releases cancellation ownership after %s completion",
    async (stage) => {
      const error = new Error("Synthetic failure");
      const fetcher = vi
        .spyOn(globalThis, "fetch")
        .mockImplementation(async () => {
          if (stage === "network") throw error;
          if (stage === "problem")
            return Response.json({ title: "Rejected" }, { status: 400 });
          if (stage === "body") return new Response("{", { status: 200 });
          return Response.json(me);
        });
      const api = createApi(baseUrl, async () => {
        if (stage === "token") throw error;
        return "token";
      });
      const result = api.identity.getMe({
        signal: new AbortController().signal,
        cancelToken: "cleanup",
      });
      if (stage === "success") await result;
      else await expect(result).rejects.toThrow();
      const abort = vi.spyOn(AbortController.prototype, "abort");
      api.abortRequest("cleanup");
      expect(abort).not.toHaveBeenCalled();
      if (stage !== "token")
        expect(fetcher.mock.calls[0][1]?.signal?.aborted).toBe(false);
    },
  );

  it.each([null, ""])("does not send without a token (%s)", async (token) => {
    const transport = vi.spyOn(globalThis, "fetch");
    const api = createApi(baseUrl, async () => token);

    await expect(api.identity.getMe()).rejects.toThrow("Sign in is required");
    expect(transport).not.toHaveBeenCalled();
  });

  it("uses a fresh bearer token and preserves the generated response envelope", async () => {
    const getToken = vi
      .fn()
      .mockResolvedValueOnce("first")
      .mockResolvedValueOnce("second");
    const transport = vi
      .spyOn(globalThis, "fetch")
      .mockImplementation(async () => Response.json(me));
    const api = createApi(baseUrl, getToken);

    const response = await api.identity.getMe({
      headers: { Authorization: "Bearer stale", "X-Request-Id": "request-1" },
    });
    const data: MeResponse = response.data;
    expect(data).toEqual(me);
    expect(response.status).toBe(200);
    expect(transport.mock.calls[0][0]).toBe(`${baseUrl}/v1/me`);
    const headers = new Headers(transport.mock.calls[0][1]?.headers);
    expect(headers.get("Authorization")).toBe("Bearer first");
    expect(headers.get("X-Request-Id")).toBe("request-1");

    await api.identity.getMe();
    expect(
      new Headers(transport.mock.calls[1][1]?.headers).get("Authorization"),
    ).toBe("Bearer second");
    expect(getToken).toHaveBeenCalledTimes(2);
  });

  it("preserves the caller's abort signal", async () => {
    const controller = new AbortController();
    const transport = vi
      .spyOn(globalThis, "fetch")
      .mockResolvedValue(Response.json(me));
    await createApi(baseUrl, async () => "token").identity.getMe({
      signal: controller.signal,
    });
    expect(transport.mock.calls[0][1]?.signal).toBe(controller.signal);
  });

  it.each([
    [
      "record",
      {
        Authorization: "Bearer stale",
        "Content-Type": "text/plain",
        "X-Request-Id": "request-1",
        "Idempotency-Key": "mutation-1",
      },
    ],
    [
      "Headers",
      new Headers({
        Authorization: "Bearer stale",
        "Content-Type": "text/plain",
        "X-Request-Id": "request-1",
        "Idempotency-Key": "mutation-1",
      }),
    ],
    [
      "tuples",
      [
        ["Authorization", "Bearer stale"],
        ["Content-Type", "text/plain"],
        ["X-Request-Id", "request-1"],
        ["Idempotency-Key", "mutation-1"],
      ],
    ],
  ] satisfies [string, HeadersInit][])(
    "preserves %s caller headers on a JSON mutation and replaces Authorization",
    async (_kind, headers) => {
      const transport = vi
        .spyOn(globalThis, "fetch")
        .mockResolvedValue(Response.json({}, { status: 201 }));
      await createApi(
        baseUrl,
        async () => "fresh",
      ).organisations.createCurrentOrganisation(
        { baseCurrency: "XAF", timeZone: "Africa/Douala" },
        { headers },
      );
      const sent = new Headers(transport.mock.calls[0][1]?.headers);
      expect(Object.fromEntries(sent)).toEqual({
        authorization: "Bearer fresh",
        "content-type": "application/json",
        "idempotency-key": "mutation-1",
        "x-request-id": "request-1",
      });
      expect(new Headers(headers).get("Authorization")).toBe("Bearer stale");
      expect(transport).toHaveBeenCalledTimes(1);
    },
  );

  describe.each([200, 201])("successful HTTP %s body decoding", (status) => {
    it.each([
      new DOMException("Aborted after headers", "AbortError"),
      new TypeError("Body stream failed after headers"),
    ])("rejects with the original failure: %s", async (error) => {
      const response = Response.json({}, { status });
      const body = response.clone();
      vi.spyOn(body, "json").mockRejectedValue(error);
      vi.spyOn(response, "clone").mockReturnValue(body);
      const transport = vi
        .spyOn(globalThis, "fetch")
        .mockResolvedValue(response);
      await expect(
        createApi(
          baseUrl,
          async () => "token",
        ).organisations.createCurrentOrganisation({
          baseCurrency: "XAF",
          timeZone: "Africa/Douala",
        }),
      ).rejects.toBe(error);
      expect(transport).toHaveBeenCalledTimes(1);
    });

    it("keeps generated cancellation active during a successful response body read", async () => {
      const error = new DOMException("Aborted during body read", "AbortError");
      const response = Response.json(me, { status });
      const body = response.clone();
      const read = vi.spyOn(body, "json");
      vi.spyOn(response, "clone").mockReturnValue(body);
      vi.spyOn(globalThis, "fetch").mockImplementation(async (_input, init) => {
        read.mockImplementation(
          () =>
            new Promise((_resolve, reject) => {
              init?.signal?.addEventListener("abort", () => reject(error), {
                once: true,
              });
            }),
        );
        return response;
      });
      const api = createApi(baseUrl, async () => "token");
      const result = api.identity.getMe({ cancelToken: "pending-body" });
      const rejected = expect(result).rejects.toBe(error);
      await vi.waitFor(() => expect(read).toHaveBeenCalledOnce());
      api.abortRequest("pending-body");
      await rejected;
    });

    it("explicitly rejects a SyntaxError instead of fulfilling the DTO envelope", async () => {
      const response = Response.json({}, { status });
      const body = response.clone();
      vi.spyOn(body, "json").mockRejectedValue(new SyntaxError("Invalid JSON"));
      vi.spyOn(response, "clone").mockReturnValue(body);
      vi.spyOn(globalThis, "fetch").mockResolvedValue(response);
      await expect(
        createApi(baseUrl, async () => "token").identity.getMe(),
      ).rejects.toMatchObject({
        name: "ApiError",
        status,
        message: "The API returned invalid success JSON",
      });
    });

    it.each(["{", "<html>Proxy response</html>", ""])(
      "rejects actual malformed JSON (%s)",
      async (body) => {
        vi.spyOn(globalThis, "fetch").mockResolvedValue(
          new Response(body, { status }),
        );
        await expect(
          createApi(baseUrl, async () => "token").identity.getMe(),
        ).rejects.toMatchObject({
          name: "ApiError",
          status,
          message: "The API returned invalid success JSON",
        });
      },
    );

    it("retains valid JSON and response metadata in the typed envelope", async () => {
      vi.spyOn(globalThis, "fetch").mockResolvedValue(
        Response.json(me, {
          status,
          headers: { "X-Request-Id": "response-1" },
        }),
      );
      const response = await createApi(
        baseUrl,
        async () => "token",
      ).identity.getMe();
      const data: MeResponse = response.data;
      expect(data).toEqual(me);
      expect(response.status).toBe(status);
      expect(response.error).toBeNull();
      expect(response.headers.get("X-Request-Id")).toBe("response-1");
    });
  });

  it.each([
    new DOMException("The request was aborted", "AbortError"),
    new TypeError("Failed to fetch"),
  ])("preserves transport failures: %s", async (error) => {
    const transport = vi.spyOn(globalThis, "fetch").mockRejectedValue(error);
    await expect(
      createApi(baseUrl, async () => "token").identity.getMe(),
    ).rejects.toBe(error);
    expect(transport).toHaveBeenCalledTimes(1);
  });

  it("does not relabel token provider failures or send a request", async () => {
    const error = new Error("Token provider unavailable");
    const transport = vi.spyOn(globalThis, "fetch");
    await expect(
      createApi(baseUrl, async () => {
        throw error;
      }).identity.getMe(),
    ).rejects.toBe(error);
    expect(transport).not.toHaveBeenCalled();
  });

  it.each([
    [401, "Sign in is required", "unauthenticated"],
    [403, "Access is denied", "forbidden"],
    [503, "Service is temporarily unavailable", "dependency_unavailable"],
  ])(
    "validates ProblemDetails with HTTP status %s",
    async (status, title, code) => {
      mockProblem(status as number, {
        title,
        code,
        status: 999,
        detail: "Not for display",
      });
      await expect(
        createApi(baseUrl, async () => "token").identity.getMe(),
      ).rejects.toMatchObject({
        name: "ApiError",
        status,
        message: title,
        code,
        fieldErrors: {},
      });
    },
  );

  it("exposes validated field errors", async () => {
    const errors = {
      baseCurrency: ["Choose a supported currency"],
      timeZone: ["Required"],
    };
    mockProblem(400, {
      title: "Validation failed",
      code: "validation_failed",
      errors,
    });
    await expect(
      createApi(
        baseUrl,
        async () => "token",
      ).organisations.createCurrentOrganisation({
        baseCurrency: "",
        timeZone: "",
      }),
    ).rejects.toMatchObject({ status: 400, fieldErrors: errors });
  });

  it.each([
    null,
    [],
    "invalid",
    { name: "invalid" },
    { name: [42] },
    { name: [null] },
  ])("rejects malformed field errors (%j)", async (errors) => {
    mockProblem(400, { title: "Validation failed", errors });
    await expect(
      createApi(baseUrl, async () => "token").identity.getMe(),
    ).rejects.toMatchObject({
      status: 400,
      message: "The API returned invalid field errors",
    });
  });

  it("treats special field names as data, not object prototype setters", async () => {
    mockProblem(
      400,
      JSON.parse(
        '{"title":"Validation failed","errors":{"__proto__":["Invalid"]}}',
      ),
    );
    try {
      await createApi(baseUrl, async () => "token").identity.getMe();
      expect.fail("Expected validation failure");
    } catch (error) {
      expect(error).toBeInstanceOf(ApiError);
      const fields = (error as ApiError).fieldErrors;
      expect(Object.hasOwn(fields, "__proto__")).toBe(true);
      expect(fields["__proto__"]).toEqual(["Invalid"]);
      expect(Object.getPrototypeOf(fields)).toBe(Object.prototype);
    }
  });

  it.each([
    null,
    [],
    "invalid",
    {},
    { title: 42 },
    { title: "" },
    { title: "  " },
  ])("rejects malformed ProblemDetails (%j)", async (body) => {
    mockProblem(503, body);
    await expect(
      createApi(baseUrl, async () => "token").identity.getMe(),
    ).rejects.toMatchObject({
      status: 503,
      message: "The API returned an invalid error response",
    });
  });

  it.each(["<html>Proxy failure</html>", "{", ""])(
    "rejects invalid JSON errors (%s)",
    async (body) => {
      vi.spyOn(globalThis, "fetch").mockResolvedValue(
        new Response(body, { status: 502 }),
      );
      await expect(
        createApi(baseUrl, async () => "token").identity.getMe(),
      ).rejects.toMatchObject({
        status: 502,
        message: "The API returned an invalid error response",
      });
    },
  );

  it("ignores a non-string optional problem code", async () => {
    mockProblem(403, { title: "Access is denied", code: { unexpected: true } });
    await expect(
      createApi(baseUrl, async () => "token").identity.getMe(),
    ).rejects.toMatchObject({ code: undefined, message: "Access is denied" });
  });

  it.each([
    new DOMException("The request was aborted", "AbortError"),
    new TypeError("Body stream failed"),
  ])("preserves error-body read failures: %s", async (error) => {
    const response = new Response(null, { status: 503 });
    vi.spyOn(response, "json").mockRejectedValue(error);
    vi.spyOn(globalThis, "fetch").mockResolvedValue(response);
    await expect(
      createApi(baseUrl, async () => "token").identity.getMe(),
    ).rejects.toBe(error);
  });

  it.each(["post", "delete"] as const)(
    "does not retry failed %s mutations",
    async (method) => {
      const transport = mockProblem(503, {
        title: "Service is temporarily unavailable",
      });
      const api = createApi(baseUrl, async () => "token");
      const operation =
        method === "post"
          ? api.apiKeys.createApiKey("org-id", {
              name: "Integration",
              scopes: ["financial:read"],
            })
          : api.apiKeys.revokeApiKey("org-id", "key-id");
      await expect(operation).rejects.toBeInstanceOf(ApiError);
      expect(transport).toHaveBeenCalledTimes(1);
      expect(transport.mock.calls[0][1]?.method).toBe(method.toUpperCase());
    },
  );

  it("does not retry a mutation after a network failure", async () => {
    const error = new TypeError("Failed to fetch");
    const transport = vi.spyOn(globalThis, "fetch").mockRejectedValue(error);
    await expect(
      createApi(
        baseUrl,
        async () => "token",
      ).organisations.createCurrentOrganisation({
        baseCurrency: "XAF",
        timeZone: "Africa/Douala",
      }),
    ).rejects.toBe(error);
    expect(transport).toHaveBeenCalledTimes(1);
  });

  it("supports the generated 204 revocation response", async () => {
    const empty = new Response(null, { status: 204 });
    const parse = vi.spyOn(empty, "json");
    const clone = vi.spyOn(empty, "clone");
    vi.spyOn(globalThis, "fetch").mockResolvedValue(empty);
    const response = await createApi(
      baseUrl,
      async () => "token",
    ).apiKeys.revokeApiKey("org-id", "key-id");
    expect(response.status).toBe(204);
    expect(response.error).toBeNull();
    expect(parse).not.toHaveBeenCalled();
    expect(clone).not.toHaveBeenCalled();
  });
});
