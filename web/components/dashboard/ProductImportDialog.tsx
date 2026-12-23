"use client";

import { useEffect, useId, useRef, useState } from "react";
import { LuDownload, LuUpload, LuX } from "react-icons/lu";
import { createProduct, importProductsFile } from "@/lib/botia/api";
import type { ProductResponse, ProductWriteRequest } from "@/lib/botia/types";
import { formatMoneyDisplay, parseCsvProducts } from "@/lib/botia/validation";

interface ProductImportDialogProps {
  tenantId: string;
  onClose: () => void;
  onImported: (createdProducts: ProductResponse[], message: string) => void;
}

export const ProductImportDialog = ({
  tenantId,
  onClose,
  onImported,
}: ProductImportDialogProps) => {
  const dialogRef = useRef<HTMLDialogElement>(null);
  const titleId = useId();
  const fileInputId = useId();

  const [selectedFile, setSelectedFile] = useState<File | null>(null);
  const [parsedProducts, setParsedProducts] = useState<ProductWriteRequest[]>([]);
  const [isImporting, setIsImporting] = useState(false);
  const [errorMessage, setErrorMessage] = useState<string | null>(null);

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

  const handleFileChange = async (event: React.ChangeEvent<HTMLInputElement>) => {
    const file = event.target.files?.[0] ?? null;
    setSelectedFile(file);
    setParsedProducts([]);
    setErrorMessage(null);

    if (!file) {
      return;
    }

    const lowerName = file.name.toLowerCase();
    if (lowerName.endsWith(".csv")) {
      const content = await file.text();
      const result = parseCsvProducts(content);
      if (result.error) {
        setErrorMessage(result.error);
        return;
      }
      setParsedProducts(result.products);
    }
  };

  const handleDownloadTemplate = () => {
    const sampleCsv = [
      "nombre,sku,descripcion,precio,moneda,stock",
      "Pan de campo,PAN-CAMPO,Pan artesanal de masa madre,3.50,USD,20",
      "Croissant de mantequilla,CROISSANT,Horneado cada manana,2.25,USD,30",
    ].join("\n");

    const blob = new Blob([sampleCsv], { type: "text/csv;charset=utf-8;" });
    const url = URL.createObjectURL(blob);
    const link = document.createElement("a");
    link.href = url;
    link.download = "plantilla-productos-akryonix.csv";
    link.click();
    URL.revokeObjectURL(url);
  };

  const handleSubmit = async (event: React.FormEvent<HTMLFormElement>) => {
    event.preventDefault();

    if (!selectedFile) {
      setErrorMessage("Selecciona un archivo Excel, CSV o PDF.");
      return;
    }

    setIsImporting(true);
    setErrorMessage(null);

    try {
      if (parsedProducts.length > 0) {
        const created: ProductResponse[] = [];
        for (const item of parsedProducts) {
          const saved = await createProduct(tenantId, item);
          created.push(saved);
        }
        onImported(
          created,
          `Se importaron ${created.length} productos correctamente.`,
        );
        onClose();
        return;
      }

      const result = await importProductsFile(tenantId, selectedFile);
      onImported(
        [],
        result.message || `Archivo procesado: ${result.imported_count} productos importados.`,
      );
      onClose();
    } catch (error) {
      setErrorMessage(
        error instanceof Error
          ? error.message
          : "No se pudo importar el archivo de productos.",
      );
    } finally {
      setIsImporting(false);
    }
  };

  const handleCancel = (event: React.SyntheticEvent<HTMLDialogElement>) => {
    event.preventDefault();
    if (!isImporting) {
      onClose();
    }
  };

  const fileExtension = selectedFile?.name.split(".").pop()?.toLowerCase() ?? "";
  const isBinarySpreadsheetOrPdf =
    fileExtension === "xlsx" || fileExtension === "xls" || fileExtension === "pdf";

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
              Importar catalogo desde Excel o PDF
            </h1>
            <p className="mt-1 text-sm text-slate-600">
              Sube tu lista de productos en Excel (.xlsx / .csv) o PDF para cargarlos rapido.
            </p>
          </div>
          <button
            type="button"
            disabled={isImporting}
            onClick={onClose}
            className="inline-flex min-h-10 items-center gap-1.5 rounded-lg border border-slate-300 px-3 py-1.5 text-sm font-medium text-slate-700 transition hover:cursor-pointer hover:bg-slate-50 disabled:cursor-not-allowed disabled:opacity-50"
          >
            <LuX aria-hidden="true" className="h-4 w-4 shrink-0" />
            <span>Cerrar</span>
          </button>
        </div>

        {errorMessage ? (
          <div
            role="alert"
            className="rounded-xl border border-rose-300 bg-rose-50 px-4 py-3 text-sm text-rose-800"
          >
            {errorMessage}
          </div>
        ) : null}

        <div className="flex flex-col gap-2">
          <div className="flex flex-wrap items-center justify-between gap-2">
            <label htmlFor={fileInputId} className="text-sm font-medium text-slate-800">
              Archivo (.xlsx, .xls, .csv, .pdf) <span aria-hidden="true">*</span>
            </label>
            <button
              type="button"
              onClick={handleDownloadTemplate}
              className="inline-flex items-center gap-1.5 text-xs font-semibold text-[#141d24] underline-offset-2 hover:cursor-pointer hover:underline"
            >
              <LuDownload aria-hidden="true" className="h-3.5 w-3.5 shrink-0" />
              <span>Descargar plantilla CSV</span>
            </button>
          </div>

          <input
            id={fileInputId}
            name="catalog_file"
            type="file"
            accept=".xlsx,.xls,.csv,.pdf,application/pdf,text/csv,application/vnd.openxmlformats-officedocument.spreadsheetml.sheet,application/vnd.ms-excel"
            onChange={(event) => void handleFileChange(event)}
            className="min-h-12 w-full rounded-xl border border-slate-300 bg-slate-50 px-3.5 py-2.5 text-sm text-slate-800 file:mr-3 file:rounded-lg file:border-0 file:bg-[#141d24] file:px-3 file:py-1.5 file:text-xs file:font-semibold file:text-white"
          />
          <p className="text-xs text-slate-500">
            Para carga inmediata desde el navegador puedes exportar tu Excel como CSV (utf-8) con columnas nombre, sku, descripcion, precio, moneda y stock.
          </p>
        </div>

        {isBinarySpreadsheetOrPdf ? (
          <div className="rounded-xl border border-slate-200 bg-slate-50 px-4 py-3 text-xs text-slate-700">
            Archivo seleccionado: <span className="font-semibold">{selectedFile?.name}</span>. Se enviara al backend para extraer los productos automaticamente.
          </div>
        ) : null}

        {parsedProducts.length > 0 ? (
          <div className="flex flex-col gap-2 rounded-xl border border-slate-200 bg-slate-50 p-3.5">
            <p className="text-xs font-semibold text-slate-800">
              Vista previa lista para importar ({parsedProducts.length} productos):
            </p>
            <ul className="max-h-44 divide-y divide-slate-200 overflow-y-auto rounded-lg border border-slate-200 bg-white text-xs">
              {parsedProducts.map((item, index) => (
                <li
                  key={`${item.name}-${index}`}
                  className="flex items-center justify-between gap-3 px-3 py-2"
                >
                  <span className="font-medium text-slate-900">{item.name}</span>
                  <span className="shrink-0 text-slate-600">
                    ${formatMoneyDisplay(item.price_cents, item.currency)} ·{" "}
                    {item.stock_quantity} disp.
                  </span>
                </li>
              ))}
            </ul>
          </div>
        ) : null}

        <div className="flex flex-col-reverse gap-2 border-t border-slate-200 pt-4 sm:flex-row sm:justify-end">
          <button
            type="button"
            disabled={isImporting}
            onClick={onClose}
            className="min-h-12 rounded-xl border border-slate-300 px-4 py-2.5 text-sm font-medium text-slate-700 transition hover:cursor-pointer hover:bg-slate-50 disabled:cursor-not-allowed disabled:opacity-50"
          >
            Cancelar
          </button>
          <button
            type="submit"
            disabled={isImporting || !selectedFile}
            className="inline-flex min-h-12 items-center justify-center gap-2 rounded-xl bg-[#141d24] px-5 py-2.5 text-sm font-semibold text-white transition hover:cursor-pointer hover:bg-[#1e2c36] disabled:cursor-not-allowed disabled:opacity-60"
          >
            <LuUpload aria-hidden="true" className="h-4 w-4 shrink-0" />
            <span>{isImporting ? "Importando..." : "Importar productos"}</span>
          </button>
        </div>
      </form>
    </dialog>
  );
};
