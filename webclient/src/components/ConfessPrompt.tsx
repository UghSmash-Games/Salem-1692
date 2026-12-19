/**
 * Confess prompt — shown to all players during the night confess window.
 * Tapping a tryal card reveals it for immunity. Anyone may confess, so this
 * prompt is genuinely identical for everyone (no masking concern here).
 *
 * The card choices come from the shared `TryalChoiceRow`, the same component the masked confess
 * window uses, so the two confess surfaces stay identical.
 */

import { useState } from 'react';
import type { TryalCardView } from '../socket/types';
import { TryalChoiceRow } from './TryalChoiceRow';

interface Props {
  tryals: TryalCardView[];
  onConfess: (tryalIndex: number) => void;
}

export function ConfessPrompt({ tryals, onConfess }: Props) {
  const [selected, setSelected] = useState<number | null>(null);

  const faceDown = tryals
    .map((card, index) => ({ card, index }))
    .filter(({ card }) => !card.faceUp);

  return (
    <div className="flex flex-col gap-4" data-testid="confess-prompt">
      <p className="text-sm text-parchment/80">
        Reveal a tryal card to confess for immunity, or wait.
      </p>
      <TryalChoiceRow choices={faceDown} selectedIndex={selected} onSelect={setSelected} />
      <button
        type="button"
        disabled={selected === null}
        onClick={() => selected !== null && onConfess(selected)}
        className="rounded-md bg-ember px-4 py-3 font-semibold text-parchment disabled:opacity-40"
      >
        Confess
      </button>
    </div>
  );
}
