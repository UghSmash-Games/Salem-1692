/**
 * The player's own hand, rendered as the ACTUAL CARD FACES in a horizontal strip the player
 * swipes through. On the idle screen cards are display-only; on the action screen they are
 * selectable.
 *
 * WHY A NATIVE SCROLL CONTAINER, NOT A GESTURE LIBRARY. `overflow-x-auto` + scroll snapping gives
 * touch momentum, trackpad and mouse-wheel scrolling, keyboard focus scrolling, and screen-reader
 * behaviour for free, all matching what the phone's browser does everywhere else. A hand-rolled
 * swipe handler would have to re-earn every one of those and would fight the page's own vertical
 * scroll on a phone.
 *
 * ⚠️ THE CARD NAME STAYS ON SCREEN, under the art. The art is the point of this component, but a
 * name is what the rules, the host screen and the other players all say out loud — and several of
 * these faces are hard to tell apart at thumbnail size. The accessible name of each button is
 * therefore the card's name, which is also what the colour-independence tests select on.
 *
 * Art comes from the same `cardArt` registry the mirror uses, so there is no second source of truth
 * for the images. An unknown label returns null and we render a name-only tile at the same size —
 * never a broken-image icon.
 */

import { cardArt } from '../data/cardArt';

interface Props {
  hand: string[];
  selectable?: boolean;
  selectedIndex?: number | null;
  onSelect?: (index: number) => void;
  /** Card NAMES that can't be played right now (host-computed, e.g. Robbery/Scapegoat
   *  with fewer than 3 players alive). Rendered greyed-out and non-selectable. */
  disabledCards?: string[];
}

/** 2:3, the aspect of every file in public/cards (176×264). Fixed width so a partly-visible
 *  neighbour peeks in at the edge — that peek IS the affordance that the strip scrolls. */
const CARD_W = 'w-[8.25rem]';
const CARD_H = 'h-[12.375rem]';

/** The face, or — for a label we have no file for — an empty frame of the same size. The NAME is
 *  never drawn here: it is the caption below, so every card names itself exactly once. */
function CardFace({ art, dimmed }: { art: string | null; dimmed?: boolean }) {
  const frame = `${CARD_W} ${CARD_H} overflow-hidden rounded-lg shadow-md`;

  if (!art) {
    return <div className={`${frame} border-2 border-dashed border-parchment/30 bg-ink/50`} />;
  }

  return (
    <div className={`${frame} border border-parchment/25 bg-ink/40`}>
      <img
        src={art}
        /* Decorative: the name is rendered as the caption below, so alt text here would make
           every card announce itself twice. */
        alt=""
        draggable={false}
        className={`h-full w-full object-cover ${dimmed ? 'opacity-45 grayscale' : ''}`}
      />
    </div>
  );
}

export function HandList({
  hand,
  selectable = false,
  selectedIndex = null,
  onSelect,
  disabledCards = [],
}: Props) {
  if (hand.length === 0) {
    return <p className="text-sm italic text-parchment/60">No cards in hand.</p>;
  }

  return (
    <ul
      /* -mx-5 px-5 cancels the screens' own page padding so a card can sit against the screen edge
         while scrolled, instead of stopping short of it and looking like the end of the list. */
      className="-mx-5 flex snap-x gap-3 overflow-x-auto px-5 pb-2"
      data-testid="hand-list"
    >
      {hand.map((card, i) => {
        const isSelected = selectable && selectedIndex === i;
        const isDisabled = selectable && disabledCards.includes(card);
        const art = cardArt(card);
        const name = (
          <span className="mt-1 block text-center text-xs font-semibold leading-tight">
            {card}
          </span>
        );

        if (!selectable) {
          return (
            <li key={i} className={`${CARD_W} shrink-0 snap-center text-parchment`}>
              <CardFace art={art} />
              {name}
            </li>
          );
        }

        return (
          <li key={i} className="shrink-0 snap-center">
            <button
              type="button"
              disabled={isDisabled}
              onClick={(e) => {
                onSelect?.(i);
                // Centre the tapped card, which confirms the tap and reveals its neighbours.
                // Optional-called: jsdom does not implement scrollIntoView.
                e.currentTarget.scrollIntoView?.({
                  behavior: 'smooth',
                  block: 'nearest',
                  inline: 'center',
                });
              }}
              aria-pressed={isSelected}
              data-disabled={isDisabled || undefined}
              data-selected={isSelected || undefined}
              className={`${CARD_W} rounded-lg p-1 transition-colors ${
                isDisabled
                  ? 'cursor-not-allowed text-parchment/40'
                  : isSelected
                    ? 'bg-candle/25 text-parchment ring-2 ring-candle'
                    : 'text-parchment'
              }`}
            >
              <CardFace art={art} dimmed={isDisabled} />
              {/* Non-colour carriers: ✓ for the chosen card, — for one that cannot be played.
                  A ring or a grey wash alone reads as "just styled" to plenty of players. */}
              <span className="mt-1 flex items-center justify-center gap-1 text-xs font-semibold leading-tight">
                <span aria-hidden className="text-candle">
                  {isSelected ? '✓' : isDisabled ? '—' : ''}
                </span>
                {card}
              </span>
              {isDisabled && (
                <span className="block text-center text-[0.65rem] italic text-parchment/50">
                  can’t play
                </span>
              )}
            </button>
          </li>
        );
      })}
    </ul>
  );
}
