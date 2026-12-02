/**
 * HostAwayBanner — the host has lost its socket and the relay is holding the room open.
 *
 * WHY THIS EXISTS. Before the room was reservable, a host drop destroyed the game outright and
 * every phone was sent `room_closed`. Now the game survives — but from the phone's side a surviving
 * game and a dead one look identical: nothing arrives. Without this, a player sits in front of a
 * frozen screen with no explanation and reasonably concludes the app is broken, and the single
 * worst thing they can then do is leave.
 *
 * So the copy does two jobs: it says this is not their fault or their device's, and it says what
 * will fix it — which is the HOST's screen, not anything they can reach.
 *
 * Style: a fixed banner, NOT a full-screen takeover. The board behind it is still accurate and
 * worth reading, and a modal would imply the game is over. z-30 keeps it under PublicRevealToast
 * (z-40) and RevealOverlay (z-50), both of which are dramatic beats that should win. It does not
 * auto-dismiss — it is a live status, cleared only by `host_reconnected` or `room_closed`.
 *
 * Shared by the phone and the mirror. Both learn it from no-payload events, which is exactly what
 * makes the fact safe to broadcast: it says the host is unreachable and nothing about the game.
 */

import { useGameStore } from '../store/gameStore';

export function HostAwayBanner() {
  const hostAway = useGameStore((s) => s.session.hostAway);

  if (!hostAway) return null;

  return (
    <div
      className="pointer-events-none fixed inset-x-0 top-0 z-30 flex justify-center px-4 pt-3"
      // Politely announced rather than asserted: a screen reader should hear it, but it must not
      // interrupt a prompt the player is part-way through answering.
      role="status"
      aria-live="polite"
      data-testid="host-away-banner"
    >
      <div className="max-w-md rounded-md border border-ember/60 bg-ink/95 px-4 py-2 text-center shadow-lg">
        <p className="text-sm font-semibold text-ember">Waiting for the host</p>
        <p className="mt-0.5 text-xs text-parchment/80">
          The game is still here and your cards are safe. Check the host&apos;s screen.
        </p>
      </div>
    </div>
  );
}
