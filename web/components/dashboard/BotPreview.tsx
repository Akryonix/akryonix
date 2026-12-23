"use client";

import { useId, useState } from "react";
import { LuSend, LuTrash2 } from "react-icons/lu";
import { previewBot } from "@/lib/botia/api";
import type { BotResponse, PreviewResponse } from "@/lib/botia/types";

interface BotPreviewProps {
  tenantId: string;
  bots: BotResponse[];
  initialBotId: string | null;
}

interface PreviewTurn {
  id: string;
  prompt: string;
  response: PreviewResponse;
}

const SAMPLE_PROMPTS: readonly string[] = [
  "Hola, que productos o servicios tienen disponibles?",
  "Cual es el precio y que incluye?",
  "En que horario atienden?",
];

export const BotPreview = ({
  tenantId,
  bots,
  initialBotId,
}: BotPreviewProps) => {
  const selectId = useId();
  const promptId = useId();

  const [selectedBotId, setSelectedBotId] = useState(
    initialBotId ?? bots[0]?.id ?? "",
  );
  const [messageText, setMessageText] = useState("");
  const [isSending, setIsSending] = useState(false);
  const [errorMessage, setErrorMessage] = useState<string | null>(null);
  const [turns, setTurns] = useState<PreviewTurn[]>([]);

  const activeBotId = bots.some((bot) => bot.id === selectedBotId)
    ? selectedBotId
    : initialBotId && bots.some((bot) => bot.id === initialBotId)
      ? initialBotId
      : (bots[0]?.id ?? "");

  const sendPreviewText = async (rawText: string) => {
    const trimmed = rawText.trim();
    if (!activeBotId) {
      setErrorMessage("Selecciona un asistente para probar.");
      return;
    }

    if (!trimmed) {
      setErrorMessage("Escribe un mensaje antes de enviar.");
      return;
    }

    setIsSending(true);
    setErrorMessage(null);

    try {
      const response = await previewBot(
        tenantId,
        activeBotId,
        { text: trimmed },
      );

      setTurns((prev) => [
        ...prev,
        { id: `turn-${Date.now()}`, prompt: trimmed, response },
      ]);
      setMessageText("");
    } catch (error) {
      const message =
        error instanceof Error
          ? error.message
          : "No se pudo obtener respuesta del asistente.";
      setErrorMessage(message);
    } finally {
      setIsSending(false);
    }
  };

  const handleSubmit = async (event: React.FormEvent<HTMLFormElement>) => {
    event.preventDefault();
    await sendPreviewText(messageText);
  };

  const handleKeyDown = (event: React.KeyboardEvent<HTMLTextAreaElement>) => {
    if (
      event.key === "Enter" &&
      !event.shiftKey &&
      !event.nativeEvent.isComposing
    ) {
      event.preventDefault();
      if (!isSending) {
        void sendPreviewText(messageText);
      }
    }
  };

  return (
    <section aria-labelledby="preview-heading" className="flex flex-col gap-5 pb-8">
      <div>
        <h2 id="preview-heading" className="text-xl font-semibold text-slate-900">
          Probar chat
        </h2>
        <p className="mt-0.5 text-sm text-slate-600">
          Simula preguntas de un cliente para revisar como responde tu asistente con el catalogo actual.
        </p>
      </div>

      {bots.length === 0 ? (
        <div className="rounded-2xl border border-slate-200 bg-white p-6 text-sm text-slate-600">
          Crea primero un asistente en la seccion Asistente para poder probar respuestas aqui.
        </div>
      ) : (
        <div className="mx-auto flex w-full max-w-3xl flex-col overflow-hidden rounded-2xl border border-slate-200 bg-white shadow-xs">
          <div className="flex flex-wrap items-center justify-between gap-3 border-b border-slate-200 bg-slate-50 px-4 py-3">
            <div className="flex flex-1 items-center gap-2.5">
              <label
                htmlFor={selectId}
                className="shrink-0 text-xs font-semibold uppercase tracking-wide text-slate-500"
              >
                Asistente
              </label>
              <select
                id={selectId}
                name="bot_id"
                value={activeBotId}
                onChange={(event) => {
                  setSelectedBotId(event.target.value);
                  setErrorMessage(null);
                }}
                className="min-h-10 w-full rounded-xl border border-slate-300 bg-white px-3 text-sm font-medium text-slate-900 sm:max-w-xs"
              >
                {bots.map((bot) => (
                  <option key={bot.id} value={bot.id}>
                    {bot.name}
                  </option>
                ))}
              </select>
            </div>

            {turns.length > 0 ? (
              <button
                type="button"
                onClick={() => setTurns([])}
                className="inline-flex min-h-9 items-center gap-1.5 rounded-lg border border-slate-300 bg-white px-3 text-xs font-medium text-slate-700 transition hover:cursor-pointer hover:bg-slate-100"
              >
                <LuTrash2 aria-hidden="true" className="h-3.5 w-3.5 shrink-0" />
                <span>Limpiar chat</span>
              </button>
            ) : null}
          </div>

          <div
            aria-live="polite"
            className="flex min-h-72 max-h-[52dvh] flex-col gap-4 overflow-y-auto bg-[#f8fafc] p-4 sm:p-5"
          >
            {turns.length === 0 ? (
              <div className="my-auto flex flex-col items-center gap-3 text-center">
                <p className="text-sm text-slate-600">
                  Envia un mensaje de prueba o elige una pregunta rapida:
                </p>
                <div className="flex flex-wrap justify-center gap-2">
                  {SAMPLE_PROMPTS.map((sample) => (
                    <button
                      key={sample}
                      type="button"
                      disabled={isSending}
                      onClick={() => void sendPreviewText(sample)}
                      className="min-h-10 rounded-xl border border-slate-300 bg-white px-3.5 py-2 text-xs font-medium text-slate-700 transition hover:cursor-pointer hover:border-slate-400 hover:bg-slate-50 disabled:cursor-not-allowed disabled:opacity-50"
                    >
                      {sample}
                    </button>
                  ))}
                </div>
              </div>
            ) : (
              <ul className="flex flex-col gap-4">
                {turns.map((turn) => (
                  <li key={turn.id} className="flex flex-col gap-2.5">
                    <div className="ml-auto max-w-[85%] rounded-2xl rounded-br-xs bg-[#141d24] px-4 py-2.5 text-sm text-white">
                      <p className="whitespace-pre-wrap">{turn.prompt}</p>
                    </div>

                    <div className="mr-auto max-w-[88%] rounded-2xl rounded-bl-xs border border-slate-200 bg-white px-4 py-3 text-sm text-slate-900 shadow-2xs">
                      <p className="whitespace-pre-wrap leading-relaxed">
                        {turn.response.text}
                      </p>
                      <p className="mt-2 text-[11px] text-slate-400">
                        Consumo: {turn.response.input_tokens} entrada ·{" "}
                        {turn.response.output_tokens} salida
                      </p>
                    </div>
                  </li>
                ))}
              </ul>
            )}
          </div>

          <form
            onSubmit={handleSubmit}
            className="flex flex-col gap-2.5 border-t border-slate-200 bg-white p-3.5 sm:p-4"
          >
            {errorMessage ? (
              <div
                role="alert"
                className="rounded-xl border border-rose-300 bg-rose-50 px-3 py-2 text-xs text-rose-800"
              >
                {errorMessage}
              </div>
            ) : null}

            <div className="flex flex-col gap-2 sm:flex-row sm:items-end">
              <label htmlFor={promptId} className="sr-only">
                Mensaje de prueba
              </label>
              <textarea
                id={promptId}
                name="preview_text"
                rows={2}
                enterKeyHint="send"
                value={messageText}
                onChange={(event) => {
                  setMessageText(event.target.value);
                  setErrorMessage(null);
                }}
                onKeyDown={handleKeyDown}
                placeholder="Escribe como si fueras un cliente..."
                className="w-full flex-1 rounded-xl border border-slate-300 bg-white px-3.5 py-2.5 text-base text-slate-900 placeholder:text-slate-400"
              />
              <button
                type="submit"
                disabled={isSending}
                className="inline-flex min-h-12 shrink-0 items-center justify-center gap-2 rounded-xl bg-[#141d24] px-5 py-2.5 text-sm font-semibold text-white transition hover:cursor-pointer hover:bg-[#1e2c36] disabled:cursor-not-allowed disabled:opacity-60"
              >
                <LuSend aria-hidden="true" className="h-4 w-4 shrink-0" />
                <span>{isSending ? "Enviando..." : "Enviar"}</span>
              </button>
            </div>
            <p className="text-xs text-slate-500">
              Cada prueba se evalua por separado y no queda guardada en la base de datos.
            </p>
          </form>
        </div>
      )}
    </section>
  );
};
