"use client";

import { useId, useState } from "react";
import { LuMessageSquare, LuPlus, LuRefreshCw, LuSave } from "react-icons/lu";
import type {
  BotResponse,
  BotWriteRequest,
  BusinessHoursSchedule,
  EnabledTools,
} from "@/lib/botia/types";
import {
  BOT_GOAL_TEMPLATES,
  DEFAULT_LLM_MODEL,
  DEFAULT_LLM_PROVIDER,
  LLM_MODEL_OPTIONS,
  SANDBOX_TELEGRAM_CHANNEL_ID,
  TONE_PRESETS,
} from "@/lib/botia/types";
import {
  buildCleanBusinessHours,
  isBusinessHoursSchedule,
  validateBotPayload,
} from "@/lib/botia/validation";
import { BusinessHoursEditor } from "./BusinessHoursEditor";
import { ToggleSwitch } from "./ToggleSwitch";

interface BotEditorViewProps {
  bots: BotResponse[];
  selectedBotId: string | null;
  isLoading: boolean;
  isSaving: boolean;
  saveError: string | null;
  onSelectBot: (botId: string | null) => void;
  onRefresh: () => void;
  onSaveBot: (botId: string | null, payload: BotWriteRequest) => Promise<void>;
  onOpenPreview: (botId: string) => void;
}

const DEFAULT_SCHEDULE: BusinessHoursSchedule = {
  time_zone: "America/Guayaquil",
  mode: "handoff_only",
  days: {
    monday: [{ open: "08:00", close: "18:00" }],
    tuesday: [{ open: "08:00", close: "18:00" }],
    wednesday: [{ open: "08:00", close: "18:00" }],
    thursday: [{ open: "08:00", close: "18:00" }],
    friday: [{ open: "08:00", close: "18:00" }],
  },
  out_of_hours_message:
    "Nuestro equipo atiende de lunes a viernes de 08:00 a 18:00.",
};

const normalizeTools = (tools?: Partial<EnabledTools>): EnabledTools => ({
  catalog: Boolean(tools?.catalog),
  leads: Boolean(tools?.leads),
  faq: Boolean(tools?.faq),
  handoff: Boolean(tools?.handoff),
});

interface BotFormInnerProps {
  editingBot: BotResponse | null;
  isSaving: boolean;
  saveError: string | null;
  onSaveBot: (botId: string | null, payload: BotWriteRequest) => Promise<void>;
  onOpenPreview: (botId: string) => void;
}

const BotEditorForm = ({
  editingBot,
  isSaving,
  saveError,
  onSaveBot,
  onOpenPreview,
}: BotFormInnerProps) => {
  const nameId = useId();
  const promptId = useId();
  const channelIdInput = useId();
  const modelIdInput = useId();

  const initialSchedule =
    editingBot && isBusinessHoursSchedule(editingBot.business_hours)
      ? editingBot.business_hours
      : DEFAULT_SCHEDULE;

  const [name, setName] = useState(editingBot?.name ?? "");
  const [channelIdValue, setChannelIdValue] = useState(editingBot?.channel_id ?? "");
  const [systemPrompt, setSystemPrompt] = useState(editingBot?.system_prompt ?? "");
  const [tone, setTone] = useState(editingBot?.tone || "friendly");
  const [llmProvider, setLlmProvider] = useState(
    editingBot?.llm_provider || DEFAULT_LLM_PROVIDER,
  );
  const [llmModel, setLlmModel] = useState(editingBot?.llm_model || DEFAULT_LLM_MODEL);
  const [enabledTools, setEnabledTools] = useState<EnabledTools>(
    editingBot
      ? normalizeTools(editingBot.enabled_tools)
      : { catalog: true, leads: true, faq: true, handoff: true },
  );
  const [isAlwaysOpen, setIsAlwaysOpen] = useState(
    editingBot ? !isBusinessHoursSchedule(editingBot.business_hours) : true,
  );
  const [schedule, setSchedule] = useState<BusinessHoursSchedule>(initialSchedule);
  const [isActive, setIsActive] = useState(editingBot?.is_active ?? true);
  const [validationError, setValidationError] = useState<string | null>(null);

  const handleSubmit = async (event: React.FormEvent<HTMLFormElement>) => {
    event.preventDefault();

    const trimmedChannel = channelIdValue.trim();
    const payload: BotWriteRequest = {
      channel_id: trimmedChannel.length > 0 ? trimmedChannel : null,
      name: name.trim(),
      system_prompt: systemPrompt.trim(),
      tone: tone.trim(),
      llm_provider: llmProvider.trim(),
      llm_model: llmModel.trim(),
      enabled_tools: enabledTools,
      business_hours: buildCleanBusinessHours(isAlwaysOpen, schedule),
      is_active: isActive,
    };

    const clientError = validateBotPayload(payload, isAlwaysOpen);
    if (clientError) {
      setValidationError(clientError);
      return;
    }

    setValidationError(null);
    await onSaveBot(editingBot?.id ?? null, payload);
  };

  const activeError = validationError || saveError;

  return (
    <form onSubmit={handleSubmit} className="flex flex-col gap-5 pb-8">
      {activeError ? (
        <div
          role="alert"
          className="rounded-xl border border-rose-300 bg-rose-50 px-4 py-3 text-sm text-rose-800"
        >
          {activeError}
        </div>
      ) : null}

      <section className="rounded-2xl border border-slate-200 bg-white p-5 sm:p-6">
        <div className="flex flex-col gap-4 sm:flex-row sm:items-start sm:justify-between">
          <div>
            <h3 className="text-base font-semibold text-slate-900">
              Identidad del asistente
            </h3>
            <p className="mt-0.5 text-sm text-slate-600">
              Nombre visible y estilo con el que saluda y responde a tus clientes.
            </p>
          </div>
          {editingBot ? (
            <button
              type="button"
              onClick={() => onOpenPreview(editingBot.id)}
              className="inline-flex min-h-11 shrink-0 items-center justify-center gap-2 rounded-xl border border-slate-300 bg-white px-4 py-2 text-sm font-medium text-slate-800 transition hover:cursor-pointer hover:bg-slate-50"
            >
              <LuMessageSquare aria-hidden="true" className="h-4 w-4 shrink-0" />
              <span>Probar en chat</span>
            </button>
          ) : null}
        </div>

        <div className="mt-5 flex flex-col gap-5">
          <div className="flex flex-col gap-2">
            <span className="text-sm font-medium text-slate-800">
              Plantilla rapida segun tu negocio (opcional)
            </span>
            <div className="grid gap-2 sm:grid-cols-2">
              {BOT_GOAL_TEMPLATES.map((template) => (
                <button
                  key={template.id}
                  type="button"
                  onClick={() => {
                    setSystemPrompt(template.system_prompt);
                    setTone(template.tone);
                    setEnabledTools(template.enabled_tools);
                    setValidationError(null);
                  }}
                  className="flex flex-col items-start rounded-xl border border-slate-200 bg-slate-50/70 px-3.5 py-2.5 text-left transition hover:cursor-pointer hover:border-[#141d24]/40 hover:bg-white"
                >
                  <span className="text-sm font-semibold text-[#141d24]">
                    {template.label}
                  </span>
                  <span className="mt-0.5 text-xs text-slate-600">
                    {template.description}
                  </span>
                </button>
              ))}
            </div>
          </div>

          <div className="flex flex-col gap-1.5">
            <label htmlFor={nameId} className="text-sm font-medium text-slate-800">
              Nombre del asistente <span aria-hidden="true">*</span>
            </label>
            <input
              id={nameId}
              name="name"
              type="text"
              required
              maxLength={120}
              value={name}
              onChange={(event) => {
                setName(event.target.value);
                setValidationError(null);
              }}
              className="min-h-12 w-full rounded-xl border border-slate-300 bg-white px-3.5 py-2.5 text-base text-slate-900"
              placeholder="Ej. Asistente de atencion"
            />
          </div>

          <fieldset className="flex flex-col gap-2">
            <legend className="text-sm font-medium text-slate-800">
              Tono de conversacion
            </legend>
            <div className="grid grid-cols-2 gap-2.5 sm:grid-cols-4">
              {TONE_PRESETS.map((preset) => (
                <label
                  key={preset.value}
                  className="flex min-h-11 cursor-pointer items-center justify-center rounded-xl border border-slate-300 bg-white px-3 py-2 text-center text-sm font-medium text-slate-700 transition has-[:checked]:border-[#141d24] has-[:checked]:bg-[#141d24] has-[:checked]:text-white"
                >
                  <input
                    type="radio"
                    name="tone"
                    value={preset.value}
                    checked={tone === preset.value}
                    onChange={() => setTone(preset.value)}
                    className="sr-only"
                  />
                  <span>{preset.label}</span>
                </label>
              ))}
            </div>
          </fieldset>

          <div className="flex flex-col gap-1.5">
            <label htmlFor={promptId} className="text-sm font-medium text-slate-800">
              Instrucciones <span aria-hidden="true">*</span>
            </label>
            <textarea
              id={promptId}
              name="system_prompt"
              required
              rows={5}
              value={systemPrompt}
              onChange={(event) => {
                setSystemPrompt(event.target.value);
                setValidationError(null);
              }}
              className="w-full rounded-xl border border-slate-300 bg-white px-3.5 py-2.5 text-base leading-relaxed text-slate-900"
              placeholder="Describe como debe atender el asistente, que debe priorizar y que evitar..."
            />
            <span className="text-xs text-slate-500">
              Estas instrucciones guian todas las respuestas en Telegram y en la vista previa.
            </span>
          </div>

          <div className="flex flex-col gap-1.5">
            <label
              htmlFor={modelIdInput}
              className="text-sm font-medium text-slate-800"
            >
              Modelo de inteligencia artificial
            </label>
            <select
              id={modelIdInput}
              name="llm_model"
              value={`${llmProvider}::${llmModel}`}
              onChange={(event) => {
                const [nextProvider, nextModel] = event.target.value.split("::");
                if (nextProvider && nextModel) {
                  setLlmProvider(nextProvider);
                  setLlmModel(nextModel);
                  setValidationError(null);
                }
              }}
              className="min-h-12 w-full rounded-xl border border-slate-300 bg-white px-3.5 py-2.5 text-base text-slate-900"
            >
              {(["Google Gemini", "Anthropic Claude", "OpenAI ChatGPT"] as const).map(
                (groupLabel) => (
                  <optgroup key={groupLabel} label={groupLabel}>
                    {LLM_MODEL_OPTIONS.filter(
                      (option) => option.providerLabel === groupLabel,
                    ).map((option) => (
                      <option
                        key={`${option.provider}::${option.model}`}
                        value={`${option.provider}::${option.model}`}
                      >
                        {option.label}
                      </option>
                    ))}
                  </optgroup>
                ),
              )}
              {!LLM_MODEL_OPTIONS.some(
                (option) =>
                  option.provider === llmProvider && option.model === llmModel,
              ) ? (
                <option value={`${llmProvider}::${llmModel}`}>
                  {llmProvider} — {llmModel}
                </option>
              ) : null}
            </select>
            {llmProvider !== DEFAULT_LLM_PROVIDER ? (
              <span className="text-xs text-amber-700">
                Nota: actualmente el backend procesa solo Gemini; los demas proveedores requieren activacion en el servidor.
              </span>
            ) : (
              <span className="text-xs text-slate-500">
                Gemini es el motor activo por defecto para respuestas y vista previa.
              </span>
            )}
          </div>

          <div className="border-t border-slate-200 pt-3">
            <ToggleSwitch
              name="is_active"
              label="Asistente activo"
              description="Si lo pausas, dejara de responder automaticamente en su canal."
              checked={isActive}
              onChange={setIsActive}
            />
          </div>
        </div>
      </section>

      <section className="rounded-2xl border border-slate-200 bg-white p-5 sm:p-6">
        <h3 className="text-base font-semibold text-slate-900">
          Que puede hacer
        </h3>
        <p className="mt-0.5 text-sm text-slate-600">
          Activa o desactiva funciones segun lo que necesite tu negocio.
        </p>

        <div className="mt-4 divide-y divide-slate-200">
          <ToggleSwitch
            name="tool_catalog"
            label="Consultar catalogo y tarifas"
            description="Usa tus productos, servicios o estudios activos para informar precios y detalles."
            checked={enabledTools.catalog}
            onChange={(checked) =>
              setEnabledTools((prev) => ({ ...prev, catalog: checked }))
            }
          />
          <ToggleSwitch
            name="tool_leads"
            label="Registrar clientes interesados"
            description="Detecta interesados o solicitudes de cotizacion para seguimiento."
            checked={enabledTools.leads}
            onChange={(checked) =>
              setEnabledTools((prev) => ({ ...prev, leads: checked }))
            }
          />
          <ToggleSwitch
            name="tool_faq"
            label="Responder preguntas frecuentes"
            description="Responde dudas generales (horarios, ubicacion, preparacion o politicas)."
            checked={enabledTools.faq}
            onChange={(checked) =>
              setEnabledTools((prev) => ({ ...prev, faq: checked }))
            }
          />
          <ToggleSwitch
            name="tool_handoff"
            label="Pasar a una persona"
            description="Permite transferir la conversacion a un asesor cuando haga falta."
            checked={enabledTools.handoff}
            onChange={(checked) =>
              setEnabledTools((prev) => ({ ...prev, handoff: checked }))
            }
          />
        </div>
      </section>

      <section className="rounded-2xl border border-slate-200 bg-white p-5 sm:p-6">
        <div className="mb-4">
          <h3 className="text-base font-semibold text-slate-900">
            Horario de atencion
          </h3>
          <p className="mt-0.5 text-sm text-slate-600">
            Define cuando responde con normalidad y que mensaje enviar fuera de horario.
          </p>
        </div>

        <BusinessHoursEditor
          isAlwaysOpen={isAlwaysOpen}
          schedule={schedule}
          onAlwaysOpenChange={setIsAlwaysOpen}
          onScheduleChange={setSchedule}
        />
      </section>

      <details className="rounded-2xl border border-slate-200 bg-white p-5">
        <summary className="cursor-pointer text-sm font-semibold text-slate-800">
          Opciones tecnicas (canal vinculado)
        </summary>
        <div className="mt-4 flex flex-col gap-1.5 border-t border-slate-200 pt-4">
          <div className="flex flex-wrap items-center justify-between gap-2">
            <label
              htmlFor={channelIdInput}
              className="text-sm font-medium text-slate-800"
            >
              Canal vinculado (opcional)
            </label>
            <button
              type="button"
              onClick={() => setChannelIdValue(SANDBOX_TELEGRAM_CHANNEL_ID)}
              className="text-xs font-semibold text-[#141d24] underline-offset-2 hover:cursor-pointer hover:underline"
            >
              Usar Telegram Sandbox
            </button>
          </div>
          <input
            id={channelIdInput}
            name="channel_id"
            type="text"
            spellCheck={false}
            autoCorrect="off"
            autoCapitalize="none"
            value={channelIdValue}
            onChange={(event) => {
              setChannelIdValue(event.target.value);
              setValidationError(null);
            }}
            className="min-h-12 w-full rounded-xl border border-slate-300 bg-white px-3.5 py-2.5 font-mono text-base text-slate-900 sm:max-w-md"
            placeholder="Vacio = asistente por defecto"
          />
        </div>
      </details>

      <div className="flex flex-col gap-3 sm:flex-row sm:justify-end">
        <button
          type="submit"
          disabled={isSaving}
          className="inline-flex min-h-12 w-full items-center justify-center gap-2 rounded-xl bg-[#141d24] px-6 py-3 text-sm font-semibold text-white transition hover:cursor-pointer hover:bg-[#1e2c36] disabled:cursor-not-allowed disabled:opacity-60 sm:w-auto"
        >
          <LuSave aria-hidden="true" className="h-4 w-4 shrink-0" />
          <span>
            {isSaving
              ? "Guardando cambios..."
              : editingBot
                ? "Guardar cambios"
                : "Crear asistente"}
          </span>
        </button>
      </div>
    </form>
  );
};

export const BotEditorView = ({
  bots,
  selectedBotId,
  isLoading,
  isSaving,
  saveError,
  onSelectBot,
  onRefresh,
  onSaveBot,
  onOpenPreview,
}: BotEditorViewProps) => {
  const botSwitcherId = useId();

  const isCreatingNew = selectedBotId === "__new__";
  const activeBot = isCreatingNew
    ? null
    : bots.find((bot) => bot.id === selectedBotId) ?? bots[0] ?? null;

  return (
    <section aria-labelledby="assistant-heading" className="flex flex-col gap-5">
      <div className="flex flex-col gap-3 sm:flex-row sm:items-center sm:justify-between">
        <div>
          <h2 id="assistant-heading" className="text-xl font-semibold text-slate-900">
            Configurar asistente
          </h2>
          <p className="mt-0.5 text-sm text-slate-600">
            Ajusta como responde tu bot de prueba sin salir de esta pantalla.
          </p>
        </div>

        <div className="flex flex-wrap items-center gap-2">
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
            onClick={() => onSelectBot("__new__")}
            className="inline-flex min-h-11 items-center gap-1.5 rounded-xl border border-slate-300 bg-white px-4 py-2 text-sm font-semibold text-slate-900 transition hover:cursor-pointer hover:bg-slate-50"
          >
            <LuPlus aria-hidden="true" className="h-4 w-4 shrink-0" />
            <span>Nuevo asistente</span>
          </button>
        </div>
      </div>

      {bots.length > 1 || isCreatingNew ? (
        <div className="flex flex-wrap items-center gap-3 rounded-2xl border border-slate-200 bg-white px-4 py-3">
          <label
            htmlFor={botSwitcherId}
            className="text-sm font-medium text-slate-700"
          >
            Editando:
          </label>
          <select
            id={botSwitcherId}
            value={isCreatingNew ? "__new__" : (activeBot?.id ?? "")}
            onChange={(event) => onSelectBot(event.target.value)}
            className="min-h-11 flex-1 rounded-xl border border-slate-300 bg-white px-3 text-base text-slate-900 sm:max-w-xs"
          >
            {bots.map((bot) => (
              <option key={bot.id} value={bot.id}>
                {bot.name} ({bot.is_active ? "Activo" : "Pausado"})
              </option>
            ))}
            {isCreatingNew ? (
              <option value="__new__">Nuevo asistente</option>
            ) : null}
          </select>
        </div>
      ) : null}

      {isLoading && bots.length === 0 ? (
        <div className="rounded-2xl border border-slate-200 bg-white p-6 text-sm text-slate-600">
          Cargando configuracion del asistente...
        </div>
      ) : (
        <BotEditorForm
          key={activeBot?.id ?? "new-assistant"}
          editingBot={activeBot}
          isSaving={isSaving}
          saveError={saveError}
          onSaveBot={onSaveBot}
          onOpenPreview={onOpenPreview}
        />
      )}
    </section>
  );
};
