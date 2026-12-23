import type { Metadata } from "next";
import { DashboardWorkspace } from "@/components/dashboard/DashboardWorkspace";

export const metadata: Metadata = {
  title: "Dashboard BotIA | Akryonix",
  description:
    "Configura bots, catalogo de productos y pruebas de respuesta de BotIA.",
};

export default function DashboardPage() {
  return <DashboardWorkspace />;
}
