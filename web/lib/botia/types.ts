export type DayKey =
  | "monday"
  | "tuesday"
  | "wednesday"
  | "thursday"
  | "friday"
  | "saturday"
  | "sunday";

export type BusinessHoursMode = "handoff_only" | "full";

export interface TimeRangeDto {
  open: string;
  close: string;
}

export type BusinessHoursSchedule = {
  time_zone: string;
  mode: BusinessHoursMode;
  days: Partial<Record<DayKey, TimeRangeDto[]>>;
  out_of_hours_message: string;
};

export type BusinessHoursPayload = Record<string, never> | BusinessHoursSchedule;

export interface EnabledTools {
  catalog: boolean;
  leads: boolean;
  faq: boolean;
  handoff: boolean;
}

export interface BotResponse {
  id: string;
  tenant_id: string;
  channel_id: string | null;
  name: string;
  system_prompt: string;
  tone: string;
  llm_provider: string;
  llm_model: string;
  enabled_tools: Partial<EnabledTools>;
  business_hours: BusinessHoursPayload;
  is_active: boolean;
  created_at: string;
  updated_at: string;
}

export interface BotWriteRequest {
  channel_id: string | null;
  name: string;
  system_prompt: string;
  tone: string;
  llm_provider: string;
  llm_model: string;
  enabled_tools: EnabledTools;
  business_hours: BusinessHoursPayload;
  is_active: boolean;
}

export interface PreviewRequest {
  text: string;
}

export interface PreviewResponse {
  text: string;
  input_tokens: number;
  output_tokens: number;
}

export interface ProductResponse {
  id: string;
  tenant_id: string;
  sku: string | null;
  name: string;
  description: string | null;
  price_cents: number;
  currency: string;
  stock_quantity: number;
  attributes: Record<string, unknown>;
  is_active: boolean;
  created_at: string;
  updated_at: string;
}

export interface ProductWriteRequest {
  sku: string | null;
  name: string;
  description: string | null;
  price_cents: number;
  currency: string;
  stock_quantity: number;
  attributes: Record<string, unknown>;
  is_active: boolean;
}

export interface PanelServerConfig {
  default_tenant_id: string;
  has_server_api_key: boolean;
  api_url_configured: boolean;
}

export interface AttributeEntry {
  id: string;
  key: string;
  value: string;
}

export const SANDBOX_TENANT_ID = "00000000-0000-4000-a100-000000000001";
export const SANDBOX_TELEGRAM_CHANNEL_ID = "00000000-0000-4000-b100-000000000001";

export const DEFAULT_LLM_PROVIDER = "gemini";
export const DEFAULT_LLM_MODEL = "gemini-3.5-flash-lite";

export interface LlmModelOption {
  provider: string;
  providerLabel: string;
  model: string;
  label: string;
}

export const LLM_MODEL_OPTIONS: readonly LlmModelOption[] = [
  {
    provider: "gemini",
    providerLabel: "Google Gemini",
    model: "gemini-3.5-flash-lite",
    label: "Gemini 3.5 Flash Lite (Recomendado)",
  },
  {
    provider: "gemini",
    providerLabel: "Google Gemini",
    model: "gemini-2.5-flash",
    label: "Gemini 2.5 Flash",
  },
  {
    provider: "claude",
    providerLabel: "Anthropic Claude",
    model: "claude-sonnet-4-6",
    label: "Claude Sonnet 4.6",
  },
  {
    provider: "claude",
    providerLabel: "Anthropic Claude",
    model: "claude-haiku-4-5",
    label: "Claude Haiku 4.5",
  },
  {
    provider: "openai",
    providerLabel: "OpenAI ChatGPT",
    model: "gpt-5-mini",
    label: "ChatGPT (GPT-5 Mini)",
  },
  {
    provider: "openai",
    providerLabel: "OpenAI ChatGPT",
    model: "gpt-4o",
    label: "ChatGPT (GPT-4o)",
  },
];

export interface BotGoalTemplate {
  id: string;
  label: string;
  description: string;
  system_prompt: string;
  tone: string;
  enabled_tools: EnabledTools;
}

export const BOT_GOAL_TEMPLATES: readonly BotGoalTemplate[] = [
  {
    id: "info_services",
    label: "Consultas, precios y horarios",
    description: "Ideal para clinicas, laboratorios, consultorios o servicios.",
    system_prompt:
      "Eres el asistente de atencion e informacion del negocio. Responde con claridad los precios de estudios, consultas o servicios usando el catalogo activo, indica requisitos o detalles cuando existan y comparte el horario de atencion. Si el cliente necesita atencion personalizada o agendar algo complejo, ofrece pasarlo con una persona.",
    tone: "professional",
    enabled_tools: { catalog: true, leads: false, faq: true, handoff: true },
  },
  {
    id: "sales",
    label: "Ventas y catalogo",
    description: "Ideal para tiendas, restaurantes o ecommerce.",
    system_prompt:
      "Eres el asistente comercial del negocio. Ayuda a los clientes a encontrar productos, informa precios y disponibilidad real del catalogo activo y orienta la compra de forma amable y breve.",
    tone: "friendly",
    enabled_tools: { catalog: true, leads: true, faq: true, handoff: true },
  },
  {
    id: "leads",
    label: "Captacion de clientes",
    description: "Ideal para cotizaciones, inmobiliarias o servicios B2B.",
    system_prompt:
      "Eres el asistente de contacto comercial. Responde dudas iniciales sobre servicios y solicita de manera amable los datos basicos del interesado para que un asesor lo contacte.",
    tone: "friendly",
    enabled_tools: { catalog: true, leads: true, faq: true, handoff: true },
  },
  {
    id: "support",
    label: "Solo atencion y FAQ",
    description: "Responde preguntas frecuentes y deriva casos complejos.",
    system_prompt:
      "Eres el asistente de soporte al cliente. Responde dudas frecuentes con base en la informacion del negocio y transfiere a una persona cuando el caso requiera revision humana.",
    tone: "concise",
    enabled_tools: { catalog: false, leads: false, faq: true, handoff: true },
  },
];

export const COUNTRY_OPTIONS: ReadonlyArray<{ code: string; label: string }> = [
  { code: "EC", label: "Ecuador" },
  { code: "VE", label: "Venezuela" },
  { code: "CL", label: "Chile" },
  { code: "CO", label: "Colombia" },
  { code: "PE", label: "Peru" },
  { code: "MX", label: "Mexico" },
  { code: "AR", label: "Argentina" },
  { code: "US", label: "Estados Unidos" },
  { code: "ES", label: "Espana" },
  { code: "OTHER", label: "Otro pais" },
];

export interface AuthLoginPayload {
  identifier: string;
  password: string;
}

export interface AuthRegisterPayload {
  first_name: string;
  last_name: string;
  full_name: string;
  email: string;
  phone: string;
  country: string;
  business_name: string;
  password: string;
}

export const DAY_OPTIONS: ReadonlyArray<{ key: DayKey; label: string; shortLabel: string }> = [
  { key: "monday", label: "Lunes", shortLabel: "Lun" },
  { key: "tuesday", label: "Martes", shortLabel: "Mar" },
  { key: "wednesday", label: "Miercoles", shortLabel: "Mie" },
  { key: "thursday", label: "Jueves", shortLabel: "Jue" },
  { key: "friday", label: "Viernes", shortLabel: "Vie" },
  { key: "saturday", label: "Sabado", shortLabel: "Sab" },
  { key: "sunday", label: "Domingo", shortLabel: "Dom" },
];

export const TIME_ZONE_OPTIONS: ReadonlyArray<{ value: string; label: string }> = [
  { value: "America/Guayaquil", label: "Ecuador (Guayaquil)" },
  { value: "America/Caracas", label: "Venezuela (Caracas)" },
  { value: "America/Santiago", label: "Chile (Santiago)" },
  { value: "America/Bogota", label: "Colombia (Bogota)" },
  { value: "America/Lima", label: "Peru (Lima)" },
  { value: "America/Mexico_City", label: "Mexico (CDMX)" },
  { value: "America/Argentina/Buenos_Aires", label: "Argentina (Buenos Aires)" },
  { value: "UTC", label: "Horario universal (UTC)" },
];

export const TONE_PRESETS: ReadonlyArray<{ value: string; label: string }> = [
  { value: "friendly", label: "Amable" },
  { value: "professional", label: "Profesional" },
  { value: "concise", label: "Directo" },
  { value: "enthusiastic", label: "Entusiasta" },
];
