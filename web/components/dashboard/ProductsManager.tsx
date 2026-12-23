"use client";

import { useId, useState } from "react";
import { LuPencil, LuPlus, LuRefreshCw, LuSearch, LuUpload } from "react-icons/lu";
import type { ProductResponse } from "@/lib/botia/types";
import { formatMoneyDisplay } from "@/lib/botia/validation";

interface ProductsManagerProps {
  products: ProductResponse[];
  isLoading: boolean;
  onRefresh: () => void;
  onCreateClick: () => void;
  onImportClick: () => void;
  onEditClick: (product: ProductResponse) => void;
}

const formatAttributesSummary = (attributes: Record<string, unknown>): string => {
  const entries = Object.entries(attributes ?? {}).filter(
    ([key]) => key !== "item_type",
  );
  if (entries.length === 0) {
    return "";
  }

  return entries.map(([key, value]) => `${key}: ${String(value)}`).join(" · ");
};

const formatStockLabel = (product: ProductResponse, compact = false): string => {
  if (product.attributes?.item_type === "service") {
    return "Servicio";
  }

  if (product.stock_quantity > 0) {
    return compact
      ? `${product.stock_quantity} disp.`
      : `${product.stock_quantity} disponibles`;
  }

  return compact ? "Agotado" : "Sin stock";
};

export const ProductsManager = ({
  products,
  isLoading,
  onRefresh,
  onCreateClick,
  onImportClick,
  onEditClick,
}: ProductsManagerProps) => {
  const searchInputId = useId();
  const [searchQuery, setSearchQuery] = useState("");

  const normalizedQuery = searchQuery.trim().toLowerCase();
  const filteredProducts = normalizedQuery
    ? products.filter((product) => {
        const nameMatch = product.name.toLowerCase().includes(normalizedQuery);
        const skuMatch = product.sku?.toLowerCase().includes(normalizedQuery) ?? false;
        const descriptionMatch =
          product.description?.toLowerCase().includes(normalizedQuery) ?? false;
        return nameMatch || skuMatch || descriptionMatch;
      })
    : products;

  return (
    <section aria-labelledby="products-heading" className="flex flex-col gap-5 pb-8">
      <div className="flex flex-col gap-3 sm:flex-row sm:items-center sm:justify-between">
        <div>
          <h2 id="products-heading" className="text-xl font-semibold text-slate-900">
            Catalogo y tarifas
          </h2>
          <p className="mt-0.5 text-sm text-slate-600">
            Productos, servicios o estudios con sus precios y disponibilidad para que el asistente informe.
          </p>
        </div>

        <div className="flex flex-wrap gap-2">
          <button
            type="button"
            onClick={onRefresh}
            disabled={isLoading}
            className="inline-flex min-h-11 items-center gap-2 rounded-xl border border-slate-300 bg-white px-4 py-2 text-sm font-medium text-slate-700 transition hover:cursor-pointer hover:bg-slate-50 disabled:cursor-not-allowed disabled:opacity-50"
          >
            <LuRefreshCw
              aria-hidden="true"
              className={`h-4 w-4 shrink-0 ${isLoading ? "animate-spin" : ""}`}
            />
            <span>{isLoading ? "Actualizando..." : "Actualizar"}</span>
          </button>
          <button
            type="button"
            onClick={onImportClick}
            className="inline-flex min-h-11 items-center gap-2 rounded-xl border border-[#141d24]/25 bg-white px-4 py-2 text-sm font-semibold text-[#141d24] transition hover:cursor-pointer hover:bg-slate-50"
          >
            <LuUpload aria-hidden="true" className="h-4 w-4 shrink-0" />
            <span>Subir Excel / PDF</span>
          </button>
          <button
            type="button"
            onClick={onCreateClick}
            className="inline-flex min-h-11 items-center gap-1.5 rounded-xl bg-[#141d24] px-4 py-2 text-sm font-semibold text-white transition hover:cursor-pointer hover:bg-[#1e2c36]"
          >
            <LuPlus aria-hidden="true" className="h-4 w-4 shrink-0" />
            <span>Nuevo producto</span>
          </button>
        </div>
      </div>

      {products.length > 0 ? (
        <search>
          <form
            onSubmit={(event) => event.preventDefault()}
            className="flex flex-col gap-1.5"
          >
            <label htmlFor={searchInputId} className="sr-only">
              Buscar productos
            </label>
            <div className="relative sm:max-w-sm">
              <LuSearch
                aria-hidden="true"
                className="pointer-events-none absolute top-1/2 left-3.5 h-4 w-4 -translate-y-1/2 text-slate-400"
              />
              <input
                id={searchInputId}
                type="search"
                value={searchQuery}
                onChange={(event) => setSearchQuery(event.target.value)}
                spellCheck={false}
                autoCorrect="off"
                autoCapitalize="none"
                placeholder="Buscar producto por nombre o codigo..."
                className="min-h-12 w-full rounded-xl border border-slate-300 bg-white py-2.5 pr-4 pl-10 text-base text-slate-900 placeholder:text-slate-400"
              />
            </div>
          </form>
        </search>
      ) : null}

      {isLoading && products.length === 0 ? (
        <div className="rounded-2xl border border-slate-200 bg-white p-6 text-sm text-slate-600">
          Cargando catalogo...
        </div>
      ) : products.length === 0 ? (
        <div className="rounded-2xl border border-slate-200 bg-white p-8 text-center">
          <p className="text-base font-medium text-slate-900">
            Tu catalogo esta vacio
          </p>
          <p className="mt-1 text-sm text-slate-600">
            Agrega tu primer producto para que el asistente pueda informar precios y disponibilidad.
          </p>
          <button
            type="button"
            onClick={onCreateClick}
            className="mt-4 inline-flex min-h-12 items-center gap-1.5 rounded-xl bg-[#141d24] px-5 py-2.5 text-sm font-semibold text-white transition hover:cursor-pointer hover:bg-[#1e2c36]"
          >
            <LuPlus aria-hidden="true" className="h-4 w-4 shrink-0" />
            <span>Agregar producto</span>
          </button>
        </div>
      ) : filteredProducts.length === 0 ? (
        <div className="rounded-2xl border border-slate-200 bg-white p-6 text-sm text-slate-600">
          No hay productos que coincidan con &ldquo;{searchQuery}&rdquo;.
        </div>
      ) : (
        <>
          <ul className="grid gap-3 md:hidden">
            {filteredProducts.map((product) => {
              const extraSummary = formatAttributesSummary(product.attributes);
              return (
                <li
                  key={product.id}
                  className="flex flex-col gap-3 rounded-2xl border border-slate-200 bg-white p-4"
                >
                  <div className="flex items-start justify-between gap-2">
                    <div>
                      <h3 className="text-base font-semibold text-slate-900">
                        {product.name}
                      </h3>
                      {product.sku ? (
                        <p className="mt-0.5 text-xs text-slate-500">
                          Codigo: {product.sku}
                        </p>
                      ) : null}
                    </div>
                    <span
                      className={
                        product.is_active
                          ? "inline-flex items-center gap-1.5 rounded-full bg-emerald-50 px-2.5 py-1 text-xs font-medium text-emerald-800"
                          : "inline-flex items-center gap-1.5 rounded-full bg-slate-100 px-2.5 py-1 text-xs font-medium text-slate-600"
                      }
                    >
                      <span
                        aria-hidden="true"
                        className={
                          product.is_active
                            ? "h-1.5 w-1.5 rounded-full bg-emerald-600"
                            : "h-1.5 w-1.5 rounded-full bg-slate-400"
                        }
                      />
                      {product.is_active ? "Visible" : "Oculto"}
                    </span>
                  </div>

                  {product.description ? (
                    <p className="text-sm text-slate-600">{product.description}</p>
                  ) : null}

                  {extraSummary ? (
                    <p className="text-xs text-slate-500">{extraSummary}</p>
                  ) : null}

                  <div className="flex items-center justify-between border-t border-slate-100 pt-3">
                    <div className="flex items-baseline gap-3">
                      <span className="text-base font-semibold text-slate-900">
                        ${formatMoneyDisplay(product.price_cents, product.currency)}
                      </span>
                      <span className="text-xs text-slate-500">
                        {formatStockLabel(product)}
                      </span>
                    </div>

                    <button
                      type="button"
                      onClick={() => onEditClick(product)}
                      className="inline-flex min-h-11 items-center gap-1.5 rounded-xl border border-slate-300 px-4 py-2 text-sm font-medium text-slate-800 transition hover:cursor-pointer hover:bg-slate-50"
                    >
                      <LuPencil aria-hidden="true" className="h-3.5 w-3.5 shrink-0" />
                      <span>
                        Editar <span className="sr-only">{product.name}</span>
                      </span>
                    </button>
                  </div>
                </li>
              );
            })}
          </ul>

          <div
            tabIndex={0}
            role="region"
            aria-labelledby="products-table-caption"
            className="hidden overflow-x-auto rounded-2xl border border-slate-200 bg-white md:block"
          >
            <table className="w-full border-collapse text-left text-sm">
              <caption
                id="products-table-caption"
                className="border-b border-slate-200 px-5 py-3 text-left text-xs font-medium text-slate-500"
              >
                Mostrando {filteredProducts.length} de {products.length} productos
              </caption>
              <thead className="border-b border-slate-200 bg-slate-50 text-xs font-semibold text-slate-600">
                <tr>
                  <th scope="col" className="px-5 py-3.5">
                    Producto
                  </th>
                  <th scope="col" className="px-4 py-3.5">
                    Codigo
                  </th>
                  <th scope="col" className="px-4 py-3.5">
                    Precio
                  </th>
                  <th scope="col" className="px-4 py-3.5">
                    Stock
                  </th>
                  <th scope="col" className="px-4 py-3.5">
                    Estado
                  </th>
                  <th scope="col" className="px-5 py-3.5 text-right">
                    Acciones
                  </th>
                </tr>
              </thead>
              <tbody className="divide-y divide-slate-200">
                {filteredProducts.map((product) => {
                  const extraSummary = formatAttributesSummary(product.attributes);
                  return (
                    <tr key={product.id} className="hover:bg-slate-50/70">
                      <th scope="row" className="px-5 py-4 font-normal">
                        <div className="font-semibold text-slate-900">
                          {product.name}
                        </div>
                        {product.description ? (
                          <div className="mt-0.5 max-w-md truncate text-xs text-slate-600">
                            {product.description}
                          </div>
                        ) : null}
                        {extraSummary ? (
                          <div className="mt-1 text-xs text-slate-500">
                            {extraSummary}
                          </div>
                        ) : null}
                      </th>
                      <td className="px-4 py-4 text-xs text-slate-600">
                        {product.sku ?? "—"}
                      </td>
                      <td className="px-4 py-4 font-semibold text-slate-900">
                        ${formatMoneyDisplay(product.price_cents, product.currency)}
                      </td>
                      <td className="px-4 py-4 text-slate-700">
                        {formatStockLabel(product, true)}
                      </td>
                      <td className="px-4 py-4">
                        <span
                          className={
                            product.is_active
                              ? "inline-flex items-center gap-1.5 rounded-full bg-emerald-50 px-2.5 py-1 text-xs font-medium text-emerald-800"
                              : "inline-flex items-center gap-1.5 rounded-full bg-slate-100 px-2.5 py-1 text-xs font-medium text-slate-600"
                          }
                        >
                          <span
                            aria-hidden="true"
                            className={
                              product.is_active
                                ? "h-1.5 w-1.5 rounded-full bg-emerald-600"
                                : "h-1.5 w-1.5 rounded-full bg-slate-400"
                            }
                          />
                          {product.is_active ? "Visible" : "Oculto"}
                        </span>
                      </td>
                      <td className="px-5 py-4 text-right">
                        <button
                          type="button"
                          onClick={() => onEditClick(product)}
                          className="inline-flex min-h-10 items-center gap-1.5 rounded-xl border border-slate-300 bg-white px-3.5 py-1.5 text-xs font-semibold text-slate-800 transition hover:cursor-pointer hover:bg-slate-50"
                        >
                          <LuPencil aria-hidden="true" className="h-3.5 w-3.5 shrink-0" />
                          <span>
                            Editar <span className="sr-only">{product.name}</span>
                          </span>
                        </button>
                      </td>
                    </tr>
                  );
                })}
              </tbody>
            </table>
          </div>
        </>
      )}
    </section>
  );
};
