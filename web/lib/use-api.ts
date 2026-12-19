"use client";

import { useAuth } from "@clerk/react";
import { useEffect, useMemo } from "react";
import { createApi } from "@/lib/api";
import { validateApiUrl } from "@/lib/api-config";
import type { Api, FullRequestParams } from "@/lib/generated/api";

export { validateApiUrl } from "@/lib/api-config";

export function useApi(): Api<unknown> {
  const { getToken, userId, orgId, isLoaded, isSignedIn } = useAuth();
  const baseUrl = validateApiUrl(process.env.NEXT_PUBLIC_API_URL);
  const scope = useMemo(() => {
    const lifetime = { active: true, requests: new Set<AbortController>() };
    const assertActive = () => {
      if (!lifetime.active)
        throw new DOMException("Identity changed", "AbortError");
    };
    const api = createApi(baseUrl, async () => {
      assertActive();
      if (!isLoaded || !isSignedIn || !userId) return null;
      const token = await getToken({
        organizationId: orgId ?? undefined,
        skipCache: true,
      });
      assertActive();
      return token;
    });
    const request = api.request;
    api.request = async <T, E>(params: FullRequestParams) => {
      assertActive();
      const controller = new AbortController();
      lifetime.requests.add(controller);
      const signal = params.signal
        ? AbortSignal.any([params.signal, controller.signal])
        : controller.signal;
      try {
        signal.throwIfAborted();
        const response = await request<T, E>({ ...params, signal });
        signal.throwIfAborted();
        return response;
      } finally {
        lifetime.requests.delete(controller);
      }
    };
    return {
      api,
      activate: () => {
        lifetime.active = true;
      },
      deactivate: () => {
        lifetime.active = false;
        for (const controller of lifetime.requests) controller.abort();
        lifetime.requests.clear();
      },
    };
  }, [baseUrl, getToken, isLoaded, isSignedIn, orgId, userId]);

  useEffect(() => {
    scope.activate();
    return scope.deactivate;
  }, [scope]);
  return scope.api;
}
