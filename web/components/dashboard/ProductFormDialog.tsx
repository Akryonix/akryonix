"use client";

import { useEffect, useId, useRef, useState } from "react";
import { LuPlus, LuSave, LuTrash2, LuX } from "react-icons/lu";
import type {
  AttributeEntry,
  ProductResponse,
  ProductWriteRequest,
} from "@/lib/botia/types";
import {
  formatCentsToDecimal,
  parseAttributesEntries,
  parsePriceToCents,
  validateProductPayload,
} from "@/lib/botia/validation";
import { ToggleSwitch } from "./ToggleSwitch";

interface ProductFormDialogProps {
  editingProduct: ProductResponse | null;
  isSaving: boolean;
  serverError: string | null;
  onClose: () => void;
  onSubmit: (payload: ProductWriteRequest) => Promise<void>;
}

const mapAttributesToEntries = (
  attributes: Record<string, unknown>,
): AttributeEntry[] => {
  return Object.entries(attributes).map(([key, value], index) => ({
    id: `attr-${index}-${key}`,
    key,
    value: typeof value === "string" ? value : JSON.stringify(value),
  }));
};

export const ProductFormDialog = ({
  editingProduct,
  isSaving,
  serverError,
  onClose,
  onSubmit,
}: ProductFormDialogProps) => {
  const dialogRef = useRef<HTMLDialogElement>(null);
  const titleId = useId();
  const nameId = useId();
  const skuId = useId();
  const descriptionId = useId();
  const priceId = useId();
  const currencyId = useId();
  const stockId = useId();

  const [isServiceItem, setIsServiceItem] = useState(
    editingProduct?.attributes?.item_type === "service",
  );
  const [name, setName] = useState(editingProduct?.name ?? "");
  const [sku, setSku] = useState(editingProduct?.sku ?? "");
  const [description, setDescription] = useState(editingProduct?.description ?? "");
  const [priceText, setPriceText] = useState(
    editingProduct ? formatCentsToDecimal(editingProduct.price_cents) : "0.00",
  );
  const [currency, setCurrency] = useState(editingProduct?.currency ?? "USD");
  const [stockText, setStockText] = useState(
    editingProduct ? String(editingProduct.stock_quantity) : "1",
  );
  const [attributes, setAttributes] = useState<AttributeEntry[]>(
    editingProduct
      ? mapAttributesToEntries(editingProduct.attributes ?? {}).filter(
          (entry) => entry.key !== "item_type",
        )
      : [],
  );
  const [isActive, setIsActive] = useState(editingProduct?.is_active ?? true);
  const [validationError, setValidationError] = useState<string | null>(null);

  useEffect(() => {
    const dialog = dialogRef.current;
    if (dialog && !dialog.open) {
      dialog.showModal();
    }

    return () => {
      if (dialog?.open) {
        dialog.close();
      }
    };
  }, []);

  const handleAddAttribute = () => {
    setAttributes((prev) => [
      ...prev,
      { id: `attr-${Date.now()}-${prev.length}`, key: "", value: "" },
    ]);
  };

  const handleAttributeChange = (
    id: string,
    field: "key" | "value",
    nextValue: string,
  ) => {
    setAttributes((prev) =>
      prev.map((item) => (item.id === id ? { ...item, [field]: nextValue } : item)),
    );
    setValidationError(null);
  };

  const handleRemoveAttribute = (id: string) => {
    setAttributes((prev) => prev.filter((item) => item.id !== id));
  };

  const handleSubmit = async (event: React.FormEvent<HTMLFormElement>) => {
    event.preventDefault();

    const priceCents = parsePriceToCents(priceText);
    if (priceCents === null) {
      setValidationError(
        "El precio debe ser un numero positivo con hasta 2 decimales (ej. 3.50).",
      );
      return;
    }

    const trimmedStock = stockText.trim();
    if (!/^\d+$/.test(trimmedStock)) {
      setValidationError("La cantidad disponible debe ser un numero entero.");
      return;
    }

    const parsedAttributes = parseAttributesEntries(attributes);
    if (parsedAttributes.error) {
      setValidationError(parsedAttributes.error);
      return;
    }

    const finalAttributes = isServiceItem
      ? { ...parsedAttributes.value, item_type: "service" }
      : parsedAttributes.value;

    const payload: ProductWriteRequest = {
      sku: sku.trim().length > 0 ? sku.trim() : null,
      name: name.trim(),
      description: description.trim().length > 0 ? description.trim() : null,
      price_cents: priceCents,
      currency: currency.trim().toUpperCase(),
      stock_quantity: isServiceItem ? 999 : Number(trimmedStock),
      attributes: finalAttributes,
      is_active: isActive,
    };

    const clientError = validateProductPayload(payload);
    if (clientError) {
      setValidationError(clientError);
      return;
    }

    setValidationError(null);
    await onSubmit(payload);
  };

  const handleCancel = (event: React.SyntheticEvent<HTMLDialogElement>) => {
    event.preventDefault();
    if (!isSaving) {
      onClose();
    }
  };

  const activeError = validationError || serverError;

  return (
    <dialog
      ref={dialogRef}
      aria-labelledby={titleId}
      onCancel={handleCancel}
      className="m-auto max-h-[92dvh] w-[min(96dvw,38rem)] overflow-y-auto rounded-2xl border border-slate-200 bg-white p-0 text-slate-900 shadow-xl"
    >
      <form onSubmit={handleSubmit} className="flex flex-col gap-5 p-5 sm:p-6">
        <div className="flex items-start justify-between gap-4 border-b border-slate-200 pb-4">
          <div>
            <h1 id={titleId} className="text-lg font-semibold text-slate-900">
              {editingProduct
                ? `Editar ${editingProduct.name}`
                : "Agregar producto o servicio"}
            </h1>
            <p className="mt-1 text-sm text-slate-600">
              Esta informacion la usa el asistente para informar precios, requisitos y disponibilidad.
            </p>
          </div>
          <button
            type="button"
            disabled={isSaving}
            onClick={onClose}
            className="inline-flex min-h-10 items-center gap-1.5 rounded-lg border border-slate-300 px-3 py-1.5 text-sm font-medium text-slate-700 transition hover:cursor-pointer hover:bg-slate-50 disabled:cursor-not-allowed disabled:opacity-50"
          >
            <LuX aria-hidden="true" className="h-4 w-4 shrink-0" />
            <span>Cerrar</span>
          </button>
        </div>

        {activeError ? (
          <div
            role="alert"
            className="rounded-xl border border-rose-300 bg-rose-50 px-4 py-3 text-sm text-rose-800"
          >
            {activeError}
          </div>
        ) : null}

        <fieldset className="flex flex-col gap-2">
          <legend className="text-sm font-medium text-slate-800">
            Tipo de registro
          </legend>
          <div className="grid grid-cols-2 gap-2.5">
            <button
              type="button"
              aria-pressed={!isServiceItem}
              onClick={() => setIsServiceItem(false)}
              className={
                !isServiceItem
                  ? "min-h-11 rounded-xl border border-[#141d24] bg-[#141d24] px-3 py-2 text-xs font-semibold text-white hover:cursor-pointer sm:text-sm"
                  : "min-h-11 rounded-xl border border-slate-300 bg-white px-3 py-2 text-xs font-medium text-slate-700 hover:cursor-pointer hover:bg-slate-50 sm:text-sm"
              }
            >
              Producto (con stock)
            </button>
            <button
              type="button"
              aria-pressed={isServiceItem}
              onClick={() => setIsServiceItem(true)}
              className={
                isServiceItem
                  ? "min-h-11 rounded-xl border border-[#141d24] bg-[#141d24] px-3 py-2 text-xs font-semibold text-white hover:cursor-pointer sm:text-sm"
                  : "min-h-11 rounded-xl border border-slate-300 bg-white px-3 py-2 text-xs font-medium text-slate-700 hover:cursor-pointer hover:bg-slate-50 sm:text-sm"
              }
            >
              Servicio / Estudio / Tarifa
            </button>
          </div>
        </fieldset>

        <div className="grid gap-4 sm:grid-cols-2">
          <div className="flex flex-col gap-1.5">
            <label htmlFor={nameId} className="text-sm font-medium text-slate-800">
              Nombre <span aria-hidden="true">*</span>
            </label>
            <input
              id={nameId}
              name="name"
              type="text"
              required
              autoFocus
              maxLength={200}
              value={name}
              onChange={(event) => {
                setName(event.target.value);
                setValidationError(null);
              }}
              className="min-h-12 w-full rounded-xl border border-slate-300 bg-white px-3.5 py-2.5 text-base text-slate-900"
              placeholder={isServiceItem ? "Ej. Perfil 20" : "Ej. Pan de campo"}
            />
          </div>

          <div className="flex flex-col gap-1.5">
            <label htmlFor={skuId} className="text-sm font-medium text-slate-800">
              Codigo o SKU (opcional)
            </label>
            <input
              id={skuId}
              name="sku"
              type="text"
              maxLength={80}
              spellCheck={false}
              autoCorrect="off"
              autoCapitalize="characters"
              value={sku}
              onChange={(event) => {
                setSku(event.target.value);
                setValidationError(null);
              }}
              className="min-h-12 w-full rounded-xl border border-slate-300 bg-white px-3.5 py-2.5 text-base text-slate-900"
              placeholder="Ej. PAN-CAMPO"
            />
          </div>
        </div>

        <div className="flex flex-col gap-1.5">
          <label htmlFor={descriptionId} className="text-sm font-medium text-slate-800">
            Descripcion (opcional)
          </label>
          <textarea
            id={descriptionId}
            name="description"
            rows={3}
            value={description}
            onChange={(event) => setDescription(event.target.value)}
            className="w-full rounded-xl border border-slate-300 bg-white px-3.5 py-2.5 text-base text-slate-900"
            placeholder="Describe brevemente que incluye o sus caracteristicas principales..."
          />
        </div>

        <div className="grid gap-4 sm:grid-cols-3">
          <div className="flex flex-col gap-1.5">
            <label htmlFor={priceId} className="text-sm font-medium text-slate-800">
              Precio <span aria-hidden="true">*</span>
            </label>
            <input
              id={priceId}
              name="price"
              type="text"
              inputMode="decimal"
              required
              value={priceText}
              onChange={(event) => {
                setPriceText(event.target.value);
                setValidationError(null);
              }}
              className="min-h-12 w-full rounded-xl border border-slate-300 bg-white px-3.5 py-2.5 text-base text-slate-900"
              placeholder="3.50"
            />
          </div>

          <div className="flex flex-col gap-1.5">
            <label htmlFor={currencyId} className="text-sm font-medium text-slate-800">
              Moneda <span aria-hidden="true">*</span>
            </label>
            <input
              id={currencyId}
              name="currency"
              type="text"
              required
              maxLength={10}
              spellCheck={false}
              autoCorrect="off"
              autoCapitalize="characters"
              value={currency}
              onChange={(event) => {
                setCurrency(event.target.value);
                setValidationError(null);
              }}
              className="min-h-12 w-full rounded-xl border border-slate-300 bg-white px-3.5 py-2.5 text-base uppercase text-slate-900"
              placeholder="USD"
            />
          </div>

          {!isServiceItem ? (
            <div className="flex flex-col gap-1.5">
              <label htmlFor={stockId} className="text-sm font-medium text-slate-800">
                Disponibles <span aria-hidden="true">*</span>
              </label>
              <input
                id={stockId}
                name="stock_quantity"
                type="text"
                inputMode="numeric"
                required
                value={stockText}
                onChange={(event) => {
                  setStockText(event.target.value);
                  setValidationError(null);
                }}
                className="min-h-12 w-full rounded-xl border border-slate-300 bg-white px-3.5 py-2.5 text-base text-slate-900"
                placeholder="20"
              />
            </div>
          ) : (
            <div className="flex flex-col justify-center rounded-xl border border-slate-200 bg-slate-50 px-3.5 py-2 text-xs text-slate-600">
              Servicio o estudio sin limite de inventario fisico.
            </div>
          )}
        </div>

        <fieldset className="flex flex-col gap-3 rounded-xl border border-slate-200 bg-slate-50/70 p-4">
          <legend className="px-1.5 text-sm font-medium text-slate-800">
            Detalles extra (opcional)
          </legend>

          {attributes.length === 0 ? (
            <p className="text-xs text-slate-500">
              Agrega datos como peso, color, talla o tiempo de preparacion si el bot los necesita.
            </p>
          ) : (
            <div className="flex flex-col gap-2.5">
              {attributes.map((entry, index) => (
                <div
                  key={entry.id}
                  className="grid gap-2 sm:grid-cols-[1fr_1fr_auto]"
                >
                  <input
                    type="text"
                    aria-label={`Nombre del detalle ${index + 1}`}
                    value={entry.key}
                    onChange={(event) =>
                      handleAttributeChange(entry.id, "key", event.target.value)
                    }
                    className="min-h-11 rounded-xl border border-slate-300 bg-white px-3 text-base text-slate-900"
                    placeholder="Ej. peso"
                  />
                  <input
                    type="text"
                    aria-label={`Valor del detalle ${index + 1}`}
                    value={entry.value}
                    onChange={(event) =>
                      handleAttributeChange(entry.id, "value", event.target.value)
                    }
                    className="min-h-11 rounded-xl border border-slate-300 bg-white px-3 text-base text-slate-900"
                    placeholder="Ej. 500 g"
                  />
                  <button
                    type="button"
                    onClick={() => handleRemoveAttribute(entry.id)}
                    className="inline-flex min-h-11 items-center gap-1.5 rounded-xl border border-slate-300 bg-white px-3 text-xs font-medium text-slate-700 transition hover:cursor-pointer hover:bg-slate-100"
                  >
                    <LuTrash2 aria-hidden="true" className="h-3.5 w-3.5 shrink-0" />
                    <span>Quitar</span>
                  </button>
                </div>
              ))}
            </div>
          )}

          <div>
            <button
              type="button"
              onClick={handleAddAttribute}
              className="inline-flex items-center gap-1 text-xs font-semibold text-[#141d24] underline-offset-2 hover:cursor-pointer hover:underline"
            >
              <LuPlus aria-hidden="true" className="h-3.5 w-3.5 shrink-0" />
              <span>Agregar detalle</span>
            </button>
          </div>
        </fieldset>

        <div className="border-t border-slate-200 pt-2">
          <ToggleSwitch
            name="is_active"
            label="Disponible en catalogo"
            description="Si lo ocultas, el asistente dejara de ofrecer este producto."
            checked={isActive}
            onChange={setIsActive}
          />
        </div>

        <div className="flex flex-col-reverse gap-2 border-t border-slate-200 pt-4 sm:flex-row sm:justify-end">
          <button
            type="button"
            disabled={isSaving}
            onClick={onClose}
            className="min-h-12 rounded-xl border border-slate-300 px-4 py-2.5 text-sm font-medium text-slate-700 transition hover:cursor-pointer hover:bg-slate-50 disabled:cursor-not-allowed disabled:opacity-50"
          >
            Cancelar
          </button>
          <button
            type="submit"
            disabled={isSaving}
            className="inline-flex min-h-12 items-center justify-center gap-2 rounded-xl bg-[#141d24] px-5 py-2.5 text-sm font-semibold text-white transition hover:cursor-pointer hover:bg-[#1e2c36] disabled:cursor-not-allowed disabled:opacity-60"
          >
            <LuSave aria-hidden="true" className="h-4 w-4 shrink-0" />
            <span>
              {isSaving
                ? "Guardando..."
                : editingProduct
                  ? "Guardar cambios"
                  : "Agregar producto"}
            </span>
          </button>
        </div>
      </form>
    </dialog>
  );
};
