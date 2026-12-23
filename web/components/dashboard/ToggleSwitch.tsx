"use client";

import { useId } from "react";

interface ToggleSwitchProps {
  label: string;
  description?: string;
  checked: boolean;
  onChange: (checked: boolean) => void;
  name?: string;
}

export const ToggleSwitch = ({
  label,
  description,
  checked,
  onChange,
  name,
}: ToggleSwitchProps) => {
  const inputId = useId();
  const descriptionId = useId();

  return (
    <div className="flex min-h-12 items-center justify-between gap-4 py-2">
      <div className="flex flex-col">
        <label
          htmlFor={inputId}
          className="cursor-pointer text-sm font-medium text-slate-900"
        >
          {label}
        </label>
        {description ? (
          <span id={descriptionId} className="text-xs text-slate-600">
            {description}
          </span>
        ) : null}
      </div>

      <label
        htmlFor={inputId}
        className="relative inline-flex h-7 w-12 shrink-0 cursor-pointer items-center"
      >
        <input
          id={inputId}
          name={name}
          type="checkbox"
          checked={checked}
          aria-describedby={description ? descriptionId : undefined}
          onChange={(event) => onChange(event.target.checked)}
          className="peer sr-only"
        />
        <span
          aria-hidden="true"
          className="h-7 w-12 rounded-full border border-slate-300 bg-slate-200 transition-colors peer-checked:border-[#141d24] peer-checked:bg-[#141d24] peer-focus-visible:outline peer-focus-visible:outline-2 peer-focus-visible:outline-offset-2 peer-focus-visible:outline-[#141d24]"
        />
        <span
          aria-hidden="true"
          className="pointer-events-none absolute left-0.5 h-6 w-6 rounded-full bg-white shadow-sm transition-transform peer-checked:translate-x-5"
        />
      </label>
    </div>
  );
};
