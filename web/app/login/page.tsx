import type { Metadata } from "next";
import { LoginForm } from "@/components/auth/LoginForm";

export const metadata: Metadata = {
  title: "Iniciar sesion | Akryonix",
  description: "Accede a tu cuenta de Akryonix para gestionar BotIA.",
};

export default function LoginPage() {
  return <LoginForm />;
}
