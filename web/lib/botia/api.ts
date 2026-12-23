import type {
  AuthLoginPayload,
  AuthRegisterPayload,
  BotResponse,
  BotWriteRequest,
  PanelServerConfig,
  PreviewRequest,
  PreviewResponse,
  ProductResponse,
  ProductWriteRequest,
} from "./types";

export class DashboardApiError extends Error {
  public readonly status: number;

  public constructor(message: string, status: number) {
    super(message);
    this.name = "DashboardApiError";
    this.status = status;
  }
}

const requestJson = async <T>(
  url: string,
  options: RequestInit = {},
): Promise<T> => {
  const isFormData = options.body instanceof FormData;
  const headers: Record<string, string> = isFormData
    ? {}
    : { "Content-Type": "application/json" };

  const response = await fetch(url, {
    ...options,
    headers: {
      ...headers,
      ...(options.headers ?? {}),
    },
    cache: "no-store",
  });

  const text = await response.text();
  let parsed: unknown = null;

  if (text.length > 0) {
    try {
      parsed = JSON.parse(text);
    } catch {
      parsed = null;
    }
  }

  if (!response.ok) {
    const errorMessage =
      parsed &&
      typeof parsed === "object" &&
      "error" in parsed &&
      typeof parsed.error === "string"
        ? parsed.error
        : `Error HTTP ${response.status} al comunicarse con el servidor.`;
    throw new DashboardApiError(errorMessage, response.status);
  }

  return parsed as T;
};

export const getDashboardServerConfig = async (): Promise<PanelServerConfig> => {
  return requestJson<PanelServerConfig>("/api/dashboard/config");
};

export const listBots = async (tenantId: string): Promise<BotResponse[]> => {
  return requestJson<BotResponse[]>(
    `/api/dashboard/tenants/${tenantId}/bots`,
    { method: "GET" },
  );
};

export const createBot = async (
  tenantId: string,
  payload: BotWriteRequest,
): Promise<BotResponse> => {
  return requestJson<BotResponse>(`/api/dashboard/tenants/${tenantId}/bots`, {
    method: "POST",
    body: JSON.stringify(payload),
  });
};

export const updateBot = async (
  tenantId: string,
  botId: string,
  payload: BotWriteRequest,
): Promise<BotResponse> => {
  return requestJson<BotResponse>(
    `/api/dashboard/tenants/${tenantId}/bots/${botId}`,
    {
      method: "PUT",
      body: JSON.stringify(payload),
    },
  );
};

export const previewBot = async (
  tenantId: string,
  botId: string,
  payload: PreviewRequest,
): Promise<PreviewResponse> => {
  return requestJson<PreviewResponse>(
    `/api/dashboard/tenants/${tenantId}/bots/${botId}/preview`,
    {
      method: "POST",
      body: JSON.stringify(payload),
    },
  );
};

export const listProducts = async (
  tenantId: string,
): Promise<ProductResponse[]> => {
  return requestJson<ProductResponse[]>(
    `/api/dashboard/tenants/${tenantId}/products`,
    { method: "GET" },
  );
};

export const createProduct = async (
  tenantId: string,
  payload: ProductWriteRequest,
): Promise<ProductResponse> => {
  return requestJson<ProductResponse>(
    `/api/dashboard/tenants/${tenantId}/products`,
    {
      method: "POST",
      body: JSON.stringify(payload),
    },
  );
};

export const updateProduct = async (
  tenantId: string,
  productId: string,
  payload: ProductWriteRequest,
): Promise<ProductResponse> => {
  return requestJson<ProductResponse>(
    `/api/dashboard/tenants/${tenantId}/products/${productId}`,
    {
      method: "PUT",
      body: JSON.stringify(payload),
    },
  );
};

export const importProductsFile = async (
  tenantId: string,
  file: File,
): Promise<{ imported_count: number; message?: string }> => {
  const formData = new FormData();
  formData.append("file", file);

  return requestJson<{ imported_count: number; message?: string }>(
    `/api/dashboard/tenants/${tenantId}/products/import`,
    {
      method: "POST",
      body: formData,
    },
  );
};

export const loginUser = async (
  payload: AuthLoginPayload,
): Promise<{ redirect_to?: string; message?: string }> => {
  return requestJson<{ redirect_to?: string; message?: string }>(
    "/api/auth/login",
    {
      method: "POST",
      body: JSON.stringify(payload),
    },
  );
};

export const registerUser = async (
  payload: AuthRegisterPayload,
): Promise<{ redirect_to?: string; message?: string }> => {
  return requestJson<{ redirect_to?: string; message?: string }>(
    "/api/auth/register",
    {
      method: "POST",
      body: JSON.stringify(payload),
    },
  );
};
