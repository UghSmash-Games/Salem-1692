/**
 * HandList — the hand is rendered as card FACES in a swipeable strip.
 *
 * The art itself is the feature, so these assert the image a card resolves to, the name-only
 * fallback for a label we have no file for, and that the name survives alongside the art (the
 * rules, the host screen and the other players all speak in card names).
 */

import { describe, it, expect, vi } from 'vitest';
import { render, screen, fireEvent } from '@testing-library/react';
import { HandList } from './HandList';

describe('HandList', () => {
  it('shows the real card face for each card in hand', () => {
    // Queried through the DOM, not by role: the art carries alt="" (the name is rendered as
    // adjacent text, so alt would make every card announce itself twice), which puts the images
    // out of the accessibility tree by design.
    const { container } = render(<HandList hand={['Alibi', 'Black Cat']} />);

    const art = [...container.querySelectorAll('img')].map((img) => img.getAttribute('src'));

    // Normalization must match the host's: "Black Cat" → blackcat.jpg.
    expect(art).toEqual(['/cards/alibi.jpg', '/cards/blackcat.jpg']);
  });

  it('keeps the card NAME on screen next to the art', () => {
    render(<HandList hand={['Scapegoat']} />);
    expect(screen.getByText('Scapegoat')).toBeInTheDocument();
  });

  it('falls back to a name-only tile rather than a broken image', () => {
    // An unknown label must not emit a 404 and a broken-image icon on a player's phone.
    const { container } = render(<HandList hand={['Not A Real Card']} />);

    expect(container.querySelectorAll('img')).toHaveLength(0);
    expect(screen.getByText('Not A Real Card')).toBeInTheDocument();
  });

  it('lays the hand out as a horizontal scroller, not a wrapping grid', () => {
    // Asserted on the class because the mechanism IS a CSS overflow container and jsdom has no
    // layout to observe it through. A wrapping list would still render every card, so nothing
    // else here would catch the regression.
    render(<HandList hand={['Alibi', 'Curse', 'Piety']} />);
    expect(screen.getByTestId('hand-list').className).toContain('overflow-x-auto');
  });

  it('reports the index of a selected card', () => {
    const onSelect = vi.fn();
    render(
      <HandList hand={['Alibi', 'Curse']} selectable selectedIndex={null} onSelect={onSelect} />,
    );

    fireEvent.click(screen.getByRole('button', { name: /Curse/ }));
    expect(onSelect).toHaveBeenCalledWith(1);
  });

  it('greys the art of a card that cannot be played', () => {
    render(
      <HandList
        hand={['Robbery', 'Alibi']}
        selectable
        selectedIndex={null}
        onSelect={() => {}}
        disabledCards={['Robbery']}
      />,
    );

    const robbery = screen.getByRole('button', { name: /Robbery/ });
    expect(robbery.querySelector('img')?.className).toContain('grayscale');

    const alibi = screen.getByRole('button', { name: /Alibi/ });
    expect(alibi.querySelector('img')?.className).not.toContain('grayscale');
  });

  it('renders nothing but a note for an empty hand', () => {
    render(<HandList hand={[]} />);
    expect(screen.queryByTestId('hand-list')).not.toBeInTheDocument();
    expect(screen.getByText(/no cards in hand/i)).toBeInTheDocument();
  });
});
