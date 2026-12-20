/**
 * Renders ONLY the current player's own tryal cards (from privateState), as the card faces.
 * It never receives or renders another player's tryals — the data simply
 * isn't in this slice. This is a hard privacy boundary.
 *
 * 🔴 FACES, NOT BACKS, AND THAT IS THE POINT. A player may look at their own tryals at the
 * physical table, so their own phone shows what each card IS. The mirror's face-down tryals are
 * the opposite case and go through TRYAL_BACK — one shared image, so no code path can pick art
 * from an identity that screen was never sent. Do not blur the two.
 *
 * A WRAPPING ROW, NOT THE HAND'S SCROLL STRIP. A player holds a handful of tryals and needs to see
 * all of them at once to reason about what is left to reveal; the hand can run long, so it scrolls.
 * Same `CardImage` frame either way, one size down here.
 */

import type { TryalCardView } from '../socket/types';
import { CardImage } from './CardImage';

interface Props {
  tryals: TryalCardView[];
}

export function TryalCardList({ tryals }: Props) {
  if (tryals.length === 0) {
    return <p className="text-sm italic text-parchment/60">No tryal cards.</p>;
  }

  return (
    <div className="flex flex-wrap gap-3" data-testid="tryal-card-list">
      {tryals.map((card, i) => (
        <div key={i} className="flex flex-col items-center">
          {/* A revealed tryal is public knowledge and gone as a bluff; the ring marks it, and the
              word below carries the same fact without relying on the colour. */}
          <CardImage
            label={card.label}
            size="sm"
            className={card.faceUp ? 'ring-2 ring-ember' : ''}
          />
          <span
            className={`mt-1 text-center text-[0.7rem] font-semibold leading-tight ${
              card.faceUp ? 'text-ember' : 'text-parchment'
            }`}
          >
            {card.label}
            {card.faceUp && (
              <span className="block text-[0.65rem] font-normal opacity-80">(revealed)</span>
            )}
          </span>
        </div>
      ))}
    </div>
  );
}
