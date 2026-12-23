import { NextRequest, NextResponse } from "next/server";

const getBackendBaseUrl = (): string => {
  const rawUrl = process.env.BOTIA_API_URL?.trim() || "http://localhost:5000";
  return rawUrl.replace(/\/+$/, "");
};

export async function POST(request: NextRequest) {
  const bodyText = await request.text();

  try {
    const upstreamResponse = await fetch(
      `${getBackendBaseUrl()}/api/auth/login`,
      {
        method: "POST",
        headers: { "Content-Type": "application/json" },
        body: bodyText,
        cache: "no-store",
      },
    );

    if (upstreamResponse.status === 404) {
      return NextResponse.json(
        {
          error:
            "El inicio de sesion estara activo en cuanto el backend habilite POST /api/auth/login.",
        },
        { status: 501 },
      );
    }

    const responseText = await upstreamResponse.text();
    const contentType =
      upstreamResponse.headers.get("content-type") || "application/json";

    return new NextResponse(responseText, {
      status: upstreamResponse.status,
      headers: { "Content-Type": contentType },
    });
  } catch {
    return NextResponse.json(
      {
        error:
          "No se pudo conectar con el servidor de autenticacion. Verifica que bot-ia/Api este corriendo.",
      },
      { status: 502 },
    );
  }
}
