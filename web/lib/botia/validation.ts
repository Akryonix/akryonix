import type {
  AttributeEntry,
  BotWriteRequest,
  BusinessHoursPayload,
  BusinessHoursSchedule,
  DayKey,
  ProductWriteRequest,
  TimeRangeDto,
} from "./types";
import { DAY_OPTIONS } from "./types";

const UUID_PATTERN =
  /^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$/i;
const TIME_PATTERN = /^([01]\d|2[0-3]):[0-5]\d$/;

export const isValidUuid = (value: string): boolean => {
  return UUID_PATTERN.test(value.trim());
};

export const isBusinessHoursSchedule = (
  hours: BusinessHoursPayload,
): hours is BusinessHoursSchedule => {
  return (
    typeof (hours as Partial<BusinessHoursSchedule>).time_zone === "string"
  );
};

export const isAlwaysOpenSchedule = (hours: BusinessHoursPayload): boolean => {
  return !isBusinessHoursSchedule(hours);
};

const toMinutes = (time: string): number => {
  const [hoursText, minutesText] = time.split(":");
  return Number(hoursText) * 60 + Number(minutesText);
};

export const validateBusinessHours = (
  isAlwaysOpen: boolean,
  schedule: BusinessHoursSchedule,
): string | null => {
  if (isAlwaysOpen) {
    return null;
  }

  if (!schedule.time_zone.trim()) {
    return "La zona horaria IANA es obligatoria.";
  }

  if (!schedule.out_of_hours_message.trim()) {
    return "El mensaje de fuera de horario es obligatorio.";
  }

  let totalRanges = 0;

  for (const day of DAY_OPTIONS) {
    const ranges = schedule.days[day.key] ?? [];
    if (ranges.length === 0) {
      continue;
    }

    totalRanges += ranges.length;

    for (const range of ranges) {
      if (!TIME_PATTERN.test(range.open) || !TIME_PATTERN.test(range.close)) {
        return `Formato de hora invalido en ${day.label}. Usa HH:mm en 24 horas.`;
      }

      if (toMinutes(range.open) >= toMinutes(range.close)) {
        return `En ${day.label}, la hora de apertura (${range.open}) debe ser menor que la de cierre (${range.close}).`;
      }
    }

    const sorted = [...ranges].sort((a, b) => toMinutes(a.open) - toMinutes(b.open));
    for (let index = 1; index < sorted.length; index += 1) {
      if (toMinutes(sorted[index - 1].close) > toMinutes(sorted[index].open)) {
        return `Hay rangos que se solapan en ${day.label}.`;
      }
    }
  }

  if (totalRanges === 0) {
    return "Configura al menos un rango de atencion o activa el modo 24/7.";
  }

  return null;
};

export const buildCleanBusinessHours = (
  isAlwaysOpen: boolean,
  schedule: BusinessHoursSchedule,
): BusinessHoursPayload => {
  if (isAlwaysOpen) {
    return {};
  }

  const cleanDays: Partial<Record<DayKey, TimeRangeDto[]>> = {};

  for (const day of DAY_OPTIONS) {
    const ranges = schedule.days[day.key];
    if (ranges && ranges.length > 0) {
      cleanDays[day.key] = [...ranges].sort(
        (a, b) => toMinutes(a.open) - toMinutes(b.open),
      );
    }
  }

  return {
    time_zone: schedule.time_zone.trim(),
    mode: schedule.mode,
    days: cleanDays,
    out_of_hours_message: schedule.out_of_hours_message.trim(),
  };
};

export const validateBotPayload = (
  payload: BotWriteRequest,
  isAlwaysOpen: boolean,
): string | null => {
  if (payload.channel_id !== null && !isValidUuid(payload.channel_id)) {
    return "El ID del canal debe ser un UUID valido o quedar vacio.";
  }

  const name = payload.name.trim();
  if (!name) {
    return "El nombre del bot es obligatorio.";
  }
  if (name.length > 120) {
    return "El nombre del bot no puede superar 120 caracteres.";
  }

  if (!payload.system_prompt.trim()) {
    return "El prompt del sistema es obligatorio.";
  }

  const tone = payload.tone.trim();
  if (!tone) {
    return "El tono es obligatorio.";
  }
  if (tone.length > 60) {
    return "El tono no puede superar 60 caracteres.";
  }

  const provider = payload.llm_provider.trim().toLowerCase();
  if (!provider) {
    return "El proveedor de IA es obligatorio.";
  }
  if (provider.length > 50) {
    return "El proveedor de IA no puede superar 50 caracteres.";
  }

  const model = payload.llm_model.trim();
  if (!model) {
    return "El modelo de IA es obligatorio.";
  }
  if (model.length > 100) {
    return "El modelo de IA no puede superar 100 caracteres.";
  }

  if (!isAlwaysOpen && isBusinessHoursSchedule(payload.business_hours)) {
    return validateBusinessHours(false, payload.business_hours);
  }

  return null;
};

// Parse decimal text (e.g. "3.50" or "3,50") into integer cents without float drift
export const parsePriceToCents = (rawValue: string): number | null => {
  const normalized = rawValue.trim().replace(",", ".");
  if (!/^\d+(\.\d{1,2})?$/.test(normalized)) {
    return null;
  }

  const [wholePart, fractionalPart = ""] = normalized.split(".");
  const paddedFraction = fractionalPart.padEnd(2, "0");
  const cents = Number(wholePart) * 100 + Number(paddedFraction);

  if (!Number.isSafeInteger(cents) || cents < 0 || cents > 2147483647) {
    return null;
  }

  return cents;
};

export const formatCentsToDecimal = (priceCents: number): string => {
  const whole = Math.floor(priceCents / 100);
  const fraction = String(priceCents % 100).padStart(2, "0");
  return `${whole}.${fraction}`;
};

export const formatMoneyDisplay = (priceCents: number, currency: string): string => {
  return `${formatCentsToDecimal(priceCents)} ${currency.toUpperCase()}`;
};

export const parseAttributesEntries = (
  entries: AttributeEntry[],
): { value: Record<string, unknown>; error: string | null } => {
  const result: Record<string, unknown> = {};

  for (const entry of entries) {
    const key = entry.key.trim();
    const rawValue = entry.value.trim();

    if (!key && !rawValue) {
      continue;
    }

    if (!key) {
      return { value: {}, error: "Cada atributo debe tener un nombre de clave." };
    }

    if (rawValue === "true") {
      result[key] = true;
    } else if (rawValue === "false") {
      result[key] = false;
    } else if (/^-?\d+(\.\d+)?$/.test(rawValue)) {
      result[key] = Number(rawValue);
    } else {
      result[key] = rawValue;
    }
  }

  return { value: result, error: null };
};

export const validateProductPayload = (payload: ProductWriteRequest): string | null => {
  const name = payload.name.trim();
  if (!name) {
    return "El nombre del producto es obligatorio.";
  }
  if (name.length > 200) {
    return "El nombre del producto no puede superar 200 caracteres.";
  }

  if (payload.sku && payload.sku.trim().length > 80) {
    return "El SKU no puede superar 80 caracteres.";
  }

  if (!Number.isInteger(payload.price_cents) || payload.price_cents < 0) {
    return "El precio debe ser un monto valido mayor o igual a cero.";
  }

  if (!Number.isInteger(payload.stock_quantity) || payload.stock_quantity < 0) {
    return "El stock debe ser un numero entero mayor o igual a cero.";
  }

  const currency = payload.currency.trim();
  if (!currency) {
    return "La moneda es obligatoria.";
  }
  if (currency.length > 10) {
    return "La moneda no puede superar 10 caracteres.";
  }

  return null;
};

const splitCsvLine = (line: string, delimiter: string): string[] => {
  const fields: string[] = [];
  let current = "";
  let inQuotes = false;

  for (let index = 0; index < line.length; index += 1) {
    const char = line[index];
    if (char === '"') {
      if (inQuotes && line[index + 1] === '"') {
        current += '"';
        index += 1;
      } else {
        inQuotes = !inQuotes;
      }
    } else if (char === delimiter && !inQuotes) {
      fields.push(current.trim());
      current = "";
    } else {
      current += char;
    }
  }

  fields.push(current.trim());
  return fields;
};

export const parseCsvProducts = (
  csvText: string,
): { products: ProductWriteRequest[]; error: string | null } => {
  const lines = csvText
    .replace(/^\uFEFF/, "")
    .split(/\r?\n/)
    .map((line) => line.trim())
    .filter((line) => line.length > 0);

  if (lines.length < 2) {
    return {
      products: [],
      error: "El archivo debe incluir una fila de encabezados y al menos un producto.",
    };
  }

  const delimiter = lines[0].includes(";") && !lines[0].includes(",") ? ";" : ",";
  const headers = splitCsvLine(lines[0], delimiter).map((header) =>
    header.toLowerCase().trim(),
  );

  const findColumn = (candidates: string[]): number => {
    return headers.findIndex((header) => candidates.includes(header));
  };

  const nameIndex = findColumn(["nombre", "name", "producto"]);
  const skuIndex = findColumn(["sku", "codigo", "code"]);
  const descriptionIndex = findColumn(["descripcion", "description", "detalle"]);
  const priceIndex = findColumn(["precio", "price", "valor"]);
  const currencyIndex = findColumn(["moneda", "currency"]);
  const stockIndex = findColumn(["stock", "cantidad", "stock_quantity", "disponibles"]);

  if (nameIndex < 0 || priceIndex < 0) {
    return {
      products: [],
      error:
        "El archivo necesita al menos las columnas 'nombre' (o 'name') y 'precio' (o 'price').",
    };
  }

  const products: ProductWriteRequest[] = [];

  for (let rowIndex = 1; rowIndex < lines.length; rowIndex += 1) {
    const cells = splitCsvLine(lines[rowIndex], delimiter);
    const name = cells[nameIndex] ?? "";
    const rawPrice = cells[priceIndex] ?? "0";
    const priceCents = parsePriceToCents(rawPrice);

    if (priceCents === null) {
      return {
        products: [],
        error: `Precio invalido en la fila ${rowIndex + 1}: "${rawPrice}".`,
      };
    }

    const rawStock = stockIndex >= 0 ? (cells[stockIndex] ?? "0") : "0";
    if (!/^\d+$/.test(rawStock.trim() || "0")) {
      return {
        products: [],
        error: `Stock invalido en la fila ${rowIndex + 1}: "${rawStock}".`,
      };
    }

    const product: ProductWriteRequest = {
      sku: skuIndex >= 0 && cells[skuIndex] ? cells[skuIndex] : null,
      name,
      description:
        descriptionIndex >= 0 && cells[descriptionIndex]
          ? cells[descriptionIndex]
          : null,
      price_cents: priceCents,
      currency:
        currencyIndex >= 0 && cells[currencyIndex]
          ? cells[currencyIndex].toUpperCase()
          : "USD",
      stock_quantity: Number(rawStock.trim() || "0"),
      attributes: {},
      is_active: true,
    };

    const validationError = validateProductPayload(product);
    if (validationError) {
      return {
        products: [],
        error: `Fila ${rowIndex + 1}: ${validationError}`,
      };
    }

    products.push(product);
  }

  return { products, error: null };
};
