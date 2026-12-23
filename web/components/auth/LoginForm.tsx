"use client";

import Image from "next/image";
import Link from "next/link";
import { useRouter } from "next/navigation";
import { useId, useState } from "react";
import { FcGoogle } from "react-icons/fc";
import { LuEye, LuEyeOff, LuLogIn } from "react-icons/lu";
import { loginUser } from "@/lib/botia/api";

export const LoginForm = () => {
  const router = useRouter();
  const identifierId = useId();
  const passwordId = useId();

  const [identifier, setIdentifier] = useState("");
  const [password, setPassword] = useState("");
  const [showPassword, setShowPassword] = useState(false);
  const [isSubmitting, setIsSubmitting] = useState(false);
  const [isGoogleLoading, setIsGoogleLoading] = useState(false);
  const [errorMessage, setErrorMessage] = useState<string | null>(null);

  const handleSubmit = async (event: React.FormEvent<HTMLFormElement>) => {
    event.preventDefault();

    const trimmedIdentifier = identifier.trim();
    if (!trimmedIdentifier) {
      setErrorMessage("Ingresa tu correo electronico o numero de telefono.");
      return;
    }

    if (!password) {
      setErrorMessage("Ingresa tu clave.");
      return;
    }

    setIsSubmitting(true);
    setErrorMessage(null);

    try {
      const result = await loginUser({
        identifier: trimmedIdentifier,
        password,
      });
      router.push(result.redirect_to || "/dashboard");
    } catch (error) {
      setErrorMessage(
        error instanceof Error
          ? error.message
          : "No se pudo iniciar sesion.",
      );
    } finally {
      setIsSubmitting(false);
    }
  };

  const handleGoogleSignIn = async () => {
    setIsGoogleLoading(true);
    setErrorMessage(null);

    try {
      const response = await fetch("/api/auth/google", {
        method: "GET",
        redirect: "manual",
      });

      if (response.type === "opaqueredirect" || response.redirected) {
        window.location.href = response.url || "/api/auth/google";
        return;
      }

      const data = (await response.json().catch(() => null)) as
        | { error?: string }
        | null;
      setErrorMessage(
        data?.error ||
          "El acceso con Google estara disponible cuando el backend lo habilite.",
      );
    } catch {
      setErrorMessage("No se pudo iniciar el acceso con Google.");
    } finally {
      setIsGoogleLoading(false);
    }
  };

  return (
    <main className="dashboard-surface flex min-h-dvh flex-col items-center justify-center bg-[#f6f7f9] px-4 py-8 text-slate-900">
      <div className="w-full max-w-md rounded-2xl border border-slate-200 bg-white p-6 shadow-xs sm:p-8">
        <div className="flex flex-col items-center text-center">
          <div className="flex items-center gap-2.5">
            <Image
              src="/images/icon.png"
              alt=""
              aria-hidden="true"
              width={36}
              height={36}
              priority
              className="h-9 w-9 object-contain"
            />
            <Image
              src="/images/tipografia.png"
              alt="Akryonix"
              width={1728}
              height={576}
              priority
              className="h-5 w-auto object-contain"
            />
          </div>
          <h1 className="mt-5 text-xl font-semibold text-[#141d24]">
            Iniciar sesion
          </h1>
          <p className="mt-1 text-sm text-slate-600">
            Accede a tu asistente y catalogo en Akryonix.
          </p>
        </div>

        <div className="mt-6 flex flex-col gap-4">
          <button
            type="button"
            disabled={isGoogleLoading || isSubmitting}
            onClick={() => void handleGoogleSignIn()}
            className="inline-flex min-h-12 w-full items-center justify-center gap-2.5 rounded-xl border border-slate-300 bg-white px-4 py-2.5 text-sm font-semibold text-slate-800 transition hover:cursor-pointer hover:bg-slate-50 disabled:cursor-not-allowed disabled:opacity-60"
          >
            <FcGoogle aria-hidden="true" className="h-5 w-5 shrink-0" />
            <span>
              {isGoogleLoading ? "Conectando con Google..." : "Continuar con Google"}
            </span>
          </button>

          <div className="relative flex items-center py-1">
            <div className="grow border-t border-slate-200" />
            <span className="shrink-0 px-3 text-xs text-slate-500">
              o con tus credenciales
            </span>
            <div className="grow border-t border-slate-200" />
          </div>

          {errorMessage ? (
            <div
              role="alert"
              className="rounded-xl border border-rose-300 bg-rose-50 px-4 py-3 text-sm text-rose-800"
            >
              {errorMessage}
            </div>
          ) : null}

          <form onSubmit={handleSubmit} className="flex flex-col gap-4">
            <div className="flex flex-col gap-1.5">
              <label
                htmlFor={identifierId}
                className="text-sm font-medium text-slate-800"
              >
                Email o numero de telefono <span aria-hidden="true">*</span>
              </label>
              <input
                id={identifierId}
                name="identifier"
                type="text"
                required
                autoComplete="username"
                autoCorrect="off"
                autoCapitalize="none"
                spellCheck={false}
                enterKeyHint="next"
                value={identifier}
                onChange={(event) => {
                  setIdentifier(event.target.value);
                  setErrorMessage(null);
                }}
                placeholder="correo@negocio.com o +593991234567"
                className="min-h-12 w-full rounded-xl border border-slate-300 bg-white px-3.5 py-2.5 text-base text-slate-900 placeholder:text-slate-400"
              />
            </div>

            <div className="flex flex-col gap-1.5">
              <label
                htmlFor={passwordId}
                className="text-sm font-medium text-slate-800"
              >
                Clave <span aria-hidden="true">*</span>
              </label>
              <div className="flex gap-2">
                <input
                  id={passwordId}
                  name="password"
                  type={showPassword ? "text" : "password"}
                  required
                  autoComplete="current-password"
                  enterKeyHint="done"
                  value={password}
                  onChange={(event) => {
                    setPassword(event.target.value);
                    setErrorMessage(null);
                  }}
                  placeholder="Tu clave"
                  className="min-h-12 w-full rounded-xl border border-slate-300 bg-white px-3.5 py-2.5 text-base text-slate-900 placeholder:text-slate-400"
                />
                <button
                  type="button"
                  aria-pressed={showPassword}
                  aria-label={showPassword ? "Ocultar clave" : "Ver clave"}
                  onClick={() => setShowPassword((prev) => !prev)}
                  className="inline-flex min-h-12 shrink-0 items-center justify-center gap-1.5 rounded-xl border border-slate-300 bg-white px-3.5 text-sm font-medium text-slate-700 transition hover:cursor-pointer hover:bg-slate-50"
                >
                  {showPassword ? (
                    <LuEyeOff aria-hidden="true" className="h-4 w-4 shrink-0" />
                  ) : (
                    <LuEye aria-hidden="true" className="h-4 w-4 shrink-0" />
                  )}
                  <span>{showPassword ? "Ocultar" : "Ver"}</span>
                </button>
              </div>
            </div>

            <button
              type="submit"
              disabled={isSubmitting || isGoogleLoading}
              className="mt-1 inline-flex min-h-12 w-full items-center justify-center gap-2 rounded-xl bg-[#141d24] px-5 py-3 text-sm font-semibold text-white transition hover:cursor-pointer hover:bg-[#1e2c36] disabled:cursor-not-allowed disabled:opacity-60"
            >
              <LuLogIn aria-hidden="true" className="h-4 w-4 shrink-0" />
              <span>{isSubmitting ? "Ingresando..." : "Iniciar sesion"}</span>
            </button>
          </form>
        </div>

        <p className="mt-6 text-center text-sm text-slate-600">
          No tienes cuenta?{" "}
          <Link
            href="/registro"
            className="font-semibold text-[#141d24] underline-offset-2 hover:underline"
          >
            Registrate
          </Link>
        </p>
      </div>
    </main>
  );
};
