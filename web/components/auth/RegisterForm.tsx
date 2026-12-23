"use client";

import Image from "next/image";
import Link from "next/link";
import { useRouter } from "next/navigation";
import { useId, useState } from "react";
import { FcGoogle } from "react-icons/fc";
import { LuEye, LuEyeOff, LuUserPlus } from "react-icons/lu";
import { registerUser } from "@/lib/botia/api";
import { COUNTRY_OPTIONS } from "@/lib/botia/types";

export const RegisterForm = () => {
  const router = useRouter();
  const firstNameId = useId();
  const lastNameId = useId();
  const businessNameId = useId();
  const emailId = useId();
  const phoneId = useId();
  const countryId = useId();
  const passwordId = useId();
  const confirmPasswordId = useId();

  const [firstName, setFirstName] = useState("");
  const [lastName, setLastName] = useState("");
  const [businessName, setBusinessName] = useState("");
  const [email, setEmail] = useState("");
  const [phone, setPhone] = useState("");
  const [country, setCountry] = useState("EC");
  const [password, setPassword] = useState("");
  const [confirmPassword, setConfirmPassword] = useState("");
  const [showPassword, setShowPassword] = useState(false);
  const [isSubmitting, setIsSubmitting] = useState(false);
  const [isGoogleLoading, setIsGoogleLoading] = useState(false);
  const [errorMessage, setErrorMessage] = useState<string | null>(null);

  const handleSubmit = async (event: React.FormEvent<HTMLFormElement>) => {
    event.preventDefault();

    const trimmedFirst = firstName.trim();
    const trimmedLast = lastName.trim();
    const trimmedBusiness = businessName.trim();
    const trimmedEmail = email.trim();
    const trimmedPhone = phone.trim();

    if (!trimmedFirst || !trimmedLast) {
      setErrorMessage("Ingresa tu nombre y apellido.");
      return;
    }

    if (!trimmedBusiness) {
      setErrorMessage("Ingresa el nombre de tu negocio.");
      return;
    }

    if (!trimmedEmail && !trimmedPhone) {
      setErrorMessage("Ingresa al menos tu email o numero de telefono.");
      return;
    }

    if (password.length < 8) {
      setErrorMessage("La clave debe tener al menos 8 caracteres.");
      return;
    }

    if (password !== confirmPassword) {
      setErrorMessage("Las claves no coinciden.");
      return;
    }

    setIsSubmitting(true);
    setErrorMessage(null);

    try {
      const result = await registerUser({
        first_name: trimmedFirst,
        last_name: trimmedLast,
        full_name: `${trimmedFirst} ${trimmedLast}`,
        email: trimmedEmail,
        phone: trimmedPhone,
        country,
        business_name: trimmedBusiness,
        password,
      });
      router.push(result.redirect_to || "/dashboard");
    } catch (error) {
      setErrorMessage(
        error instanceof Error ? error.message : "No se pudo completar el registro.",
      );
    } finally {
      setIsSubmitting(false);
    }
  };

  const handleGoogleRegister = async () => {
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
          "El registro con Google estara disponible cuando el backend lo habilite.",
      );
    } catch {
      setErrorMessage("No se pudo iniciar el registro con Google.");
    } finally {
      setIsGoogleLoading(false);
    }
  };

  return (
    <main className="dashboard-surface flex min-h-dvh flex-col items-center justify-center bg-[#f6f7f9] px-4 py-8 text-slate-900">
      <div className="w-full max-w-lg rounded-2xl border border-slate-200 bg-white p-6 shadow-xs sm:p-8">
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
            Crear cuenta
          </h1>
          <p className="mt-1 text-sm text-slate-600">
            Registra tu negocio para configurar tu asistente en minutos.
          </p>
        </div>

        <div className="mt-6 flex flex-col gap-4">
          <button
            type="button"
            disabled={isGoogleLoading || isSubmitting}
            onClick={() => void handleGoogleRegister()}
            className="inline-flex min-h-12 w-full items-center justify-center gap-2.5 rounded-xl border border-slate-300 bg-white px-4 py-2.5 text-sm font-semibold text-slate-800 transition hover:cursor-pointer hover:bg-slate-50 disabled:cursor-not-allowed disabled:opacity-60"
          >
            <FcGoogle aria-hidden="true" className="h-5 w-5 shrink-0" />
            <span>
              {isGoogleLoading ? "Conectando con Google..." : "Registrarse con Google"}
            </span>
          </button>

          <div className="relative flex items-center py-1">
            <div className="grow border-t border-slate-200" />
            <span className="shrink-0 px-3 text-xs text-slate-500">
              o completa tus datos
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
            <div className="grid gap-4 sm:grid-cols-2">
              <div className="flex flex-col gap-1.5">
                <label
                  htmlFor={firstNameId}
                  className="text-sm font-medium text-slate-800"
                >
                  Nombre <span aria-hidden="true">*</span>
                </label>
                <input
                  id={firstNameId}
                  name="first_name"
                  type="text"
                  required
                  autoComplete="given-name"
                  value={firstName}
                  onChange={(event) => {
                    setFirstName(event.target.value);
                    setErrorMessage(null);
                  }}
                  placeholder="Manuel"
                  className="min-h-12 w-full rounded-xl border border-slate-300 bg-white px-3.5 py-2.5 text-base text-slate-900 placeholder:text-slate-400"
                />
              </div>

              <div className="flex flex-col gap-1.5">
                <label
                  htmlFor={lastNameId}
                  className="text-sm font-medium text-slate-800"
                >
                  Apellido <span aria-hidden="true">*</span>
                </label>
                <input
                  id={lastNameId}
                  name="last_name"
                  type="text"
                  required
                  autoComplete="family-name"
                  value={lastName}
                  onChange={(event) => {
                    setLastName(event.target.value);
                    setErrorMessage(null);
                  }}
                  placeholder="Rios"
                  className="min-h-12 w-full rounded-xl border border-slate-300 bg-white px-3.5 py-2.5 text-base text-slate-900 placeholder:text-slate-400"
                />
              </div>
            </div>

            <div className="flex flex-col gap-1.5">
              <label
                htmlFor={businessNameId}
                className="text-sm font-medium text-slate-800"
              >
                Nombre del negocio <span aria-hidden="true">*</span>
              </label>
              <input
                id={businessNameId}
                name="business_name"
                type="text"
                required
                autoComplete="organization"
                value={businessName}
                onChange={(event) => {
                  setBusinessName(event.target.value);
                  setErrorMessage(null);
                }}
                placeholder="Panaderia Central"
                className="min-h-12 w-full rounded-xl border border-slate-300 bg-white px-3.5 py-2.5 text-base text-slate-900 placeholder:text-slate-400"
              />
            </div>

            <div className="grid gap-4 sm:grid-cols-2">
              <div className="flex flex-col gap-1.5">
                <label
                  htmlFor={emailId}
                  className="text-sm font-medium text-slate-800"
                >
                  Email <span aria-hidden="true">*</span>
                </label>
                <input
                  id={emailId}
                  name="email"
                  type="email"
                  required
                  autoComplete="email"
                  autoCorrect="off"
                  autoCapitalize="none"
                  spellCheck={false}
                  value={email}
                  onChange={(event) => {
                    setEmail(event.target.value);
                    setErrorMessage(null);
                  }}
                  placeholder="correo@negocio.com"
                  className="min-h-12 w-full rounded-xl border border-slate-300 bg-white px-3.5 py-2.5 text-base text-slate-900 placeholder:text-slate-400"
                />
              </div>

              <div className="flex flex-col gap-1.5">
                <label
                  htmlFor={phoneId}
                  className="text-sm font-medium text-slate-800"
                >
                  Numero de telefono <span aria-hidden="true">*</span>
                </label>
                <input
                  id={phoneId}
                  name="phone"
                  type="tel"
                  required
                  inputMode="tel"
                  autoComplete="tel"
                  value={phone}
                  onChange={(event) => {
                    setPhone(event.target.value);
                    setErrorMessage(null);
                  }}
                  placeholder="+593 99 123 4567"
                  className="min-h-12 w-full rounded-xl border border-slate-300 bg-white px-3.5 py-2.5 text-base text-slate-900 placeholder:text-slate-400"
                />
              </div>
            </div>

            <div className="flex flex-col gap-1.5">
              <label
                htmlFor={countryId}
                className="text-sm font-medium text-slate-800"
              >
                Pais <span aria-hidden="true">*</span>
              </label>
              <select
                id={countryId}
                name="country"
                required
                autoComplete="country-name"
                value={country}
                onChange={(event) => setCountry(event.target.value)}
                className="min-h-12 w-full rounded-xl border border-slate-300 bg-white px-3.5 py-2.5 text-base text-slate-900"
              >
                {COUNTRY_OPTIONS.map((option) => (
                  <option key={option.code} value={option.code}>
                    {option.label}
                  </option>
                ))}
              </select>
            </div>

            <div className="grid gap-4 sm:grid-cols-2">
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
                    minLength={8}
                    autoComplete="new-password"
                    value={password}
                    onChange={(event) => {
                      setPassword(event.target.value);
                      setErrorMessage(null);
                    }}
                    placeholder="Minimo 8 caracteres"
                    className="min-h-12 w-full rounded-xl border border-slate-300 bg-white px-3.5 py-2.5 text-base text-slate-900 placeholder:text-slate-400"
                  />
                  <button
                    type="button"
                    aria-pressed={showPassword}
                    aria-label={showPassword ? "Ocultar clave" : "Ver clave"}
                    onClick={() => setShowPassword((prev) => !prev)}
                    className="inline-flex min-h-12 shrink-0 items-center justify-center gap-1 rounded-xl border border-slate-300 bg-white px-3 text-xs font-medium text-slate-700 transition hover:cursor-pointer hover:bg-slate-50"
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

              <div className="flex flex-col gap-1.5">
                <label
                  htmlFor={confirmPasswordId}
                  className="text-sm font-medium text-slate-800"
                >
                  Confirmar clave <span aria-hidden="true">*</span>
                </label>
                <input
                  id={confirmPasswordId}
                  name="confirm_password"
                  type={showPassword ? "text" : "password"}
                  required
                  minLength={8}
                  autoComplete="new-password"
                  value={confirmPassword}
                  onChange={(event) => {
                    setConfirmPassword(event.target.value);
                    setErrorMessage(null);
                  }}
                  placeholder="Repite tu clave"
                  className="min-h-12 w-full rounded-xl border border-slate-300 bg-white px-3.5 py-2.5 text-base text-slate-900 placeholder:text-slate-400"
                />
              </div>
            </div>

            <button
              type="submit"
              disabled={isSubmitting || isGoogleLoading}
              className="mt-1 inline-flex min-h-12 w-full items-center justify-center gap-2 rounded-xl bg-[#141d24] px-5 py-3 text-sm font-semibold text-white transition hover:cursor-pointer hover:bg-[#1e2c36] disabled:cursor-not-allowed disabled:opacity-60"
            >
              <LuUserPlus aria-hidden="true" className="h-4 w-4 shrink-0" />
              <span>{isSubmitting ? "Creando cuenta..." : "Crear cuenta"}</span>
            </button>
          </form>
        </div>

        <p className="mt-6 text-center text-sm text-slate-600">
          Ya tienes cuenta?{" "}
          <Link
            href="/login"
            className="font-semibold text-[#141d24] underline-offset-2 hover:underline"
          >
            Iniciar sesion
          </Link>
        </p>
      </div>
    </main>
  );
};
