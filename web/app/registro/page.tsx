import type { Metadata } from "next";
import { RegisterForm } from "@/components/auth/RegisterForm";

export const metadata: Metadata = {
  title: "Crear cuenta | Akryonix",
  description: "Registra tu negocio en Akryonix.",
};

export default function RegistroPage() {
  return <RegisterForm />;
}
