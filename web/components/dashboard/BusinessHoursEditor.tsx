"use client";

import { useId } from "react";
import { LuClock, LuPlus, LuTrash2 } from "react-icons/lu";
import type {
  BusinessHoursMode,
  BusinessHoursSchedule,
  DayKey,
  TimeRangeDto,
} from "@/lib/botia/types";
import { DAY_OPTIONS, TIME_ZONE_OPTIONS } from "@/lib/botia/types";

interface BusinessHoursEditorProps {
  isAlwaysOpen: boolean;
  schedule: BusinessHoursSchedule;
  onAlwaysOpenChange: (nextAlwaysOpen: boolean) => void;
  onScheduleChange: (nextSchedule: BusinessHoursSchedule) => void;
}

const DEFAULT_RANGE: TimeRangeDto = { open: "08:00", close: "18:00" };

export const BusinessHoursEditor = ({
  isAlwaysOpen,
  schedule,
  onAlwaysOpenChange,
  onScheduleChange,
}: BusinessHoursEditorProps) => {
  const timeZoneSelectId = useId();
  const customTimeZoneId = useId();
  const messageId = useId();

  const isPresetZone = TIME_ZONE_OPTIONS.some(
    (option) => option.value === schedule.time_zone,
  );

  const handleModeChange = (mode: BusinessHoursMode) => {
    onScheduleChange({ ...schedule, mode });
  };

  const handleToggleDay = (dayKey: DayKey, enabled: boolean) => {
    const nextDays = { ...schedule.days };
    if (enabled) {
      nextDays[dayKey] = nextDays[dayKey]?.length
        ? nextDays[dayKey]
        : [{ ...DEFAULT_RANGE }];
    } else {
      delete nextDays[dayKey];
    }
    onScheduleChange({ ...schedule, days: nextDays });
  };

  const handleRangeChange = (
    dayKey: DayKey,
    index: number,
    field: "open" | "close",
    value: string,
  ) => {
    const existing = schedule.days[dayKey] ?? [];
    const updated = existing.map((range, itemIndex) =>
      itemIndex === index ? { ...range, [field]: value } : range,
    );
    onScheduleChange({
      ...schedule,
      days: { ...schedule.days, [dayKey]: updated },
    });
  };

  const handleAddRange = (dayKey: DayKey) => {
    const existing = schedule.days[dayKey] ?? [];
    const nextRange =
      existing.length > 0
        ? { open: "14:00", close: "18:00" }
        : { ...DEFAULT_RANGE };

    onScheduleChange({
      ...schedule,
      days: { ...schedule.days, [dayKey]: [...existing, nextRange] },
    });
  };

  const handleRemoveRange = (dayKey: DayKey, index: number) => {
    const existing = schedule.days[dayKey] ?? [];
    const filtered = existing.filter((_, itemIndex) => itemIndex !== index);
    const nextDays = { ...schedule.days };
    if (filtered.length === 0) {
      delete nextDays[dayKey];
    } else {
      nextDays[dayKey] = filtered;
    }
    onScheduleChange({ ...schedule, days: nextDays });
  };

  return (
    <div className="flex flex-col gap-5">
      <div className="inline-grid w-full grid-cols-2 rounded-xl border border-slate-200 bg-slate-100 p-1 sm:w-auto sm:self-start">
        <button
          type="button"
          aria-pressed={isAlwaysOpen}
          onClick={() => onAlwaysOpenChange(true)}
          className={
            isAlwaysOpen
              ? "inline-flex min-h-11 items-center justify-center gap-1.5 rounded-lg bg-white px-4 py-2 text-sm font-semibold text-slate-900 shadow-xs hover:cursor-pointer"
              : "inline-flex min-h-11 items-center justify-center gap-1.5 rounded-lg px-4 py-2 text-sm font-medium text-slate-600 transition hover:cursor-pointer hover:text-slate-900"
          }
        >
          <LuClock aria-hidden="true" className="h-4 w-4 shrink-0" />
          <span>Siempre abierto (24/7)</span>
        </button>
        <button
          type="button"
          aria-pressed={!isAlwaysOpen}
          onClick={() => onAlwaysOpenChange(false)}
          className={
            !isAlwaysOpen
              ? "min-h-11 rounded-lg bg-white px-4 py-2 text-sm font-semibold text-slate-900 shadow-xs hover:cursor-pointer"
              : "min-h-11 rounded-lg px-4 py-2 text-sm font-medium text-slate-600 transition hover:cursor-pointer hover:text-slate-900"
          }
        >
          Definir horario
        </button>
      </div>

      {isAlwaysOpen ? (
        <p className="text-sm text-slate-600">
          El asistente responde y puede transferir a un asesor a cualquier hora del dia.
        </p>
      ) : (
        <div className="flex flex-col gap-5 border-t border-slate-200 pt-5">
          <div className="grid gap-4 sm:grid-cols-2">
            <div className="flex flex-col gap-1.5">
              <label
                htmlFor={timeZoneSelectId}
                className="text-sm font-medium text-slate-800"
              >
                Pais / zona horaria
              </label>
              <select
                id={timeZoneSelectId}
                name="time_zone_preset"
                value={isPresetZone ? schedule.time_zone : "__custom__"}
                onChange={(event) => {
                  const value = event.target.value;
                  onScheduleChange({
                    ...schedule,
                    time_zone: value === "__custom__" ? "" : value,
                  });
                }}
                className="min-h-12 w-full rounded-xl border border-slate-300 bg-white px-3.5 py-2.5 text-base text-slate-900"
              >
                {TIME_ZONE_OPTIONS.map((option) => (
                  <option key={option.value} value={option.value}>
                    {option.label}
                  </option>
                ))}
                <option value="__custom__">Otra zona horaria...</option>
              </select>
            </div>

            {!isPresetZone ? (
              <div className="flex flex-col gap-1.5">
                <label
                  htmlFor={customTimeZoneId}
                  className="text-sm font-medium text-slate-800"
                >
                  Codigo de zona horaria <span aria-hidden="true">*</span>
                </label>
                <input
                  id={customTimeZoneId}
                  name="time_zone"
                  type="text"
                  required
                  spellCheck={false}
                  autoCorrect="off"
                  autoCapitalize="none"
                  value={schedule.time_zone}
                  onChange={(event) =>
                    onScheduleChange({ ...schedule, time_zone: event.target.value })
                  }
                  className="min-h-12 w-full rounded-xl border border-slate-300 bg-white px-3.5 py-2.5 text-base text-slate-900"
                  placeholder="Ej. America/Panama"
                />
              </div>
            ) : null}
          </div>

          <fieldset className="flex flex-col gap-2.5">
            <legend className="text-sm font-medium text-slate-800">
              Que hacer cuando escriben fuera de horario
            </legend>
            <div className="grid gap-3 sm:grid-cols-2">
              <label className="flex min-h-12 cursor-pointer items-start gap-3 rounded-xl border border-slate-300 bg-white p-3.5 transition has-[:checked]:border-[#141d24] has-[:checked]:bg-[#141d24]/5">
                <input
                  type="radio"
                  name="business_hours_mode"
                  value="handoff_only"
                  checked={schedule.mode === "handoff_only"}
                  onChange={() => handleModeChange("handoff_only")}
                  className="mt-0.5 h-5 w-5 shrink-0 accent-[#141d24]"
                />
                <span className="text-sm">
                  <span className="block font-medium text-[#141d24]">
                    Seguir respondiendo sin traspaso
                  </span>
                  <span className="mt-0.5 block text-xs text-slate-600">
                    La IA atiende normal, pero no pasa a un asesor humano.
                  </span>
                </span>
              </label>

              <label className="flex min-h-12 cursor-pointer items-start gap-3 rounded-xl border border-slate-300 bg-white p-3.5 transition has-[:checked]:border-[#141d24] has-[:checked]:bg-[#141d24]/5">
                <input
                  type="radio"
                  name="business_hours_mode"
                  value="full"
                  checked={schedule.mode === "full"}
                  onChange={() => handleModeChange("full")}
                  className="mt-0.5 h-5 w-5 shrink-0 accent-[#141d24]"
                />
                <span className="text-sm">
                  <span className="block font-medium text-[#141d24]">
                    Enviar solo mensaje de cierre
                  </span>
                  <span className="mt-0.5 block text-xs text-slate-600">
                    Pausa la IA y avisa el horario de atencion.
                  </span>
                </span>
              </label>
            </div>
          </fieldset>

          <div className="flex flex-col gap-1.5">
            <label htmlFor={messageId} className="text-sm font-medium text-slate-800">
              Mensaje de fuera de horario <span aria-hidden="true">*</span>
            </label>
            <textarea
              id={messageId}
              name="out_of_hours_message"
              required
              rows={2}
              value={schedule.out_of_hours_message}
              onChange={(event) =>
                onScheduleChange({
                  ...schedule,
                  out_of_hours_message: event.target.value,
                })
              }
              className="w-full rounded-xl border border-slate-300 bg-white px-3.5 py-2.5 text-base text-slate-900"
              placeholder="Atendemos de lunes a viernes de 08:00 a 18:00."
            />
          </div>

          <div className="flex flex-col gap-2">
            <span className="text-sm font-medium text-slate-800">
              Dias y horas de atencion
            </span>
            <div className="divide-y divide-slate-200 rounded-xl border border-slate-200 bg-slate-50/60">
              {DAY_OPTIONS.map((day) => {
                const ranges = schedule.days[day.key] ?? [];
                const isDayEnabled = ranges.length > 0;

                return (
                  <div
                    key={day.key}
                    className="flex flex-col gap-3 p-3.5 sm:flex-row sm:items-start sm:justify-between"
                  >
                    <div className="flex min-h-10 items-center justify-between gap-4 sm:min-w-36 sm:justify-start">
                      <label className="flex cursor-pointer items-center gap-2.5 text-sm font-medium text-slate-900">
                        <input
                          type="checkbox"
                          checked={isDayEnabled}
                          onChange={(event) =>
                            handleToggleDay(day.key, event.target.checked)
                          }
                          className="h-5 w-5 rounded border-slate-400 accent-[#141d24]"
                        />
                        <span>{day.label}</span>
                      </label>
                      {!isDayEnabled ? (
                        <span className="text-xs text-slate-500 sm:hidden">
                          Cerrado
                        </span>
                      ) : null}
                    </div>

                    {isDayEnabled ? (
                      <div className="flex flex-1 flex-col gap-2 sm:items-end">
                        {ranges.map((range, index) => (
                          <div
                            key={`${day.key}-${index}`}
                            className="flex flex-wrap items-center gap-2"
                          >
                            <input
                              type="time"
                              value={range.open}
                              aria-label={`Apertura ${day.label} franja ${index + 1}`}
                              onChange={(event) =>
                                handleRangeChange(
                                  day.key,
                                  index,
                                  "open",
                                  event.target.value,
                                )
                              }
                              className="min-h-11 rounded-lg border border-slate-300 bg-white px-2.5 text-base text-slate-900"
                            />
                            <span className="text-xs text-slate-500">a</span>
                            <input
                              type="time"
                              value={range.close}
                              aria-label={`Cierre ${day.label} franja ${index + 1}`}
                              onChange={(event) =>
                                handleRangeChange(
                                  day.key,
                                  index,
                                  "close",
                                  event.target.value,
                                )
                              }
                              className="min-h-11 rounded-lg border border-slate-300 bg-white px-2.5 text-base text-slate-900"
                            />
                            <button
                              type="button"
                              onClick={() => handleRemoveRange(day.key, index)}
                              className="inline-flex min-h-11 items-center gap-1.5 rounded-lg border border-slate-300 bg-white px-3 text-xs font-medium text-slate-700 transition hover:cursor-pointer hover:bg-slate-100"
                            >
                              <LuTrash2 aria-hidden="true" className="h-3.5 w-3.5 shrink-0" />
                              <span>Quitar</span>
                            </button>
                          </div>
                        ))}
                        <button
                          type="button"
                          onClick={() => handleAddRange(day.key)}
                          className="inline-flex items-center gap-1 self-start text-xs font-semibold text-[#141d24] underline-offset-2 hover:cursor-pointer hover:underline sm:self-end"
                        >
                          <LuPlus aria-hidden="true" className="h-3.5 w-3.5 shrink-0" />
                          <span>Agregar otro horario</span>
                        </button>
                      </div>
                    ) : (
                      <span className="hidden py-2 text-xs text-slate-500 sm:inline">
                        Cerrado
                      </span>
                    )}
                  </div>
                );
              })}
            </div>
          </div>
        </div>
      )}
    </div>
  );
};
