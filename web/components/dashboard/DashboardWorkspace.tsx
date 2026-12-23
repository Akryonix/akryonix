"use client";

import Image from "next/image";
import { useCallback, useEffect, useState } from "react";
import { LuBot, LuMessageSquare, LuPackage, LuX } from "react-icons/lu";
import {
  createBot,
  createProduct,
  getDashboardServerConfig,
  listBots,
  listProducts,
  updateBot,
  updateProduct,
} from "@/lib/botia/api";
import type {
  BotResponse,
  BotWriteRequest,
  ProductResponse,
  ProductWriteRequest,
} from "@/lib/botia/types";
import { SANDBOX_TENANT_ID } from "@/lib/botia/types";
import { BotEditorView } from "./BotEditorView";
import { BotPreview } from "./BotPreview";
import { ProductFormDialog } from "./ProductFormDialog";
import { ProductImportDialog } from "./ProductImportDialog";
import { ProductsManager } from "./ProductsManager";

type DashboardTab = "assistant" | "catalog" | "preview";

export const DashboardWorkspace = () => {
  const [activeTab, setActiveTab] = useState<DashboardTab>("assistant");
  const [tenantId, setTenantId] = useState(SANDBOX_TENANT_ID);
  const [isReady, setIsReady] = useState(false);

  const [bots, setBots] = useState<BotResponse[]>([]);
  const [selectedBotId, setSelectedBotId] = useState<string | null>(null);
  const [products, setProducts] = useState<ProductResponse[]>([]);
  const [isLoadingBots, setIsLoadingBots] = useState(false);
  const [isLoadingProducts, setIsLoadingProducts] = useState(false);

  const [statusMessage, setStatusMessage] = useState<string | null>(null);
  const [loadError, setLoadError] = useState<string | null>(null);

  const [isSavingBot, setIsSavingBot] = useState(false);
  const [botSaveError, setBotSaveError] = useState<string | null>(null);

  const [isProductDialogOpen, setIsProductDialogOpen] = useState(false);
  const [isImportDialogOpen, setIsImportDialogOpen] = useState(false);
  const [editingProduct, setEditingProduct] = useState<ProductResponse | null>(null);
  const [isSavingProduct, setIsSavingProduct] = useState(false);
  const [productSaveError, setProductSaveError] = useState<string | null>(null);

  const [previewBotId, setPreviewBotId] = useState<string | null>(null);

  const fetchAllData = useCallback(async (targetTenantId: string) => {
    setLoadError(null);
    setIsLoadingBots(true);
    setIsLoadingProducts(true);

    const [botsResult, productsResult] = await Promise.allSettled([
      listBots(targetTenantId),
      listProducts(targetTenantId),
    ]);

    if (botsResult.status === "fulfilled") {
      setBots(botsResult.value);
      setSelectedBotId((prev) =>
        prev && botsResult.value.some((bot) => bot.id === prev)
          ? prev
          : (botsResult.value[0]?.id ?? null),
      );
    } else {
      setBots([]);
      setSelectedBotId(null);
    }

    if (productsResult.status === "fulfilled") {
      setProducts(productsResult.value);
    } else {
      setProducts([]);
    }

    const firstError =
      botsResult.status === "rejected"
        ? botsResult.reason
        : productsResult.status === "rejected"
          ? productsResult.reason
          : null;

    if (firstError) {
      const message =
        firstError instanceof Error
          ? firstError.message
          : "No se pudieron cargar los datos del dashboard.";
      setLoadError(message);
    }

    setIsLoadingBots(false);
    setIsLoadingProducts(false);
  }, []);

  useEffect(() => {
    const initialize = async () => {
      let resolvedTenant = SANDBOX_TENANT_ID;

      try {
        const serverConfig = await getDashboardServerConfig();
        resolvedTenant = serverConfig.default_tenant_id || SANDBOX_TENANT_ID;
      } catch {
        resolvedTenant = SANDBOX_TENANT_ID;
      }

      setTenantId(resolvedTenant);
      setIsReady(true);

      await fetchAllData(resolvedTenant);
    };

    void initialize();
  }, [fetchAllData]);

  const handleRefreshBots = () => {
    void (async () => {
      setIsLoadingBots(true);
      setLoadError(null);
      try {
        const updated = await listBots(tenantId);
        setBots(updated);
      } catch (error) {
        setLoadError(
          error instanceof Error ? error.message : "Error al cargar asistentes.",
        );
      } finally {
        setIsLoadingBots(false);
      }
    })();
  };

  const handleRefreshProducts = () => {
    void (async () => {
      setIsLoadingProducts(true);
      setLoadError(null);
      try {
        const updated = await listProducts(tenantId);
        setProducts(updated);
      } catch (error) {
        setLoadError(
          error instanceof Error ? error.message : "Error al cargar el catalogo.",
        );
      } finally {
        setIsLoadingProducts(false);
      }
    })();
  };

  const handleSaveBot = async (botId: string | null, payload: BotWriteRequest) => {
    setIsSavingBot(true);
    setBotSaveError(null);

    try {
      if (botId) {
        const updated = await updateBot(tenantId, botId, payload);
        setBots((prev) =>
          prev.map((item) => (item.id === updated.id ? updated : item)),
        );
        setSelectedBotId(updated.id);
        setStatusMessage(`Cambios guardados en "${updated.name}".`);
      } else {
        const created = await createBot(tenantId, payload);
        setBots((prev) => [created, ...prev]);
        setSelectedBotId(created.id);
        setStatusMessage(`Asistente "${created.name}" creado.`);
      }
    } catch (error) {
      setBotSaveError(
        error instanceof Error ? error.message : "No se pudieron guardar los cambios.",
      );
    } finally {
      setIsSavingBot(false);
    }
  };

  const handleOpenCreateProduct = () => {
    setEditingProduct(null);
    setProductSaveError(null);
    setIsProductDialogOpen(true);
  };

  const handleOpenEditProduct = (product: ProductResponse) => {
    setEditingProduct(product);
    setProductSaveError(null);
    setIsProductDialogOpen(true);
  };

  const handleSubmitProduct = async (payload: ProductWriteRequest) => {
    setIsSavingProduct(true);
    setProductSaveError(null);

    try {
      if (editingProduct) {
        const updated = await updateProduct(
          tenantId,
          editingProduct.id,
          payload,
        );
        setProducts((prev) =>
          prev.map((item) => (item.id === updated.id ? updated : item)),
        );
        setStatusMessage(`Producto "${updated.name}" actualizado.`);
      } else {
        const created = await createProduct(tenantId, payload);
        setProducts((prev) => [created, ...prev]);
        setStatusMessage(`Producto "${created.name}" agregado al catalogo.`);
      }

      setIsProductDialogOpen(false);
    } catch (error) {
      setProductSaveError(
        error instanceof Error ? error.message : "No se pudo guardar el producto.",
      );
    } finally {
      setIsSavingProduct(false);
    }
  };

  const handleProductsImported = (
    createdProducts: ProductResponse[],
    message: string,
  ) => {
    if (createdProducts.length > 0) {
      setProducts((prev) => [...createdProducts, ...prev]);
    } else {
      handleRefreshProducts();
    }
    setStatusMessage(message);
  };

  const handleOpenPreviewForBot = (botId: string) => {
    setPreviewBotId(botId);
    setActiveTab("preview");
  };

  const businessName =
    tenantId === SANDBOX_TENANT_ID
      ? "Sandbox Ventas"
      : `Negocio ${tenantId.slice(0, 8)}`;

  return (
    <div className="dashboard-surface min-h-dvh bg-[#f6f7f9] text-slate-900 md:grid md:grid-cols-[248px_1fr]">
      <aside className="border-b border-slate-200 bg-white md:sticky md:top-0 md:flex md:h-dvh md:flex-col md:justify-between md:border-r md:border-b-0">
        <div className="flex items-center justify-between gap-3 px-4 py-3 md:flex-col md:items-stretch md:gap-5 md:p-5">
          <div className="flex items-center gap-2.5 md:hidden">
            <Image
              src="/images/icon.png"
              alt="Akryonix"
              width={36}
              height={36}
              priority
              className="h-9 w-9 shrink-0 object-contain"
            />
            <div className="flex flex-col">
              <span className="text-sm font-bold leading-tight text-[#141d24]">
                Akryonix
              </span>
              <span className="text-xs text-slate-500">{businessName}</span>
            </div>
          </div>

          <div className="hidden flex-col gap-1.5 md:flex">
            <div className="flex items-center gap-2.5 px-1 py-1">
              <Image
                src="/images/icon.png"
                alt=""
                aria-hidden="true"
                width={34}
                height={34}
                priority
                className="h-8 w-8 shrink-0 object-contain"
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
            <p className="px-1 text-xs font-medium text-slate-500">
              Dashboard BotIA
            </p>
          </div>

          <nav
            aria-label="Secciones del dashboard"
            className="fixed inset-x-0 bottom-0 z-20 grid grid-cols-3 gap-1 border-t border-slate-200 bg-white/95 px-2 py-1.5 pb-[max(0.375rem,env(safe-area-inset-bottom))] backdrop-blur-sm md:static md:flex md:flex-col md:gap-1.5 md:border-t-0 md:bg-transparent md:p-0"
          >
            {(
              [
                { id: "assistant", label: "Asistente", Icon: LuBot },
                { id: "catalog", label: `Catalogo (${products.length})`, Icon: LuPackage },
                { id: "preview", label: "Probar chat", Icon: LuMessageSquare },
              ] as const
            ).map((tab) => {
              const isSelected = activeTab === tab.id;
              const TabIcon = tab.Icon;
              return (
                <button
                  key={tab.id}
                  type="button"
                  aria-pressed={isSelected}
                  onClick={() => {
                    setActiveTab(tab.id);
                    setBotSaveError(null);
                  }}
                  className={
                    isSelected
                      ? "flex min-h-12 flex-col items-center justify-center gap-1 rounded-xl bg-[#141d24] px-3 py-2 text-xs font-semibold text-white shadow-xs hover:cursor-pointer md:flex-row md:justify-start md:gap-2.5 md:text-sm"
                      : "flex min-h-12 flex-col items-center justify-center gap-1 rounded-xl px-3 py-2 text-xs font-medium text-slate-600 transition hover:cursor-pointer hover:bg-[#141d24]/5 hover:text-[#141d24] md:flex-row md:justify-start md:gap-2.5 md:text-sm"
                  }
                >
                  <TabIcon aria-hidden="true" className="h-4 w-4 shrink-0" />
                  <span>{tab.label}</span>
                </button>
              );
            })}
          </nav>
        </div>

        <div className="hidden border-t border-slate-200 p-4 md:block">
          <p className="text-xs font-medium text-slate-500">Negocio activo</p>
          <p className="mt-0.5 truncate text-sm font-semibold text-[#141d24]">
            {businessName}
          </p>
        </div>
      </aside>

      <main className="mx-auto flex w-full max-w-4xl flex-col gap-5 px-4 pt-5 pb-24 sm:px-8 sm:pt-8 md:pb-12">
        {statusMessage ? (
          <div
            role="status"
            aria-live="polite"
            className="flex flex-wrap items-center justify-between gap-2 rounded-xl border border-emerald-200 bg-emerald-50 px-4 py-3 text-sm text-emerald-900"
          >
            <span>{statusMessage}</span>
            <button
              type="button"
              onClick={() => setStatusMessage(null)}
              aria-label="Cerrar aviso"
              className="inline-flex items-center gap-1 rounded-lg px-2 py-1 text-xs font-medium text-emerald-800 hover:cursor-pointer hover:bg-emerald-100"
            >
              <LuX aria-hidden="true" className="h-3.5 w-3.5" />
              <span>Cerrar</span>
            </button>
          </div>
        ) : null}

        {loadError ? (
          <div
            role="alert"
            className="flex flex-wrap items-center justify-between gap-3 rounded-xl border border-rose-200 bg-rose-50 px-4 py-3 text-sm text-rose-900"
          >
            <span>{loadError}</span>
            <button
              type="button"
              onClick={() => void fetchAllData(tenantId)}
              className="min-h-10 rounded-lg bg-[#141d24] px-3 py-1.5 text-xs font-semibold text-white hover:cursor-pointer hover:bg-[#1e2c36]"
            >
              Reintentar
            </button>
          </div>
        ) : null}

        {!isReady ? (
          <div className="rounded-2xl border border-slate-200 bg-white p-6 text-sm text-slate-600">
            Cargando dashboard...
          </div>
        ) : activeTab === "assistant" ? (
          <BotEditorView
            bots={bots}
            selectedBotId={selectedBotId}
            isLoading={isLoadingBots}
            isSaving={isSavingBot}
            saveError={botSaveError}
            onSelectBot={(id) => {
              setSelectedBotId(id);
              setBotSaveError(null);
            }}
            onRefresh={handleRefreshBots}
            onSaveBot={handleSaveBot}
            onOpenPreview={handleOpenPreviewForBot}
          />
        ) : activeTab === "catalog" ? (
          <ProductsManager
            products={products}
            isLoading={isLoadingProducts}
            onRefresh={handleRefreshProducts}
            onCreateClick={handleOpenCreateProduct}
            onImportClick={() => setIsImportDialogOpen(true)}
            onEditClick={handleOpenEditProduct}
          />
        ) : (
          <BotPreview
            tenantId={tenantId}
            bots={bots}
            initialBotId={previewBotId ?? selectedBotId}
          />
        )}
      </main>

      {isProductDialogOpen ? (
        <ProductFormDialog
          key={editingProduct?.id ?? "new-product"}
          editingProduct={editingProduct}
          isSaving={isSavingProduct}
          serverError={productSaveError}
          onClose={() => setIsProductDialogOpen(false)}
          onSubmit={handleSubmitProduct}
        />
      ) : null}

      {isImportDialogOpen ? (
        <ProductImportDialog
          tenantId={tenantId}
          onClose={() => setIsImportDialogOpen(false)}
          onImported={handleProductsImported}
        />
      ) : null}
    </div>
  );
};
