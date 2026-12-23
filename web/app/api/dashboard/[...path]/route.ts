import { NextRequest, NextResponse } from "next/server";

const ALLOWED_PATH_PATTERN =
  /^tenants\/[0-9a-fA-F-]{36}\/(bots(\/[0-9a-fA-F-]{36}(\/preview)?)?|products(\/(import|[0-9a-fA-F-]{36}))?)$/;

const getBackendBaseUrl = (): string => {
  const rawUrl = process.env.BOTIA_API_URL?.trim() || "http://localhost:5000";
  return rawUrl.replace(/\/+$/, "");
};

const forwardRequest = async (
  request: NextRequest,
  context: { params: Promise<{ path: string[] }> },
) => {
  const { path } = await context.params;
  const joinedPath = path.join("/");

  // Restrict proxy to known BotIA tenant configuration endpoints
  if (!ALLOWED_PATH_PATTERN.test(joinedPath)) {
    return NextResponse.json(
      { error: "Ruta de configuracion no permitida." },
      { status: 400 },
    );
  }

  const apiKey = process.env.BOTIA_API_KEY?.trim() || "";
  if (!apiKey) {
    return NextResponse.json(
      {
        error:
          "Falta configurar BOTIA_API_KEY en el servidor Next.js (web/.env.local).",
      },
      { status: 500 },
    );
  }

  const targetUrl = `${getBackendBaseUrl()}/api/${joinedPath}`;
  const incomingContentType = request.headers.get("content-type") || "";
  const isMultipart = incomingContentType.includes("multipart/form-data");
  const hasBody = request.method !== "GET" && request.method !== "HEAD";

  try {
    const headers: Record<string, string> = {
      "X-Api-Key": apiKey,
    };

    let body: BodyInit | undefined;
    if (hasBody) {
      if (isMultipart) {
        body = await request.formData();
      } else {
        headers["Content-Type"] = "application/json";
        body = await request.text();
      }
    } else {
      headers["Content-Type"] = "application/json";
    }

    const upstreamResponse = await fetch(targetUrl, {
      method: request.method,
      headers,
      body,
      cache: "no-store",
    });

    const responseText = await upstreamResponse.text();
    const contentType =
      upstreamResponse.headers.get("content-type") || "application/json";

    if (upstreamResponse.status === 404 && joinedPath.endsWith("/products/import")) {
      return NextResponse.json(
        {
          error:
            "El backend aun no tiene habilitado el endpoint /products/import para procesar archivos Excel/PDF.",
        },
        { status: 501 },
      );
    }

    return new NextResponse(responseText, {
      status: upstreamResponse.status,
      headers: {
        "Content-Type": contentType,
      },
    });
  } catch {
    return NextResponse.json(
      {
        error:
          "No se pudo conectar con bot-ia/Api. Verifica que el backend este corriendo.",
      },
      { status: 502 },
    );
  }
};

export async function GET(
  request: NextRequest,
  context: { params: Promise<{ path: string[] }> },
) {
  return forwardRequest(request, context);
}

export async function POST(
  request: NextRequest,
  context: { params: Promise<{ path: string[] }> },
) {
  return forwardRequest(request, context);
}

export async function PUT(
  request: NextRequest,
  context: { params: Promise<{ path: string[] }> },
) {
  return forwardRequest(request, context);
}
