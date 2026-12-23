import { NextResponse } from "next/server";

const DEFAULT_SANDBOX_TENANT_ID = "00000000-0000-4000-a100-000000000001";

export async function GET() {
  const defaultTenantId =
    process.env.BOTIA_DEFAULT_TENANT_ID?.trim() || DEFAULT_SANDBOX_TENANT_ID;
  const hasServerApiKey = Boolean(process.env.BOTIA_API_KEY?.trim());
  const apiUrlConfigured = Boolean(process.env.BOTIA_API_URL?.trim());

  return NextResponse.json({
    default_tenant_id: defaultTenantId,
    has_server_api_key: hasServerApiKey,
    api_url_configured: apiUrlConfigured,
  });
}
