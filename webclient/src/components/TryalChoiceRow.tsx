/**
 * A row of the player's OWN face-down tryals, offered as a choice — "which one do I turn over?".
 *
 * Shared by the two confess surfaces (the in-turn `ConfessPrompt` and the masked confess window in
 * `SecretPhaseScreen`) so they cannot drift. That matters more here than ordinary tidiness: the
 * confess window's structure is a masking surface, and two hand-maintained copies of the same
 * choice UI are two chances for one of them to look different.
 *
 * Only ever handed the caller's own tryals (privateState) — same privacy boundary as
 * `TryalCardList`, and for the same reason it draws faces rather than backs.
 */

import type { TryalCardView } from '../socket/types';
import { CardImage } from './CardImage';

export interface TryalChoice {
  card: TryalCardView;
  /** Index into the player's FULL tryal array — what the host expects back, not a position
   *  within the filtered face-down subset. */
  index: number;
}

interface Props {
  choices: TryalChoice[];
  selectedIndex: number | null;
  onSelect: (index: number) => void;
}

export function TryalChoiceRow({ choices, selectedIndex, onSelect }: Props) {
  return (
    <div className="flex flex-wrap justify-center gap-3">
      {choices.map(({ card, index }) => {
        const isSelected = selectedIndex === index;
        return (
          <button
            key={index}
            type="button"
            onClick={() => onSelect(index)}
            aria-pressed={isSelected}
            data-selected={isSelected || undefined}
            className={`rounded-lg p-1 transition-colors ${
              isSelected ? 'bg-ember/25 ring-2 ring-ember' : ''
            }`}
          >
            <CardImage label={card.label} size="sm" />
            <span className="mt-1 flex items-center justify-center gap-1 text-[0.7rem] font-semibold leading-tight text-parchment">
              {/* Non-colour carrier for the choice — an ember ring alone is a hue cue. Empty when
                  unselected, so the button's text stays exactly the card's name. */}
              <span aria-hidden className="text-ember">
                {isSelected ? '✓' : ''}
              </span>
              {card.label}
            </span>
          </button>
        );
      })}
    </div>
  );
}
