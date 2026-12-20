/**
 * ConfessPrompt — the player picks one of their OWN face-down tryals to turn over for immunity.
 *
 * The index it reports is the one that matters: the host expects a position in the player's FULL
 * tryal array, not in the filtered face-down subset shown. Off by one here reveals the wrong card.
 */

import { describe, it, expect, vi } from 'vitest';
import { render, screen, fireEvent } from '@testing-library/react';
import { ConfessPrompt } from './ConfessPrompt';

const TRYALS = [
  { label: 'Not a Witch', faceUp: false },
  { label: 'Witch', faceUp: true }, // already revealed — must not be offered
  { label: 'Constable', faceUp: false },
];

describe('ConfessPrompt', () => {
  it('offers only the face-down tryals, as card faces', () => {
    const { container } = render(<ConfessPrompt tryals={TRYALS} onConfess={() => {}} />);

    const art = [...container.querySelectorAll('img')].map((img) => img.getAttribute('src'));
    expect(art).toEqual(['/cards/notawitch.jpg', '/cards/constable.jpg']);
    expect(screen.queryByRole('button', { name: /^Witch/ })).not.toBeInTheDocument();
  });

  it('confesses with the index into the FULL tryal array, not the offered subset', () => {
    const onConfess = vi.fn();
    render(<ConfessPrompt tryals={TRYALS} onConfess={onConfess} />);

    // Constable is the SECOND option shown but the THIRD tryal the player holds.
    fireEvent.click(screen.getByRole('button', { name: /Constable/ }));
    fireEvent.click(screen.getByRole('button', { name: 'Confess' }));

    expect(onConfess).toHaveBeenCalledWith(2);
  });

  it('marks the chosen card with more than a colour', () => {
    render(<ConfessPrompt tryals={TRYALS} onConfess={() => {}} />);

    const constable = screen.getByRole('button', { name: /Constable/ });
    expect(constable).toHaveAttribute('aria-pressed', 'false');

    fireEvent.click(constable);
    expect(constable).toHaveAttribute('aria-pressed', 'true');
    expect(constable).toHaveTextContent('\u2713');
  });

  it('cannot confess before a card is chosen', () => {
    render(<ConfessPrompt tryals={TRYALS} onConfess={() => {}} />);
    expect(screen.getByRole('button', { name: 'Confess' })).toBeDisabled();
  });
});
