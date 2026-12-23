import { NextResponse } from "next/server";

const getBackendBaseUrl = (): string => {
  const rawUrl = process.env.BOTIA_API_URL?.trim() || "http://localhost:5000";
  return rawUrl.replace(/\/+$/, "");
};

export async function GET() {
  try {
    const probeResponse = await fetch(`${getBackendBaseUrl()}/api/auth/google`, {
      method: "GET",
      redirect: "manual",
      cache: "no-store",
    });

    if (probeResponse.status >= 300 && probeResponse.status < 400) {
      const location = probeResponse.headers.get("location");
      if (location) {
        return NextResponse.redirect(location);
      }
    }

    return NextResponse.json(
      {
        error:
          "El acceso con Google estara disponible en cuanto el backend habilite /api/auth/google.",
      },
      { status: 501 },
    );
  } catch {
    return NextResponse.json(
      {
        error:
          "No se pudo conectar con el servidor para iniciar con Google.",
      },
      { status: 502 },
    );
  }
}
