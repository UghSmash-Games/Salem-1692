/**
 * `/join?code=ABCD` prefills the room code.
 *
 * This exists for the Android host, which opens this screen inside its own app to take a seat and
 * would otherwise be asking someone to read a code off the screen the panel is covering. But the
 * feature is general — a QR code or a shared link needs exactly this — so it is tested as a normal
 * property of the join screen, not as Android plumbing.
 *
 * 🔴 The load-bearing assertion is the LAST one: prefilling must NOT auto-join. A seat is claimed on
 * submit, and claiming one when a link is merely opened would take a seat for someone who was only
 * looking, under whatever name happened to be lying around. If someone ever "improves" this into an
 * auto-join, that test is what should stop them.
 */

import { describe, it, expect, beforeEach, afterEach, vi } from 'vitest';
import { render, screen } from '@testing-library/react';
import { JoinScreen } from './JoinScreen';
import { useGameStore } from '../store/gameStore';
import * as socketClient from '../socket/socketClient';

/** Point the screen at a URL without navigating the test runner. */
function withSearch(search: string) {
  window.history.replaceState({}, '', `/join${search}`);
}

const codeField = () => screen.getByLabelText(/room code/i) as HTMLInputElement;

beforeEach(() => {
  useGameStore.getState().reset();
  withSearch('');
});

afterEach(() => {
  vi.restoreAllMocks();
});

describe('join code prefill', () => {
  it('prefills the code from ?code=', () => {
    withSearch('?code=ABCD');
    render(<JoinScreen />);
    expect(codeField().value).toBe('ABCD');
  });

  it('normalises a lower-case code the same way typing it would', () => {
    withSearch('?code=abcd');
    render(<JoinScreen />);
    expect(codeField().value).toBe('ABCD');
  });

  it('leaves an empty field when there is no code at all', () => {
    render(<JoinScreen />);
    expect(codeField().value).toBe('');
  });

  it('treats a malformed code as absent rather than as an error', () => {
    // A link mangled in a chat app should leave something to type into, not a dead end.
    withSearch('?code=12%2034!!');
    render(<JoinScreen />);
    expect(codeField().value).toBe('');
    expect(screen.queryByRole('alert')).toBeNull();
  });

  it('truncates an over-long code to four letters', () => {
    withSearch('?code=ABCDEFGH');
    render(<JoinScreen />);
    expect(codeField().value).toBe('ABCD');
  });

  it('does NOT auto-join — the seat is only claimed on submit', () => {
    const joinRoom = vi.spyOn(socketClient, 'joinRoom');
    const connect = vi.spyOn(socketClient, 'connect');
    withSearch('?code=ABCD');
    render(<JoinScreen />);
    expect(joinRoom).not.toHaveBeenCalled();
    expect(connect).not.toHaveBeenCalled();
  });

  it('still requires a display name before the button is usable', () => {
    withSearch('?code=ABCD');
    render(<JoinScreen />);
    expect(screen.getByRole('button', { name: /join game/i })).toBeDisabled();
  });
});
