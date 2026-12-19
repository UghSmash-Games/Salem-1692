/**
 * One card face, framed — the shared piece behind the hand, the tryal row, the confess choices and
 * the end-of-game reveal, so those four cannot drift apart in size, corner radius or fallback.
 *
 * Art comes from the same `cardArt` registry the mirror uses: the Unity .jpgs copied to
 * public/cards/, with the host's exact label normalization. There is no second source of truth for
 * the images and no export step.
 *
 * ⚠️ A label we have no file for renders an EMPTY frame of the same size, never an <img> — a 404
 * and a broken-image icon on a player's phone mid-game is worse than a blank. The NAME is never
 * drawn inside the frame: every caller captions the card beneath it, so a card names itself once.
 *
 * ⛔ THIS COMPONENT ONLY EVER DRAWS A CARD IT IS HANDED A LABEL FOR. It has no face-down mode and
 * must not grow one that selects art from a hidden identity — the mirror's face-down tryals go
 * through TRYAL_BACK, a single shared image, for exactly that reason. The phone renders faces here
 * only because a player's own tryals are their own private_state.
 */

import { cardArt } from '../data/cardArt';

/** 2:3, the aspect of every file in public/cards (176×264). */
const SIZES = {
  /** Deck-rearrange rows: a RECOGNITION aid beside the card's name down a 40-row list — the
   *  printed title on the art is far too small to read at this size, and is not meant to be. */
  xs: 'w-[3rem] h-[4.5rem]',
  /** Tryal rows and confess choices: several on screen at once, all visible without scrolling. */
  sm: 'w-[5.25rem] h-[7.875rem]',
  /** The hand: big enough to read the card's own printed title. */
  md: 'w-[8.25rem] h-[12.375rem]',
} as const;

export type CardImageSize = keyof typeof SIZES;

export const CARD_WIDTH: Record<CardImageSize, string> = {
  xs: 'w-[3rem]',
  sm: 'w-[5.25rem]',
  md: 'w-[8.25rem]',
};

interface Props {
  label: string;
  size?: CardImageSize;
  /** Greys the art out — a card that cannot be played right now. Never the only cue. */
  dimmed?: boolean;
  /** Extra classes on the frame, for a caller's own selection ring. */
  className?: string;
}

export function CardImage({ label, size = 'md', dimmed = false, className = '' }: Props) {
  const art = cardArt(label);
  const frame = `${SIZES[size]} shrink-0 overflow-hidden rounded-lg shadow-md ${className}`;

  if (!art) {
    return <div className={`${frame} border-2 border-dashed border-parchment/30 bg-ink/50`} />;
  }

  return (
    <div className={`${frame} border border-parchment/25 bg-ink/40`}>
      <img
        src={art}
        /* Decorative: every caller renders the name as adjacent text, so alt text here would make
           each card announce itself twice. */
        alt=""
        draggable={false}
        className={`h-full w-full object-cover ${dimmed ? 'opacity-45 grayscale' : ''}`}
      />
    </div>
  );
}
